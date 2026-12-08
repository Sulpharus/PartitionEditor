namespace PartitionEditor.Core;

public enum PartitionStyle { Raw = 0, Mbr = 1, Gpt = 2 }

/// <summary>A partition (or a planned partition) on a disk. Identified by its byte offset, which is stable across resizes.</summary>
public sealed class PartModel
{
    public int DiskNumber { get; set; }
    public int PartitionNumber { get; set; }
    public long Offset { get; set; }
    public long Size { get; set; }
    public long End => Offset + Size;

    public Guid? GptType { get; set; }
    public byte? MbrType { get; set; }
    public Guid? UniqueGuid { get; set; }

    public char? DriveLetter { get; set; }
    public List<string> AccessPaths { get; set; } = [];
    public string? VolumePath { get; set; }          // \\?\Volume{...}\
    public string? FileSystem { get; set; }          // NTFS, FAT32, exFAT, ReFS, RAW, or null if unknown
    public string? Label { get; set; }
    public long? FreeBytes { get; set; }
    public uint? ClusterSize { get; set; }
    public string? VolumeHealth { get; set; }

    public bool IsActive { get; set; }
    public bool IsBoot { get; set; }
    public bool IsSystem { get; set; }
    public bool IsHidden { get; set; }
    public bool IsReadOnly { get; set; }
    public bool IsOffline { get; set; }
    public bool IsShadowCopy { get; set; }
    public bool NoDefaultDriveLetter { get; set; }
    /// <summary>"Locked" or "Unlocked" for BitLocker partitions, null otherwise (or unknown when not elevated).</summary>
    public string? BitLocker { get; set; }

    /// <summary>True when this partition only exists in the pending-operations preview.</summary>
    public bool IsPending { get; set; }
    /// <summary>True when a pending operation will change this partition.</summary>
    public bool IsModified { get; set; }

    public bool IsExtended => MbrType is { } t && PartitionTypes.IsExtended(t);

    public string TypeName => GptType is { } g ? PartitionTypes.GptName(g) : MbrType is { } m ? PartitionTypes.MbrName(m) : "Unknown";

    public string ColorKey
    {
        get
        {
            if (IsExtended) return "FsExtended";
            if (GptType == PartitionTypes.Efi || MbrType == 0xEF) return "FsEfi";
            if (GptType == PartitionTypes.Msr) return "FsMsr";
            if (GptType == PartitionTypes.WinRecovery || MbrType == 0x27) return "FsRecovery";
            switch (FileSystem?.ToUpperInvariant())
            {
                case "NTFS": return "FsNtfs";
                case "FAT32": case "FAT": case "FAT16": return "FsFat32";
                case "EXFAT": return "FsExfat";
                case "REFS": return "FsRefs";
            }
            if (GptType is { } g && PartitionTypes.FindGpt(g) is { } gi) return gi.ColorKey;
            if (MbrType is { } m && PartitionTypes.FindMbr(m) is { } mi) return mi.ColorKey;
            return "FsRaw";
        }
    }

    /// <summary>Protected partitions are the ones the running Windows boots from. Never deleted or moved by this app.</summary>
    public bool IsProtected => IsBoot || IsSystem;

    public string DisplayName
    {
        get
        {
            var parts = new List<string>();
            if (DriveLetter is { } l) parts.Add(l + ":");
            if (!string.IsNullOrEmpty(Label)) parts.Add(Label!);
            if (parts.Count == 0) parts.Add(IsPending ? "New partition" : "Partition " + PartitionNumber);
            return string.Join(" ", parts);
        }
    }

    public string FileSystemDisplay => BitLocker == "Locked" ? "BitLocker (locked)"
        : string.IsNullOrEmpty(FileSystem) ? (IsExtended ? "Extended" : "—") : FileSystem!;
    public string SizeDisplay => Units.Format(Size);
    public string UsedDisplay => FreeBytes is { } f && Size > 0 ? $"{Units.Format(Size - f)} used, {Units.Format(f)} free" : "";
    /// <summary>Starts off a 4 KiB boundary: every filesystem cluster straddles two physical sectors / flash pages, which
    /// slows writes (Advanced Format drives, SSDs). Typical of partitions made by Windows XP-era tools. Fix: Dangerous Tools › Move.</summary>
    public bool IsMisaligned => !IsExtended && !IsPending && Size > 0 && Offset % 4096 != 0;

