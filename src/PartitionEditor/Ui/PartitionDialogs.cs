using System.Windows;
using System.Windows.Controls;
using PartitionEditor.Core;

namespace PartitionEditor.Ui;

public sealed record LetterChoice(LetterMode Mode, char? Letter, string Text)
{
    public override string ToString() => Text;
}

public sealed record FsChoice(string? Name, string Text, string Tip);

public sealed record Preset(string Name, string Tip, string? Fs, Guid Gpt, byte Mbr, string Label, long? Size, LetterMode Letter, bool Hidden = false);

/// <summary>All partition and disk editing dialogs. Each returns a queued operation (or null when cancelled).</summary>
public static class PartitionDialogs
{
    public static readonly FsChoice[] FileSystems =
    [
        new("NTFS", "NTFS — Windows drives",
            "Windows' native filesystem: journaling, permissions, compression, BitLocker. No practical file-size limit.\n" +
            "macOS reads it but cannot write without extra software; modern Linux reads and writes it.\nBest for internal Windows drives."),
        new("exFAT", "exFAT — shared between Windows, macOS, Linux, cameras",
            "Lightweight filesystem with no 4 GiB file limit, supported read/write by Windows, macOS, Linux, Android, cameras and consoles.\n" +
            "No journal: always eject before unplugging.\nBest for USB sticks, SD cards and external drives used on several systems."),
        new("FAT32", "FAT32 — maximum compatibility, small drives",
            "Oldest and most compatible: BIOS/UEFI firmware, car stereos, 3D printers, old consoles.\n" +
            "Files are limited to 4 GiB. Windows only creates FAT32 up to 32 GiB (use Dangerous Tools › Large FAT32 for bigger).\nRequired for EFI System Partitions."),
        new("ReFS", "ReFS — resilient, large data volumes",
            "Resilient File System: checksums, automatic repair with Storage Spaces mirrors, huge volumes, fast VM operations.\n" +
            "Cannot hold Windows itself; no compression or EFS. Creating ReFS requires Windows Pro for Workstations, Enterprise, Server, or a Dev Drive-capable build."),
        new(null, "None — leave unformatted",
            "Create the partition without a filesystem. Use this when you will format it from another operating system (Linux ext4/Btrfs, macOS APFS) or for raw use."),
    ];

    private static readonly (uint Bytes, string Text)[] Clusters =
    [
        (0, "Default (recommended)"), (512, "512 bytes"), (1024, "1 KiB"), (2048, "2 KiB"), (4096, "4 KiB"), (8192, "8 KiB"),
        (16384, "16 KiB"), (32768, "32 KiB"), (65536, "64 KiB"), (131072, "128 KiB"), (262144, "256 KiB"), (524288, "512 KiB"),
        (1048576, "1 MiB"), (2097152, "2 MiB"),
    ];

    private const string ClusterTip =
        "Allocation unit: the smallest block a file can occupy.\n" +
        "Default suits almost everything (4 KiB for NTFS).\n" +
        "Larger clusters (64 KiB+) are slightly faster for drives holding only large files such as videos, backups or VM images, but waste space on small files.\n" +
        "NTFS compression only works with clusters of 4 KiB or less.";

