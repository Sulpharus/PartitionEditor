using System.Text.Json.Serialization;

namespace PartitionEditor.Core;

public sealed class InvalidOperationPlanException(string message) : Exception(message);

public sealed class SimContext
{
    public HashSet<char> UsedLetters { get; } = [];
}

public sealed class ExecContext(StorageService storage, Action<string> log)
{
    public StorageService Storage { get; } = storage;
    public Action<string> Log { get; } = log;
    private readonly Dictionary<(int, long), long> _offsetMap = [];

    /// <summary>Translates a planned offset to the one Windows actually used when the partition was created.</summary>
    public long Resolve(int disk, long plannedOffset) => _offsetMap.TryGetValue((disk, plannedOffset), out var real) ? real : plannedOffset;
    public void Remap(int disk, long planned, long actual) { if (planned != actual) _offsetMap[(disk, planned)] = actual; }
}

public enum LetterMode { None, Auto, Specific }

/// <summary>A change the user has queued. Nothing touches the disk until the queue is applied.
/// Serialises to JSON with an "op" tag, so a plan can be saved from the UI and applied with  --apply plan.json.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "op")]
[JsonDerivedType(typeof(InitializeDiskOp), "initialize-disk")]
[JsonDerivedType(typeof(ClearDiskOp), "clear-disk")]
[JsonDerivedType(typeof(ConvertEmptyDiskOp), "convert-empty-disk")]
[JsonDerivedType(typeof(DiskOnlineOp), "disk-online")]
[JsonDerivedType(typeof(DiskReadOnlyOp), "disk-read-only")]
[JsonDerivedType(typeof(CreatePartitionOp), "create")]
[JsonDerivedType(typeof(DeletePartitionOp), "delete")]
[JsonDerivedType(typeof(ResizePartitionOp), "resize")]
[JsonDerivedType(typeof(FormatOp), "format")]
[JsonDerivedType(typeof(ChangeLetterOp), "letter")]
[JsonDerivedType(typeof(MountFolderOp), "mount-folder")]
[JsonDerivedType(typeof(SetLabelOp), "label")]
[JsonDerivedType(typeof(SetAttributesOp), "attributes")]
public abstract class PendingOperation
{
    public int DiskNumber { get; init; }
    public abstract string Title { get; }
    public virtual string Detail => "";
    /// <summary>Destroys data that is on the disk today.</summary>
    public virtual bool DestroysData => false;
    public abstract void Simulate(DiskModel disk, SimContext ctx);
    public abstract void Execute(ExecContext ctx);

    [JsonIgnore] public string Display => $"Disk {DiskNumber}: {Title}";

    protected static PartModel Require(DiskModel d, long offset)
        => d.FindPartition(offset) ?? throw new InvalidOperationPlanException($"No partition at {Units.Format(offset)} on disk {d.Number}.");

    protected static void RequireInitialized(DiskModel d)
    {
        if (d.Style == PartitionStyle.Raw) throw new InvalidOperationPlanException("The disk must be initialized (MBR or GPT) first.");
    }

    protected static void RequireWritable(DiskModel d)
    {
        if (d.IsOffline) throw new InvalidOperationPlanException("The disk is offline. Bring it online first.");
        if (d.IsReadOnly) throw new InvalidOperationPlanException("The disk is read-only. Clear the read-only flag first.");
    }
}

// ======================================================================= disk-level

public sealed class InitializeDiskOp : PendingOperation
{
    public PartitionStyle Style { get; init; }
    public override string Title => $"Initialize as {(Style == PartitionStyle.Gpt ? "GPT" : "MBR")}";
    public override void Simulate(DiskModel d, SimContext ctx)
    {
        RequireWritable(d);
        if (d.Style != PartitionStyle.Raw) throw new InvalidOperationPlanException("The disk is already initialized. Use 'Wipe partition table' first.");
        d.Style = Style;
        if (Style == PartitionStyle.Gpt)
        {
            // Windows creates a Microsoft Reserved partition from the first usable sector up to 16 MiB (verified on 512 and 4Kn disks).
            d.Partitions.Add(new PartModel
            {
                DiskNumber = d.Number, Offset = d.UsableStart, Size = 16 * Units.MiB - d.UsableStart,
                GptType = PartitionTypes.Msr, IsPending = true,
            });
        }
    }

