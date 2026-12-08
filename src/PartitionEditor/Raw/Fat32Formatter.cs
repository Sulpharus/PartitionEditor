using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using PartitionEditor.Core;

namespace PartitionEditor.Raw;

/// <summary>
/// Writes a FAT32 filesystem directly, following Microsoft's FAT specification (fatgen103).
/// Exists because Windows refuses to create FAT32 volumes above 32 GiB, while cameras,
/// consoles, car stereos and 3D printers often only accept FAT32.
/// </summary>
public static unsafe class Fat32Formatter
{
    private const int MinClusters = 65525;
    private const int MaxClusters = 0x0FFFFFF5;

    public static int DefaultClusterBytes(long size) => size switch
    {
        <= 8L * Units.GiB => 4096,
        <= 16L * Units.GiB => 8192,
        <= 32L * Units.GiB => 16384,
        _ => 32768,
    };

    public static string? Check(long size, int sectorSize, int clusterBytes = 0)
    {
        if (clusterBytes == 0) clusterBytes = Math.Max(DefaultClusterBytes(size), sectorSize);
        if (size / sectorSize > uint.MaxValue) return "FAT32 cannot address a partition this large with this sector size.";
        long clusters = size / clusterBytes;
        if (clusters < MinClusters) return $"Too small for FAT32 with {Units.Format(clusterBytes)} clusters (needs at least {MinClusters:N0} clusters). Use FAT16 or a smaller cluster size.";
        if (clusters >= MaxClusters) return "Too many clusters for FAT32; choose a larger cluster size.";
        return null;
    }

