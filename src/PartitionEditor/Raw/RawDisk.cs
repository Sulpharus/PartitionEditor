using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PartitionEditor.Raw;

/// <summary>Direct sector-level access to \\.\PhysicalDriveN. Everything here bypasses Windows' safety checks.</summary>
public sealed unsafe class RawDisk : IDisposable
{
    public int Number { get; }
    public long Size { get; }
    public int SectorSize { get; }
    private readonly SafeFileHandle _h;

    public RawDisk(int number, bool write)
    {
        Number = number;
        uint access = Native.GENERIC_READ | (write ? Native.GENERIC_WRITE : 0);
        _h = Native.CreateFile($@"\\.\PhysicalDrive{number}", access, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, IntPtr.Zero,
            Native.OPEN_EXISTING, Native.FILE_FLAG_NO_BUFFERING | Native.FILE_FLAG_WRITE_THROUGH, IntPtr.Zero);
        if (_h.IsInvalid) throw Native.LastError($"Opening disk {number}");
        // DISK_GEOMETRY_EX: DISK_GEOMETRY (24 bytes: Cylinders 8, MediaType 4, TracksPerCylinder 4, SectorsPerTrack 4, BytesPerSector 4) + DiskSize 8
        var geo = Native.Ioctl(_h, Native.IOCTL_DISK_GET_DRIVE_GEOMETRY_EX, null, 256, "Reading disk geometry");
        SectorSize = BinaryPrimitives.ReadInt32LittleEndian(geo.AsSpan(20));
        Size = BinaryPrimitives.ReadInt64LittleEndian(geo.AsSpan(24));
        if (SectorSize <= 0) SectorSize = 512;
    }

    public SafeFileHandle Handle => _h;

    /// <summary>Allocates a buffer aligned for unbuffered I/O. Free with <see cref="FreeBuffer"/>.</summary>
    public static byte* AllocBuffer(int size) => (byte*)NativeMemory.AlignedAlloc((nuint)size, 4096);
    public static void FreeBuffer(byte* p) => NativeMemory.AlignedFree(p);

    private void Seek(long offset)
    {
        if (offset % SectorSize != 0) throw new ArgumentException($"Offset {offset} is not sector-aligned ({SectorSize}).");
        if (!Native.SetFilePointerEx(_h, offset, out _, 0)) throw Native.LastError("Seeking");
    }

    public void Read(long offset, byte* buffer, int count)
    {
        if (count % SectorSize != 0) throw new ArgumentException("Read length must be whole sectors.");
        Seek(offset);
        int total = 0;
        while (total < count)
        {
            if (!Native.ReadFile(_h, buffer + total, count - total, out int n, IntPtr.Zero)) throw Native.LastError($"Reading disk {Number} at {offset + total}");
            if (n == 0) throw new IOException($"Unexpected end of disk {Number} at byte {offset + total}.");
            total += n;
        }
    }

    public void Write(long offset, byte* buffer, int count)
    {
        if (count % SectorSize != 0) throw new ArgumentException("Write length must be whole sectors.");
        Seek(offset);
        int total = 0;
        while (total < count)
        {
            if (!Native.WriteFile(_h, buffer + total, count - total, out int n, IntPtr.Zero)) throw Native.LastError($"Writing disk {Number} at {offset + total}");
            if (n == 0) throw new IOException($"Write to disk {Number} at byte {offset + total} wrote nothing.");
            total += n;
        }
    }

    public byte[] ReadBytes(long offset, int count)
    {
        var p = AllocBuffer(count);
        try
        {
            Read(offset, p, count);
            return new Span<byte>(p, count).ToArray();
        }
        finally { FreeBuffer(p); }
    }

    public void WriteBytes(long offset, ReadOnlySpan<byte> data)
    {
        var p = AllocBuffer(data.Length);
        try
        {
            data.CopyTo(new Span<byte>(p, data.Length));
            Write(offset, p, data.Length);
        }
        finally { FreeBuffer(p); }
    }

    public void Flush() => Native.FlushFileBuffers(_h);

    public DriveLayout GetLayout() =>
        DriveLayout.Parse(Native.Ioctl(_h, Native.IOCTL_DISK_GET_DRIVE_LAYOUT_EX, null, 64 * 1024, "Reading partition table"));