    /// <summary>FAT32 needs at least 65,525 clusters, and a cluster can't be smaller than a sector.</summary>
    public static string? Fat32SizeProblem(long size, int sectorSize)
    {
        long min = 65527L * Math.Max(sectorSize, 512) + 4 * Units.MiB;
        return size < min ? $"FAT32 needs at least {Units.Format(Units.AlignUp(min, Units.MiB))} on a disk with {sectorSize}-byte sectors. Use exFAT or make the partition larger." : null;
    }
    public override void Execute(ExecContext ctx) => ctx.Storage.InitializeDisk(DiskNumber, Style);
}

public sealed class ClearDiskOp : PendingOperation
{
    public bool ZeroOut { get; init; }
    public override string Title => ZeroOut ? "Wipe disk (remove all partitions and zero every sector)" : "Wipe partition table (remove all partitions)";
    public override bool DestroysData => true;
    public override void Simulate(DiskModel d, SimContext ctx)
    {
        if (d.IsProtected) throw new InvalidOperationPlanException("This disk runs the current Windows installation and cannot be wiped.");
        RequireWritable(d);
        foreach (var p in d.Partitions) if (p.DriveLetter is { } l) ctx.UsedLetters.Remove(l);
        d.Partitions.Clear();
        d.Style = PartitionStyle.Raw;
    }
    public override void Execute(ExecContext ctx) => ctx.Storage.ClearDisk(DiskNumber, removeOem: true, zeroOut: ZeroOut);
}

public sealed class ConvertEmptyDiskOp : PendingOperation
{
    public PartitionStyle Style { get; init; }
    public override string Title => $"Convert empty disk to {(Style == PartitionStyle.Gpt ? "GPT" : "MBR")}";
    public override void Simulate(DiskModel d, SimContext ctx)
    {
        RequireWritable(d);
        RequireInitialized(d);
        if (d.Partitions.Count > 0)
            throw new InvalidOperationPlanException("Windows can only convert an empty disk. Delete all partitions first, or use the lossless converter in Dangerous Tools.");
        if (d.Style == Style) throw new InvalidOperationPlanException("The disk already uses that partition style.");
        d.Style = Style;
    }
    public override void Execute(ExecContext ctx) => ctx.Storage.ConvertStyle(DiskNumber, Style);
}

public sealed class DiskOnlineOp : PendingOperation
{
    public bool Online { get; init; }
    public override string Title => Online ? "Bring disk online" : "Take disk offline";
    public override void Simulate(DiskModel d, SimContext ctx)
    {
        if (!Online && d.IsProtected) throw new InvalidOperationPlanException("The system disk cannot be taken offline.");
        d.IsOffline = !Online;
    }
    public override void Execute(ExecContext ctx) => ctx.Storage.SetDiskOnline(DiskNumber, Online);
}

public sealed class DiskReadOnlyOp : PendingOperation
{
    public bool ReadOnly { get; init; }
    public override string Title => ReadOnly ? "Set disk read-only" : "Clear disk read-only flag";
    public override void Simulate(DiskModel d, SimContext ctx)
    {
        if (ReadOnly && d.IsProtected) throw new InvalidOperationPlanException("The system disk cannot be made read-only.");
        d.IsReadOnly = ReadOnly;
    }
    public override void Execute(ExecContext ctx) => ctx.Storage.SetDiskReadOnly(DiskNumber, ReadOnly);
}

// ======================================================================= partition-level

