using System.Buffers.Binary;
using System.Security.Cryptography;
using PartitionEditor.Core;

namespace PartitionEditor.Raw;

public sealed record ToolProgress(double Fraction, string Status);

/// <summary>What a dangerous tool is about to do. Blockers prevent running; warnings must be acknowledged.</summary>
public sealed class ToolPlan
{
    public List<string> Blockers { get; } = [];
    public List<string> Warnings { get; } = [];
    public List<string> Steps { get; } = [];
    public bool CanRun => Blockers.Count == 0;
}

/// <summary>
/// The GParted-class engine: raw sector copying and direct partition-table rewriting.
/// Windows does not supervise any of this. A bug, a power cut or a failing drive in the middle
/// of one of these operations can destroy every partition on the disk.
/// Each tool saves a partition-table backup first and refuses to touch the running Windows' disk.
/// </summary>
public sealed unsafe partial class DangerousTools(StorageService storage)
{
    private const int MaxChunk = 4 * 1024 * 1024;

    public Action<string> Log { get; set; } = _ => { };

    // ================================================================== shared guards

    private DiskModel DiskInfo(int disk) => storage.GetDisk(disk) ?? throw new InvalidOperationException($"Disk {disk} not found.");

    private static void GuardNotProtected(DiskModel d, ToolPlan plan)
    {
        if (d.IsProtected) plan.Blockers.Add($"Disk {d.Number} holds the running Windows installation. Dangerous tools never write to it.");
        if (d.IsReadOnly) plan.Blockers.Add($"Disk {d.Number} is read-only.");
    }

    private TableBackup Backup(RawDisk raw, string reason)
    {
        var name = storage.GetDisk(raw.Number)?.FriendlyName ?? "";
        var b = Backups.SaveTable(raw, name, reason);
        Log($"Partition table backup saved: {b.FilePath}");
        return b;
    }

    /// <summary>
    /// Writes an empty table, releases the volume locks and waits until Windows has removed the old partition and
    /// volume devices. Only then may the new entries be written: if the old devices are still alive when partitions
    /// reappear at the same offsets, Windows keeps them and they never get a volume name (no drive letter, not mountable).
    /// </summary>
    private void EmptyTableAndRelease(RawDisk raw, VolumeLock? locks, int style, uint mbrSignature, Guid gptDiskId)
    {
        raw.CreateDisk(style, mbrSignature, gptDiskId);
        locks?.Dispose();
        WaitPartitionsGone(raw.Number);
    }

    private static void WaitPartitionsGone(int disk)
    {
        for (int i = 0; i < 60; i++)
        {
            using var h = Native.CreateFile($@"\\.\Harddisk{disk}Partition1", 0, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);
            if (h.IsInvalid) break;
            Thread.Sleep(250);
        }
        Thread.Sleep(750); // let volume and mount manager finish tearing down
    }

    private static long GptFirstUsable(int ss) => 2L * ss + 16384;
    private static long GptLastUsableEnd(long size, int ss) => size - (ss + 16384L);

    // ================================================================== MBR → GPT

    public ToolPlan PlanMbrToGpt(int disk)
    {
        var plan = new ToolPlan();
        var d = DiskInfo(disk);
        GuardNotProtected(d, plan);
        if (d.Style != PartitionStyle.Mbr) { plan.Blockers.Add("The disk is not MBR."); return plan; }
        using var raw = new RawDisk(disk, false);
        var layout = raw.GetLayout();
        var used = layout.Used.Where(e => !PartitionTypes.IsExtended(e.MbrType)).ToList();
        if (used.Any(e => e.MbrType == 0x42)) plan.Blockers.Add("This is a dynamic disk (LDM). Convert it to basic in Windows first.");
        long first = GptFirstUsable(raw.SectorSize), last = GptLastUsableEnd(raw.Size, raw.SectorSize);
        foreach (var e in used)
        {
            if (e.StartingOffset < first)
                plan.Blockers.Add($"Partition at {Units.Format(e.StartingOffset)} starts too close to the beginning of the disk; the GPT header needs the first {Units.Format(first)}. Move it right by 1 MiB first.");
            if (e.End > last)
                plan.Blockers.Add($"Partition ending at {Units.Format(e.End)} reaches into the last {Units.Format(raw.Size - last)} of the disk, where GPT keeps its backup table. Shrink it first.");
            PartitionTypes.MbrToGpt(e.MbrType, out bool exact);
            if (!exact) plan.Warnings.Add($"MBR type 0x{e.MbrType:X2} has no exact GPT equivalent and becomes 'Basic data'.");
        }
        if (used.Any(e => e.BootIndicator))
            plan.Warnings.Add("The disk has an 'active' partition: it boots in legacy BIOS mode. After conversion it will only boot via UEFI (if at all). For a Windows system disk use Microsoft's mbr2gpt.exe instead.");
        if (layout.Used.Any(e => PartitionTypes.IsExtended(e.MbrType)))
            plan.Steps.Add("Logical partitions become normal GPT partitions; the extended container disappears.");
        plan.Steps.Add($"Back up the current partition table.");
        plan.Steps.Add($"Lock and dismount all {VolumeLock.FindVolumes(disk).Count} volume(s) on disk {disk}.");
        plan.Steps.Add($"Write a new GPT with {used.Count} partition(s) at exactly the same positions. File data is not moved.");
        return plan;
    }

    public void MbrToGpt(int disk)
    {
        var plan = PlanMbrToGpt(disk);
        if (!plan.CanRun) throw new InvalidOperationException(string.Join("\n", plan.Blockers));
        using var raw = new RawDisk(disk, true);
        var original = raw.GetLayout();
        Backup(raw, "Before MBR→GPT conversion");
        using var locks = VolumeLock.Acquire(disk, log: Log);
        var used = original.Used.Where(e => !PartitionTypes.IsExtended(e.MbrType)).OrderBy(e => e.StartingOffset).ToList();
        try
        {
            EmptyTableAndRelease(raw, locks, 1, 0, Guid.NewGuid());
            var fresh = raw.GetLayout();
            var gpt = new DriveLayout
            {
                Style = 1,
                GptDiskId = fresh.GptDiskId,
                GptStartingUsableOffset = fresh.GptStartingUsableOffset,
                GptUsableLength = fresh.GptUsableLength,
                GptMaxPartitionCount = fresh.GptMaxPartitionCount == 0 ? 128 : fresh.GptMaxPartitionCount,
            };
            int n = 1;
            foreach (var e in used)
            {
                var type = PartitionTypes.MbrToGpt(e.MbrType, out _);
                ulong attrs = 0;
                if (type == PartitionTypes.WinRecovery) attrs = DriveLayout.GptAttrRequired | DriveLayout.GptAttrNoDriveLetter;
                if (e.MbrType is 0x17 or 0x1C or 0x1B or 0x1E or 0x16 or 0x14 or 0x11) attrs |= DriveLayout.GptAttrHidden | DriveLayout.GptAttrNoDriveLetter;
                gpt.Entries.Add(new LayoutEntry
                {
                    StartingOffset = e.StartingOffset,
                    Length = e.Length,
                    PartitionNumber = n++,
                    Rewrite = true,
                    GptType = type,
                    GptId = Guid.NewGuid(),
                    GptAttributes = attrs,
                    GptName = PartitionTypes.FindGpt(type)?.Name ?? "Basic data partition",
                });
            }
            raw.SetLayout(gpt);
            Log("New GPT written.");
        }
        catch (Exception ex)
        {
            Log("Conversion failed, restoring the original MBR table: " + ex.Message);
            RestoreLayout(raw, original);
            throw;
        }
    }

