namespace PartitionEditor.Core;

public sealed record GptTypeInfo(Guid Id, string Name, string Description, string ColorKey);
public sealed record MbrTypeInfo(byte Id, string Name, string Description, string ColorKey);

/// <summary>Catalog of well-known GPT partition type GUIDs and MBR partition type IDs.</summary>
public static class PartitionTypes
{
    public static readonly Guid BasicData = new("ebd0a0a2-b9e5-4433-87c0-68b6b72699c7");
    public static readonly Guid Efi = new("c12a7328-f81f-11d2-ba4b-00a0c93ec93b");
    public static readonly Guid Msr = new("e3c9e316-0b5c-4db8-817d-f92df00215ae");
    public static readonly Guid WinRecovery = new("de94bba4-06d1-4d40-a16a-bfd50179d6ac");
    public static readonly Guid LdmMetadata = new("5808c8aa-7e8f-42e0-85d2-e1e90434cfb3");
    public static readonly Guid LdmData = new("af9b60a0-1431-4f62-bc68-3311714a69ad");
    public static readonly Guid StorageSpaces = new("e75caf8f-f680-4cee-afa3-b001e56efc2d");
    public static readonly Guid LinuxFs = new("0fc63daf-8483-4772-8e79-3d69d8477de4");
    public static readonly Guid LinuxSwap = new("0657fd6d-a4ab-43c4-84e5-0933c84b4f4f");

    public static readonly IReadOnlyList<GptTypeInfo> Gpt =
    [
        new(BasicData, "Basic data", "Normal Windows data partition (NTFS, exFAT, FAT32, ReFS). Gets a drive letter.", "FsNtfs"),
        new(Efi, "EFI System Partition", "Holds UEFI boot loaders. FAT32, usually 100–300 MiB. One per disk that boots.", "FsEfi"),
        new(Msr, "Microsoft Reserved (MSR)", "16 MiB placeholder Windows wants on every GPT disk it boots from. Holds no files.", "FsMsr"),
        new(WinRecovery, "Windows Recovery", "Windows Recovery Environment (WinRE). Hidden; needed for 'Reset this PC' and repair.", "FsRecovery"),
        new(LdmMetadata, "LDM metadata (dynamic disk)", "Legacy Windows dynamic-disk database. Do not edit by hand.", "FsRaw"),
        new(LdmData, "LDM data (dynamic disk)", "Legacy Windows dynamic-disk data area.", "FsRaw"),
        new(StorageSpaces, "Storage Spaces", "Member of a Windows Storage Spaces pool.", "FsRaw"),
        new(LinuxFs, "Linux filesystem", "Generic Linux data partition (ext4, Btrfs, XFS…).", "FsLinux"),
        new(new Guid("4f68bce3-e8cd-4db1-96e7-fbcaf984b709"), "Linux root (x86-64)", "Linux root partition; lets systemd find '/' automatically.", "FsLinux"),
        new(new Guid("933ac7e1-2eb4-4f13-b844-0e14e2aef915"), "Linux /home", "Linux home partition (auto-discovered by systemd).", "FsLinux"),
        new(new Guid("bc13c2ff-59e6-4262-a352-b275fd6f7172"), "Linux extended boot (/boot)", "XBOOTLDR partition for kernels when the ESP is too small.", "FsLinux"),
        new(LinuxSwap, "Linux swap", "Linux swap space (virtual memory).", "FsSwap"),
        new(new Guid("e6d6d379-f507-44c2-a23c-238f2a3df928"), "Linux LVM", "Linux Logical Volume Manager physical volume.", "FsLinux"),
        new(new Guid("a19d880f-05fc-4d3b-a006-743f0f84911e"), "Linux RAID", "Linux software RAID (mdadm) member.", "FsLinux"),
        new(new Guid("ca7d7ccb-63ed-4c53-861c-1742536059cc"), "Linux LUKS", "Encrypted Linux partition (LUKS).", "FsLinux"),
        new(new Guid("21686148-6449-6e6f-744e-656564454649"), "BIOS boot", "1 MiB area for GRUB when booting a GPT disk in legacy BIOS mode.", "FsEfi"),
        new(new Guid("7c3457ef-0000-11aa-aa11-00306543ecac"), "Apple APFS", "macOS APFS container. Windows cannot read it.", "FsApple"),
        new(new Guid("48465300-0000-11aa-aa11-00306543ecac"), "Apple HFS+", "Older macOS filesystem.", "FsApple"),
        new(new Guid("426f6f74-0000-11aa-aa11-00306543ecac"), "Apple Boot (Recovery HD)", "macOS boot helper partition.", "FsApple"),
        new(new Guid("516e7cb4-6ecf-11d6-8ff8-00022d09712b"), "FreeBSD data", "FreeBSD disklabel partition.", "FsRaw"),
        new(new Guid("516e7cba-6ecf-11d6-8ff8-00022d09712b"), "FreeBSD ZFS", "FreeBSD ZFS partition.", "FsRaw"),
        new(new Guid("6a898cc3-1dd2-11b2-99a6-080020736631"), "ZFS (Solaris / OpenZFS)", "ZFS pool member (also used by Linux OpenZFS).", "FsRaw"),
        new(new Guid("3cb8e202-3b7e-47dd-8a3c-7ff2a13cfcec"), "ChromeOS root", "ChromeOS root filesystem.", "FsRaw"),
    ];