public sealed class CreatePartitionOp : PendingOperation
{
    public long Offset { get; init; }
    public long Size { get; init; }
    public Guid? GptType { get; init; }
    public byte? MbrType { get; init; }
    public bool Active { get; init; }
    public bool Hidden { get; init; }
    public StorageService.FormatOptions? Format { get; init; }
    public LetterMode LetterMode { get; init; }
    public char? Letter { get; init; }

    public override string Title => $"Create {Units.Format(Size)} {(Format?.FileSystem ?? "unformatted")} partition";
    public override string Detail
    {
        get
        {
            var t = GptType is { } g ? PartitionTypes.GptName(g) : MbrType is { } m ? PartitionTypes.MbrName(m) : "";
            var letter = LetterMode switch { LetterMode.Auto => "next free letter", LetterMode.Specific => Letter + ":", _ => "no letter" };
            return $"at {Units.Format(Offset)}, type {t}, {letter}{(string.IsNullOrEmpty(Format?.Label) ? "" : ", label \"" + Format!.Label + "\"")}";
        }
    }

    public override void Simulate(DiskModel d, SimContext ctx)
    {
        RequireWritable(d);
        RequireInitialized(d);
        if (Size < Units.MiB) throw new InvalidOperationPlanException("A partition must be at least 1 MiB.");
        if (Format?.FileSystem.Equals("FAT32", StringComparison.OrdinalIgnoreCase) == true && InitializeDiskOp.Fat32SizeProblem(Size, d.LogicalSectorSize) is { } fe)
            throw new InvalidOperationPlanException(fe);
        if (Offset % d.LogicalSectorSize != 0 || Size % d.LogicalSectorSize != 0)
            throw new InvalidOperationPlanException("Offset and size must be whole sectors.");
        var region = d.FreeRegions().FirstOrDefault(r => Offset >= r.Offset && Offset + Size <= r.End)
            ?? throw new InvalidOperationPlanException("The requested range is not inside unallocated space.");
        if (d.Style == PartitionStyle.Mbr && !region.InsideExtended)
        {
            int primaries = d.TopLevel.Count();
            bool makingExtended = MbrType is { } mt && PartitionTypes.IsExtended(mt);
            if (primaries >= 4)
                throw new InvalidOperationPlanException("MBR disks hold at most 4 primary partitions. Create an extended partition first, or use GPT.");
            if (makingExtended && d.Partitions.Any(p => p.IsExtended))
                throw new InvalidOperationPlanException("An MBR disk can only have one extended partition.");
        }
        if (LetterMode == LetterMode.Specific && Letter is { } l)
        {
            if (ctx.UsedLetters.Contains(l)) throw new InvalidOperationPlanException($"Drive letter {l}: is already in use.");
            ctx.UsedLetters.Add(l);
        }
        d.Partitions.Add(new PartModel
        {
            DiskNumber = d.Number,
            Offset = Offset,
            Size = Size,
            GptType = d.Style == PartitionStyle.Gpt ? GptType ?? PartitionTypes.BasicData : null,
            MbrType = d.Style == PartitionStyle.Mbr ? MbrType ?? PartitionTypes.MbrForFileSystem(Format?.FileSystem) : null,
            FileSystem = Format?.FileSystem ?? "RAW",
            Label = Format?.Label,
            DriveLetter = LetterMode == LetterMode.Specific ? Letter : null,
            IsActive = Active,
            IsHidden = Hidden,
            IsPending = true,
        });
        d.Partitions.Sort((a, b) => a.Offset.CompareTo(b.Offset));
    }

    public override void Execute(ExecContext ctx)
    {
        var s = ctx.Storage;
        long actual = s.CreatePartition(DiskNumber, Offset, Size, GptType, MbrType, Active, Hidden);
        ctx.Remap(DiskNumber, Offset, actual);
        if (actual != Offset) ctx.Log($"  Windows placed the partition at {Units.Format(actual)} instead of {Units.Format(Offset)}.");
        if (Format != null)
        {
            ctx.Log($"  Formatting as {Format.FileSystem}…");
            s.Format(DiskNumber, actual, Format);
        }
        if (LetterMode == LetterMode.Specific && Letter is { } l) s.AddAccessPath(DiskNumber, actual, l + ":\\");
        else if (LetterMode == LetterMode.Auto) s.AssignAnyDriveLetter(DiskNumber, actual);
    }
}

