using System.Security.Cryptography;
using PartitionEditor.Raw;

namespace PartitionEditor.Core;

/// <summary>
/// Guided multi-step repairs that combine Windows' storage engine, Windows' own tools and (where needed) the raw engine:
/// extend a partition past the recovery partition, merge two partitions, repair boot files, convert FAT32 → NTFS.
/// Each has a Plan… (blockers / warnings / steps, nothing changed) and an execute method.
/// </summary>
public sealed class Repairs(StorageService storage, DangerousTools dangerous)
{
    public Action<string> Log { get; set; } = _ => { };

    private DiskModel Disk(int n)
    {
        storage.RescanHost();
        return storage.GetDisk(n) ?? throw new InvalidOperationException($"Disk {n} not found.");
    }

    public static bool IsRecovery(PartModel p) => p.GptType == PartitionTypes.WinRecovery || p.MbrType == 0x27;

    // ================================================================== extend past the recovery partition

    public enum RecoveryMethod
    {
        /// <summary>Raw-copy the recovery partition to the end of the free space (contents kept). Not possible on the running Windows' disk.</summary>
        MoveRaw,
        /// <summary>Microsoft's procedure (KB5028997): reagentc /disable, delete, extend, recreate at the end, reagentc /enable.
        /// On the running Windows' disk WinRE is parked in C:\Windows\System32\Recovery meanwhile; on any other disk the old contents are lost.</summary>
        Recreate,
    }

    private sealed record RecoveryCase(DiskModel Disk, PartModel Target, PartModel Recovery, long FreeStart, long FreeEnd);

    private static RecoveryCase? FindRecoveryCase(DiskModel d, PartModel target, out string? why)
    {
        why = null;
        var next = d.Partitions.Where(x => !x.IsExtended && x.Offset >= target.End).OrderBy(x => x.Offset).FirstOrDefault();
        if (next == null || !IsRecovery(next)) { why = "The partition directly after this one is not a Windows recovery partition."; return null; }
        var after = d.Partitions.Where(x => !x.IsExtended && x.Offset >= next.End).OrderBy(x => x.Offset).FirstOrDefault();
        long end = after?.Offset ?? d.UsableEnd;
        long start = Units.AlignUp(next.End, Units.MiB);
        if (end - start < Units.MiB) { why = "There is no unallocated space after the recovery partition to grow into."; return null; }
        return new RecoveryCase(d, target, next, start, end);
    }

    public static bool HasRecoveryBlock(DiskModel d, PartModel target) => FindRecoveryCase(d, target, out _) != null;

    public RecoveryMethod DefaultRecoveryMethod(int disk) => Disk(disk).IsProtected ? RecoveryMethod.Recreate : RecoveryMethod.MoveRaw;

    public ToolPlan PlanExtendPastRecovery(int disk, long targetOffset, RecoveryMethod method)
    {
        var plan = new ToolPlan();
        var d = Disk(disk);
        var t = d.FindPartition(targetOffset);
        if (t == null) { plan.Blockers.Add("Partition not found."); return plan; }
        if (t.FileSystem is not ("NTFS" or "ReFS")) plan.Blockers.Add("Only NTFS and ReFS partitions can be extended by Windows.");
        var c = FindRecoveryCase(d, t, out var why);
        if (c == null) { plan.Blockers.Add(why!); return plan; }
        if (d.IsReadOnly || d.IsOffline) plan.Blockers.Add("The disk is offline or read-only.");
        long gain = c.FreeEnd - c.FreeStart;
        string rName = $"recovery partition ({Units.Format(c.Recovery.Size)})";

        if (method == RecoveryMethod.MoveRaw)
        {
            var newR = Units.AlignDown(c.FreeEnd - c.Recovery.Size, Units.MiB);
            var mp = dangerous.PlanMove(disk, c.Recovery.Offset, newR);
            plan.Blockers.AddRange(mp.Blockers);
            plan.Warnings.AddRange(mp.Warnings);
            plan.Steps.Add($"Move the {rName} to the end of the free space — a raw sector copy, its contents are kept.");
            plan.Steps.Add($"Extend {t.DisplayName} by {Units.Format(gain)} into the freed space (Windows' storage engine).");
        }
        else
        {
            bool os = d.IsProtected;
            if (os)
            {
                plan.Steps.Add("reagentc /disable — Windows moves its recovery image (winre.wim) back into C:\\Windows\\System32\\Recovery.");
                plan.Steps.Add("Check that winre.wim really is there; if not, stop before anything is deleted.");
            }
            else plan.Warnings.Add("This disk is not the running Windows' disk, so its recovery image cannot be parked: the recovery partition's contents are lost. Prefer 'Move' for other disks.");
            plan.Steps.Add($"Delete the {rName}.");
            plan.Steps.Add($"Extend {t.DisplayName} by {Units.Format(gain)}.");
            plan.Steps.Add($"Create a new recovery partition of the same size at the end of the disk, mark it as recovery ({(d.Style == PartitionStyle.Gpt ? "GPT type + 'required, no drive letter' attributes" : "MBR type 0x27")}) and format it NTFS \"Recovery\".");
            if (os) plan.Steps.Add("reagentc /enable — Windows copies its recovery image into the new partition.");
            plan.Warnings.Add("This is Microsoft's documented procedure (KB5028997). While it runs, 'Reset this PC' and automatic repair are off; if a step fails, this program tells you how to finish (normally just  reagentc /enable).");
            if (t.BitLocker != null) plan.Warnings.Add("BitLocker: extending an encrypted volume works, but have your recovery key at hand.");
        }
        return plan;
    }