    // ================================================================== GPT → MBR

    public ToolPlan PlanGptToMbr(int disk)
    {
        var plan = new ToolPlan();
        var d = DiskInfo(disk);
        GuardNotProtected(d, plan);
        if (d.Style != PartitionStyle.Gpt) { plan.Blockers.Add("The disk is not GPT."); return plan; }
        using var raw = new RawDisk(disk, false);
        var layout = raw.GetLayout();
        var kept = new List<LayoutEntry>();
        foreach (var e in layout.Used)
        {
            var fs = d.FindPartition(e.StartingOffset)?.FileSystem;
            var mbr = PartitionTypes.GptToMbr(e.GptType, fs, out bool exact);
            if (mbr == null)
            {
                plan.Warnings.Add($"The Microsoft Reserved partition at {Units.Format(e.StartingOffset)} ({Units.Format(e.Length)}) has no MBR equivalent and is dropped. It contains no files.");
                continue;
            }
            if (!exact) plan.Warnings.Add($"Partition type {PartitionTypes.GptName(e.GptType)} has no exact MBR equivalent and becomes 0x07.");
            if (e.GptType == LdmGuid1 || e.GptType == LdmGuid2) plan.Blockers.Add("Dynamic (LDM) partitions cannot be converted.");
            kept.Add(e);
            if ((ulong)(e.End / raw.SectorSize) > uint.MaxValue)
                plan.Blockers.Add($"Partition at {Units.Format(e.StartingOffset)} ends beyond {Units.Format((long)uint.MaxValue * raw.SectorSize)}, the most MBR can address with {raw.SectorSize}-byte sectors.");
        }
        if (kept.Count > 4) plan.Blockers.Add($"MBR holds at most 4 primary partitions; this disk would need {kept.Count}.");
        if (d.Partitions.Any(p => p.GptType == PartitionTypes.Efi))
            plan.Warnings.Add("The disk has an EFI System Partition: if it boots via UEFI it will no longer boot from MBR on most firmware.");
        plan.Steps.Add("Back up the current partition table.");
        plan.Steps.Add($"Lock and dismount all volumes on disk {disk}.");
        plan.Steps.Add($"Write a new MBR with {kept.Count} primary partition(s) at exactly the same positions. File data is not moved.");
        return plan;
    }

    private static readonly Guid LdmGuid1 = PartitionTypes.LdmData, LdmGuid2 = PartitionTypes.LdmMetadata;

    public void GptToMbr(int disk)
    {
        var plan = PlanGptToMbr(disk);
        if (!plan.CanRun) throw new InvalidOperationException(string.Join("\n", plan.Blockers));
        var d = DiskInfo(disk);
        using var raw = new RawDisk(disk, true);
        var original = raw.GetLayout();
        Backup(raw, "Before GPT→MBR conversion");
        using var locks = VolumeLock.Acquire(disk, log: Log);
        try
        {
            uint sig = (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue);
            EmptyTableAndRelease(raw, locks, 0, sig, Guid.Empty);
            var mbr = new DriveLayout { Style = 0, MbrSignature = sig };
            int n = 1;
            foreach (var e in original.Used.OrderBy(e => e.StartingOffset))
            {
                var t = PartitionTypes.GptToMbr(e.GptType, d.FindPartition(e.StartingOffset)?.FileSystem, out _);
                if (t == null) continue;
                byte type = t.Value;
                if ((e.GptAttributes & DriveLayout.GptAttrHidden) != 0 && type == 0x07) type = 0x17;
                mbr.Entries.Add(new LayoutEntry
                {
                    StartingOffset = e.StartingOffset,
                    Length = e.Length,
                    PartitionNumber = n++,
                    Rewrite = true,
                    MbrType = type,
                    HiddenSectors = (uint)(e.StartingOffset / raw.SectorSize),
                });
            }
            raw.SetLayout(mbr);
            Log("New MBR written.");
        }
        catch (Exception ex)
        {
            Log("Conversion failed, restoring the original GPT: " + ex.Message);
            RestoreLayout(raw, original);
            throw;
        }
    }

    // ================================================================== restore a saved table

    private void RestoreLayout(RawDisk raw, DriveLayout layout)
    {
        try
        {
            EmptyTableAndRelease(raw, null, layout.Style, layout.MbrSignature, layout.GptDiskId);
            var l = layout.Clone();
            foreach (var e in l.Entries.Where(e => e.Length > 0)) e.Rewrite = true;
            raw.SetLayout(l);
            Log("Original partition table restored.");
        }
        catch (Exception ex)
        {
            Log("RESTORE FAILED: " + ex.Message + " — use Dangerous Tools › Restore partition table backup.");
        }
    }

    public ToolPlan PlanRestoreTable(TableBackup b, int targetDisk)
    {
        var plan = new ToolPlan();
        var d = DiskInfo(targetDisk);
        GuardNotProtected(d, plan);
        if (d.Size < b.DiskSize) plan.Blockers.Add($"Disk {targetDisk} ({Units.Format(d.Size)}) is smaller than the disk the backup was taken from ({Units.Format(b.DiskSize)}).");
        if (d.LogicalSectorSize != b.SectorSize) plan.Blockers.Add($"Sector size differs ({d.LogicalSectorSize} vs {b.SectorSize} bytes).");
        if (targetDisk != b.DiskNumber) plan.Warnings.Add($"The backup was taken from disk {b.DiskNumber} ({b.DiskName}), not disk {targetDisk}. Disk numbers can change between boots — make sure this is the right disk.");
        if (d.Size != b.DiskSize && b.DiskSize > 0) plan.Warnings.Add("The disk size differs from when the backup was taken.");
        plan.Steps.Add("Back up the table currently on the disk (so this restore can itself be undone).");
        plan.Steps.Add($"Write the saved {(b.Layout.Style == 1 ? "GPT" : "MBR")} with {b.Layout.Used.Count()} partition(s).");
        return plan;
    }