    public static readonly Preset[] Presets =
    [
        new("General data drive (NTFS)", "Everyday storage for a Windows PC: games, documents, media.", "NTFS", PartitionTypes.BasicData, 0x07, "Data", null, LetterMode.Auto),
        new("USB stick / external drive for every OS (exFAT)", "Works on Windows, macOS, Linux, TVs, cameras and consoles. No 4 GiB file limit.", "exFAT", PartitionTypes.BasicData, 0x07, "USB", null, LetterMode.Auto),
        new("Old devices, car stereo, firmware updates (FAT32)", "FAT32 for devices that accept nothing else. Files must be under 4 GiB.", "FAT32", PartitionTypes.BasicData, 0x0C, "FAT32", null, LetterMode.Auto),
        new("EFI System Partition (UEFI boot)", "FAT32 partition holding boot loaders. 260 MiB fits Windows plus a Linux boot loader comfortably.", "FAT32", PartitionTypes.Efi, 0xEF, "SYSTEM", 260 * Units.MiB, LetterMode.None),
        new("Microsoft Reserved (MSR)", "16 MiB placeholder Windows Setup creates on GPT system disks. Contains no files.", null, PartitionTypes.Msr, 0, "", 16 * Units.MiB, LetterMode.None),
        new("Windows Recovery (WinRE)", "Hidden NTFS partition for the recovery environment. 1 GiB leaves room for future WinRE updates.", "NTFS", PartitionTypes.WinRecovery, 0x27, "Recovery", 1 * Units.GiB, LetterMode.None, true),
        new("Large data / VM storage (ReFS)", "ReFS for large data or virtual machine files on supported editions.", "ReFS", PartitionTypes.BasicData, 0x07, "Data", null, LetterMode.Auto),
        new("Linux root or data (format in Linux)", "Reserves the partition with the Linux type; format it as ext4/Btrfs/XFS from the Linux installer.", null, PartitionTypes.LinuxFs, 0x83, "", null, LetterMode.None),
        new("Linux swap", "Swap space for Linux. Typically equal to RAM if you want hibernation, otherwise 2–8 GiB.", null, PartitionTypes.LinuxSwap, 0x82, "", 4 * Units.GiB, LetterMode.None),
        new("Extended partition (MBR only)", "Container that holds logical partitions, to get around MBR's 4-partition limit.", null, Guid.Empty, 0x0F, "", null, LetterMode.None),
    ];

    private static List<LetterChoice> LetterChoices(HashSet<char> used, char? current, bool includeKeep)
    {
        var list = new List<LetterChoice>();
        if (includeKeep && current is { } c) list.Add(new(LetterMode.Specific, c, $"{c}:  (keep current)"));
        list.Add(new(LetterMode.Auto, null, "Next free letter (automatic)"));
        list.Add(new(LetterMode.None, null, "No drive letter"));
        for (char l = 'C'; l <= 'Z'; l++)
            if (!used.Contains(l) && l != current) list.Add(new(LetterMode.Specific, l, l + ":"));
        return list;
    }

    // ================================================================== create