    public void ExtendPastRecovery(int disk, long targetOffset, RecoveryMethod method, IProgress<ToolProgress>? progress)
    {
        var plan = PlanExtendPastRecovery(disk, targetOffset, method);
        if (!plan.CanRun) throw new InvalidOperationException(string.Join("\n", plan.Blockers));
        var d = Disk(disk);
        var t = d.FindPartition(targetOffset)!;
        var c = FindRecoveryCase(d, t, out _)!;
        var r = c.Recovery;

        if (method == RecoveryMethod.MoveRaw)
        {
            long newR = Units.AlignDown(c.FreeEnd - r.Size, Units.MiB);
            Log($"Moving the recovery partition to {Units.Format(newR)}…");
            dangerous.Move(disk, r.Offset, newR, progress);
            ExtendTo(disk, targetOffset, newR);
            return;
        }

        bool os = d.IsProtected;
        string winre = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"System32\Recovery\Winre.wim");
        if (os)
        {
            progress?.Report(new ToolProgress(0.05, "Disabling WinRE"));
            int rc = ConsoleTool.Run("reagentc.exe", "/disable", Log);
            Log($"reagentc /disable exited with {rc}");
            if (!File.Exists(winre))
                throw new InvalidOperationException($"After 'reagentc /disable' the recovery image is not in {Path.GetDirectoryName(winre)}. Nothing was deleted. " +
                                                    "Run  reagentc /enable  to switch WinRE back on, then look at  reagentc /info.");
            Log("WinRE image parked in " + winre);
        }

        long rSize = r.Size;
        long newOffset = Units.AlignDown(c.FreeEnd - rSize, Units.MiB);
        if (newOffset < c.FreeStart) newOffset = c.FreeStart;
        rSize = Math.Min(rSize, c.FreeEnd - newOffset);
        try
        {
            progress?.Report(new ToolProgress(0.2, "Deleting the old recovery partition"));
            Log($"Deleting the recovery partition at {Units.Format(r.Offset)}…");
            storage.DeletePartition(disk, r.Offset);
            progress?.Report(new ToolProgress(0.4, "Extending"));
            ExtendTo(disk, targetOffset, newOffset);
            progress?.Report(new ToolProgress(0.6, "Creating the new recovery partition"));
            bool gpt = d.Style == PartitionStyle.Gpt;
            long created = storage.CreatePartition(disk, newOffset, rSize, gpt ? PartitionTypes.WinRecovery : null, gpt ? null : (byte)0x27, false, false);
            Log($"Created the recovery partition at {Units.Format(created)}, {Units.Format(rSize)}.");
            storage.Format(disk, created, new StorageService.FormatOptions("NTFS", "Recovery"));
            if (gpt) SetRecoveryGptAttributes(disk, created);
            else storage.SetPartitionAttributes(disk, created, mbrType: 0x27);
        }
        catch (Exception ex) when (os)
        {
            throw new InvalidOperationException(ex.Message + "\n\nWinRE is parked in C:\\Windows\\System32\\Recovery and still intact. " +
                                                "Once a recovery partition exists again (or even without one), run  reagentc /enable  to switch WinRE back on.", ex);
        }