public sealed class DeletePartitionOp : PendingOperation
{
    public long Offset { get; init; }
    public string Name { get; init; } = "";
    public override string Title => $"Delete partition {Name}";
    public override bool DestroysData => true;
    public override void Simulate(DiskModel d, SimContext ctx)
    {
        RequireWritable(d);
        var p = Require(d, Offset);
        if (p.IsProtected) throw new InvalidOperationPlanException("This partition is used by the running Windows (boot or system) and cannot be deleted.");
        if (p.IsExtended && d.Partitions.Any(x => x != p && x.Offset >= p.Offset && x.End <= p.End))
            throw new InvalidOperationPlanException("Delete the logical partitions inside this extended partition first.");
        if (p.DriveLetter is { } l) ctx.UsedLetters.Remove(l);
        d.Partitions.Remove(p);
    }
    public override void Execute(ExecContext ctx) => ctx.Storage.DeletePartition(DiskNumber, ctx.Resolve(DiskNumber, Offset));
}

public sealed class ResizePartitionOp : PendingOperation
{
    public long Offset { get; init; }
    public long OldSize { get; init; }
    public long NewSize { get; init; }
    public string Name { get; init; } = "";
    public override string Title => $"{(NewSize < OldSize ? "Shrink" : "Extend")} {Name} from {Units.Format(OldSize)} to {Units.Format(NewSize)}";
    public override void Simulate(DiskModel d, SimContext ctx)
    {
        RequireWritable(d);
        var p = Require(d, Offset);
        if (p.IsExtended) throw new InvalidOperationPlanException("Windows cannot resize an extended partition container.");
        var fs = p.FileSystem?.ToUpperInvariant();
        if (fs is "FAT32" or "FAT" or "EXFAT")
            throw new InvalidOperationPlanException($"Windows cannot resize {p.FileSystem} filesystems. Back up, delete and recreate the partition instead.");
        if (NewSize < Units.MiB) throw new InvalidOperationPlanException("The new size is too small.");
        if (NewSize > p.Size)
        {
            long limit = d.UsableEnd;
            var next = d.Partitions.Where(x => x != p && x.Offset >= p.End && !(x.IsExtended && x.Offset <= p.Offset)).OrderBy(x => x.Offset).FirstOrDefault();
            var container = d.Partitions.FirstOrDefault(x => x.IsExtended && p.Offset >= x.Offset && p.End <= x.End);
            if (next != null) limit = Math.Min(limit, next.Offset);
            if (container != null) limit = Math.Min(limit, container.End);
            if (p.Offset + NewSize > limit)
                throw new InvalidOperationPlanException($"Not enough unallocated space directly after the partition. Maximum is {Units.Format(limit - p.Offset)}.");
        }
        p.Size = NewSize;
        if (p.FreeBytes is { } f) p.FreeBytes = Math.Max(0, f + (NewSize - OldSize));
        p.IsModified = true;
    }
    public override void Execute(ExecContext ctx) => ctx.Storage.ResizePartition(DiskNumber, ctx.Resolve(DiskNumber, Offset), NewSize);
}