    public static void Format(RawDisk disk, long partOffset, long partLength, string label, int clusterBytes, IProgress<ToolProgress>? progress)
    {
        int ss = disk.SectorSize;
        if (clusterBytes == 0) clusterBytes = Math.Max(DefaultClusterBytes(partLength), ss);
        var err = Check(partLength, ss, clusterBytes);
        if (err != null) throw new InvalidOperationException(err);
        uint totalSectors = (uint)(partLength / ss);
        uint spc = (uint)(clusterBytes / ss);
        const uint numFats = 2;
        uint reserved = 32;

        // FAT size in sectors (fatgen103 / fat32format): each cluster costs (cluster bytes) of data + 4 bytes per FAT.
        // Result is in sectors; +1 rounds up. A slightly oversized FAT is harmless.
        ulong fatSz = (4UL * (totalSectors - reserved)) / ((ulong)spc * (ulong)ss + 4UL * numFats) + 1;
        // Align the data region to the cluster size (partitions are 1 MiB aligned, so this aligns clusters to flash pages).
        uint align = Math.Max(spc, (uint)(Units.MiB / ss));
        ulong dataStart = reserved + numFats * fatSz;
        reserved += (uint)((align - dataStart % align) % align);
        dataStart = reserved + numFats * fatSz;
        ulong clusters = (totalSectors - dataStart) / spc;
        if (clusters < MinClusters) throw new InvalidOperationException("Too few clusters after layout; use a smaller cluster size.");
        if (clusters + 2 > fatSz * (ulong)ss / 4) throw new InvalidOperationException("Internal FAT sizing error.");

        uint volId = (uint)RandomNumberGenerator.GetInt32(int.MaxValue);
        string lab = (string.IsNullOrWhiteSpace(label) ? "NO NAME" : label.ToUpperInvariant());
        lab = new string(lab.Where(c => c >= 0x20 && c < 0x7F && !"\"*+,./:;<=>?[\\]|".Contains(c)).ToArray());
        if (lab.Length > 11) lab = lab[..11];
        var labelBytes = Encoding.ASCII.GetBytes(lab.PadRight(11));

        // ---- boot sector
        var boot = new byte[ss];
        boot[0] = 0xEB; boot[1] = 0x58; boot[2] = 0x90;
        Encoding.ASCII.GetBytes("MSWIN4.1").CopyTo(boot, 3);
        BinaryPrimitives.WriteUInt16LittleEndian(boot.AsSpan(0x0B), (ushort)ss);
        boot[0x0D] = (byte)spc;
        BinaryPrimitives.WriteUInt16LittleEndian(boot.AsSpan(0x0E), (ushort)reserved);
        boot[0x10] = (byte)numFats;
        boot[0x15] = 0xF8;
        BinaryPrimitives.WriteUInt16LittleEndian(boot.AsSpan(0x18), 63);
        BinaryPrimitives.WriteUInt16LittleEndian(boot.AsSpan(0x1A), 255);
        BinaryPrimitives.WriteUInt32LittleEndian(boot.AsSpan(0x1C), (uint)Math.Min(uint.MaxValue, partOffset / ss));
        BinaryPrimitives.WriteUInt32LittleEndian(boot.AsSpan(0x20), totalSectors);
        BinaryPrimitives.WriteUInt32LittleEndian(boot.AsSpan(0x24), (uint)fatSz);
        BinaryPrimitives.WriteUInt32LittleEndian(boot.AsSpan(0x2C), 2);      // root cluster
        BinaryPrimitives.WriteUInt16LittleEndian(boot.AsSpan(0x30), 1);      // FSInfo sector
        BinaryPrimitives.WriteUInt16LittleEndian(boot.AsSpan(0x32), 6);      // backup boot sector
        boot[0x40] = 0x80;
        boot[0x42] = 0x29;
        BinaryPrimitives.WriteUInt32LittleEndian(boot.AsSpan(0x43), volId);
        labelBytes.CopyTo(boot, 0x47);
        Encoding.ASCII.GetBytes("FAT32   ").CopyTo(boot, 0x52);
        boot[510] = 0x55; boot[511] = 0xAA;

        // ---- FSInfo
        var fsinfo = new byte[ss];
        BinaryPrimitives.WriteUInt32LittleEndian(fsinfo.AsSpan(0), 0x41615252);
        BinaryPrimitives.WriteUInt32LittleEndian(fsinfo.AsSpan(484), 0x61417272);
        BinaryPrimitives.WriteUInt32LittleEndian(fsinfo.AsSpan(488), (uint)(clusters - 1));
        BinaryPrimitives.WriteUInt32LittleEndian(fsinfo.AsSpan(492), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(fsinfo.AsSpan(508), 0xAA550000);

        // ---- zero reserved area + FATs + root cluster, then write structures
        long zeroLen = (long)(dataStart + spc) * ss;
        const int chunk = 4 * 1024 * 1024;
        byte* buf = RawDisk.AllocBuffer(chunk);
        try
        {
            new Span<byte>(buf, chunk).Clear();
            for (long pos = 0; pos < zeroLen; pos += chunk)
            {
                int n = (int)Math.Min(chunk, zeroLen - pos);
                disk.Write(partOffset + pos, buf, n);
                progress?.Report(new ToolProgress((double)(pos + n) / zeroLen, $"Clearing FAT area… {Units.Format(pos + n)} of {Units.Format(zeroLen)}"));
            }
        }
        finally { RawDisk.FreeBuffer(buf); }

        disk.WriteBytes(partOffset, boot);
        disk.WriteBytes(partOffset + 1L * ss, fsinfo);
        disk.WriteBytes(partOffset + 6L * ss, boot);
        disk.WriteBytes(partOffset + 7L * ss, fsinfo);

        var fat0 = new byte[ss];
        BinaryPrimitives.WriteUInt32LittleEndian(fat0.AsSpan(0), 0x0FFFFFF8);
        BinaryPrimitives.WriteUInt32LittleEndian(fat0.AsSpan(4), 0x0FFFFFFF);
        BinaryPrimitives.WriteUInt32LittleEndian(fat0.AsSpan(8), 0x0FFFFFFF); // root directory: end of chain
        for (uint f = 0; f < numFats; f++) disk.WriteBytes(partOffset + (long)(reserved + f * fatSz) * ss, fat0);

        if (!string.IsNullOrWhiteSpace(lab) && lab != "NO NAME")
        {
            // Volume label entry in the root directory (Windows shows this one, not the boot-sector copy)
            var root = new byte[ss];
            labelBytes.CopyTo(root, 0);
            root[11] = 0x08;
            disk.WriteBytes(partOffset + (long)dataStart * ss, root);
        }
        disk.Flush();
    }
}
