using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;
using PartitionEditor.Core;

namespace PartitionEditor.Raw;

/// <summary>Options for <see cref="DangerousTools.ImageToFile"/>.</summary>
/// <param name="Compress">Write a gzip-compressed image (.img.gz).</param>
/// <param name="Compact">Store unused NTFS clusters as zeros so they compress to almost nothing.</param>
public sealed record ImageOptions(bool Compress = false, bool Compact = false);

public sealed record SurfaceScanResult(long BytesScanned, TimeSpan Duration, List<long> BadSectors, int SlowChunks)
{
    public double MiBPerSecond => Duration.TotalSeconds > 0 ? BytesScanned / (double)Units.MiB / Duration.TotalSeconds : 0;
}

/// <summary>A filesystem or table entry found in unallocated space by <see cref="DangerousTools.ScanLostPartitions"/>.</summary>
public sealed record FoundPartition(long Offset, long Length, string Kind, string Source, string? Label, Guid? GptType, string? GptName, bool LengthEstimated)
{
    public long End => Offset + Length;
    public string Display =>
        $"{Kind}{(Label != null ? " \"" + Label + "\"" : "")} · {Units.Format(Length)}{(LengthEstimated ? " (size estimated)" : "")} @ {Units.Format(Offset)} — {Source}";
}

public sealed unsafe partial class DangerousTools
{
    // ================================================================== BitLocker awareness

    /// <summary>Adds BitLocker warnings/blockers for the partition at <paramref name="offset"/> (or every partition when null).</summary>
    private static void AddBitLockerNotes(DiskModel d, long? offset, ToolPlan plan, bool destructive)
    {
        var parts = offset is { } o ? d.Partitions.Where(p => p.Offset == o) : d.Partitions;
        foreach (var p in parts.Where(p => p.BitLocker != null))
        {
            bool locked = p.BitLocker == "Locked";
            if (destructive)
                plan.Warnings.Add(locked
                    ? $"{p.DisplayName} is BitLocker-encrypted and LOCKED. Windows shows it as RAW/unformatted, but it is NOT empty — it holds encrypted data that will be destroyed."
                    : $"{p.DisplayName} is BitLocker-encrypted. Its data will be destroyed; the recovery key will no longer be needed for it.");
            else if (locked)
                plan.Blockers.Add($"{p.DisplayName} is BitLocker-encrypted and locked. Unlock it first (double-click it in Explorer, or 'manage-bde -unlock'), so the result can be checked afterwards.");
            else
                plan.Warnings.Add($"{p.DisplayName} is BitLocker-encrypted. The sectors are copied as they are, so the result stays encrypted with the same key. Keep your recovery key at hand.");
        }
    }

    // ================================================================== SSD TRIM

    /// <summary>True/false if the disk reports TRIM support; null if it cannot be determined.</summary>
    public static bool? QueryTrimSupport(int disk)
    {
        try
        {
            using var raw = new RawDisk(disk, false);
            var q = new byte[12];
            BinaryPrimitives.WriteInt32LittleEndian(q, 8);  // StorageDeviceTrimProperty
            BinaryPrimitives.WriteInt32LittleEndian(q.AsSpan(4), 0); // PropertyStandardQuery
            var r = Native.Ioctl(raw.Handle, Native.IOCTL_STORAGE_QUERY_PROPERTY, q, 64, "Querying TRIM support");
            return r.Length >= 9 ? r[8] != 0 : null;
        }
        catch { return null; }
    }