    public void SetLayout(DriveLayout layout)
    {
        if (layout.Style == 0) InvalidateStaleGpt(layout);
        Native.Ioctl(_h, Native.IOCTL_DISK_SET_DRIVE_LAYOUT_EX, layout.Serialize(), 0, "Writing partition table");
        UpdateProperties();
    }

    /// <summary>
    /// IOCTL_DISK_CREATE_DISK / SET_DRIVE_LAYOUT for MBR leave an earlier GPT's primary and backup headers intact.
    /// Windows then never creates volumes for the new MBR partitions (seen whenever the GPT data partition was #1),
    /// so before writing an MBR table, zero any sector that still carries an "EFI PART" header — unless that
    /// sector lies inside a partition of the new table (then it is that partition's data, not ours to touch).
    /// </summary>
    private bool InvalidateStaleGpt(DriveLayout? layout)
    {
        bool any = false;
        bool Free(long a, long b) => layout == null || !layout.Used.Any(e => a < e.End && e.StartingOffset < b);
        foreach (long off in new[] { (long)SectorSize, Size - SectorSize })
        {
            if (off <= 0 || !Free(off, off + SectorSize)) continue;
            var s = ReadBytes(off, SectorSize);
            if (!IsGptHeader(s)) continue;
            // The header's own entry array goes too (usually 16 KiB right after the primary / before the backup header).
            long entriesAt = BinaryPrimitives.ReadInt64LittleEndian(s.AsSpan(72)) * SectorSize;
            long entriesLen = (long)BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(80)) * BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(84));
            entriesLen = (entriesLen + SectorSize - 1) / SectorSize * SectorSize;
            if (entriesAt > 0 && entriesLen is > 0 and <= 1024 * 1024 && entriesAt + entriesLen <= Size && Free(entriesAt, entriesAt + entriesLen))
                WriteBytes(entriesAt, new byte[entriesLen]);
            WriteBytes(off, new byte[SectorSize]);
            any = true;
        }
        return any;
    }

    /// <summary>"EFI PART" signature, revision 1.0 and a 92-byte header: a real GPT header, not file data that happens to match.</summary>
    private static bool IsGptHeader(byte[] s) =>
        s.AsSpan(0, 8).SequenceEqual("EFI PART"u8) &&
        BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(8)) == 0x00010000 &&
        BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(12)) == 92;

    /// <summary>Writes a brand-new, empty partition table (does not touch partition data).</summary>
    public void CreateDisk(int style, uint mbrSignature, Guid gptDiskId)
    {
        var buf = DriveLayout.CreateDiskBuffer(style, mbrSignature, gptDiskId);
        Native.Ioctl(_h, Native.IOCTL_DISK_CREATE_DISK, buf, 0, "Creating partition table");
        UpdateProperties();
        // GPT → MBR: the old GPT survives CREATE_DISK. Erase it, then create the MBR once more so the partition
        // manager re-reads a disk that is unambiguously MBR (verified to be what makes the new volumes appear).
        if (style == 0 && InvalidateStaleGpt(null))
        {
            Native.Ioctl(_h, Native.IOCTL_DISK_CREATE_DISK, buf, 0, "Creating partition table");
            UpdateProperties();
        }
    }

    public void UpdateProperties()
    {
        try { Native.Ioctl(_h, Native.IOCTL_DISK_UPDATE_PROPERTIES, null, 0, "Refreshing disk"); } catch { }
    }

    public void Dispose() => _h.Dispose();
}

/// <summary>Locks and dismounts every volume on a disk (or in a byte range) so raw writes are allowed and nothing else writes concurrently.</summary>
public sealed class VolumeLock : IDisposable
{
    private readonly List<SafeFileHandle> _locked = [];
    public IReadOnlyList<string> Volumes { get; }

    private VolumeLock(List<string> volumes) => Volumes = volumes;

    public sealed record Extent(int Disk, long Offset, long Length);