    public static CreatePartitionOp? Create(DiskModel disk, FreeRegion region, HashSet<char> usedLetters)
    {
        bool gpt = disk.Style == PartitionStyle.Gpt;
        var d = new FormDialog("New partition",
            $"Disk {disk.Number}: unallocated space of {Units.Format(region.Size)} starting at {Units.Format(region.Offset)}." +
            (region.InsideExtended ? " This space is inside the extended partition, so the new partition will be a logical partition." : ""),
            "Add to queue", width: 500);

        var presets = Presets.Where(p => gpt ? p.Gpt != Guid.Empty : p.Mbr != 0).ToList();
        if (region.InsideExtended) presets = presets.Where(p => !PartitionTypes.IsExtended(p.Mbr)).ToList();
        var presetBox = d.AddCombo<Preset?>("Use case", "Pick what the partition is for and sensible settings are filled in for you. You can still change everything below.\nSee the Wiki for detailed guidance.",
            [null, .. presets], null, p => p?.Name ?? "Custom");
        FormDialog.SetItemTooltips<Preset>(presetBox, p => p.Tip);

        var size = d.AddText("Size", "How big the partition is. Type a number with a unit: 500 MiB, 120 GiB, 1.5 TiB. A plain number means MiB.\nPartitions are aligned to 1 MiB, which suits every SSD and Advanced-Format hard drive.", Units.Format(region.Size));
        var slider = new Slider { Minimum = 1, Maximum = Math.Max(1, region.Size / Units.MiB), Value = region.Size / Units.MiB, Margin = new Thickness(0, 6, 0, 0),
            ToolTip = "Drag to choose the size. The text box above shows the exact value." };
        d.AddElement(slider);
        var before = d.AddText("Free space before (MiB)", "Leaves a gap before the partition. Normally 0. Use it to keep room for a partition you will create later in front of this one.", "0");
        var maxInfo = d.AddMuted($"Maximum: {Units.Format(region.Size)}");

        var fs = d.AddCombo("Filesystem", "The format the partition is prepared with. Hover each choice for details. 'None' leaves it unformatted.",
            FileSystems, FileSystems[0], f => f.Text);
        FormDialog.SetItemTooltips<FsChoice>(fs, f => f.Tip);
        var label = d.AddText("Volume label", "The name shown in Explorer (e.g. 'Games'). NTFS allows 32 characters; FAT32 11 (upper-cased); exFAT 15.", "New Volume");
        var letters = LetterChoices(usedLetters, null, false);
        var letter = d.AddCombo("Drive letter", "Where the partition appears in Explorer. 'No drive letter' keeps it hidden from Explorer (still usable via a mounted folder).", letters, letters[0]);

        IEnumerable<object> types = gpt
            ? PartitionTypes.Gpt.Cast<object>()
            : PartitionTypes.Mbr.Where(m => m.Id != 0xEE && (!region.InsideExtended || !PartitionTypes.IsExtended(m.Id))).Cast<object>();
        var type = d.AddCombo("Partition type", gpt
                ? "GPT partition type GUID: tells operating systems what the partition is for. 'Basic data' is right for anything Windows should mount."
                : "MBR partition type byte: tells operating systems what the partition contains. Use 0x07 for NTFS/exFAT and 0x0C for FAT32.",
            types, types.First(), o => o is GptTypeInfo g ? g.Name : ((MbrTypeInfo)o).Name);
        FormDialog.SetItemTooltips<object>(type, o => o is GptTypeInfo g ? g.Description + "\n{" + g.Id + "}" : ((MbrTypeInfo)o).Description);

        d.AddSection("Advanced");
        var cluster = d.AddCombo("Allocation unit (cluster) size", ClusterTip, Clusters, Clusters[0], c => c.Text);
        var quick = d.AddCheck("Quick format", "Quick format only writes the filesystem structures (seconds).\nA full format also checks every sector for errors and zeroes the space — useful for second-hand or suspect drives, but it can take hours.", true);
        var compress = d.AddCheck("Enable NTFS compression", "Transparent per-file compression. Saves space on compressible data at some CPU cost. Rarely worth it on modern drives. NTFS only.", false);
        var hidden = d.AddCheck("Hidden", "Marks the partition hidden so Windows does not assign it a drive letter automatically.", false);
        var active = d.AddCheck("Active (boot partition)", "MBR only: marks the partition the BIOS boots from. Only one partition per disk can be active.", false);
        active.IsEnabled = !gpt;

        bool updating = false;
        void SyncFsControls()
        {
            var f = FormDialog.Selected<FsChoice>(fs);
            bool formatted = f?.Name != null;
            label.IsEnabled = cluster.IsEnabled = quick.IsEnabled = formatted;
            compress.IsEnabled = f?.Name == "NTFS";
            if (!gpt && !updating && f?.Name != null)
            {
                byte want = PartitionTypes.MbrForFileSystem(f.Name);
                foreach (ComboBoxItem ci in type.Items) if (ci.Tag is MbrTypeInfo m && m.Id == want) { type.SelectedItem = ci; break; }
            }
        }
        fs.SelectionChanged += (_, _) => SyncFsControls();
        SyncFsControls();

        size.TextChanged += (_, _) =>
        {
            if (updating) return;
            if (Units.TryParse(size.Text, out long b)) { updating = true; slider.Value = Math.Clamp(b / Units.MiB, slider.Minimum, slider.Maximum); updating = false; }
        };
        slider.ValueChanged += (_, _) =>
        {
            if (updating) return;
            updating = true;
            size.Text = Units.Format((long)Math.Round(slider.Value) * Units.MiB);
            updating = false;
        };
        before.TextChanged += (_, _) =>
        {
            if (long.TryParse(before.Text, out long mb) && mb >= 0)
                maxInfo.Text = $"Maximum: {Units.Format(Math.Max(0, region.Size - mb * Units.MiB))}";
        };

        presetBox.SelectionChanged += (_, _) =>
        {
            if (FormDialog.Selected<Preset>(presetBox) is not { } p) return;
            updating = true;
            foreach (ComboBoxItem ci in fs.Items) if (ci.Tag is FsChoice f && f.Name == p.Fs) fs.SelectedItem = ci;
            foreach (ComboBoxItem ci in type.Items)
                if ((ci.Tag is GptTypeInfo g && g.Id == p.Gpt) || (ci.Tag is MbrTypeInfo m && m.Id == p.Mbr)) type.SelectedItem = ci;
            label.Text = p.Label;
            hidden.IsChecked = p.Hidden;
            foreach (ComboBoxItem ci in letter.Items) if (ci.Tag is LetterChoice lc && lc.Mode == p.Letter && lc.Letter == null) letter.SelectedItem = ci;
            if (p.Size is { } s && s <= region.Size) size.Text = Units.Format(s);
            updating = false;
            SyncFsControls();
            slider.Value = Math.Clamp((Units.TryParse(size.Text, out long b) ? b : region.Size) / Units.MiB, slider.Minimum, slider.Maximum);
        };

        CreatePartitionOp? result = null;
        d.Validate = () =>
        {
            if (!Units.TryParse(size.Text, out long bytes)) return "Enter a size such as 100 GiB or 500 MiB.";
            if (!long.TryParse(before.Text, out long gapMb) || gapMb < 0) return "'Free space before' must be a whole number of MiB (0 or more).";
            long offset = region.Offset + gapMb * Units.MiB;
            bytes = Units.AlignDown(bytes, Units.MiB);
            if (bytes > region.End - offset)
            {
                // Typing the full displayed size can round up by a fraction; clamp when it is within 1 MiB.
                if (bytes - (region.End - offset) <= Units.MiB) bytes = region.End - offset;
                else return $"Too big: at most {Units.Format(region.End - offset)} fits here.";
            }
            if (bytes < Units.MiB) return "The partition must be at least 1 MiB.";
            var f = FormDialog.Selected<FsChoice>(fs)!;
            var t = (type.SelectedItem as ComboBoxItem)?.Tag;
            if (f.Name == "FAT32" && bytes > 32 * Units.GiB) return "Windows cannot format FAT32 above 32 GiB. Choose exFAT, or create it unformatted and use Dangerous Tools › Large FAT32.";
            if (t is MbrTypeInfo mi && PartitionTypes.IsExtended(mi.Id) && f.Name != null) return "An extended partition cannot be formatted. Choose filesystem 'None'.";
            var lc = FormDialog.Selected<LetterChoice>(letter)!;
            var fmt = f.Name == null ? null : new StorageService.FormatOptions(f.Name, label.Text.Trim(),
                FormDialog.Selected<(uint, string)>(cluster).Item1, Full: quick.IsChecked != true, Compress: compress.IsChecked == true && compress.IsEnabled);
            result = new CreatePartitionOp
            {
                DiskNumber = disk.Number,
                Offset = offset,
                Size = bytes,
                GptType = t is GptTypeInfo g ? g.Id : null,
                MbrType = t is MbrTypeInfo m ? m.Id : null,
                Format = fmt,
                LetterMode = fmt == null && lc.Mode == LetterMode.Auto ? LetterMode.None : lc.Mode,
                Letter = lc.Letter,
                Hidden = hidden.IsChecked == true,
                Active = active.IsChecked == true && !gpt,
            };
            return TryQueue(result);
        };
        return d.ShowDialog() == true ? result : null;
    }