public sealed class FormatOp : PendingOperation
{
    public long Offset { get; init; }
    public string Name { get; init; } = "";
    public StorageService.FormatOptions Options { get; init; } = new("NTFS", null);
    public override string Title => $"Format {Name} as {Options.FileSystem}{(string.IsNullOrEmpty(Options.Label) ? "" : " \"" + Options.Label + "\"")}";
    public override string Detail => $"{(Options.Full ? "Full" : "Quick")} format{(Options.AllocationUnit > 0 ? ", " + Units.Format(Options.AllocationUnit) + " clusters" : "")}";
    public override bool DestroysData => true;
    public override void Simulate(DiskModel d, SimContext ctx)
    {
        RequireWritable(d);
        var p = Require(d, Offset);
        if (p.IsProtected) throw new InvalidOperationPlanException("The running Windows' boot or system partition cannot be formatted.");
        if (p.IsExtended) throw new InvalidOperationPlanException("An extended partition is a container; format the logical partitions inside it.");
        if (Options.FileSystem.Equals("FAT32", StringComparison.OrdinalIgnoreCase) && p.Size > 32 * Units.GiB)
            throw new InvalidOperationPlanException("Windows refuses to format FAT32 above 32 GiB. Use 'Large FAT32 format' in Dangerous Tools, or choose exFAT.");
        if (Options.FileSystem.Equals("FAT32", StringComparison.OrdinalIgnoreCase) && InitializeDiskOp.Fat32SizeProblem(p.Size, d.LogicalSectorSize) is { } fe)
            throw new InvalidOperationPlanException(fe);
        p.FileSystem = Options.FileSystem;
        p.Label = Options.Label;
        p.FreeBytes = null;
        p.IsModified = true;
        if (MbrTypeAfter is { } t) p.MbrType = t;
    }
    /// <summary>On MBR disks the partition type byte should match the filesystem (0x0C for FAT32, 0x07 for NTFS/exFAT).</summary>
    public byte? MbrTypeAfter { get; init; }
    public override void Execute(ExecContext ctx)
    {
        long off = ctx.Resolve(DiskNumber, Offset);
        ctx.Storage.Format(DiskNumber, off, Options);
        if (MbrTypeAfter is { } t)
        {
            try { ctx.Storage.SetPartitionAttributes(DiskNumber, off, mbrType: t); }
            catch (Exception ex) { ctx.Log($"  Note: could not set MBR type 0x{t:X2}: {ex.Message}"); }
        }
    }
}

public sealed class ChangeLetterOp : PendingOperation
{
    public long Offset { get; init; }
    public string Name { get; init; } = "";
    public char? OldLetter { get; init; }
    public LetterMode Mode { get; init; }
    public char? NewLetter { get; init; }
    public override string Title => Mode switch
    {
        LetterMode.None => $"Remove drive letter {OldLetter}: from {Name}",
        LetterMode.Auto => $"Assign next free drive letter to {Name}",
        _ => $"Change drive letter of {Name} to {NewLetter}:",
    };
    public override void Simulate(DiskModel d, SimContext ctx)
    {
        RequireWritable(d);
        var p = Require(d, Offset);
        if (p.IsBoot) throw new InvalidOperationPlanException("The Windows boot volume's letter cannot be changed while Windows is running.");
        if (p.DriveLetter is { } old) ctx.UsedLetters.Remove(old);
        if (Mode == LetterMode.Specific && NewLetter is { } l)
        {
            if (ctx.UsedLetters.Contains(l)) throw new InvalidOperationPlanException($"Drive letter {l}: is already in use.");
            ctx.UsedLetters.Add(l);
        }
        p.DriveLetter = Mode == LetterMode.Specific ? NewLetter : null;
        p.IsModified = true;
    }
    public override void Execute(ExecContext ctx)
    {
        long off = ctx.Resolve(DiskNumber, Offset);
        if (OldLetter is { } old) ctx.Storage.RemoveAccessPath(DiskNumber, off, old + ":\\");
        if (Mode == LetterMode.Specific && NewLetter is { } l) ctx.Storage.AddAccessPath(DiskNumber, off, l + ":\\");
        else if (Mode == LetterMode.Auto) ctx.Storage.AssignAnyDriveLetter(DiskNumber, off);
    }
}