    /// <summary>TRIMs a byte range, then zeros its first and last MiB so no filesystem or table remains readable.</summary>
    private void TrimRange(RawDisk raw, long start, long len, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        const long RangeMax = 256 * Units.MiB;
        const int RangesPerCall = 64;
        long pos = 0;
        while (pos < len)
        {
            ct.ThrowIfCancellationRequested();
            var ranges = new List<(long Off, long Len)>();
            while (ranges.Count < RangesPerCall && pos < len)
            {
                long n = Math.Min(RangeMax, len - pos);
                ranges.Add((start + pos, n));
                pos += n;
            }
            // DEVICE_MANAGE_DATA_SET_ATTRIBUTES (28 bytes, ranges start 8-aligned at 32) + DEVICE_DATA_SET_RANGE[] (16 bytes each)
            var buf = new byte[32 + ranges.Count * 16];
            BinaryPrimitives.WriteInt32LittleEndian(buf, 28);                  // Size
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(4), 1);         // Action = DeviceDsmAction_Trim
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(20), 32);       // DataSetRangesOffset
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(24), ranges.Count * 16);
            for (int i = 0; i < ranges.Count; i++)
            {
                BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(32 + i * 16), ranges[i].Off);
                BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(40 + i * 16), ranges[i].Len);
            }
            Native.Ioctl(raw.Handle, Native.IOCTL_STORAGE_MANAGE_DATA_SET_ATTRIBUTES, buf, 0, "TRIM");
            progress?.Report(new ToolProgress((double)pos / len, $"TRIM… {Units.Format(pos)} of {Units.Format(len)}"));
        }
        long edge = Math.Min(Units.MiB, len);
        var zeros = new byte[edge];
        raw.WriteBytes(start, zeros);
        if (len > edge) raw.WriteBytes(start + len - edge, zeros);
        Log($"TRIMmed {Units.Format(len)}; first and last {Units.Format(edge)} zeroed.");
    }

    // ================================================================== image backup (compressed, compacted, checksummed)

    /// <summary>Writes a raw image of a disk or partition plus a ".json" sidecar with its SHA-256. Returns the image path.</summary>
    public string ImageToFile(ImageTarget src, string file, bool allowLive, IProgress<ToolProgress>? progress, CancellationToken ct, ImageOptions? options = null)
    {
        options ??= new ImageOptions();
        if (options.Compress && !file.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)) file += ".gz";
        var d = DiskInfo(src.Disk);
        using var raw = new RawDisk(src.Disk, false);
        long start = 0, len = raw.Size;
        if (src.PartitionOffset is { } off)
        {
            var e = raw.GetLayout().Used.FirstOrDefault(x => x.StartingOffset == off) ?? throw new InvalidOperationException("Partition not found.");
            start = off; len = e.Length;
        }

        long clusterSize = 0;
        bool compact = options.Compact && src.PartitionOffset != null;
        if (compact)
        {
            var boot = raw.ReadBytes(start, Math.Max(raw.SectorSize, 512));
            if (FsSignature.Detect(boot) is { Kind: "NTFS" })
            {
                int spc = boot[0x0D];
                clusterSize = BinaryPrimitives.ReadUInt16LittleEndian(boot.AsSpan(0x0B)) * (spc <= 0x80 ? spc : 1L << (256 - spc));
            }
            else { Log("Compaction skipped: only NTFS partitions can be compacted. Every sector is stored."); compact = false; }
        }

        byte[]? bitmap = null;
        long bitmapClusters = 0;
        VolumeLock? locks = null;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try
        {
            try
            {
                locks = VolumeLock.Acquire(src.Disk, start, start + len, Log,
                    compact ? h => (bitmap, bitmapClusters) = ReadVolumeBitmap(h, len / clusterSize + 1) : null);
            }
            catch (Exception ex) when (allowLive)
            {
                Log("Could not lock (" + ex.Message + "). Continuing with a LIVE copy that may be inconsistent.");
            }
            if (compact && bitmap == null) Log("Compaction skipped: the filesystem's allocation bitmap could not be read.");
            else if (bitmap != null) Log($"Compacting: unused clusters ({Units.Format(clusterSize)} each) are stored as zeros.");

            using (var fs = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
            using (Stream output = options.Compress ? new GZipStream(fs, CompressionLevel.Fastest) : fs)
            {
                byte* buf = RawDisk.AllocBuffer(MaxChunk);
                try
                {
                    for (long pos = 0; pos < len; pos += MaxChunk)
                    {
                        ct.ThrowIfCancellationRequested();
                        int n = (int)Math.Min(MaxChunk, len - pos);
                        raw.Read(start + pos, buf, n);
                        var span = new Span<byte>(buf, n);
                        if (bitmap != null) ZeroFreeClusters(span, pos, clusterSize, bitmap, bitmapClusters);
                        hash.AppendData(span);
                        output.Write(span);
                        progress?.Report(new ToolProgress((double)(pos + n) / len, $"Imaging… {Units.Format(pos + n)} of {Units.Format(len)}"));
                    }
                }
                finally { RawDisk.FreeBuffer(buf); }
            }
        }
        finally { locks?.Dispose(); }

        var meta = new ImageMeta
        {
            Length = len,
            Sha256 = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant(),
            Compressed = options.Compress,
            Compacted = bitmap != null,
            SectorSize = raw.SectorSize,
            Source = $"disk {src.Disk} ({d.FriendlyName}), {(src.PartitionOffset is { } o ? "partition at byte " + o : "whole disk")}",
        };
        ImageFile.WriteMeta(file, meta);
        Log($"Image written: {file} ({Units.Format(len)} of data, {Units.Format(new FileInfo(file).Length)} on disk). SHA-256 {meta.Sha256}");
        return file;
    }

    /// <summary>FSCTL_GET_VOLUME_BITMAP on a locked (still mounted) volume. Bit set = cluster in use.</summary>
    private static (byte[]? Bitmap, long Clusters) ReadVolumeBitmap(SafeFileHandle volume, long maxClusters)
    {
        int size = (int)Math.Min(int.MaxValue - 64, 16 + (maxClusters + 7) / 8 + 64);
        var output = new byte[size];
        var input = new byte[8]; // StartingLcn = 0
        if (!Native.DeviceIoControl(volume, Native.FSCTL_GET_VOLUME_BITMAP, input, 8, output, size, out int ret, IntPtr.Zero)
            && Marshal.GetLastWin32Error() != 234) return (null, 0);
        if (ret < 16 || BinaryPrimitives.ReadInt64LittleEndian(output) != 0) return (null, 0);
        long clusters = Math.Min(BinaryPrimitives.ReadInt64LittleEndian(output.AsSpan(8)), (ret - 16) * 8L);
        return (output.AsSpan(16, ret - 16).ToArray(), clusters);
    }

    private static void ZeroFreeClusters(Span<byte> chunk, long chunkPos, long clusterSize, byte[] bitmap, long clusters)
    {
        for (long c = chunkPos / clusterSize; c * clusterSize < chunkPos + chunk.Length; c++)
        {
            if (c >= clusters) break; // past the bitmap (tail, backup boot sector): keep
            if ((bitmap[c >> 3] & (1 << (int)(c & 7))) != 0) continue;
            long from = c * clusterSize - chunkPos;
            if (from < 0) continue;
            int n = (int)Math.Min(clusterSize, chunk.Length - from);
            chunk.Slice((int)from, n).Clear();
        }
    }

    // ================================================================== surface scan (read test)

    /// <summary>Reads every sector of a disk or partition and reports unreadable sectors and unusually slow areas. Writes nothing.</summary>
    public SurfaceScanResult SurfaceScan(ImageTarget t, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        using var raw = new RawDisk(t.Disk, false);
        long start = 0, len = raw.Size;
        if (t.PartitionOffset is { } off)
        {
            var e = raw.GetLayout().Used.FirstOrDefault(x => x.StartingOffset == off) ?? throw new InvalidOperationException("Partition not found.");
            start = off; len = e.Length;
        }
        int ss = raw.SectorSize;
        var bad = new List<long>();
        int slow = 0;
        var total = Stopwatch.StartNew();
        byte* buf = RawDisk.AllocBuffer(MaxChunk);
        try
        {
            for (long pos = 0; pos < len; pos += MaxChunk)
            {
                ct.ThrowIfCancellationRequested();
                int n = (int)Math.Min(MaxChunk, len - pos);
                var sw = Stopwatch.StartNew();
                try { raw.Read(start + pos, buf, n); }
                catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception)
                {
                    // Narrow the failure down to single sectors.
                    for (long s = 0; s < n; s += ss)
                    {
                        ct.ThrowIfCancellationRequested();
                        try { raw.Read(start + pos + s, buf, ss); }
                        catch (Exception ex2) when (ex2 is IOException or System.ComponentModel.Win32Exception)
                        {
                            long lba = (start + pos + s) / ss;
                            if (bad.Count < 100000) bad.Add(lba);
                            if (bad.Count <= 20) Log($"Unreadable sector at LBA {lba} (byte {start + pos + s}).");
                        }
                    }
                }
                if (sw.ElapsedMilliseconds > 1000)
                {
                    slow++;
                    if (slow <= 20) Log($"Slow area: {Units.Format(n)} at {Units.Format(start + pos)} took {sw.ElapsedMilliseconds} ms (the drive may be retrying weak sectors).");
                }
                double secs = Math.Max(0.001, total.Elapsed.TotalSeconds);
                progress?.Report(new ToolProgress((double)(pos + n) / len,
                    $"Reading… {Units.Format(pos + n)} of {Units.Format(len)} · {(pos + n) / (double)Units.MiB / secs:0} MiB/s · {bad.Count} bad sector(s)"));
            }
        }
        finally { RawDisk.FreeBuffer(buf); }
        var r = new SurfaceScanResult(len, total.Elapsed, bad, slow);
        Log($"Scan finished: {Units.Format(len)} in {r.Duration:hh\\:mm\\:ss} ({r.MiBPerSecond:0} MiB/s). Unreadable sectors: {bad.Count}. Slow areas: {slow}.");
        if (bad.Count > 0) Log("Unreadable sectors mean the drive is failing: copy your data off it now and replace it.");
        else if (slow > 0) Log("Slow areas can be an early sign of wear on hard drives. Check the SMART values (Disks › Details & health).");
        return r;
    }

    // ================================================================== lost partition recovery

    /// <summary>
    /// Searches unallocated space for filesystems (at 1 MiB alignment and at legacy cylinder positions) and reads the
    /// GPT backup table at the end of the disk. Reads only.
    /// </summary>
    public List<FoundPartition> ScanLostPartitions(int disk, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        using var raw = new RawDisk(disk, false);
        int ss = raw.SectorSize;
        var layout = raw.GetLayout();
        var occupied = layout.Used.Where(e => !(layout.Style == 0 && PartitionTypes.IsExtended(e.MbrType)))
            .Select(e => (e.StartingOffset, e.End)).OrderBy(x => x.StartingOffset).ToList();
        bool Overlaps(long a, long b) => occupied.Any(o => a < o.End && o.StartingOffset < b);

        var found = new List<FoundPartition>();

        // 1) GPT tables: backup at the last sector, primary at LBA 1 (useful when the protective MBR was overwritten).
        foreach (long hdrLba in new[] { raw.Size / ss - 1, 1 })
        {
            try
            {
                var hdr = raw.ReadBytes(hdrLba * ss, ss);
                if (Encoding.ASCII.GetString(hdr, 0, 8) != "EFI PART") continue;
                long entriesLba = BinaryPrimitives.ReadInt64LittleEndian(hdr.AsSpan(72));
                int count = (int)Math.Min(1024, BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(80)));
                int esize = (int)BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(84));
                if (esize < 128 || esize > 1024 || entriesLba <= 0) continue;
                int bytes = (count * esize + ss - 1) / ss * ss;
                var arr = raw.ReadBytes(entriesLba * ss, bytes);
                for (int i = 0; i < count; i++)
                {
                    var e = arr.AsSpan(i * esize, esize);
                    var type = new Guid(e[..16]);
                    if (type == Guid.Empty) continue;
                    long first = BinaryPrimitives.ReadInt64LittleEndian(e[32..]), last = BinaryPrimitives.ReadInt64LittleEndian(e[40..]);
                    if (first <= 0 || last < first || (last + 1) * ss > raw.Size) continue;
                    long o = first * ss, l = (last - first + 1) * ss;
                    if (Overlaps(o, o + l) || found.Any(f => f.Offset == o)) continue;
                    string name = Encoding.Unicode.GetString(e.Slice(56, 72)).TrimEnd('\0');
                    var sig = FsSignature.Detect(raw.ReadBytes(o, FsSignature.ProbeBytes));
                    found.Add(new FoundPartition(o, l, sig?.Kind ?? PartitionTypes.GptName(type), hdrLba == 1 ? "primary GPT" : "backup GPT",
                        sig?.Label, type, name.Length > 0 ? name : null, false));
                }
            }
            catch { /* unreadable header: ignore */ }
        }

        // 2) Filesystem signatures in every gap.
        long areaStart = layout.Style == 1 ? GptFirstUsable(ss) : ss;
        long areaEnd = layout.Style == 1 ? GptLastUsableEnd(raw.Size, ss) : raw.Size;
        var gaps = new List<(long A, long B)>();
        long cur = areaStart;
        foreach (var o in occupied)
        {
            if (o.StartingOffset > cur) gaps.Add((cur, Math.Min(o.StartingOffset, areaEnd)));
            cur = Math.Max(cur, o.End);
        }
        if (areaEnd > cur) gaps.Add((cur, areaEnd));
        var unconfirmed = new HashSet<FoundPartition>(ReferenceEqualityComparer.Instance);
        long totalGap = Math.Max(1, gaps.Sum(g => g.B - g.A));
        long scanned = 0;
        const long Cyl = 255L * 63 * 512;
        foreach (var (ga, gb) in gaps)
        {
            var cands = new SortedSet<long>();
            for (long c = Units.AlignUp(ga, Units.MiB); c < gb; c += Units.MiB) cands.Add(c);
            if (ss == 512)
                for (long c = Units.AlignUp(ga, Cyl); c < gb; c += Cyl) { cands.Add(c); if (c + 63 * 512 < gb) cands.Add(c + 63 * 512); }
            if (ga == ss && ss == 512 && 63 * 512 < gb) cands.Add(63 * 512); // classic first partition (Windows XP era)
            long skipUntil = 0, lastReport = 0;
            foreach (long c in cands)
            {
                ct.ThrowIfCancellationRequested();
                if (c < skipUntil || c + FsSignature.ProbeBytes > raw.Size) continue;
                if (c - lastReport >= 64 * Units.MiB)
                {
                    lastReport = c;
                    progress?.Report(new ToolProgress(Math.Min(1, (scanned + c - ga) / (double)totalGap), $"Scanning… {Units.Format(c)} · {found.Count} found"));
                }
                var probe = raw.ReadBytes(c, FsSignature.ProbeBytes);
                var hit = FsSignature.Detect(probe);
                if (hit == null) continue;
                long l = hit.Length ?? 0;
                bool est = hit.Length == null;
                if (l <= 0 || c + l > gb) { l = gb - c; est = true; }
                l = l / ss * ss;
                if (found.FirstOrDefault(f => f.Offset == c) is { } g) { skipUntil = g.End; continue; }
                // A partition that was moved leaves its old boot sector behind. NTFS keeps a copy of the boot sector in
                // its last sector; if that copy isn't there, this is probably such a leftover: keep looking inside it,
                // and let a confirmed filesystem that overlaps it win.
                bool confirmed = hit.Kind != "NTFS" || est || NtfsBackupMatches(raw, c, l, probe);
                if (Overlaps(c, c + l) || found.Any(f => !unconfirmed.Contains(f) && c < f.End && f.Offset < c + l)) continue;
                if (confirmed) found.RemoveAll(f => unconfirmed.Contains(f) && c < f.End && f.Offset < c + l);
                var fp = new FoundPartition(c, l, hit.Kind, confirmed ? "filesystem signature" : "filesystem signature (unconfirmed: no backup boot sector)", hit.Label, null, null, est);
                found.Add(fp);
                Log($"Found {hit.Kind} at {Units.Format(c)}, {Units.Format(l)}{(est ? " (size estimated)" : "")}{(confirmed ? "" : " — unconfirmed")}.");
                if (confirmed) skipUntil = c + l; else unconfirmed.Add(fp);
            }
            scanned += gb - ga;
        }
        progress?.Report(new ToolProgress(1, $"Done · {found.Count} found"));
        Log(found.Count == 0 ? "No lost partitions found in unallocated space." : $"{found.Count} candidate(s) found.");
        return found.OrderBy(f => f.Offset).ToList();
    }

    /// <summary>NTFS writes a copy of its boot sector into the volume's last sector; checks that it is there and agrees.</summary>
    private static bool NtfsBackupMatches(RawDisk raw, long offset, long length, byte[] boot)
    {
        try
        {
            int bps = BinaryPrimitives.ReadUInt16LittleEndian(boot.AsSpan(11));
            if (bps < 256) return false;
            long at = offset + length - bps;
            long sectorStart = at / raw.SectorSize * raw.SectorSize;
            var s = raw.ReadBytes(sectorStart, raw.SectorSize);
            var copy = s.AsSpan((int)(at - sectorStart), Math.Min(bps, raw.SectorSize - (int)(at - sectorStart)));
            // OEM ID, BPB and total sector count (bytes 3..0x30) must match the primary.
            return copy.Length >= 0x30 && copy[3..0x30].SequenceEqual(boot.AsSpan(3, 0x2D));
        }
        catch { return false; }
    }

    public ToolPlan PlanRecover(int disk, IReadOnlyList<FoundPartition> sel, PartitionStyle styleIfRaw)
    {
        var plan = new ToolPlan();
        var d = DiskInfo(disk);
        GuardNotProtected(d, plan);
        if (sel.Count == 0) { plan.Blockers.Add("Select at least one partition to recover."); return plan; }
        var style = d.Style == PartitionStyle.Raw ? styleIfRaw : d.Style;
        var sorted = sel.OrderBy(f => f.Offset).ToList();
        for (int i = 1; i < sorted.Count; i++)
            if (sorted[i].Offset < sorted[i - 1].End) plan.Blockers.Add($"The selected entries at {Units.Format(sorted[i - 1].Offset)} and {Units.Format(sorted[i].Offset)} overlap. Pick one of them.");
        foreach (var f in sorted)
        {
            if (d.Partitions.Any(p => !p.IsExtended && f.Offset < p.End && p.Offset < f.End))
                plan.Blockers.Add($"{f.Kind} at {Units.Format(f.Offset)} overlaps an existing partition.");
            if (style == PartitionStyle.Gpt && (f.Offset < GptFirstUsable(d.LogicalSectorSize) || f.End > GptLastUsableEnd(d.Size, d.LogicalSectorSize)))
                plan.Blockers.Add($"{f.Kind} at {Units.Format(f.Offset)} lies where GPT keeps its own tables. Recover it on an MBR disk instead.");
            if (style == PartitionStyle.Mbr && f.End / d.LogicalSectorSize > uint.MaxValue)
                plan.Blockers.Add($"{f.Kind} at {Units.Format(f.Offset)} ends beyond what MBR can address.");
            if (f.LengthEstimated)
                plan.Warnings.Add($"The size of the {f.Kind} at {Units.Format(f.Offset)} is estimated ({Units.Format(f.Length)}, up to the next partition or the end of the free space). The filesystem may need repair afterwards.");
        }
        if (style == PartitionStyle.Mbr)
        {
            int primaries = d.Partitions.Count(p => p.PartitionNumber is >= 1 and <= 4 || p.IsExtended);
            if (primaries + sel.Count > 4) plan.Blockers.Add($"MBR holds at most 4 primary partitions; this would need {primaries + sel.Count}.");
        }
        plan.Steps.Add("Back up the current partition table.");
        if (d.Style == PartitionStyle.Raw) plan.Steps.Add($"Create an empty {(style == PartitionStyle.Gpt ? "GPT" : "MBR")} partition table (the disk has none).");
        plan.Steps.Add($"Add {sel.Count} partition table entr{(sel.Count == 1 ? "y" : "ies")}. No data is written inside the partitions.");
        return plan;
    }

    public void Recover(int disk, IReadOnlyList<FoundPartition> sel, PartitionStyle styleIfRaw)
    {
        var plan = PlanRecover(disk, sel, styleIfRaw);
        if (!plan.CanRun) throw new InvalidOperationException(string.Join("\n", plan.Blockers));
        using var raw = new RawDisk(disk, true);
        Backup(raw, "Before recovering lost partitions");
        var layout = raw.GetLayout();
        // An uninitialised disk is reported either as RAW or as an empty MBR whose signature is 0.
        bool uninitialised = layout.Style == 2 || layout.Style == 0 && layout.MbrSignature == 0 && !layout.Used.Any();
        if (uninitialised)
        {
            EmptyTableAndRelease(raw, null, styleIfRaw == PartitionStyle.Gpt ? 1 : 0, (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue), Guid.NewGuid());
            layout = raw.GetLayout();
        }
        foreach (var f in sel.OrderBy(f => f.Offset))
        {
            var e = new LayoutEntry { StartingOffset = f.Offset, Length = f.Length, Rewrite = true };
            if (layout.Style == 1)
            {
                e.GptType = f.GptType ?? (f.Kind switch { "ext4" => PartitionTypes.LinuxFs, "Linux swap" => PartitionTypes.LinuxSwap, _ => PartitionTypes.BasicData });
                e.GptId = Guid.NewGuid();
                e.GptName = f.GptName ?? PartitionTypes.GptName(e.GptType);
                e.PartitionNumber = layout.Entries.Count + 1;
                layout.Entries.Add(e);
            }
            else
            {
                e.MbrType = f.Kind switch
                {
                    "FAT32" => (byte)0x0C, "FAT16" => (byte)0x0E, "FAT12" => (byte)0x01, "ext4" => (byte)0x83, "Linux swap" => (byte)0x82,
                    _ => f.GptType is { } g ? PartitionTypes.GptToMbr(g, null, out _) ?? (byte)0x07 : (byte)0x07,
                };
                e.HiddenSectors = (uint)(f.Offset / raw.SectorSize);
                int slot = layout.Entries.FindIndex(x => x.MbrType == 0 || x.Length == 0);
                if (slot >= 0 && slot < 4) { e.PartitionNumber = slot + 1; layout.Entries[slot] = e; }
                else { e.PartitionNumber = layout.Entries.Count + 1; layout.Entries.Add(e); }
            }
            Log($"Adding {f.Kind} at {Units.Format(f.Offset)} ({Units.Format(f.Length)}).");
        }
        raw.SetLayout(layout);
        Log("Partition table updated. Windows mounts recognised filesystems automatically; check them with Disks › Check.");
    }

    // ================================================================== write an image to a USB stick / memory card

    public ToolPlan PlanWriteImageToDisk(string file, int disk, bool allowNonRemovable)
    {
        var plan = PlanImageRestore(file, new ImageTarget(disk, null));
        var d = DiskInfo(disk);
        bool removable = d.IsRemovable || d.BusType is "USB" or "SD" or "MMC";
        if (!removable && !allowNonRemovable)
            plan.Blockers.Add($"Disk {disk} ({d.FriendlyName}) is not a USB stick or memory card (bus: {d.BusType}). This protects internal drives; tick 'Allow a non-removable target' only if you are certain.");
        if (file.EndsWith(".iso", StringComparison.OrdinalIgnoreCase) && File.Exists(file))
        {
            var head = new byte[512];
            using (var fs = File.OpenRead(file)) fs.ReadExactly(head);
            if (!(head[510] == 0x55 && head[511] == 0xAA))
                plan.Blockers.Add("This ISO is not a hybrid image, so it would not boot when copied to a stick sector by sector. " +
                                  "Windows installation ISOs are like that: use Microsoft's Media Creation Tool or Rufus for them. Most Linux ISOs are hybrid and work here.");
        }
        return plan;
    }

    /// <summary>Writes an image over a whole (removable) disk and optionally reads it back to compare checksums.</summary>
    public void WriteImageToDisk(string file, int disk, bool allowNonRemovable, bool verifyAfter, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        var plan = PlanWriteImageToDisk(file, disk, allowNonRemovable);
        if (!plan.CanRun) throw new InvalidOperationException(string.Join("\n", plan.Blockers));
        // Byte-for-byte like dd/Etcher: a GPT in the image keeps its backup header where the image put it,
        // so the read-back below can compare exactly (Windows still uses the primary header).
        ImageFromFile(file, new ImageTarget(disk, null), progress, ct, verifyFirst: true, fitGptToDisk: false, verifyWritten: verifyAfter);
    }

    /// <summary>Compares the disk from <paramref name="from"/> up to <paramref name="len"/> with the same range of the image.</summary>
    private void CompareWithImage(RawDisk raw, string file, long from, long len, IProgress<ToolProgress>? progress, CancellationToken ct)
    {
        Log("Reading the disk back to verify…");
        using var src = ImageFile.OpenRead(file);
        var img = new byte[MaxChunk];
        // Skip the first bytes of the (possibly compressed, so not seekable) image.
        for (long skip = from; skip > 0;) { int r = src.Read(img, 0, (int)Math.Min(img.Length, skip)); if (r == 0) break; skip -= r; }
        byte* buf = RawDisk.AllocBuffer(MaxChunk);
        try
        {
            for (long pos = from; pos < len;)
            {
                ct.ThrowIfCancellationRequested();
                int n = (int)Math.Min(MaxChunk, len - pos);
                int got = 0;
                while (got < n) { int r = src.Read(img, got, n - got); if (r == 0) break; got += r; }
                int aligned = (n + raw.SectorSize - 1) / raw.SectorSize * raw.SectorSize;
                raw.Read(pos, buf, aligned);
                if (!new ReadOnlySpan<byte>(buf, n).SequenceEqual(img.AsSpan(0, n)))
                    throw new IOException($"Verification FAILED near {Units.Format(pos)}: what was read back differs from the image. The stick or card may be faulty or counterfeit (smaller than it claims).");
                pos += n;
                progress?.Report(new ToolProgress((double)pos / len, $"Verifying… {Units.Format(pos)} of {Units.Format(len)}"));
            }
        }
        finally { RawDisk.FreeBuffer(buf); }
    }
}