    /// <summary>Validates against the queue without adding; returns an error message or null.</summary>
    private static string? TryQueue(PendingOperation op)
    {
        try { App.Queue.Add(op); App.Queue.Undo(); return null; }
        catch (Exception ex) { return ex.Message; }
    }

    // ================================================================== resize

    public static ResizePartitionOp? Resize(DiskModel preview, PartModel p)
    {
        long min = Units.MiB, max;
        string minNote = "";
        List<ShrinkAnalysis.Finding>? blockers = null;
        if (!p.IsPending && !p.IsModified)
        {
            try
            {
                var asked = DateTime.Now;
                var (sMin, sMax) = App.Storage.GetSupportedSize(p.DiskNumber, p.Offset);
                min = sMin;
                max = sMax;
                minNote = $"Windows can shrink this partition to {Units.Format(sMin)}.";
                if (ShrinkAnalysis.IsLimited(p, sMin)) blockers = ShrinkAnalysis.Explain(p, asked);
            }
            catch (Exception ex)
            {
                max = MaxEnd(preview, p) - p.Offset;
                minNote = "Windows could not report the supported size range: " + ex.Message;
            }
        }
        else max = MaxEnd(preview, p) - p.Offset;
        max = Math.Max(max, p.Size);

        var d = new FormDialog($"Resize {p.DisplayName}",
            $"Current size {Units.Format(p.Size)}. Possible range: {Units.Format(min)} – {Units.Format(max)}.\n" +
            "Windows can only grow a partition into unallocated space directly after it, and only NTFS and ReFS can be resized.", "Add to queue");
        var size = d.AddText("New size", "Type a size with a unit, e.g. 200 GiB. Shrinking keeps your files; extending uses the free space right after the partition.", Units.Format(p.Size));
        var slider = new Slider { Minimum = min / (double)Units.MiB, Maximum = max / (double)Units.MiB, Value = p.Size / (double)Units.MiB, Margin = new Thickness(0, 6, 0, 0),
            ToolTip = "Drag to choose the new size." };
        d.AddElement(slider);
        if (minNote != "") d.AddMuted(minNote);
        if (blockers != null)
        {
            long used = p.Size - (p.FreeBytes ?? 0);
            d.AddSection($"Why not smaller? Files only need {Units.Format(used)}");
            d.AddMuted("Shrinking cuts space off the end, and a few files can't be moved while Windows runs. The last of them sets the limit:");
            foreach (var b in blockers)
                d.AddInfo($"{b.What}\nWhy: {b.Why}.\nFix: {b.Fix}", "Callout.Warning");
            d.AddMuted("After a fix, reopen this dialog — Windows re-checks the limit each time. More in Wiki › Resizing and moving partitions.");
        }
        d.AddInfo("Back up first: shrinking moves files inside the filesystem. It is reliable, but a power cut in the middle is never good.", "Callout.Warning");
        bool upd = false;
        slider.ValueChanged += (_, _) => { if (upd) return; upd = true; size.Text = Units.Format((long)Math.Round(slider.Value) * Units.MiB); upd = false; };
        size.TextChanged += (_, _) => { if (upd) return; if (Units.TryParse(size.Text, out long b)) { upd = true; slider.Value = Math.Clamp(b / (double)Units.MiB, slider.Minimum, slider.Maximum); upd = false; } };
        ResizePartitionOp? result = null;
        d.Validate = () =>
        {
            if (!Units.TryParse(size.Text, out long b)) return "Enter a size such as 200 GiB.";
            b = Units.AlignDown(b, Units.MiB);
            if (Math.Abs(b - max) < Units.MiB) b = max;
            if (Math.Abs(b - min) < Units.MiB && b < min) b = min;
            if (b < min) return $"Windows cannot shrink below {Units.Format(min)}.";
            if (b > max) return $"At most {Units.Format(max)} is possible.";
            if (b == p.Size) return "That is the current size.";
            result = new ResizePartitionOp { DiskNumber = p.DiskNumber, Offset = p.Offset, OldSize = p.Size, NewSize = b, Name = p.DisplayName };
            return TryQueue(result);
        };
        return d.ShowDialog() == true ? result : null;
    }