    public void RestoreTable(TableBackup b, int targetDisk)
    {
        var plan = PlanRestoreTable(b, targetDisk);
        if (!plan.CanRun) throw new InvalidOperationException(string.Join("\n", plan.Blockers));
        using var raw = new RawDisk(targetDisk, true);
        Backup(raw, "Before restoring an older table backup");
        using var locks = VolumeLock.Acquire(targetDisk, log: Log);
        EmptyTableAndRelease(raw, locks, b.Layout.Style, b.Layout.MbrSignature, b.Layout.GptDiskId);
        var l = b.Layout.Clone();
        foreach (var e in l.Entries.Where(e => e.Length > 0)) e.Rewrite = true;
        raw.SetLayout(l);
        Log("Partition table restored.");
    }

    // ================================================================== edit a raw table entry

    public ToolPlan PlanEditEntry(int disk, long offset)
    {
        var plan = new ToolPlan();
        var d = DiskInfo(disk);
        GuardNotProtected(d, plan);
        if (d.FindPartition(offset) is { IsProtected: true }) plan.Blockers.Add("That partition is used by the running Windows.");
        plan.Steps.Add("Back up the current partition table.");
        plan.Steps.Add("Rewrite the selected table entry. Data inside the partition is not touched.");
        return plan;
    }

    public DriveLayout ReadLayout(int disk)
    {
        using var raw = new RawDisk(disk, false);
        return raw.GetLayout();
    }

    /// <summary>Replaces one entry (matched by starting offset) and writes the table.</summary>
    public void WriteEntry(int disk, long originalOffset, LayoutEntry updated)
    {
        var plan = PlanEditEntry(disk, originalOffset);
        if (!plan.CanRun) throw new InvalidOperationException(string.Join("\n", plan.Blockers));
        using var raw = new RawDisk(disk, true);
        var layout = raw.GetLayout();
        var idx = layout.Entries.FindIndex(e => e.StartingOffset == originalOffset && e.Length > 0);
        if (idx < 0) throw new InvalidOperationException("The entry no longer exists.");
        Backup(raw, "Before editing a partition table entry");
        using var locks = VolumeLock.Acquire(disk, originalOffset, originalOffset + layout.Entries[idx].Length, Log);
        updated.Rewrite = true;
        updated.PartitionNumber = layout.Entries[idx].PartitionNumber;
        layout.Entries[idx] = updated;
        if (layout.Style == 0 && updated.BootIndicator)
            foreach (var e in layout.Entries) if (e != updated) { if (e.BootIndicator) e.Rewrite = true; e.BootIndicator = false; }
        raw.SetLayout(layout);
        Log("Entry written.");
    }

    // ================================================================== move

    public ToolPlan PlanMove(int disk, long offset, long newOffset)
    {
        var plan = new ToolPlan();
        var d = DiskInfo(disk);
        GuardNotProtected(d, plan);
        var p = d.FindPartition(offset);
        if (p == null) { plan.Blockers.Add("Partition not found."); return plan; }
        if (p.IsProtected) plan.Blockers.Add("That partition belongs to the running Windows.");
        AddBitLockerNotes(d, offset, plan, destructive: false);
        if (p.IsExtended) plan.Blockers.Add("Extended containers cannot be moved.");
        using var raw = new RawDisk(disk, false);
        var layout = raw.GetLayout();
        var entry = layout.Used.FirstOrDefault(e => e.StartingOffset == offset);
        if (entry == null) { plan.Blockers.Add("Partition not found in the table."); return plan; }
        if (layout.Style == 0 && layout.Entries.IndexOf(entry) >= 4) plan.Blockers.Add("Logical partitions inside an extended partition cannot be moved by this tool.");
        if (newOffset % raw.SectorSize != 0) plan.Blockers.Add("The new position must be sector-aligned.");
        if (newOffset == offset) plan.Blockers.Add("The new position is the same as the current one.");
        long newEnd = newOffset + entry.Length;
        long lo = layout.Style == 1 ? layout.GptStartingUsableOffset : raw.SectorSize;
        long hi = layout.Style == 1 ? layout.GptStartingUsableOffset + layout.GptUsableLength : Math.Min(raw.Size, (long)uint.MaxValue * raw.SectorSize);
        if (newOffset < lo || newEnd > hi) plan.Blockers.Add($"The new position is outside the usable area ({Units.Format(lo)} – {Units.Format(hi)}).");
        foreach (var o in layout.Used.Where(e => e != entry))
            if (newOffset < o.End && newEnd > o.StartingOffset)
                plan.Blockers.Add($"The new position overlaps the partition at {Units.Format(o.StartingOffset)}.");
        if (newOffset % Units.MiB != 0) plan.Warnings.Add("The new position is not 1 MiB-aligned; this hurts SSD and Advanced-Format HDD performance.");
        long dist = Math.Abs(newOffset - offset);
        plan.Warnings.Add($"{Units.Format(entry.Length)} will be copied. If the copy is interrupted, the partition is unreadable until 'Resume interrupted move' finishes it — do not unplug the drive or lose power.");
        if (p.FileSystem is "NTFS" && (p.IsActive || d.Partitions.Any(x => x.GptType == PartitionTypes.Efi)))
            plan.Warnings.Add("If an operating system boots from this partition, its boot configuration (BCD/GRUB) may need repair afterwards.");
        plan.Steps.Add("Back up the partition table and start a move journal.");
        plan.Steps.Add("Lock and dismount the volume.");
        plan.Steps.Add($"Copy {Units.Format(entry.Length)} {(newOffset < offset ? "left" : "right")} by {Units.Format(dist)}, {(newOffset < offset ? "first" : "last")} block first, so overlapping ranges are safe.");
        plan.Steps.Add("Update the boot-sector 'hidden sectors' field (NTFS/FAT/exFAT) and the partition table entry.");
        return plan;
    }

