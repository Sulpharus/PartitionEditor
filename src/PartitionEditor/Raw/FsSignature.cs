using System.Buffers.Binary;
using System.Text;

namespace PartitionEditor.Raw;

/// <summary>A filesystem recognised from its first sectors. Length is the filesystem's own idea of its size, if it records one.</summary>
public sealed record FsHit(string Kind, long? Length, string? Label);

/// <summary>
/// Recognises filesystems from the first 4 KiB of a partition: NTFS, FAT12/16/32, exFAT, ReFS, BitLocker,
/// Linux ext2/3/4 and Linux swap. Used to flag BitLocker partitions and to find lost partitions.
/// </summary>
public static class FsSignature
{
    public const int ProbeBytes = 4096;

    public static FsHit? Detect(ReadOnlySpan<byte> b)
    {
        if (b.Length < 512) return null;
        string oem = Encoding.ASCII.GetString(b.Slice(3, 8));
        bool bootSig = b[510] == 0x55 && b[511] == 0xAA;
        int bps = BinaryPrimitives.ReadUInt16LittleEndian(b[0x0B..]);
        bool bpsOk = bps is 512 or 1024 or 2048 or 4096;

        if (oem == "-FVE-FS-") return new FsHit("BitLocker", null, null);
        if (oem == "NTFS    " && bootSig && bpsOk)
        {
            long total = BinaryPrimitives.ReadInt64LittleEndian(b[0x28..]);
            return new FsHit("NTFS", total > 0 ? (total + 1) * bps : null, null);
        }
        if (oem == "EXFAT   ")
        {
            long sectors = BinaryPrimitives.ReadInt64LittleEndian(b[0x48..]);
            int shift = b[0x6C];
            return new FsHit("exFAT", shift is >= 9 and <= 12 && sectors > 0 ? sectors << shift : null, null);
        }
        if (oem.StartsWith("ReFS", StringComparison.Ordinal))
        {
            long sectors = BinaryPrimitives.ReadInt64LittleEndian(b[0x18..]);
            uint rbps = BinaryPrimitives.ReadUInt32LittleEndian(b[0x20..]);
            return new FsHit("ReFS", sectors > 0 && rbps is 512 or 4096 ? sectors * rbps : null, null);
        }
        if (bootSig && bpsOk && b[0x0D] != 0)
        {
            string fat32 = Encoding.ASCII.GetString(b.Slice(0x52, 8));
            string fat16 = Encoding.ASCII.GetString(b.Slice(0x36, 8));
            long total = BinaryPrimitives.ReadUInt16LittleEndian(b[0x13..]);
            if (total == 0) total = BinaryPrimitives.ReadUInt32LittleEndian(b[0x20..]);
            if (fat32 == "FAT32   ")
                return new FsHit("FAT32", total > 0 ? total * bps : null, Label(b.Slice(0x47, 11)));
            if (fat16 is "FAT16   " or "FAT12   " or "FAT     ")
                return new FsHit(fat16.Trim() == "FAT" ? "FAT16" : fat16.Trim(), total > 0 ? total * bps : null, Label(b.Slice(0x2B, 11)));
        }
        if (b.Length >= 2048 && BinaryPrimitives.ReadUInt16LittleEndian(b[(1024 + 56)..]) == 0xEF53)
        {
            var sb = b.Slice(1024, 1024);
            long blocks = BinaryPrimitives.ReadUInt32LittleEndian(sb[4..]);
            uint logBlock = BinaryPrimitives.ReadUInt32LittleEndian(sb[24..]);
            uint incompat = BinaryPrimitives.ReadUInt32LittleEndian(sb[0x60..]);
            if ((incompat & 0x80) != 0) blocks |= (long)BinaryPrimitives.ReadUInt32LittleEndian(sb[0x150..]) << 32;
            string label = Encoding.UTF8.GetString(sb.Slice(0x78, 16)).TrimEnd('\0');
            return new FsHit("ext4", logBlock <= 6 && blocks > 0 ? blocks * (1024L << (int)logBlock) : null, label.Length > 0 ? label : null);
        }
        if (b.Length >= 4096 && Encoding.ASCII.GetString(b.Slice(4086, 10)) is "SWAPSPACE2" or "SWAP-SPACE")
        {
            uint lastPage = BinaryPrimitives.ReadUInt32LittleEndian(b[(1024 + 4)..]);
            return new FsHit("Linux swap", lastPage > 0 ? (lastPage + 1L) * 4096 : null, null);
        }
        return null;
    }

    private static string? Label(ReadOnlySpan<byte> s)
    {
        var t = Encoding.ASCII.GetString(s).Trim();
        return t.Length == 0 || t == "NO NAME" ? null : t;
    }
}