    private static long MaxEnd(DiskModel d, PartModel p)
    {
        long limit = d.UsableEnd;
        foreach (var x in d.Partitions)
            if (x != p && x.Offset >= p.End && !(x.IsExtended && x.Offset <= p.Offset)) limit = Math.Min(limit, x.Offset);
        var container = d.Partitions.FirstOrDefault(x => x.IsExtended && p.Offset >= x.Offset && p.End <= x.End);
        if (container != null) limit = Math.Min(limit, container.End);
        return Units.AlignDown(limit, Units.MiB) < p.End ? p.End : limit;
    }

    // ================================================================== format

    public static FormatOp? Format(DiskModel disk, PartModel p)
    {
        var d = new FormDialog($"Format {p.DisplayName}", $"{Units.Format(p.Size)}, currently {p.FileSystemDisplay}. Formatting erases everything on this partition.", "Add to queue", danger: true);
        var fsList = FileSystems.Where(f => f.Name != null).ToArray();
        var cur = fsList.FirstOrDefault(f => string.Equals(f.Name, p.FileSystem, StringComparison.OrdinalIgnoreCase)) ?? fsList[0];
        var fs = d.AddCombo("Filesystem", "Hover each choice for details.", fsList, cur, f => f.Text);
        FormDialog.SetItemTooltips<FsChoice>(fs, f => f.Tip);
        var label = d.AddText("Volume label", "Name shown in Explorer.", p.Label ?? "");
        var cluster = d.AddCombo("Allocation unit (cluster) size", ClusterTip, Clusters, Clusters[0], c => c.Text);
        var quick = d.AddCheck("Quick format", "Quick format writes only the filesystem structures. Full format also zeroes and verifies every sector (slow).", true);
        var compress = d.AddCheck("Enable NTFS compression", "Transparent compression for files on this volume. NTFS only.", false);
        var largeFrs = d.AddCheck("Large file records (NTFS)", "1 KiB → 4 KiB MFT records. Helps volumes with heavily fragmented or very large files (e.g. VHDX, databases, deduplication). NTFS only.", false);
        var integrity = d.AddCheck("Integrity streams (ReFS)", "Checksums file data so corruption is detected (and repaired when mirrored). ReFS only.", false);
        void Sync()
        {
            var n = FormDialog.Selected<FsChoice>(fs)?.Name;
            compress.IsEnabled = largeFrs.IsEnabled = n == "NTFS";
            integrity.IsEnabled = n == "ReFS";
        }
        fs.SelectionChanged += (_, _) => Sync();
        Sync();
        FormatOp? result = null;
        d.Validate = () =>
        {
            var f = FormDialog.Selected<FsChoice>(fs)!.Name!;
            byte? mbrAfter = disk.Style == PartitionStyle.Mbr ? PartitionTypes.MbrForFileSystem(f) : null;
            result = new FormatOp
            {
                DiskNumber = p.DiskNumber, Offset = p.Offset, Name = p.DisplayName, MbrTypeAfter = mbrAfter,
                Options = new(f, label.Text.Trim(), FormDialog.Selected<(uint, string)>(cluster).Item1, quick.IsChecked != true,
                    compress.IsChecked == true && compress.IsEnabled, largeFrs.IsChecked == true && largeFrs.IsEnabled, false,
                    integrity.IsChecked == true && integrity.IsEnabled),
            };
            return TryQueue(result);
        };
        return d.ShowDialog() == true ? result : null;
    }