    public void Move(int disk, long offset, long newOffset, IProgress<ToolProgress>? progress)
    {
        var plan = PlanMove(disk, offset, newOffset);
        if (!plan.CanRun) throw new InvalidOperationException(string.Join("\n", plan.Blockers));
        using var raw = new RawDisk(disk, true);
        var layout = raw.GetLayout();
        var entry = layout.Used.First(e => e.StartingOffset == offset);
        Backup(raw, $"Before moving partition at {Units.Format(offset)}");
        long distance = Math.Abs(newOffset - offset);
        int chunk = (int)Math.Min(MaxChunk, distance);
        chunk -= chunk % raw.SectorSize;
        var j = new MoveJournal
        {
            DiskNumber = disk, DiskSize = raw.Size, OldOffset = offset, NewOffset = newOffset, Length = entry.Length,
            ChunkSize = chunk, ChunksDone = 0, StartedUtc = DateTime.UtcNow,
        };
        // Lock before creating the journal, so a failed lock never leaves a journal for a move that never started.
        using (VolumeLock.Acquire(disk, Math.Min(offset, newOffset), Math.Max(offset, newOffset) + entry.Length, Log))
        {
            Backups.SaveJournal(j);
            Log($"Move journal: {j.FilePath}");
            RunMove(raw, j, progress);
        }
    }

    public void ResumeMove(MoveJournal j, IProgress<ToolProgress>? progress)
    {
        var d = DiskInfo(j.DiskNumber);
        if (d.IsProtected) throw new InvalidOperationException("Refusing to write to the system disk.");
        using var raw = new RawDisk(j.DiskNumber, true);
        if (raw.Size != j.DiskSize) throw new InvalidOperationException($"Disk {j.DiskNumber} is {Units.Format(raw.Size)}, but the journal was written for a {Units.Format(j.DiskSize)} disk. Disk numbers may have changed; attach the disks in the same order and retry.");
        var layout = raw.GetLayout();
        if (!layout.Used.Any(e => e.StartingOffset == j.OldOffset && e.Length == j.Length) &&
            !layout.Used.Any(e => e.StartingOffset == j.NewOffset && e.Length == j.Length))
            throw new InvalidOperationException("The partition table does not contain the partition described by the journal.");
        using var locks = VolumeLock.Acquire(j.DiskNumber, Math.Min(j.OldOffset, j.NewOffset), Math.Max(j.OldOffset, j.NewOffset) + j.Length, Log);
        RunMove(raw, j, progress);
    }

    private void RunMove(RawDisk raw, MoveJournal j, IProgress<ToolProgress>? progress)
    {
        bool backward = j.NewOffset > j.OldOffset;
        long total = j.TotalChunks;
        // After a crash we replay every chunk since the last journal save. Replaying chunk k is only safe if the chunks
        // written after it have not overwritten its source, which holds while (chunks since save) * chunk <= distance.
        long distance = Math.Abs(j.NewOffset - j.OldOffset);
        long saveEvery = Math.Clamp(distance / j.ChunkSize, 1, 16);
        byte* buf = RawDisk.AllocBuffer(j.ChunkSize);
        try
        {
            for (long i = j.ChunksDone; i < total; i++)
            {
                long pos, len;
                if (!backward) { pos = i * j.ChunkSize; len = Math.Min(j.ChunkSize, j.Length - pos); }
                else { long endPos = j.Length - i * j.ChunkSize; pos = Math.Max(0, endPos - j.ChunkSize); len = endPos - pos; }
                raw.Read(j.OldOffset + pos, buf, (int)len);
                raw.Write(j.NewOffset + pos, buf, (int)len);
                j.ChunksDone = i + 1;
                if ((i + 1) % saveEvery == 0 || i == total - 1) Backups.SaveJournal(j);
                progress?.Report(new ToolProgress((double)(i + 1) / total, $"Moving… {Units.Format(Math.Min(j.Length, (i + 1) * j.ChunkSize))} of {Units.Format(j.Length)}"));
            }
        }
        finally { RawDisk.FreeBuffer(buf); }
        raw.Flush();
        FixBootSector(raw, j.NewOffset, j.Length);
        var layout = raw.GetLayout();
        var entry = layout.Used.FirstOrDefault(e => e.StartingOffset == j.OldOffset && e.Length == j.Length);
        if (entry != null)
        {
            entry.StartingOffset = j.NewOffset;
            entry.HiddenSectors = (uint)Math.Min(uint.MaxValue, j.NewOffset / raw.SectorSize);
            entry.Rewrite = true;
            raw.SetLayout(layout);
        }
        Backups.DeleteJournal(j);
        Log("Move complete; partition table updated.");
    }

    // ================================================================== copy a partition into free space

    public ToolPlan PlanClonePartition(int srcDisk, long srcOffset, int dstDisk, long dstOffset)
    {
        var plan = new ToolPlan();
        var src = DiskInfo(srcDisk);
        var dst = DiskInfo(dstDisk);
        GuardNotProtected(dst, plan);
        var p = src.FindPartition(srcOffset);
        if (p == null) { plan.Blockers.Add("Source partition not found."); return plan; }
        if (p.IsExtended) plan.Blockers.Add("Extended containers cannot be copied.");
        AddBitLockerNotes(src, srcOffset, plan, destructive: false);
        if (p.IsProtected) plan.Blockers.Add("The running Windows partition cannot be locked for a consistent copy. Use an imaging tool with VSS support for that.");
        if (src.LogicalSectorSize != dst.LogicalSectorSize) plan.Blockers.Add($"Sector sizes differ ({src.LogicalSectorSize} vs {dst.LogicalSectorSize}); NTFS/FAT copied between them will not mount.");
        var free = dst.FreeRegions().FirstOrDefault(r => !r.InsideExtended && dstOffset >= r.Offset && dstOffset + p.Size <= r.End);
        if (free == null) plan.Blockers.Add($"There is no unallocated space of {Units.Format(p.Size)} at {Units.Format(dstOffset)} on disk {dstDisk}.");
        if (dst.Style == PartitionStyle.Mbr)
        {
            if (dst.TopLevel.Count() >= 4) plan.Blockers.Add("The destination MBR disk already has 4 primary partitions.");
            if (dst.Partitions.Any(x => x.IsExtended)) plan.Blockers.Add("The destination MBR disk has an extended partition; this tool only adds primary partitions there.");
        }
        if (dst.Style == PartitionStyle.Raw) plan.Blockers.Add("The destination disk is not initialized.");
        plan.Warnings.Add("The copy gets a new partition GUID. Both copies share the same volume serial number; that is harmless for data partitions.");
        plan.Steps.Add("Back up the destination partition table.");
        plan.Steps.Add("Lock the source volume so nothing changes while it is read.");
        plan.Steps.Add($"Copy {Units.Format(p.Size)} sector by sector to disk {dstDisk} at {Units.Format(dstOffset)}.");
        plan.Steps.Add("Add a partition table entry for the copy.");
        return plan;
    }