    public static readonly IReadOnlyList<MbrTypeInfo> Mbr =
    [
        new(0x07, "NTFS / exFAT / IFS (0x07)", "Standard type for NTFS and exFAT partitions.", "FsNtfs"),
        new(0x0C, "FAT32 LBA (0x0C)", "FAT32 using LBA addressing. Use this for FAT32.", "FsFat32"),
        new(0x0B, "FAT32 CHS (0x0B)", "Old-style FAT32 type. Prefer 0x0C.", "FsFat32"),
        new(0x0E, "FAT16 LBA (0x0E)", "FAT16 using LBA addressing.", "FsFat32"),
        new(0x06, "FAT16 (0x06)", "FAT16 over 32 MiB, CHS addressing.", "FsFat32"),
        new(0x01, "FAT12 (0x01)", "Floppy-era FAT12.", "FsFat32"),
        new(0x05, "Extended (0x05)", "Container for logical partitions (CHS).", "FsExtended"),
        new(0x0F, "Extended LBA (0x0F)", "Container for logical partitions.", "FsExtended"),
        new(0x27, "Windows Recovery (0x27)", "Hidden Windows recovery partition.", "FsRecovery"),
        new(0x17, "Hidden NTFS (0x17)", "NTFS that Windows will not give a drive letter.", "FsNtfs"),
        new(0x1C, "Hidden FAT32 LBA (0x1C)", "FAT32 hidden from Windows.", "FsFat32"),
        new(0x42, "LDM / dynamic disk (0x42)", "Windows dynamic disk. Do not edit by hand.", "FsRaw"),
        new(0x83, "Linux (0x83)", "Linux native filesystem (ext4, Btrfs, XFS…).", "FsLinux"),
        new(0x82, "Linux swap (0x82)", "Linux swap space.", "FsSwap"),
        new(0x8E, "Linux LVM (0x8E)", "Linux Logical Volume Manager.", "FsLinux"),
        new(0xFD, "Linux RAID autodetect (0xFD)", "Linux software RAID member.", "FsLinux"),
        new(0xEF, "EFI System (0xEF)", "EFI System Partition on an MBR disk.", "FsEfi"),
        new(0xEE, "GPT protective (0xEE)", "Marks a GPT disk to legacy tools. Never create by hand.", "FsRaw"),
        new(0xA5, "FreeBSD (0xA5)", "FreeBSD slice.", "FsRaw"),
        new(0xAF, "Apple HFS+ (0xAF)", "macOS HFS+.", "FsApple"),
    ];

    public static GptTypeInfo? FindGpt(Guid id) => Gpt.FirstOrDefault(t => t.Id == id);
    public static MbrTypeInfo? FindMbr(byte id) => Mbr.FirstOrDefault(t => t.Id == id);

    public static string GptName(Guid id) => FindGpt(id)?.Name ?? "Unknown {" + id + "}";
    public static string MbrName(byte id) => FindMbr(id)?.Name ?? $"Unknown (0x{id:X2})";

    public static bool IsExtended(byte mbr) => mbr is 0x05 or 0x0F or 0x85;

    /// <summary>Best MBR type for a filesystem being formatted.</summary>
    public static byte MbrForFileSystem(string? fs) => fs?.ToUpperInvariant() switch
    {
        "FAT32" => 0x0C,
        "FAT" or "FAT16" => 0x0E,
        _ => 0x07,
    };

    /// <summary>Maps an MBR type to the GPT equivalent (used by MBR→GPT conversion).</summary>
    public static Guid MbrToGpt(byte mbr, out bool exact)
    {
        exact = true;
        switch (mbr)
        {
            case 0x07: case 0x0B: case 0x0C: case 0x0E: case 0x06: case 0x04: case 0x01:
            case 0x17: case 0x1C: case 0x1B: case 0x1E: case 0x16: case 0x14: case 0x11:
                return BasicData;
            case 0xEF: return Efi;
            case 0x27: return WinRecovery;
            case 0x83: return LinuxFs;
            case 0x82: return LinuxSwap;
            case 0x8E: return new Guid("e6d6d379-f507-44c2-a23c-238f2a3df928");
            case 0xFD: return new Guid("a19d880f-05fc-4d3b-a006-743f0f84911e");
            case 0xAF: return new Guid("48465300-0000-11aa-aa11-00306543ecac");
            case 0xA5: return new Guid("516e7cb4-6ecf-11d6-8ff8-00022d09712b");
            default: exact = false; return BasicData;
        }
    }

    /// <summary>Maps a GPT type to an MBR type (used by GPT→MBR conversion). Returns null if it has no MBR equivalent.</summary>
    public static byte? GptToMbr(Guid gpt, string? fileSystem, out bool exact)
    {
        exact = true;
        if (gpt == BasicData) return MbrForFileSystem(fileSystem);
        if (gpt == Efi) return 0xEF;
        if (gpt == WinRecovery) return 0x27;
        if (gpt == Msr) { exact = false; return null; }
        if (gpt == LinuxSwap) return 0x82;
        var info = FindGpt(gpt);
        if (info?.ColorKey == "FsLinux")
        {
            if (info.Name.Contains("LVM")) return 0x8E;
            if (info.Name.Contains("RAID")) return 0xFD;
            return 0x83;
        }
        if (info?.Name.Contains("HFS") == true) return 0xAF;
        exact = false;
        return 0x07;
    }
}