    /// <summary>All volume GUID paths whose extents touch the given disk (and optionally the given byte range).</summary>
    public static List<string> FindVolumes(int disk, long? from = null, long? to = null)
    {
        var result = new List<string>();
        var seenOffsets = new HashSet<long>();
        bool Take(string vol)
        {
            foreach (var e in GetExtents(vol))
            {
                if (e.Disk != disk) continue;
                if (from is { } f && to is { } t && (e.Offset + e.Length <= f || e.Offset >= t)) continue;
                if (!seenOffsets.Add(e.Offset)) return false; // same volume reached by another name
                result.Add(vol);
                return true;
            }
            return false;
        }
        var sb = new StringBuilder(1024);
        var find = Native.FindFirstVolume(sb, sb.Capacity);
        if (find != new IntPtr(-1))
        {
            try
            {
                do Take(sb.ToString());
                while (Native.FindNextVolume(find, sb, sb.Capacity));
            }
            finally { Native.FindVolumeClose(find); }
        }
        // Volumes on hidden partition types (MBR 0x1C, 0x17, … or GPT "hidden") get no volume GUID name, so
        // FindFirstVolume skips them — but Windows still mounts them and refuses raw writes to their sectors.
        // \Device\HarddiskN\PartitionM links to each partition's volume, whatever its (ever-growing) volume number.
        for (int p = 1, misses = 0; p <= 256 && misses < 8; p++)
        {
            string link = $@"\\.\GLOBALROOT\Device\Harddisk{disk}\Partition{p}";
            if (GetExtents(link).Count == 0) { misses++; continue; }
            misses = 0;
            Take(link);
        }
        return result;
    }

    public static List<Extent> GetExtents(string volumeGuidPath)
    {
        var list = new List<Extent>();
        using var h = Native.CreateFile(volumeGuidPath.TrimEnd('\\'), 0, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid) return list;
        try
        {
            // VOLUME_DISK_EXTENTS: DWORD count; [pad 4]; DISK_EXTENT { DWORD DiskNumber; [pad]; LARGE_INTEGER Start; LARGE_INTEGER Length } (24 bytes)
            var b = Native.Ioctl(h, Native.IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, null, 1024, "Volume extents");
            int n = BinaryPrimitives.ReadInt32LittleEndian(b);
            for (int i = 0; i < n; i++)
            {
                int o = 8 + i * 24;
                list.Add(new Extent(BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(o)),
                    BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(o + 8)),
                    BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(o + 16))));
            }
        }
        catch { /* CD-ROMs etc. have no extents */ }
        return list;
    }

    /// <summary>Locks and dismounts the volumes. Throws if any volume is in use (open files, page file…).</summary>
    public static VolumeLock Acquire(int disk, long? from = null, long? to = null, Action<string>? log = null, Action<SafeFileHandle>? whileLocked = null)
    {
        var vols = FindVolumes(disk, from, to);
        var vl = new VolumeLock(vols);
        try
        {
            foreach (var v in vols)
            {
                var h = Native.CreateFile(v.TrimEnd('\\'), Native.GENERIC_READ | Native.GENERIC_WRITE, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE,
                    IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);
                if (h.IsInvalid) throw Native.LastError($"Opening volume {v}");
                bool locked = false;
                for (int i = 0; i < 10 && !locked; i++)
                {
                    locked = Native.DeviceIoControl(h, Native.FSCTL_LOCK_VOLUME, null, 0, null, 0, out _, IntPtr.Zero);
                    if (!locked) Thread.Sleep(300);
                }
                if (!locked)
                {
                    h.Dispose();
                    throw new IOException($"Volume {v} is in use (open files, Explorer window, page file or antivirus) and could not be locked. Close programs using it and try again.");
                }
                whileLocked?.Invoke(h); // filesystem still mounted but frozen: e.g. read its allocation bitmap
                Native.DeviceIoControl(h, Native.FSCTL_DISMOUNT_VOLUME, null, 0, null, 0, out _, IntPtr.Zero);
                vl._locked.Add(h);
                log?.Invoke($"Locked and dismounted {v}");
            }
        }
        catch
        {
            vl.Dispose();
            throw;
        }
        return vl;
    }

    public void Dispose()
    {
        foreach (var h in _locked)
        {
            Native.DeviceIoControl(h, Native.FSCTL_UNLOCK_VOLUME, null, 0, null, 0, out _, IntPtr.Zero);
            h.Dispose();
        }
        _locked.Clear();
    }
}