    public void ClonePartition(int srcDisk, long srcOffset, int dstDisk, long dstOffset, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var plan = PlanClonePartition(srcDisk, srcOffset, dstDisk, dstOffset);
        if (!plan.CanRun) throw new InvalidOperationException(string.Join("\n", plan.Blockers));
        using var srcRaw = new RawDisk(srcDisk, false);
        using var dstRaw = srcDisk == dstDisk ? null : new RawDisk(dstDisk, true);
        var dstHandle = dstRaw ?? new RawDisk(dstDisk, true);
        try
        {
            var srcLayout = srcRaw.GetLayout();
            var srcEntry = srcLayout.Used.First(e => e.StartingOffset == srcOffset);
            Backup(dstHandle, $"Before copying a partition to {Units.Format(dstOffset)}");
            using (VolumeLock.Acquire(srcDisk, srcOffset, srcOffset + srcEntry.Length, Log))
            {
                Copy(srcRaw, srcOffset, dstHandle, dstOffset, srcEntry.Length, progress, ct, "Copying");
            }
            FixBootSector(dstHandle, dstOffset, srcEntry.Length);
            var dl = dstHandle.GetLayout();
            var e = new LayoutEntry { StartingOffset = dstOffset, Length = srcEntry.Length, Rewrite = true };
            if (dl.Style == 1)
            {
                e.GptType = srcLayout.Style == 1 ? srcEntry.GptType : PartitionTypes.MbrToGpt(srcEntry.MbrType, out _);
                e.GptId = Guid.NewGuid();
                e.GptAttributes = srcLayout.Style == 1 ? srcEntry.GptAttributes : 0;
                e.GptName = srcLayout.Style == 1 ? srcEntry.GptName : "Basic data partition";
                e.PartitionNumber = dl.Entries.Count + 1;
                dl.Entries.Add(e);
            }
            else
            {
                e.MbrType = srcLayout.Style == 0 ? srcEntry.MbrType : PartitionTypes.GptToMbr(srcEntry.GptType, null, out _) ?? 0x07;
                e.HiddenSectors = (uint)(dstOffset / dstHandle.SectorSize);
                int slot = -1;
                for (int i = 0; i < Math.Min(4, dl.Entries.Count); i++) if (dl.Entries[i].MbrType == 0 || dl.Entries[i].Length == 0) { slot = i; break; }
                if (slot < 0 && dl.Entries.Count < 4) { dl.Entries.Add(e); slot = dl.Entries.Count - 1; }
                if (slot < 0) throw new InvalidOperationException("No free MBR slot.");
                e.PartitionNumber = slot + 1;
                dl.Entries[slot] = e;
            }
            dstHandle.SetLayout(dl);
            Log("Copy added to the partition table.");
        }
        finally
        {
            if (dstRaw == null) dstHandle.Dispose();
        }
    }

    // ================================================================== clone a whole disk

    public ToolPlan PlanCloneDisk(int srcDisk, int dstDisk)
    {
        var plan = new ToolPlan();
        if (srcDisk == dstDisk) { plan.Blockers.Add("Source and destination are the same disk."); return plan; }
        var src = DiskInfo(srcDisk);
        var dst = DiskInfo(dstDisk);
        GuardNotProtected(dst, plan);
        if (src.IsProtected) plan.Blockers.Add("The running Windows disk cannot be locked for a consistent copy. Boot from another medium to clone it.");
        if (src.Style == PartitionStyle.Raw) plan.Blockers.Add("The source disk is not initialized.");
        if (src.LogicalSectorSize != dst.LogicalSectorSize) plan.Blockers.Add($"Sector sizes differ ({src.LogicalSectorSize} vs {dst.LogicalSectorSize}).");
        long lastEnd = src.Partitions.Select(p => p.End).DefaultIfEmpty(Units.MiB).Max();
        long need = src.Style == PartitionStyle.Gpt ? lastEnd + src.LogicalSectorSize + 16384 : lastEnd;
        if (dst.Size < need) plan.Blockers.Add($"The destination ({Units.Format(dst.Size)}) is smaller than the used part of the source ({Units.Format(need)}). Shrink the last source partition first.");
        if (dst.Partitions.Count > 0) plan.Warnings.Add($"EVERYTHING on disk {dstDisk} ({dst.FriendlyName}, {dst.Partitions.Count} partition(s)) will be overwritten.");
        if (dst.Size > src.Size) plan.Warnings.Add($"The destination is larger; the extra {Units.Format(dst.Size - src.Size)} stays unallocated (extend a partition afterwards).");
        plan.Steps.Add("Back up both partition tables.");
        plan.Steps.Add("Lock all volumes on both disks.");
        plan.Steps.Add($"Copy the first {Units.Format(lastEnd)} sector by sector.");
        plan.Steps.Add("Rewrite the destination's partition table for its own size (fixes the GPT backup header position).");
        return plan;
    }