        if (os)
        {
            progress?.Report(new ToolProgress(0.9, "Enabling WinRE"));
            int rc = ConsoleTool.Run("reagentc.exe", "/enable", Log);
            if (rc != 0) throw new InvalidOperationException($"reagentc /enable failed ({rc}). The partitions are done; run  reagentc /enable  again as administrator and check  reagentc /info.");
            ConsoleTool.Run("reagentc.exe", "/info", Log);
        }
        progress?.Report(new ToolProgress(1, "Done"));
    }

    private void ExtendTo(int disk, long offset, long limit)
    {
        storage.RescanHost();
        var (_, max) = storage.GetSupportedSize(disk, offset);
        long size = Math.Min(max, limit - offset);
        Log($"Extending the partition at {Units.Format(offset)} to {Units.Format(size)}…");
        storage.ResizePartition(disk, offset, size);
    }

    /// <summary>GPT recovery partitions should carry 'required' + 'no drive letter' (0x8000000000000001). Windows' storage
    /// API can't set the 'required' bit, so this uses diskpart — exactly what Microsoft's KB tells you to type.</summary>
    private void SetRecoveryGptAttributes(int disk, long offset)
    {
        storage.RescanHost();
        var p = storage.GetDisk(disk)?.FindPartition(offset) ?? throw new InvalidOperationException("New recovery partition not found.");
        string script = Path.Combine(Path.GetTempPath(), $"pe-diskpart-{Guid.NewGuid():N}.txt");
        File.WriteAllText(script, $"select disk {disk}\r\nselect partition {p.PartitionNumber}\r\ngpt attributes=0x8000000000000001\r\nexit\r\n");
        try
        {
            int rc = ConsoleTool.Run("diskpart.exe", $"/s \"{script}\"", Log);
            if (rc != 0) Log($"diskpart exited with {rc}: the partition works, but lacks the 'required' attribute.");
        }
        finally { try { File.Delete(script); } catch { } }
    }

    // ================================================================== merge

    public ToolPlan PlanMerge(int disk, long keepOffset, long mergeOffset)
    {
        var plan = new ToolPlan();
        var d = Disk(disk);
        var a = d.FindPartition(keepOffset);
        var b = d.FindPartition(mergeOffset);
        if (a == null || b == null) { plan.Blockers.Add("Partition not found."); return plan; }
        var between = d.Partitions.Where(x => !x.IsExtended && x.Offset >= a.End && x.Offset < b.Offset).ToList();
        if (b.Offset < a.End || between.Count > 0)
            plan.Blockers.Add("The partition to merge must come directly after the one you keep: Windows can only grow a partition to the right.");
        if (a.FileSystem is not ("NTFS" or "ReFS")) plan.Blockers.Add($"{a.DisplayName} must be NTFS or ReFS so Windows can extend it.");
        if (b.IsProtected || b.IsSystem || b.IsBoot) plan.Blockers.Add($"{b.DisplayName} belongs to the running Windows.");
        if (b.GptType == PartitionTypes.Efi || b.GptType == PartitionTypes.Msr || IsRecovery(b))
            plan.Blockers.Add($"{b.DisplayName} is a system partition (EFI, MSR or recovery), not a data partition.");
        if (b.VolumePath == null || b.FileSystem is null or "RAW") plan.Blockers.Add($"{b.DisplayName} has no readable filesystem — nothing to copy. Delete it and extend instead.");
        if (a.BitLocker == "Locked" || b.BitLocker == "Locked") plan.Blockers.Add("Unlock BitLocker on both partitions first.");
        if (d.IsReadOnly || d.IsOffline) plan.Blockers.Add("The disk is offline or read-only.");
        long need = b.FreeBytes is { } bf ? b.Size - bf : b.Size;
        if (a.FreeBytes is { } af && af < need + need / 20 + 256 * Units.MiB)
            plan.Blockers.Add($"{a.DisplayName} has {Units.Format(af)} free but the files on {b.DisplayName} need about {Units.Format(need)} (plus a margin). Free up space or merge the other way round.");
        plan.Warnings.Add($"Every file on {b.DisplayName} is copied into a folder on {a.DisplayName}, checked, and only then is {b.DisplayName} deleted. " +
                          "Programs installed on it or shortcuts pointing to its drive letter will need the new path.");
        plan.Warnings.Add("Permissions (ACLs) are not copied: the files get the folder's default permissions. Hidden/system attributes and timestamps are kept.");
        plan.Steps.Add($"Copy all files from {b.DisplayName} into  {a.DisplayName} › <folder>  (skipping 'System Volume Information' and the recycle bin).");
        plan.Steps.Add("Verify every copied file (size, and SHA-256 if chosen).");
        plan.Steps.Add($"Delete {b.DisplayName}.");
        plan.Steps.Add($"Extend {a.DisplayName} over the freed space (and any unallocated space directly after it).");
        return plan;
    }

    public sealed record MergeResult(int Files, long Bytes, int Skipped);

    public MergeResult Merge(int disk, long keepOffset, long mergeOffset, string folderName, bool verifyHashes,
        IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var plan = PlanMerge(disk, keepOffset, mergeOffset);
        if (!plan.CanRun) throw new InvalidOperationException(string.Join("\n", plan.Blockers));
        var d = Disk(disk);
        var a = d.FindPartition(keepOffset)!;
        var b = d.FindPartition(mergeOffset)!;
        string srcRoot = b.VolumePath!;
        string dstRoot = Path.Combine(a.DriveLetter is { } l ? l + ":\\" : a.VolumePath!, folderName);
        if (Directory.Exists(dstRoot) && Directory.EnumerateFileSystemEntries(dstRoot).Any())
            throw new InvalidOperationException($"The folder {dstRoot} already exists and is not empty. Pick another folder name.");

        var files = new List<(string Rel, long Size)>();
        int skipped = 0;
        void Scan(string dir, string rel)
        {
            foreach (var sub in new DirectoryInfo(dir).EnumerateDirectories("*", new System.IO.EnumerationOptions { AttributesToSkip = 0 }))
            {
                if (rel == "" && (sub.Name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase) || sub.Name.Equals("$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase))) continue;
                if (sub.Attributes.HasFlag(FileAttributes.ReparsePoint)) { Log($"Skipped link (junction/symlink): {Path.Combine(rel, sub.Name)}"); skipped++; continue; }
                Directory.CreateDirectory(Path.Combine(dstRoot, rel, sub.Name));
                Scan(sub.FullName, Path.Combine(rel, sub.Name));
            }
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", new System.IO.EnumerationOptions { AttributesToSkip = 0 }))
            {
                if (f.Attributes.HasFlag(FileAttributes.ReparsePoint)) { Log($"Skipped link: {Path.Combine(rel, f.Name)}"); skipped++; continue; }
                files.Add((Path.Combine(rel, f.Name), f.Length));
            }
        }
        Directory.CreateDirectory(dstRoot);
        Scan(srcRoot, "");
        long total = Math.Max(1, files.Sum(f => f.Size));
        Log($"{files.Count} files, {Units.Format(total)} to copy into {dstRoot}.");

        long done = 0;
        var buf = new byte[4 * 1024 * 1024];
        foreach (var (rel, size) in files)
        {
            ct.ThrowIfCancellationRequested();
            string s = Path.Combine(srcRoot, rel), t = Path.Combine(dstRoot, rel);
            byte[] hs, ht;
            using (var fi = new FileStream(s, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.SequentialScan))
            using (var fo = new FileStream(t, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1))
            using (var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                int n;
                while ((n = fi.Read(buf, 0, buf.Length)) > 0)
                {
                    fo.Write(buf, 0, n);
                    h.AppendData(buf, 0, n);
                    done += n;
                    progress?.Report(new ToolProgress(0.85 * done / total, $"Copying {rel}"));
                }
                fo.Flush(true);
                hs = h.GetHashAndReset();
            }
            var si = new FileInfo(s);
            File.SetCreationTimeUtc(t, si.CreationTimeUtc);
            File.SetLastWriteTimeUtc(t, si.LastWriteTimeUtc);
            File.SetAttributes(t, si.Attributes & ~FileAttributes.Compressed & ~FileAttributes.Encrypted);
            if (new FileInfo(t).Length != size) throw new IOException($"Copy of {rel} has the wrong size. Nothing was deleted.");
            if (verifyHashes)
            {
                using var fr = new FileStream(t, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
                ht = SHA256.HashData(fr);
                if (!hs.AsSpan().SequenceEqual(ht)) throw new IOException($"Copy of {rel} does not match the original. Nothing was deleted.");
            }
        }
        Log($"Copied and verified {files.Count} files ({Units.Format(done)}).");

        progress?.Report(new ToolProgress(0.9, $"Deleting {b.DisplayName}"));
        Log($"Deleting {b.DisplayName}…");
        storage.DeletePartition(disk, b.Offset);
        progress?.Report(new ToolProgress(0.95, $"Extending {a.DisplayName}"));
        storage.RescanHost();
        var (_, max) = storage.GetSupportedSize(disk, keepOffset);
        Log($"Extending {a.DisplayName} to {Units.Format(max)}…");
        storage.ResizePartition(disk, keepOffset, max);
        progress?.Report(new ToolProgress(1, "Done"));
        return new MergeResult(files.Count, done, skipped);
    }

    // ================================================================== boot repair

    public enum Firmware { UEFI, BIOS, ALL }

    /// <summary>Folders that look like a Windows installation (\Windows\System32\config\SYSTEM) on mounted volumes.</summary>
    public static List<string> FindWindowsInstallations(IEnumerable<DiskModel> disks)
    {
        var list = new List<string>();
        foreach (var p in disks.SelectMany(x => x.Partitions))
        {
            string? root = p.DriveLetter is { } l ? l + ":\\" : null;
            if (root == null) continue;
            try { if (File.Exists(Path.Combine(root, @"Windows\System32\config\SYSTEM"))) list.Add(Path.Combine(root, "Windows")); } catch { }
        }
        return list;
    }

    public ToolPlan PlanBootRepair(int disk, long bootOffset, string windowsDir, Firmware fw)
    {
        var plan = new ToolPlan();
        var d = Disk(disk);
        var p = d.FindPartition(bootOffset);
        if (p == null) { plan.Blockers.Add("Partition not found."); return plan; }
        if (!File.Exists(Path.Combine(windowsDir, @"System32\config\SYSTEM"))) plan.Blockers.Add($"{windowsDir} does not look like a Windows folder.");
        bool esp = p.GptType == PartitionTypes.Efi || p.MbrType == 0xEF;
        if (fw == Firmware.UEFI && !esp) plan.Blockers.Add("UEFI boot files belong on an EFI System Partition (FAT32). Pick the disk's EFI partition.");
        if (p.FileSystem is not ("FAT32" or "FAT" or "NTFS")) plan.Blockers.Add("The boot partition must be FAT32 (EFI) or NTFS/FAT32 (BIOS 'System Reserved').");
        if (p.VolumePath == null) plan.Blockers.Add("The partition has no volume Windows can mount.");
        if (fw != Firmware.UEFI && d.Style == PartitionStyle.Mbr && !p.IsActive)
            plan.Steps.Add($"Mark {p.DisplayName} as the active partition (BIOS boots the active partition).");
        if (p.DriveLetter == null) plan.Steps.Add("Temporarily give the partition a drive letter (mountvol).");
        plan.Steps.Add($"bcdboot \"{windowsDir}\" /s <letter>: /f {fw} — copies fresh boot files from that Windows and creates a new boot menu (BCD) for it.");
        if (fw != Firmware.BIOS) plan.Warnings.Add("On UEFI PCs bcdboot also adds 'Windows Boot Manager' for this disk to the firmware's boot list (that's usually what fixes 'no bootable device').");
        plan.Warnings.Add("The old boot menu on that partition is replaced. Extra entries (other Windows installs, Linux via the Windows menu) must be added again.");
        if (p.DriveLetter == null) plan.Steps.Add("Remove the temporary drive letter.");
        return plan;
    }

    public void RepairBoot(int disk, long bootOffset, string windowsDir, Firmware fw)
    {
        var plan = PlanBootRepair(disk, bootOffset, windowsDir, fw);
        if (!plan.CanRun) throw new InvalidOperationException(string.Join("\n", plan.Blockers));
        var d = Disk(disk);
        var p = d.FindPartition(bootOffset)!;
        if (fw != Firmware.UEFI && d.Style == PartitionStyle.Mbr && !p.IsActive)
        {
            Log($"Marking {p.DisplayName} active…");
            storage.SetPartitionAttributes(disk, bootOffset, active: true);
        }
        using var m = TempMount(p);
        int rc = ConsoleTool.Run("bcdboot.exe", $"\"{windowsDir.TrimEnd('\\')}\" /s {m.Letter}: /f {fw}", Log);
        if (rc != 0) throw new InvalidOperationException($"bcdboot failed with exit code {rc}. See the log above.");
        Log("Boot files written.");
    }

    // ================================================================== FAT32 → NTFS

    public ToolPlan PlanConvertToNtfs(PartModel p)
    {
        var plan = new ToolPlan();
        if (p.FileSystem is not ("FAT32" or "FAT")) plan.Blockers.Add("Windows' converter only converts FAT and FAT32 to NTFS (not exFAT). For exFAT: copy the files off, format as NTFS, copy back.");
        if (p.VolumePath == null) plan.Blockers.Add("The partition has no mounted volume.");
        if (p.IsBoot || p.IsSystem || p.GptType == PartitionTypes.Efi) plan.Blockers.Add("System and EFI partitions must stay FAT32 — firmware can't read NTFS.");
        if (p.FreeBytes is { } f && f < Math.Max(64 * Units.MiB, p.Size / 100))
            plan.Blockers.Add("Not enough free space for the NTFS metadata the converter needs to create. Free up a few percent first.");
        plan.Steps.Add("Windows' convert.exe rewrites the filesystem structures in place; your files stay where they are.");
        plan.Steps.Add("The volume is dismounted while it runs (open files on it are closed).");
        plan.Warnings.Add("It is one-way: going back to FAT32 means formatting. Consoles, cameras, car stereos and TVs usually can't read NTFS.");
        plan.Warnings.Add("It is reliable, but a power cut mid-way can damage the volume — have a copy of anything important.");
        return plan;
    }

    /// <summary>Runs convert.exe headless. Returns its exit code (0 = converted).</summary>
    public int ConvertToNtfs(PartModel p, Action<string> log, CancellationToken ct = default)
    {
        var plan = PlanConvertToNtfs(p);
        if (!plan.CanRun) throw new InvalidOperationException(string.Join("\n", plan.Blockers));
        string target = p.DriveLetter is { } l ? l + ":" : p.VolumePath!.TrimEnd('\\');
        // convert asks for the current label when there is one; any later yes/no prompt (e.g. "schedule at restart?") gets "N".
        string answers = string.IsNullOrEmpty(p.Label) ? "N\nN" : p.Label + "\nN\nN";
        return ConsoleTool.Run("convert.exe", $"{target} /FS:NTFS /X", log, ct, answers);
    }

    // ================================================================== helpers

    public sealed class Mount(char letter, bool temporary, Action<string> log) : IDisposable
    {
        public char Letter { get; } = letter;
        public void Dispose()
        {
            if (!temporary) return;
            int rc = ConsoleTool.Run("mountvol.exe", $"{Letter}: /D", _ => { });
            if (rc != 0) log($"Could not remove the temporary letter {Letter}: (mountvol {rc}). Remove it in Disks & Partitions.");
        }
    }

    /// <summary>Gives a partition a drive letter for the duration of a using-block (works for EFI partitions too).</summary>
    public Mount TempMount(PartModel p)
    {
        if (p.DriveLetter is { } l) return new Mount(l, false, Log);
        var used = DriveInfo.GetDrives().Select(x => char.ToUpperInvariant(x.Name[0])).ToHashSet();
        char free = Enumerable.Range('S', 'Z' - 'S' + 1).Select(i => (char)i).Concat(Enumerable.Range('G', 'S' - 'G').Select(i => (char)i))
            .FirstOrDefault(c => !used.Contains(c));
        if (free == '\0') throw new InvalidOperationException("No free drive letter.");
        int rc = ConsoleTool.Run("mountvol.exe", $"{free}: {p.VolumePath}", Log);
        if (rc != 0 || !Directory.Exists(free + ":\\")) throw new InvalidOperationException($"Could not mount the partition as {free}: (mountvol {rc}).");
        Log($"Mounted {p.DisplayName} as {free}: temporarily.");
        return new Mount(free, true, Log);
    }
}