    public string FlagsDisplay
    {
        get
        {
            var f = new List<string>();
            if (BitLocker != null) f.Add(BitLocker == "Locked" ? "BitLocker, locked" : "BitLocker");
            if (IsSystem) f.Add("System");
            if (IsBoot) f.Add("Boot");
            if (IsActive) f.Add("Active");
            if (IsHidden) f.Add("Hidden");
            if (IsReadOnly) f.Add("Read-only");
            if (IsOffline) f.Add("Offline");
            if (NoDefaultDriveLetter) f.Add("No auto letter");
            if (IsMisaligned) f.Add("MISALIGNED");
            if (IsPending) f.Add("PENDING");
            else if (IsModified) f.Add("CHANGED");
            return string.Join(", ", f);
        }
    }

    public PartModel Clone()
    {
        var c = (PartModel)MemberwiseClone();
        c.AccessPaths = [.. AccessPaths];
        return c;
    }
}

public sealed class DiskModel
{
    public int Number { get; set; }
    public string FriendlyName { get; set; } = "";
    public string? Model { get; set; }
    public string? SerialNumber { get; set; }
    public string? FirmwareVersion { get; set; }
    public string? Location { get; set; }
    public string? UniqueId { get; set; }
    public long Size { get; set; }
    public long AllocatedSize { get; set; }
    public int LogicalSectorSize { get; set; } = 512;
    public int PhysicalSectorSize { get; set; } = 512;
    public PartitionStyle Style { get; set; }
    public Guid? DiskGuid { get; set; }
    public uint? MbrSignature { get; set; }
    public string BusType { get; set; } = "Unknown";
    public string MediaType { get; set; } = "Unknown";
    public string HealthStatus { get; set; } = "Unknown";
    public bool IsOffline { get; set; }
    public string? OfflineReason { get; set; }
    public bool IsReadOnly { get; set; }
    public bool IsBoot { get; set; }
    public bool IsSystem { get; set; }
    public bool IsClustered { get; set; }
    public bool IsRemovable { get; set; }
    public bool IsVirtual => BusType is "File Backed Virtual" or "Virtual";

    public List<PartModel> Partitions { get; set; } = [];

    /// <summary>The disk hosts the running Windows. Destructive whole-disk actions are blocked on it.</summary>
    public bool IsProtected => IsBoot || IsSystem;

    public string StyleDisplay => Style switch { PartitionStyle.Gpt => "GPT", PartitionStyle.Mbr => "MBR", _ => "Not initialized" };
    public string SizeDisplay => Units.Format(Size);
    public string Title => $"Disk {Number}";
    public string Subtitle => $"{FriendlyName}";
    public string Summary => $"{Units.Format(Size)} · {StyleDisplay} · {BusType}{(MediaType is "Unknown" or "Unspecified" ? "" : " " + MediaType)}";

    /// <summary>First byte a partition may use.</summary>
    public long UsableStart => Style == PartitionStyle.Gpt ? 2L * LogicalSectorSize + 16384 : LogicalSectorSize; // GPT: MBR + header + 16 KiB entry array

    /// <summary>One past the last byte a partition may use. GPT keeps a backup table at the end; MBR cannot address beyond 2^32 sectors.</summary>
    public long UsableEnd
    {
        get
        {
            if (Style == PartitionStyle.Gpt) return Size - (LogicalSectorSize + 16384L);
            if (Style == PartitionStyle.Mbr) return Math.Min(Size, (long)uint.MaxValue * LogicalSectorSize);
            return Size;
        }
    }

    public IEnumerable<PartModel> TopLevel
    {
        get
        {
            var ext = Partitions.Where(p => p.IsExtended).ToList();
            return Partitions.Where(p => p.IsExtended || !ext.Any(e => p.Offset >= e.Offset && p.End <= e.End));
        }
    }

    public PartModel? FindPartition(long offset) => Partitions.FirstOrDefault(p => p.Offset == offset);

    /// <summary>Unallocated regions of at least 1 MiB, aligned to 1 MiB. Free space inside an MBR extended partition is reported separately.</summary>
    public List<FreeRegion> FreeRegions()
    {
        var result = new List<FreeRegion>();
        if (Style == PartitionStyle.Raw) return result;
        void Scan(long start, long end, IEnumerable<PartModel> occupied, bool insideExtended)
        {
            long cursor = start;
            foreach (var p in occupied.OrderBy(p => p.Offset))
            {
                AddGap(cursor, p.Offset, insideExtended);
                cursor = Math.Max(cursor, p.End);
            }
            AddGap(cursor, end, insideExtended);
        }
        void AddGap(long from, long to, bool insideExtended)
        {
            long a = Units.AlignUp(from, Units.MiB);
            long b = Units.AlignDown(to, Units.MiB);
            if (b - a >= Units.MiB) result.Add(new FreeRegion(Number, a, b - a, insideExtended));
        }
        Scan(UsableStart, UsableEnd, TopLevel, false);
        foreach (var ext in Partitions.Where(p => p.IsExtended))
        {
            // Logical partitions need 1 sector for their EBR before them; alignment to 1 MiB covers that.
            var logicals = Partitions.Where(p => !p.IsExtended && p.Offset >= ext.Offset && p.End <= ext.End);
            Scan(ext.Offset + LogicalSectorSize, ext.End, logicals, true);
        }
        return result.OrderBy(r => r.Offset).ToList();
    }