    public void CloneDisk(int srcDisk, int dstDisk, bool newIdentifiers, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var plan = PlanCloneDisk(srcDisk, dstDisk);
        if (!plan.CanRun) throw new InvalidOperationException(string.Join("\n", plan.Blockers));
        using var s = new RawDisk(srcDisk, false);
        using var t = new RawDisk(dstDisk, true);
        var sl = s.GetLayout();
        Backup(s, "Before cloning this disk to another (source)");
        Backup(t, "Before being overwritten by a disk clone (destination)");
        long lastEnd = sl.Used.Select(e => e.End).DefaultIfEmpty(Units.MiB).Max();
        long copyLen = Math.Min(Units.AlignUp(lastEnd, Units.MiB), t.Size);
        using var l1 = VolumeLock.Acquire(srcDisk, log: Log);
        using var l2 = VolumeLock.Acquire(dstDisk, log: Log);
        // Empty the target's table first, and never copy sector 0 raw: Windows re-reads the table whenever sector 0 is
        // written, which would bring up the source's partitions (with the source's identity) on the target mid-copy.
        EmptyTableAndRelease(t, l2, 0, (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue), Guid.Empty);
        Copy(s, s.SectorSize, t, t.SectorSize, copyLen - s.SectorSize, progress, ct, "Cloning");
        var nl = sl.Clone();
        foreach (var e in nl.Entries.Where(e => e.Length > 0)) e.Rewrite = true;
        if (nl.Style == 1)
        {
            nl.GptDiskId = newIdentifiers ? Guid.NewGuid() : sl.GptDiskId;
            if (newIdentifiers) foreach (var e in nl.Entries.Where(e => e.Length > 0)) e.GptId = Guid.NewGuid();
            t.CreateDisk(1, 0, nl.GptDiskId);
            var fresh = t.GetLayout();
            nl.GptStartingUsableOffset = fresh.GptStartingUsableOffset;
            nl.GptUsableLength = fresh.GptUsableLength;
        }
        else
        {
            if (newIdentifiers) nl.MbrSignature = (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue);
            t.CreateDisk(0, nl.MbrSignature, Guid.Empty);
        }
        t.SetLayout(nl);
        // Carry over the boot code (bytes 0–439 of sector 0); the table part was just written by Windows.
        var srcMbr = s.ReadBytes(0, s.SectorSize);
        var dstMbr = t.ReadBytes(0, t.SectorSize);
        srcMbr.AsSpan(0, 440).CopyTo(dstMbr);
        t.WriteBytes(0, dstMbr);
        t.UpdateProperties();
        Log("Clone complete.");
        if (!newIdentifiers) Log("Note: both disks now share the same identifiers. Windows will take one of them offline while both are connected.");
    }

    // ================================================================== image backup / restore

    public sealed record ImageTarget(int Disk, long? PartitionOffset);

    // ImageToFile lives in DangerousTools.Extra.cs

    public ToolPlan PlanImageRestore(string file, ImageTarget dst)
    {
        var plan = new ToolPlan();
        var d = DiskInfo(dst.Disk);
        GuardNotProtected(d, plan);
        if (!File.Exists(file)) { plan.Blockers.Add("Image file not found."); return plan; }
        long imgLen;
        try { imgLen = ImageFile.GetLength(file); }
        catch (Exception ex) { plan.Blockers.Add(ex.Message); return plan; }
        AddBitLockerNotes(d, dst.PartitionOffset, plan, destructive: true);
        var meta = ImageFile.ReadMeta(file);
        if (meta == null) plan.Warnings.Add("The image has no checksum file next to it, so it cannot be verified before writing.");
        else plan.Steps.Add($"Verify the image against its SHA-256 checksum before writing (the target is untouched if it does not match).");
        long capacity = d.Size;
        if (dst.PartitionOffset is { } off)
        {
            var p = d.FindPartition(off);
            if (p == null) plan.Blockers.Add("Target partition not found.");
            else
            {
                capacity = p.Size;
                if (p.IsProtected) plan.Blockers.Add("Target partition belongs to the running Windows.");
                plan.Warnings.Add($"Everything in {p.DisplayName} ({Units.Format(p.Size)}) will be overwritten.");
            }
        }
        else plan.Warnings.Add($"EVERYTHING on disk {dst.Disk} ({d.FriendlyName}) will be overwritten, including its partition table.");
        if (imgLen > capacity) plan.Blockers.Add($"The image ({Units.Format(imgLen)}) is larger than the target ({Units.Format(capacity)}).");
        if (imgLen < capacity && dst.PartitionOffset != null) plan.Warnings.Add("The image is smaller than the partition; the filesystem will keep its old size (extend it afterwards).");
        plan.Steps.Add("Back up the target disk's partition table.");
        plan.Steps.Add("Lock and dismount affected volumes.");
        plan.Steps.Add($"Write {Units.Format(imgLen)} from the image.");
        return plan;
    }

    public void ImageFromFile(string file, ImageTarget dst, IProgress<ToolProgress>? progress, CancellationToken ct, bool verifyFirst = true, bool fitGptToDisk = true, bool verifyWritten = false)
    {
        var plan = PlanImageRestore(file, dst);
        if (!plan.CanRun) throw new InvalidOperationException(string.Join("\n", plan.Blockers));
        var meta = ImageFile.ReadMeta(file);
        if (verifyFirst && meta != null)
        {
            Log("Verifying the image checksum before writing…");
            var (ok, actual, expected) = ImageFile.Verify(file, progress, ct);
            if (!ok) throw new InvalidDataException($"The image is damaged: its SHA-256 is {actual}, but {expected} was recorded when it was created. Nothing was written.");
            Log("Checksum OK.");
        }
        using var raw = new RawDisk(dst.Disk, true);
        Backup(raw, "Before restoring an image");
        long start = dst.PartitionOffset ?? 0;
        long imgLen = ImageFile.GetLength(file);
        using var locks = dst.PartitionOffset == null ? VolumeLock.Acquire(dst.Disk, log: Log) : VolumeLock.Acquire(dst.Disk, start, start + imgLen, Log);
        using var fs = ImageFile.OpenRead(file);
        bool wholeDisk = dst.PartitionOffset == null;
        byte[]? sector0 = null;
        // Whole disk: empty the table and let Windows remove the old volumes first; sector 0 (the table) is written last.
        if (wholeDisk)
        {
            EmptyTableAndRelease(raw, locks, 0, (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue), Guid.Empty);
            // A backup GPT header left at the end of a bigger disk would confuse Windows about the new table (see RawDisk.InvalidateStaleGpt).
            if (imgLen <= raw.Size - raw.SectorSize)
            {
                var last = raw.ReadBytes(raw.Size - raw.SectorSize, raw.SectorSize);
                if (last.AsSpan(0, 8).SequenceEqual("EFI PART"u8)) raw.WriteBytes(raw.Size - raw.SectorSize, new byte[raw.SectorSize]);
            }
        }
        byte* buf = RawDisk.AllocBuffer(MaxChunk);
        try
        {
            long pos = 0;
            while (pos < imgLen)
            {
                ct.ThrowIfCancellationRequested();
                int want = (int)Math.Min(MaxChunk, imgLen - pos);
                var span = new Span<byte>(buf, MaxChunk);
                int got = 0;
                while (got < want) { int r = fs.Read(span[got..want]); if (r == 0) break; got += r; }
                int padded = (got + raw.SectorSize - 1) / raw.SectorSize * raw.SectorSize;
                span[got..padded].Clear();
                if (wholeDisk && pos == 0)
                {
                    sector0 = span[..raw.SectorSize].ToArray();
                    if (padded > raw.SectorSize) raw.Write(start + raw.SectorSize, buf + raw.SectorSize, padded - raw.SectorSize);
                }
                else raw.Write(start + pos, buf, padded);
                pos += got;
                progress?.Report(new ToolProgress((double)pos / imgLen, $"Restoring… {Units.Format(pos)} of {Units.Format(imgLen)}"));
                if (got < want) break;
            }
        }
        finally { RawDisk.FreeBuffer(buf); }
        raw.Flush();
        if (dst.PartitionOffset is { } o)
        {
            FixBootSector(raw, o, imgLen);
        }
        else
        {
            // Read-back check while the table is still empty: once sector 0 is written Windows mounts the
            // filesystems, and NTFS writes to them at mount time, so a later comparison would always differ.
            if (verifyWritten) CompareWithImage(raw, file, raw.SectorSize, imgLen, progress, ct);
            if (sector0 != null)
            {
                raw.WriteBytes(0, sector0);
                if (verifyWritten && !raw.ReadBytes(0, raw.SectorSize).AsSpan().SequenceEqual(sector0))
                    throw new IOException("Verification FAILED: the partition table sector reads back differently from the image.");
            }
            if (verifyWritten) Log("Verified: the disk contents match the image.");
            raw.UpdateProperties();
            var l = raw.GetLayout();
            if (l.Style == 1 && imgLen != raw.Size && fitGptToDisk)
            {
                // The image came from a different-sized disk: rewrite GPT so its backup copy sits at this disk's end.
                Log("Relocating the GPT backup header to the end of this disk.");
                var nl = l.Clone();
                EmptyTableAndRelease(raw, null, 1, 0, l.GptDiskId);
                var fresh = raw.GetLayout();
                nl.GptStartingUsableOffset = fresh.GptStartingUsableOffset;
                nl.GptUsableLength = fresh.GptUsableLength;
                foreach (var e in nl.Entries.Where(e => e.Length > 0)) e.Rewrite = true;
                raw.SetLayout(nl);
            }
        }
        Log("Image restored.");
    }