public sealed class MountFolderOp : PendingOperation
{
    public long Offset { get; init; }
    public string Name { get; init; } = "";
    public string Path { get; init; } = "";
    public bool Remove { get; init; }
    public override string Title => Remove ? $"Unmount {Name} from folder {Path}" : $"Mount {Name} at folder {Path}";
    public override void Simulate(DiskModel d, SimContext ctx)
    {
        RequireWritable(d);
        var p = Require(d, Offset);
        if (Remove) p.AccessPaths.Remove(Path); else p.AccessPaths.Add(Path);
        p.IsModified = true;
    }
    public override void Execute(ExecContext ctx)
    {
        long off = ctx.Resolve(DiskNumber, Offset);
        if (Remove) ctx.Storage.RemoveAccessPath(DiskNumber, off, Path);
        else
        {
            Directory.CreateDirectory(Path);
            ctx.Storage.AddAccessPath(DiskNumber, off, Path.EndsWith('\\') ? Path : Path + "\\");
        }
    }
}

public sealed class SetLabelOp : PendingOperation
{
    public long Offset { get; init; }
    public string Name { get; init; } = "";
    public string Label { get; init; } = "";
    public override string Title => $"Rename {Name} to \"{Label}\"";
    public override void Simulate(DiskModel d, SimContext ctx)
    {
        RequireWritable(d);
        var p = Require(d, Offset);
        if (p.FileSystem is null or "RAW") throw new InvalidOperationPlanException("Only formatted volumes have a label.");
        p.Label = Label;
        p.IsModified = true;
    }
    public override void Execute(ExecContext ctx) => ctx.Storage.SetLabel(DiskNumber, ctx.Resolve(DiskNumber, Offset), Label);
}

public sealed class SetAttributesOp : PendingOperation
{
    public long Offset { get; init; }
    public string Name { get; init; } = "";
    public bool? Hidden { get; init; }
    public bool? Active { get; init; }
    public bool? ReadOnly { get; init; }
    public bool? NoDefaultLetter { get; init; }
    public Guid? GptType { get; init; }
    public byte? MbrType { get; init; }

    public override string Title => $"Change properties of {Name}";
    public override string Detail
    {
        get
        {
            var l = new List<string>();
            if (Hidden is { } h) l.Add(h ? "hidden" : "not hidden");
            if (Active is { } a) l.Add(a ? "active" : "not active");
            if (ReadOnly is { } r) l.Add(r ? "read-only" : "writable");
            if (NoDefaultLetter is { } n) l.Add(n ? "no automatic letter" : "automatic letter allowed");
            if (GptType is { } g) l.Add("type " + PartitionTypes.GptName(g));
            if (MbrType is { } m) l.Add("type " + PartitionTypes.MbrName(m));
            return string.Join(", ", l);
        }
    }
    public override void Simulate(DiskModel d, SimContext ctx)
    {
        RequireWritable(d);
        var p = Require(d, Offset);
        if (p.IsProtected && (Hidden == true || ReadOnly == true || GptType != null || MbrType != null))
            throw new InvalidOperationPlanException("The running Windows' boot/system partition cannot be hidden, made read-only or retyped.");
        if (Active == true && d.Style != PartitionStyle.Mbr) throw new InvalidOperationPlanException("'Active' only exists on MBR disks.");
        if (Hidden is { } h) p.IsHidden = h;
        if (Active is { } a)
        {
            if (a) foreach (var other in d.Partitions) other.IsActive = false;
            p.IsActive = a;
        }
        if (ReadOnly is { } r) p.IsReadOnly = r;
        if (NoDefaultLetter is { } n) p.NoDefaultDriveLetter = n;
        if (GptType is { } g) p.GptType = g;
        if (MbrType is { } m) p.MbrType = m;
        p.IsModified = true;
    }
    public override void Execute(ExecContext ctx) =>
        ctx.Storage.SetPartitionAttributes(DiskNumber, ctx.Resolve(DiskNumber, Offset), Hidden, Active, ReadOnly, NoDefaultLetter, GptType, MbrType);
}