    public long LargestFree => FreeRegions().Select(r => r.Size).DefaultIfEmpty(0).Max();

    public DiskModel Clone()
    {
        var c = (DiskModel)MemberwiseClone();
        c.Partitions = Partitions.Select(p => p.Clone()).ToList();
        return c;
    }
}

public sealed record FreeRegion(int DiskNumber, long Offset, long Size, bool InsideExtended)
{
    public long End => Offset + Size;
}

/// <summary>An item drawn in the disk map: a partition or a free region.</summary>
public sealed class MapSegment
{
    public PartModel? Partition { get; init; }
    public FreeRegion? Free { get; init; }
    public long Offset => Partition?.Offset ?? Free!.Offset;
    public long Size => Partition?.Size ?? Free!.Size;
    public bool IsFree => Free != null;
    public bool IsLogical { get; init; }
    public string Title => IsFree ? (Free!.InsideExtended ? "Free (in extended)" : "Unallocated") : Partition!.DisplayName;
    public string Line2 => IsFree ? Units.Format(Size) : $"{Partition!.FileSystemDisplay} · {Units.Format(Size)}";
    public string ColorKey => IsFree ? "Free" : Partition!.ColorKey;
    public bool IsPending => Partition?.IsPending == true;
    public bool IsModified => Partition?.IsModified == true;
    public string TypeText => IsFree ? "Unallocated" : (IsLogical ? "Logical · " : "") + Partition!.TypeName;
    public string FsText => IsFree ? "" : Partition!.FileSystemDisplay;
    public string SizeText => Units.Format(Size);
    public string UsedText => Partition?.FreeBytes is { } f && Size > 0 ? $"{(Size - f) * 100 / Size}% · {Units.Format(f)} free" : "";
    public double UsedFraction => Partition?.FreeBytes is { } f && Size > 0 ? Math.Clamp((Size - f) / (double)Size, 0, 1) : 0;
    public string OffsetText => Units.Format(Offset);
    public string FlagsText => Partition?.FlagsDisplay ?? "";
    public string LetterText => Partition?.DriveLetter is { } l ? l + ":" : "";
    public string Tooltip
    {
        get
        {
            if (IsFree)
                return $"Unallocated space\n{Units.FormatBoth(Size)}\nStarts at {Units.Format(Offset)}\n\nRight-click or use 'New partition' to create a partition here.";
            var p = Partition!;
            var lines = new List<string>
            {
                p.DisplayName,
                $"Type: {p.TypeName}",
                $"Filesystem: {p.FileSystemDisplay}",
                $"Size: {Units.FormatBoth(p.Size)}",
                $"Offset: {Units.Format(p.Offset)} (sector {p.Offset / 512:N0} @512)",
            };
            if (!string.IsNullOrEmpty(p.UsedDisplay)) lines.Add(p.UsedDisplay);
            if (!string.IsNullOrEmpty(p.FlagsDisplay)) lines.Add("Flags: " + p.FlagsDisplay);
            if (p.IsProtected) lines.Add("\nThis partition is used by the running Windows and is protected.");
            return string.Join("\n", lines);
        }
    }
}

public sealed class ReliabilityInfo
{
    public int? Temperature { get; set; }
    public int? TemperatureMax { get; set; }
    public int? WearPercent { get; set; }
    public long? PowerOnHours { get; set; }
    public long? ReadErrorsTotal { get; set; }
    public long? ReadErrorsCorrected { get; set; }
    public long? ReadErrorsUncorrected { get; set; }
    public long? WriteErrorsTotal { get; set; }
    public long? WriteErrorsUncorrected { get; set; }
    public long? StartStopCycleCount { get; set; }
    public long? LoadUnloadCycleCount { get; set; }
    public long? ReadLatencyMax { get; set; }
    public long? WriteLatencyMax { get; set; }
    public long? FlushLatencyMax { get; set; }
}