    // ================================================================== secure wipe

    public enum WipeMethod { Zero, Random, ThreePass, Trim }

    public ToolPlan PlanWipe(ImageTarget t, WipeMethod method = WipeMethod.Zero)
    {
        var plan = new ToolPlan();
        var d = DiskInfo(t.Disk);
        GuardNotProtected(d, plan);
        if (t.PartitionOffset is { } off)
        {
            var p = d.FindPartition(off);
            if (p == null) plan.Blockers.Add("Partition not found.");
            else
            {
                if (p.IsProtected) plan.Blockers.Add("That partition belongs to the running Windows.");
                plan.Warnings.Add($"All data in {p.DisplayName} ({Units.Format(p.Size)}) is destroyed permanently. The partition stays, unformatted.");
            }
        }
        else plan.Warnings.Add($"All data on disk {t.Disk} ({d.FriendlyName}, {Units.Format(d.Size)}) is destroyed permanently, including the partition table.");
        if (method == WipeMethod.Trim)
        {
            if (QueryTrimSupport(t.Disk) == false)
                plan.Blockers.Add($"Disk {t.Disk} does not support TRIM (typical for hard drives and many USB adapters). Choose an overwrite method instead.");
            plan.Warnings.Add("TRIM tells the drive the blocks are unused and it erases them in the background. It is fast and does not wear the flash, but a lab reading the memory chips directly might find remnants until the drive's garbage collection has run. For a certified erase of a whole SSD use its built-in Secure Erase / Sanitize (manufacturer tool or BIOS).");
        }
        else if (d.MediaType == "SSD" || d.BusType == "NVMe")
            plan.Warnings.Add("On SSDs overwriting cannot reach spare/remapped flash cells and wears the drive. Prefer the \"SSD: TRIM\" method, or the drive's built-in Secure Erase / Sanitize for a certified wipe.");
        AddBitLockerNotes(d, t.PartitionOffset, plan, destructive: true);
        plan.Steps.Add("Back up the partition table (so an accidental wipe of the wrong disk can at least restore the layout).");
        plan.Steps.Add("Lock and dismount affected volumes.");
        plan.Steps.Add(method == WipeMethod.Trim ? "TRIM the whole range, then zero its first and last MiB so no filesystem or table remains readable." : "Overwrite every sector.");
        return plan;
    }

    public void Wipe(ImageTarget t, WipeMethod method, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var plan = PlanWipe(t, method);
        if (!plan.CanRun) throw new InvalidOperationException(string.Join("\n", plan.Blockers));
        using var raw = new RawDisk(t.Disk, true);
        Backup(raw, "Before wiping");
        long start = 0, len = raw.Size;
        if (t.PartitionOffset is { } off)
        {
            var e = raw.GetLayout().Used.First(x => x.StartingOffset == off);
            start = off; len = e.Length;
        }
        using var locks = t.PartitionOffset == null ? VolumeLock.Acquire(t.Disk, log: Log) : VolumeLock.Acquire(t.Disk, start, start + len, Log);
        if (method == WipeMethod.Trim)
        {
            TrimRange(raw, start, len, progress, ct);
            raw.Flush();
            raw.UpdateProperties();
            Log("TRIM wipe complete.");
            return;
        }
        var passes = method switch { WipeMethod.Zero => new[] { false }, WipeMethod.Random => [true], _ => [false, true, false] };
        byte* buf = RawDisk.AllocBuffer(MaxChunk);
        try
        {
            for (int pass = 0; pass < passes.Length; pass++)
            {
                var span = new Span<byte>(buf, MaxChunk);
                if (!passes[pass]) span.Clear();
                for (long pos = 0; pos < len; pos += MaxChunk)
                {
                    ct.ThrowIfCancellationRequested();
                    int n = (int)Math.Min(MaxChunk, len - pos);
                    if (passes[pass]) RandomNumberGenerator.Fill(span[..n]);
                    raw.Write(start + pos, buf, n);
                    double frac = (pass + (double)(pos + n) / len) / passes.Length;
                    progress?.Report(new ToolProgress(frac, $"Pass {pass + 1}/{passes.Length} ({(passes[pass] ? "random" : "zeros")}): {Units.Format(pos + n)} of {Units.Format(len)}"));
                }
            }
        }
        finally { RawDisk.FreeBuffer(buf); }
        raw.Flush();
        raw.UpdateProperties();
        Log("Wipe complete.");
    }

    // ================================================================== large FAT32