    // ================================================================== letter / mount

    public static PendingOperation? Letter(PartModel p, HashSet<char> used)
    {
        var d = new FormDialog($"Drive letter and mount points — {p.DisplayName}",
            "A partition can have one drive letter and any number of folder mount points (an empty folder on an NTFS drive that shows the partition's contents).", "Add to queue");
        var choices = LetterChoices(used, p.DriveLetter, true);
        var letter = d.AddCombo("Drive letter", "Pick a letter, let Windows pick the next free one, or remove the letter.", choices, choices[0]);
        d.AddSection("Mount in an empty NTFS folder (optional)");
        var folder = d.AddText("Folder path", "e.g. C:\\Mount\\Media. The folder must be empty and on an NTFS volume; it is created if missing. Leave blank to skip.", "");
        if (p.AccessPaths.Any(a => a.Length > 3 && !a.StartsWith(@"\\?\")))
            d.AddMuted("Current mount points: " + string.Join(", ", p.AccessPaths.Where(a => a.Length > 3 && !a.StartsWith(@"\\?\"))));
        PendingOperation? result = null;
        d.Validate = () =>
        {
            var lc = FormDialog.Selected<LetterChoice>(letter)!;
            if (!string.IsNullOrWhiteSpace(folder.Text))
            {
                var path = folder.Text.Trim();
                if (!Path.IsPathRooted(path) || path.Length < 4) return "Enter a full folder path like C:\\Mount\\Data.";
                if (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any()) return "The folder must be empty.";
                result = new MountFolderOp { DiskNumber = p.DiskNumber, Offset = p.Offset, Name = p.DisplayName, Path = path };
                return TryQueue(result);
            }
            if (lc.Mode == LetterMode.Specific && lc.Letter == p.DriveLetter) return "Nothing changed.";
            if (lc.Mode == LetterMode.None && p.DriveLetter == null) return "The partition already has no letter.";
            result = new ChangeLetterOp { DiskNumber = p.DiskNumber, Offset = p.Offset, Name = p.DisplayName, OldLetter = p.DriveLetter, Mode = lc.Mode, NewLetter = lc.Letter };
            return TryQueue(result);
        };
        return d.ShowDialog() == true ? result : null;
    }

    // ================================================================== label

    public static SetLabelOp? Label(PartModel p)
    {
        var d = new FormDialog($"Rename {p.DisplayName}", "Changes the volume label shown in Explorer. Files are not affected.", "Add to queue");
        int max = p.FileSystem?.ToUpperInvariant() switch { "FAT32" or "FAT" => 11, "EXFAT" => 15, _ => 32 };
        var tb = d.AddText("Label", $"Up to {max} characters for {p.FileSystem}.", p.Label ?? "");
        SetLabelOp? result = null;
        d.Validate = () =>
        {
            if (tb.Text.Length > max) return $"{p.FileSystem} labels are at most {max} characters.";
            result = new SetLabelOp { DiskNumber = p.DiskNumber, Offset = p.Offset, Name = p.DisplayName, Label = tb.Text.Trim() };
            return TryQueue(result);
        };
        return d.ShowDialog() == true ? result : null;
    }

    // ================================================================== properties / type

    public static SetAttributesOp? Properties(DiskModel disk, PartModel p)
    {
        bool gpt = disk.Style == PartitionStyle.Gpt;
        var d = new FormDialog($"Partition properties — {p.DisplayName}",
            "Changes the partition table entry only. Files are not touched, but a wrong type can make operating systems ignore or misuse the partition.", "Add to queue");
        ComboBox type;
        if (gpt)
        {
            var list = PartitionTypes.Gpt.ToList();
            if (p.GptType is { } g && PartitionTypes.FindGpt(g) == null) list.Insert(0, new GptTypeInfo(g, "Current: {" + g + "}", "Unknown type", "FsRaw"));
            type = d.AddCombo("Partition type (GUID)", "What the partition is for. Hover each type for an explanation.", list, list.FirstOrDefault(x => x.Id == p.GptType), x => x.Name);
            FormDialog.SetItemTooltips<GptTypeInfo>(type, x => x.Description + "\n{" + x.Id + "}");
        }
        else
        {
            var list = PartitionTypes.Mbr.Where(x => x.Id != 0xEE).ToList();
            if (p.MbrType is { } m && PartitionTypes.FindMbr(m) == null) list.Insert(0, new MbrTypeInfo(m, $"Current: 0x{m:X2}", "Unknown type", "FsRaw"));
            type = d.AddCombo("Partition type (ID byte)", "What the partition contains. Hover each type for an explanation.", list, list.FirstOrDefault(x => x.Id == p.MbrType), x => x.Name);
            FormDialog.SetItemTooltips<MbrTypeInfo>(type, x => x.Description);
        }
        var hidden = d.AddCheck("Hidden", "Windows will not give the partition a drive letter automatically. Used for recovery and OEM partitions.", p.IsHidden);
        var noLetter = d.AddCheck("No default drive letter", "GPT attribute: Windows never assigns a letter automatically, even when moved to another PC.", p.NoDefaultDriveLetter);
        var ro = d.AddCheck("Read-only", "Windows mounts the volume read-only. Useful to protect an archive or another OS's partition from accidental changes.", p.IsReadOnly);
        var active = d.AddCheck("Active (BIOS boot partition)", "MBR only: the partition legacy BIOS boots from. Exactly one per bootable MBR disk.", p.IsActive);
        active.IsEnabled = !gpt;
        noLetter.IsEnabled = gpt;
        SetAttributesOp? result = null;
        d.Validate = () =>
        {
            Guid? newGpt = gpt && FormDialog.Selected<GptTypeInfo>(type) is { } gt && gt.Id != p.GptType ? gt.Id : null;
            byte? newMbr = !gpt && FormDialog.Selected<MbrTypeInfo>(type) is { } mt && mt.Id != p.MbrType ? mt.Id : null;
            result = new SetAttributesOp
            {
                DiskNumber = p.DiskNumber, Offset = p.Offset, Name = p.DisplayName,
                Hidden = hidden.IsChecked != p.IsHidden ? hidden.IsChecked : null,
                NoDefaultLetter = gpt && noLetter.IsChecked != p.NoDefaultDriveLetter ? noLetter.IsChecked : null,
                ReadOnly = ro.IsChecked != p.IsReadOnly ? ro.IsChecked : null,
                Active = !gpt && active.IsChecked != p.IsActive ? active.IsChecked : null,
                GptType = newGpt,
                MbrType = newMbr,
            };
            if (result.Detail == "") return "Nothing changed.";
            return TryQueue(result);
        };
        return d.ShowDialog() == true ? result : null;
    }

    // ================================================================== disk-level

    public static InitializeDiskOp? Initialize(DiskModel disk)
    {
        var d = new FormDialog($"Initialize disk {disk.Number}", $"{disk.FriendlyName}, {Units.FormatBoth(disk.Size)}. A new disk needs a partition table before it can hold partitions.", "Add to queue");
        var gptR = d.AddRadio("GPT (GUID Partition Table) — recommended",
            "Modern standard. Up to 128 partitions, disks larger than 2 TiB, a backup copy of the table at the end of the disk, and checksums. Required for UEFI boot of Windows 11.", "style", true);
        var mbrR = d.AddRadio("MBR (Master Boot Record) — legacy",
            "Old standard. Max 4 primary partitions (more via an extended partition) and only the first 2 TiB usable. Choose only for very old PCs, some cameras/devices, or BIOS-only boot.", "style");
        if (disk.Size > 2 * Units.TiB) d.AddInfo($"This disk is larger than 2 TiB: with MBR, {Units.Format(disk.Size - 2 * Units.TiB)} would be unusable.", "Callout.Warning");
        d.AddMuted("Not sure? Pick GPT. See Wiki › GPT vs MBR.");
        InitializeDiskOp? result = null;
        d.Validate = () =>
        {
            result = new InitializeDiskOp { DiskNumber = disk.Number, Style = gptR.IsChecked == true ? PartitionStyle.Gpt : PartitionStyle.Mbr };
            return TryQueue(result);
        };
        return d.ShowDialog() == true ? result : null;
    }

    public static void Health(DiskModel disk)
    {
        var d = new FormDialog($"Disk {disk.Number} details and health", disk.FriendlyName, "Close", width: 520);
        void Row(string k, string? v) { if (!string.IsNullOrEmpty(v)) d.AddMuted($"{k}:  {v}").FontSize = 12.5; }
        d.AddSection("Device");
        Row("Model", disk.Model);
        Row("Serial number", disk.SerialNumber);
        Row("Firmware", disk.FirmwareVersion);
        Row("Bus", disk.BusType);
        Row("Media", disk.MediaType);
        Row("Location", disk.Location);
        Row("Capacity", Units.FormatBoth(disk.Size));
        Row("Sector size", $"{disk.LogicalSectorSize} bytes logical, {disk.PhysicalSectorSize} bytes physical" +
                           (disk.LogicalSectorSize == 512 && disk.PhysicalSectorSize == 4096 ? " (512e Advanced Format)" : disk.LogicalSectorSize == 4096 ? " (4Kn native)" : ""));
        Row("Partition style", disk.StyleDisplay);
        if (disk.DiskGuid is { } g) Row("Disk GUID", "{" + g + "}");
        if (disk.MbrSignature is { } s) Row("MBR signature", $"0x{s:X8}");
        Row("Status", (disk.IsOffline ? "Offline — " + disk.OfflineReason : "Online") + (disk.IsReadOnly ? ", read-only" : ""));
        Row("Windows uses it for", disk.IsProtected ? "the running system (protected)" : "nothing critical");
        d.AddSection("Health");
        Row("Health status", disk.HealthStatus);
        try
        {
            var r = App.Storage.GetReliability(disk.Number);
            if (r == null) d.AddMuted("The drive does not report reliability counters (common for USB enclosures and virtual disks).");
            else
            {
                Row("Temperature", r.Temperature is { } t and > 0 ? $"{t} °C" + (r.TemperatureMax is { } tm and > 0 ? $" (max allowed {tm} °C)" : "") : null);
                Row("Wear (SSD life used)", r.WearPercent is { } w ? $"{w} %" : null);
                Row("Power-on hours", r.PowerOnHours is { } h ? $"{h:N0} h ({h / 24.0 / 365:0.0} years)" : null);
                Row("Read errors (total / uncorrected)", r.ReadErrorsTotal is { } re ? $"{re:N0} / {r.ReadErrorsUncorrected ?? 0:N0}" : null);
                Row("Write errors (total / uncorrected)", r.WriteErrorsTotal is { } we ? $"{we:N0} / {r.WriteErrorsUncorrected ?? 0:N0}" : null);
                Row("Start/stop cycles", r.StartStopCycleCount?.ToString("N0"));
                Row("Load/unload cycles", r.LoadUnloadCycleCount?.ToString("N0"));
                Row("Max read / write latency", r.ReadLatencyMax is { } rl ? $"{rl:N0} ms / {r.WriteLatencyMax ?? 0:N0} ms" : null);
                if (r.ReadErrorsUncorrected > 0 || r.WriteErrorsUncorrected > 0 || r.WearPercent >= 90)
                    d.AddInfo("This drive shows signs of failure or heavy wear. Back up its data now and avoid moving or resizing partitions on it.", "Callout.Danger");
            }
        }
        catch (Exception ex) { d.AddMuted("Could not read reliability counters: " + ex.Message); }
        d.ShowDialog();
    }
}