    public ToolPlan PlanFat32(int disk, long offset)
    {
        var plan = new ToolPlan();
        var d = DiskInfo(disk);
        GuardNotProtected(d, plan);
        var p = d.FindPartition(offset);
        if (p == null) { plan.Blockers.Add("Partition not found."); return plan; }
        if (p.IsProtected) plan.Blockers.Add("That partition belongs to the running Windows.");
        AddBitLockerNotes(d, offset, plan, destructive: true);
        if (p.IsExtended) plan.Blockers.Add("Cannot format an extended container.");
        string? err = Fat32Formatter.Check(p.Size, d.LogicalSectorSize);
        if (err != null) plan.Blockers.Add(err);
        plan.Warnings.Add($"All data in {p.DisplayName} ({Units.Format(p.Size)}) will be erased.");
        if (p.Size > 2 * Units.TiB) plan.Warnings.Add("FAT32 above 2 TiB is outside the specification; many devices will refuse it.");
        plan.Warnings.Add("FAT32 cannot store files of 4 GiB or larger.");
        plan.Steps.Add("Back up the partition table.");
        plan.Steps.Add("Lock and dismount the volume.");
        plan.Steps.Add("Write FAT32 boot sectors, FSInfo and two empty FATs; set the partition type to FAT32.");
        return plan;
    }

    public void FormatFat32(int disk, long offset, string label, int clusterBytes, IProgress<ToolProgress>? progress)
    {
        var plan = PlanFat32(disk, offset);
        if (!plan.CanRun) throw new InvalidOperationException(string.Join("\n", plan.Blockers));
        using var raw = new RawDisk(disk, true);
        var layout = raw.GetLayout();
        var entry = layout.Used.First(e => e.StartingOffset == offset);
        Backup(raw, $"Before FAT32 format at {Units.Format(offset)}");
        using (VolumeLock.Acquire(disk, offset, offset + entry.Length, Log))
        {
            Fat32Formatter.Format(raw, offset, entry.Length, label, clusterBytes, progress);
            if (layout.Style == 0 && entry.MbrType != 0x0C)
            {
                entry.MbrType = 0x0C;
                entry.Rewrite = true;
                raw.SetLayout(layout);
            }
            else if (layout.Style == 1 && entry.GptType != PartitionTypes.BasicData)
            {
                entry.GptType = PartitionTypes.BasicData;
                entry.Rewrite = true;
                raw.SetLayout(layout);
            }
        }
        raw.UpdateProperties();
        Log("FAT32 format complete.");
    }

    // ================================================================== helpers

    private void Copy(RawDisk src, long srcOff, RawDisk dst, long dstOff, long len, IProgress<ToolProgress>? progress, CancellationToken ct, string verb)
    {
        byte* buf = RawDisk.AllocBuffer(MaxChunk);
        try
        {
            for (long pos = 0; pos < len; pos += MaxChunk)
            {
                ct.ThrowIfCancellationRequested();
                int n = (int)Math.Min(MaxChunk, len - pos);
                src.Read(srcOff + pos, buf, n);
                dst.Write(dstOff + pos, buf, n);
                progress?.Report(new ToolProgress((double)(pos + n) / len, $"{verb}… {Units.Format(pos + n)} of {Units.Format(len)}"));
            }
        }
        finally { RawDisk.FreeBuffer(buf); }
        dst.Flush();
    }

    /// <summary>
    /// Filesystems record where their partition starts ("hidden sectors"). After a move or copy that value is stale;
    /// Windows tolerates it for data volumes, but boot loaders and some tools do not, so we update it.
    /// </summary>
    internal void FixBootSector(RawDisk raw, long partOffset, long partLength)
    {
        int ss = raw.SectorSize;
        uint lba = (uint)Math.Min(uint.MaxValue, partOffset / ss);
        var boot = raw.ReadBytes(partOffset, ss);
        string oem = System.Text.Encoding.ASCII.GetString(boot, 3, 8);
        if (oem == "NTFS    ")
        {
            BinaryPrimitives.WriteUInt32LittleEndian(boot.AsSpan(0x1C), lba);
            raw.WriteBytes(partOffset, boot);
            long total = BinaryPrimitives.ReadInt64LittleEndian(boot.AsSpan(0x28));
            long backup = partOffset + total * ss;
            if (total > 0 && backup + ss <= partOffset + partLength)
            {
                var b2 = raw.ReadBytes(backup, ss);
                if (System.Text.Encoding.ASCII.GetString(b2, 3, 8) == "NTFS    ")
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(b2.AsSpan(0x1C), lba);
                    raw.WriteBytes(backup, b2);
                }
            }
            Log("Updated NTFS boot sector.");
        }
        else if (oem == "EXFAT   ")
        {
            var region = raw.ReadBytes(partOffset, 12 * ss);
            ulong old = BinaryPrimitives.ReadUInt64LittleEndian(region.AsSpan(0x40));
            if (old != 0)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(region.AsSpan(0x40), (ulong)(partOffset / ss));
                uint sum = 0;
                for (int i = 0; i < 11 * ss; i++)
                {
                    if (i is 106 or 107 or 112) continue;
                    sum = ((sum & 1) != 0 ? 0x80000000u : 0u) + (sum >> 1) + region[i];
                }
                for (int i = 11 * ss; i < 12 * ss; i += 4) BinaryPrimitives.WriteUInt32LittleEndian(region.AsSpan(i), sum);
                raw.WriteBytes(partOffset, region);
                raw.WriteBytes(partOffset + 12L * ss, region); // backup boot region
                Log("Updated exFAT boot region and checksum.");
            }
        }
        else if (boot[510] == 0x55 && boot[511] == 0xAA &&
                 (System.Text.Encoding.ASCII.GetString(boot, 0x52, 5) == "FAT32" || System.Text.Encoding.ASCII.GetString(boot, 0x36, 3) == "FAT"))
        {
            BinaryPrimitives.WriteUInt32LittleEndian(boot.AsSpan(0x1C), lba);
            raw.WriteBytes(partOffset, boot);
            if (System.Text.Encoding.ASCII.GetString(boot, 0x52, 5) == "FAT32")
            {
                int bk = BinaryPrimitives.ReadUInt16LittleEndian(boot.AsSpan(0x32));
                if (bk is > 0 and < 32)
                {
                    var b2 = raw.ReadBytes(partOffset + (long)bk * ss, ss);
                    BinaryPrimitives.WriteUInt32LittleEndian(b2.AsSpan(0x1C), lba);
                    raw.WriteBytes(partOffset + (long)bk * ss, b2);
                }
            }
            Log("Updated FAT boot sector.");
        }
    }
}
