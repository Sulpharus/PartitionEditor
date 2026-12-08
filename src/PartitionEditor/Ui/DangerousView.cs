using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PartitionEditor.Core;
using PartitionEditor.Raw;
using static PartitionEditor.Ui.ViewKit;

namespace PartitionEditor.Ui;

/// <summary>
/// Front-end for <see cref="DangerousTools"/>. Every tool follows the same gate: pick targets → plan
/// (blockers, warnings, steps) → typed confirmation → run with progress → refresh.
/// </summary>
public sealed class DangerousView : UserControl
{
    private static DangerousTools T => App.Dangerous;

    public DangerousView()
    {
        var page = Page("Dangerous Tools", "Raw-disk operations in the style of GParted. They do things Windows itself will not do.", out var scroller);
        Content = scroller;

        page.Children.Add(Callout(
            "⚠  Read this first. These tools write sectors and partition tables directly, bypassing Windows' storage engine. " +
            "If this program has a bug, if the power fails, if the drive is unplugged or failing, or if you pick the wrong disk, you can lose every partition on the disk. " +
            "Each tool saves a partition-table backup and refuses to touch the disk Windows is running from — but a table backup does not contain your files. " +
            "Have a real backup. Practise on a virtual disk first (sidebar › Virtual Disks).", "Callout.Danger"));

        var grid = new UniformGridWrap();
        page.Children.Add(grid);

        Tool(grid, "Convert MBR ⇄ GPT without data loss", "Rewrites the partition table in the other format, keeping every partition at exactly the same place. " +
            "Windows can only convert empty disks.", "Convert…", ConvertStyle);
        Tool(grid, "Move a partition", "Slides a partition left or right into adjacent free space by copying it sector by sector. " +
            "Use it to put free space next to a partition you want to extend. Journaled: an interrupted move can be resumed.", "Move…", Move);
        Tool(grid, "Copy a partition", "Copies a partition sector by sector into unallocated space on the same or another disk, and adds it to the partition table.", "Copy…", CopyPartition);
        Tool(grid, "Clone a whole disk", "Copies a disk to another disk of the same or larger size, then rewrites the target's partition table for its size. " +
            "For migrating to a new drive (not the running system disk — boot from another medium for that).", "Clone…", CloneDisk);
        Tool(grid, "Back up to an image file", "Saves a sector-by-sector copy of a disk or partition, compressed and with a SHA-256 checksum. Reading only — nothing on the disk is changed.", "Create image…", ImageBackup);
        Tool(grid, "Restore an image file", "Writes an image file back to a disk or partition, overwriting it. The checksum is verified first.", "Restore image…", ImageRestore);
        Tool(grid, "Verify an image file", "Re-reads an image and compares it with the checksum recorded when it was made — do this before you rely on a backup.", "Verify…", VerifyImage, safe: true);
        Tool(grid, "Write an image to a USB stick", "Writes a bootable .img or hybrid .iso (most Linux ISOs, Raspberry Pi images) to a USB stick or memory card, then reads it back to verify.", "Write to USB…", WriteUsb);
        Tool(grid, "Find lost partitions", "Searches unallocated space for filesystems and reads the backup GPT, then lets you put deleted or lost partitions back into the table.", "Scan…", FindLost);
        Tool(grid, "Surface scan (read test)", "Reads every sector and reports unreadable sectors and slow areas. Nothing is written. Use it before trusting an old drive with a move or clone.", "Scan surface…", SurfaceScan, safe: true);
        Tool(grid, "Large FAT32 format", "Formats a partition as FAT32 even above Windows' 32 GiB limit — for consoles, cameras, car stereos and 3D printers that only read FAT32.", "Format…", Fat32);
        Tool(grid, "Secure wipe", "Erases a disk or partition: overwriting for hard drives, TRIM for SSDs, so the old contents cannot be recovered with normal tools.", "Wipe…", Wipe);
        Tool(grid, "Edit a partition table entry", "Change the raw type GUID / type byte, unique GUID, attribute bits, name or boot flag of an entry. For repair work and multi-OS setups.", "Edit entry…", EditEntry);
        Tool(grid, "Restore a partition table backup", "Every dangerous tool saves the table first. Restore one of those backups if an operation went wrong or you deleted the wrong partition.", "Restore table…", RestoreTable);
        Tool(grid, "Resume an interrupted move", "If a move was interrupted (crash, power loss), finish it from the journal. Do this before anything else touches that disk.", "Resume…", ResumeMove);
        Tool(grid, "Backups folder", "Partition-table backups and move journals are stored next to the program (portable) in 'PartitionEditor-Backups'.", "Open folder", (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + Backups.Folder + "\"") { UseShellExecute = true }); }
            catch (Exception ex) { Ask.Error("Could not open", ex.Message); }
        }, safe: true);

        page.Children.Add(Card("Not available yet", "Planned for the dangerous engine, not implemented in this version. Use GParted Live (Linux) for these today:", out var planned, "Callout.Warning"));
        foreach (var s in new[]
                 {
                     "• Creating and checking Linux filesystems (ext4, Btrfs, XFS) — create the partition here with filesystem 'None', then format it from Linux.",
                     "• Filesystem-aware resizing of FAT32, exFAT and Linux filesystems (Windows resizes NTFS and ReFS).",
                     "• Moving the running Windows partition or logical partitions inside an MBR extended partition.",
                 })
            planned.Children.Add(new TextBlock { Text = s, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Margin = new Thickness(0, 2, 0, 0) });
    }

    private sealed class UniformGridWrap : WrapPanel
    {
        public UniformGridWrap() { ItemWidth = 330; }
    }

    private static void Tool(Panel host, string title, string text, string button, RoutedEventHandler click, bool safe = false)
    {
        var card = Card(title, text, out var body);
        card.Margin = new Thickness(0, 0, 12, 12);
        card.MinHeight = 170;
        body.Children.Add(Button(button, text, (s, e) =>
        {
            if (!safe && App.Queue.Items.Count > 0)
            {
                Ask.Error("Pending changes", "Apply or discard the pending changes in Disks & Partitions first. The raw tools change disks directly, which would invalidate them.");
                return;
            }
            click(s, e);
        }, safe ? "Btn.Base" : "Btn.Danger"));
        host.Children.Add(card);
    }

    // ================================================================== pickers

    private static List<DiskModel> LoadDisks()
    {
        try { App.Storage.RescanHost(); return App.Storage.GetDisks(); }
        catch (Exception ex) { Ask.Error("Could not read disks", ex.Message); return []; }
    }

    private static string DiskText(DiskModel d) =>
        $"Disk {d.Number} — {d.FriendlyName} ({Units.Format(d.Size)}, {d.StyleDisplay}){(d.IsProtected ? "  [system — protected]" : "")}";

    private static string PartText(PartModel p) =>
        $"{p.DisplayName} · {p.FileSystemDisplay} · {Units.Format(p.Size)} @ {Units.Format(p.Offset)}";

    private static ComboBox DiskPicker(FormDialog d, string label, string tip, List<DiskModel> disks, Func<DiskModel, bool>? filter = null)
    {
        var list = disks.Where(x => filter?.Invoke(x) ?? true).ToList();
        return d.AddCombo(label, tip, list, list.FirstOrDefault(x => !x.IsProtected), DiskText);
    }

    private static ComboBox PartPicker(FormDialog d, string label, string tip, ComboBox diskBox, bool includeNone = false)
    {
        var cb = d.AddCombo<PartModel?>(label, tip, [], null);
        void Fill()
        {
            cb.Items.Clear();
            var disk = FormDialog.Selected<DiskModel>(diskBox);
            if (includeNone) cb.Items.Add(new ComboBoxItem { Content = "Whole disk", Tag = null });
            if (disk != null)
                foreach (var p in disk.Partitions.Where(p => !p.IsExtended))
                    cb.Items.Add(new ComboBoxItem { Content = PartText(p), Tag = p });
            if (cb.Items.Count > 0) cb.SelectedIndex = 0;
        }
        diskBox.SelectionChanged += (_, _) => Fill();
        Fill();
        return cb;
    }

    private static async void Execute(string title, bool cancellable, Action<IProgress<ToolProgress>, CancellationToken> work)
    {
        ProgressDialog.Run(title, cancellable, (dlg, progress, ct) =>
        {
            T.Log = dlg.AppendLog;
            try { work(progress, ct); }
            finally { T.Log = _ => { }; }
        });
        await RefreshDisks();
    }

    private static ToolPlan? SafePlan(Func<ToolPlan> plan)
    {
        try { return plan(); }
        catch (Exception ex) { Ask.Error("Cannot prepare the operation", ex.Message); return null; }
    }

    // ================================================================== tools

    private static void ConvertStyle(object s, RoutedEventArgs e)
    {
        var disks = LoadDisks();
        var d = new FormDialog("Convert MBR ⇄ GPT", "Pick the disk. It is converted to the other style; partitions stay where they are.", "Next", width: 520);
        var disk = DiskPicker(d, "Disk", "Disks that are not initialized are not listed.", disks, x => x.Style != PartitionStyle.Raw);
        if (d.ShowDialog() != true || FormDialog.Selected<DiskModel>(disk) is not { } dm) return;
        bool toGpt = dm.Style == PartitionStyle.Mbr;
        var plan = SafePlan(() => toGpt ? T.PlanMbrToGpt(dm.Number) : T.PlanGptToMbr(dm.Number));
        if (plan == null || !Ask.DangerousPlan($"Convert disk {dm.Number} to {(toGpt ? "GPT" : "MBR")}", plan, $"CONVERT DISK {dm.Number}")) return;
        Execute("Converting partition table", false, (_, _) => { if (toGpt) T.MbrToGpt(dm.Number); else T.GptToMbr(dm.Number); });
    }

    private static void Move(object s, RoutedEventArgs e)
    {
        var disks = LoadDisks();
        var d = new FormDialog("Move a partition", "Choose a partition and its new start position. It can move into free space directly before or after it.", "Next", width: 520);
        var disk = DiskPicker(d, "Disk", "The disk holding the partition.", disks, x => x.Style != PartitionStyle.Raw);
        var part = PartPicker(d, "Partition", "The partition to move. Its contents move with it.", disk);
        var range = d.AddMuted("");
        var pos = d.AddText("New start (MiB from the start of the disk)", "Where the partition will begin. Keep it a whole number of MiB for correct alignment.", "");
        void Update()
        {
            var dm = FormDialog.Selected<DiskModel>(disk);
            var p = FormDialog.Selected<PartModel>(part);
            if (dm == null || p == null) { range.Text = ""; return; }
            long lo = dm.Partitions.Where(x => x != p && !x.IsExtended && x.End <= p.Offset).Select(x => x.End).DefaultIfEmpty(dm.UsableStart).Max();
            long hi = dm.Partitions.Where(x => x != p && !x.IsExtended && x.Offset >= p.End).Select(x => x.Offset).DefaultIfEmpty(dm.UsableEnd).Min();
            lo = Units.AlignUp(lo, Units.MiB);
            long maxStart = Units.AlignDown(hi - p.Size, Units.MiB);
            range.Text = maxStart >= lo
                ? $"Currently at {p.Offset / (double)Units.MiB:0.###} MiB. It can start anywhere from {lo / Units.MiB} MiB to {maxStart / Units.MiB} MiB."
                : "There is no free space next to this partition.";
            pos.Text = (maxStart > p.Offset ? maxStart : lo) / Units.MiB + "";
        }
        disk.SelectionChanged += (_, _) => Update();
        part.SelectionChanged += (_, _) => Update();
        Update();
        d.Validate = () => long.TryParse(pos.Text, out _) ? null : "Enter a whole number of MiB.";
        if (d.ShowDialog() != true) return;
        var dm2 = FormDialog.Selected<DiskModel>(disk)!;
        var p2 = FormDialog.Selected<PartModel>(part)!;
        long newOff = long.Parse(pos.Text) * Units.MiB;
        var plan = SafePlan(() => T.PlanMove(dm2.Number, p2.Offset, newOff));
        if (plan == null || !Ask.DangerousPlan($"Move {p2.DisplayName}", plan, "MOVE")) return;
        Execute("Moving partition — do not interrupt", false, (prog, _) => T.Move(dm2.Number, p2.Offset, newOff, prog));
    }

    private static void CopyPartition(object s, RoutedEventArgs e)
    {
        var disks = LoadDisks();
        var d = new FormDialog("Copy a partition", "Copies a partition into unallocated space.", "Next", width: 520);
        var sdisk = DiskPicker(d, "Source disk", "Disk holding the partition to copy.", disks, x => x.Style != PartitionStyle.Raw);
        var spart = PartPicker(d, "Source partition", "It is locked (unavailable to other programs) while being copied.", sdisk);
        var ddisk = DiskPicker(d, "Destination disk", "Where the copy goes. Must have enough unallocated space.", disks, x => x.Style != PartitionStyle.Raw && !x.IsProtected);
        var free = d.AddCombo<FreeRegion?>("Destination free space", "The unallocated region the copy is placed at the start of.", [], null);
        void Fill()
        {
            free.Items.Clear();
            var dm = FormDialog.Selected<DiskModel>(ddisk);
            var p = FormDialog.Selected<PartModel>(spart);
            if (dm == null) return;
            foreach (var r in dm.FreeRegions().Where(r => !r.InsideExtended))
                free.Items.Add(new ComboBoxItem
                {
                    Content = $"{Units.Format(r.Size)} free at {Units.Format(r.Offset)}" + (p != null && r.Size < p.Size ? "  (too small)" : ""),
                    Tag = r, IsEnabled = p == null || r.Size >= p.Size,
                });
            free.SelectedItem = free.Items.Cast<ComboBoxItem>().FirstOrDefault(i => i.IsEnabled);
        }
        ddisk.SelectionChanged += (_, _) => Fill();
        spart.SelectionChanged += (_, _) => Fill();
        Fill();
        d.Validate = () => FormDialog.Selected<FreeRegion>(free) == null ? "Choose a free region large enough." : null;
        if (d.ShowDialog() != true) return;
        var sd = FormDialog.Selected<DiskModel>(sdisk)!;
        var sp = FormDialog.Selected<PartModel>(spart)!;
        var dd = FormDialog.Selected<DiskModel>(ddisk)!;
        var fr = FormDialog.Selected<FreeRegion>(free)!;
        var plan = SafePlan(() => T.PlanClonePartition(sd.Number, sp.Offset, dd.Number, fr.Offset));
        if (plan == null || !Ask.DangerousPlan("Copy partition", plan, "COPY")) return;
        Execute("Copying partition", true, (prog, ct) => T.ClonePartition(sd.Number, sp.Offset, dd.Number, fr.Offset, prog, ct));
    }

    private static void CloneDisk(object s, RoutedEventArgs e)
    {
        var disks = LoadDisks();
        var d = new FormDialog("Clone a whole disk", "Everything on the destination disk will be replaced by a copy of the source.", "Next", width: 520);
        var src = DiskPicker(d, "Source disk", "The disk to copy. It is locked during the copy.", disks, x => x.Style != PartitionStyle.Raw);
        var dst = DiskPicker(d, "Destination disk (will be overwritten)", "The disk that receives the copy. Must be at least as large as the used part of the source.", disks, x => !x.IsProtected);
        var ids = d.AddCheck("Give the copy new disk and partition identifiers (recommended)",
            "Keeps both disks usable at the same time. Untick only if the copy will replace the original in another PC and something depends on the exact IDs.", true);
        if (d.ShowDialog() != true) return;
        var sd = FormDialog.Selected<DiskModel>(src)!;
        var dd = FormDialog.Selected<DiskModel>(dst)!;
        var plan = SafePlan(() => T.PlanCloneDisk(sd.Number, dd.Number));
        if (plan == null || !Ask.DangerousPlan($"Clone disk {sd.Number} → disk {dd.Number}", plan, $"OVERWRITE DISK {dd.Number}")) return;
        bool newIds = ids.IsChecked == true;
        Execute("Cloning disk", true, (prog, ct) => T.CloneDisk(sd.Number, dd.Number, newIds, prog, ct));
    }

    private static void ImageBackup(object s, RoutedEventArgs e)
    {
        var disks = LoadDisks();
        var d = new FormDialog("Back up to an image file", "Creates a sector-by-sector image plus a .json file holding its size and SHA-256 checksum. Keep both files together.", "Create image", width: 520);
        var disk = DiskPicker(d, "Disk", "Disk to read from.", disks);
        var part = PartPicker(d, "What to image", "A single partition or the whole disk.", disk, includeNone: true);
        var file = d.AddText("Image file", "Where to save the image. It must NOT be on the disk being imaged.", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "backup.img"));
        d.AddElement(Button("Browse…", "Choose where to save.", (_, _) =>
        {
            var sfd = new SaveFileDialog { Filter = "Raw image|*.img|All files|*.*", FileName = Path.GetFileName(file.Text) };
            if (sfd.ShowDialog() == true) file.Text = sfd.FileName;
        }));
        var gz = d.AddCheck("Compress (.img.gz)", "Empty space and repetitive data shrink a lot. Restoring decompresses on the fly. Untick for a plain .img other tools can open directly.", true);
        var compact = d.AddCheck("Skip unused space (NTFS partitions)", "Clusters the filesystem marks as free are stored as zeros, so a mostly empty partition gives a tiny image. Deleted files in free space are not kept — untick for forensic copies.", true);
        var live = d.AddCheck("Allow a live copy if the volume cannot be locked", "Normally the volume is locked so it cannot change while being read. A live copy of a volume in use may be inconsistent.", false);
        d.Validate = () =>
        {
            var dm = FormDialog.Selected<DiskModel>(disk);
            if (dm == null) return "Choose a disk.";
            var root = Path.GetPathRoot(Path.GetFullPath(file.Text))?.TrimEnd('\\').ToUpperInvariant();
            if (dm.Partitions.Any(p => p.DriveLetter is { } l && root == l + ":")) return "The image cannot be saved on the disk being imaged.";
            return null;
        };
        if (d.ShowDialog() != true) return;
        var dm2 = FormDialog.Selected<DiskModel>(disk)!;
        var p = FormDialog.Selected<PartModel>(part);
        string f = file.Text;
        bool allowLive = live.IsChecked == true;
        var opts = new ImageOptions(gz.IsChecked == true, compact.IsChecked == true);
        Execute("Creating image", true, (prog, ct) => T.ImageToFile(new(dm2.Number, p?.Offset), f, allowLive, prog, ct, opts));
    }

    private static void ImageRestore(object s, RoutedEventArgs e)
    {
        var disks = LoadDisks();
        var d = new FormDialog("Restore an image file", "Overwrites the target with the image's contents.", "Next", width: 520);
        var file = ImagePicker(d, "Image file", "An image created by this tool (.img or .img.gz), or any raw dd-style image.");
        var disk = DiskPicker(d, "Target disk", "The disk to write to.", disks, x => !x.IsProtected);
        var part = PartPicker(d, "Target", "Restore into one partition (image of a partition) or over the whole disk (image of a disk).", disk, includeNone: true);
        var verify = d.AddCheck("Verify the checksum before writing", "Reads the whole image once first. If it is damaged, nothing is written. Needs the .json file next to the image.", true);
        if (d.ShowDialog() != true) return;
        var dm = FormDialog.Selected<DiskModel>(disk)!;
        var p = FormDialog.Selected<PartModel>(part);
        string f = file.Text;
        bool v = verify.IsChecked == true;
        var plan = SafePlan(() => T.PlanImageRestore(f, new(dm.Number, p?.Offset)));
        if (plan == null || !Ask.DangerousPlan("Restore image", plan, $"OVERWRITE DISK {dm.Number}")) return;
        Execute("Restoring image", true, (prog, ct) => T.ImageFromFile(f, new(dm.Number, p?.Offset), prog, ct, v));
    }

    private static TextBox ImagePicker(FormDialog d, string label, string tip, string filter = "Images|*.img;*.img.gz;*.gz;*.raw;*.dd;*.bin;*.iso|All files|*.*")
    {
        var file = d.AddText(label, tip, "");
        d.AddElement(Button("Browse…", "Choose the file.", (_, _) =>
        {
            var ofd = new OpenFileDialog { Filter = filter };
            if (ofd.ShowDialog() == true) file.Text = ofd.FileName;
        }));
        return file;
    }

    private static void VerifyImage(object s, RoutedEventArgs e)
    {
        var d = new FormDialog("Verify an image file", "Reads the whole image and compares its SHA-256 with the value recorded in the .json file when the image was created.", "Verify", width: 520);
        var file = ImagePicker(d, "Image file", "The .img or .img.gz file. Its .json file must be next to it.");
        d.Validate = () => File.Exists(file.Text) ? null : "Choose an existing image file.";
        if (d.ShowDialog() != true) return;
        string f = file.Text;
        ProgressDialog.Run("Verifying image", true, (dlg, prog, ct) =>
        {
            if (ImageFile.ReadMeta(f) == null) throw new InvalidOperationException("There is no .json file next to this image, so there is nothing to compare with. Images made by Partition Editor 1.0 or other tools have none.");
            var (ok, actual, expected) = ImageFile.Verify(f, prog, ct);
            dlg.AppendLog("Recorded: " + expected);
            dlg.AppendLog("Actual:   " + actual);
            if (!ok) throw new InvalidDataException("The image is damaged or incomplete. Do not restore it; make a new backup.");
            dlg.AppendLog("The image is intact.");
        });
    }

    private static void WriteUsb(object s, RoutedEventArgs e)
    {
        var disks = LoadDisks();
        var d = new FormDialog("Write an image to a USB stick", "Everything on the stick is replaced. The image's partition layout is written as-is, so the stick looks exactly like the image afterwards.", "Next", width: 540);
        var file = ImagePicker(d, "Image or ISO", "A .img/.img.gz disk image, or a hybrid .iso (most Linux distributions). Windows installation ISOs are not hybrid — use Microsoft's Media Creation Tool for those.");
        bool IsUsb(DiskModel x) => x.IsRemovable || x.BusType is "USB" or "SD" or "MMC";
        var any = d.AddCheck("Allow a non-removable target", "Only removable disks (USB, SD/MMC) are listed by default, to protect internal drives. Tick and reopen to list every disk.", false);
        var disk = DiskPicker(d, "Target stick or card (will be overwritten)", "Unplug other sticks first so you cannot pick the wrong one.", disks, x => !x.IsProtected);
        void Filter()
        {
            foreach (ComboBoxItem ci in disk.Items)
                if (ci.Tag is DiskModel dm) ci.IsEnabled = any.IsChecked == true || IsUsb(dm);
            if (disk.SelectedItem is ComboBoxItem { IsEnabled: false }) disk.SelectedItem = disk.Items.Cast<ComboBoxItem>().FirstOrDefault(i => i.IsEnabled);
        }
        any.Checked += (_, _) => Filter();
        any.Unchecked += (_, _) => Filter();
        Filter();
        var verify = d.AddCheck("Read back and verify after writing", "Catches faulty and counterfeit sticks (ones that report more space than they have).", true);
        d.Validate = () => !File.Exists(file.Text) ? "Choose an existing image file." : FormDialog.Selected<DiskModel>(disk) == null ? "Plug in a USB stick or memory card." : null;
        if (d.ShowDialog() != true) return;
        var target = FormDialog.Selected<DiskModel>(disk)!;
        string f = file.Text;
        bool allow = any.IsChecked == true, v = verify.IsChecked == true;
        var plan = SafePlan(() => T.PlanWriteImageToDisk(f, target.Number, allow));
        if (plan == null || !Ask.DangerousPlan($"Write image to disk {target.Number}", plan, $"OVERWRITE DISK {target.Number}")) return;
        Execute("Writing image", true, (prog, ct) => T.WriteImageToDisk(f, target.Number, allow, v, prog, ct));
    }

    private static void FindLost(object s, RoutedEventArgs e)
    {
        var disks = LoadDisks();
        var pick = new FormDialog("Find lost partitions", "Scans the unallocated space of a disk for filesystems, and reads the GPT backup at the end of the disk. Scanning only reads.", "Scan", width: 520);
        var disk = DiskPicker(pick, "Disk", "Pick the disk whose partitions disappeared. Do not write anything to it before recovering.", disks, x => !x.IsProtected);
        if (pick.ShowDialog() != true || FormDialog.Selected<DiskModel>(disk) is not { } dm) return;

        List<FoundPartition> found = [];
        if (!ProgressDialog.Run("Scanning for lost partitions", true, (dlg, prog, ct) =>
            {
                T.Log = dlg.AppendLog;
                try { found = T.ScanLostPartitions(dm.Number, prog, ct); }
                finally { T.Log = _ => { }; }
            })) return;
        if (found.Count == 0) { Ask.Info("Nothing found", "No filesystems or table entries were found in the unallocated space of this disk."); return; }

        var d = new FormDialog("Recover partitions", "Tick what to put back into the partition table. Entries that overlap each other are alternatives — pick one.", "Next", width: 620);
        var checks = found.Select(f => (f, d.AddCheck(f.Display, $"Starts at byte {f.Offset}, {f.Length} bytes. Found via {f.Source}.", true))).ToList();
        RadioButton? gpt = null;
        if (dm.Style == PartitionStyle.Raw)
        {
            d.AddSection("The disk has no partition table");
            gpt = d.AddRadio("Create GPT (recommended unless the disk was MBR)", "Use GPT if any entry came from a GPT, or for disks above 2 TiB.", "style", found.Any(f => f.GptType != null) || dm.Size > 2 * Units.TiB);
            d.AddRadio("Create MBR", "For disks that were MBR (older PCs, cameras, most USB sticks).", "style", !(gpt.IsChecked ?? false));
        }
        if (d.ShowDialog() != true) return;
        var sel = checks.Where(c => c.Item2.IsChecked == true).Select(c => c.f).ToList();
        var style = gpt?.IsChecked == true ? PartitionStyle.Gpt : PartitionStyle.Mbr;
        var plan = SafePlan(() => T.PlanRecover(dm.Number, sel, style));
        if (plan == null || !Ask.DangerousPlan("Recover partitions", plan, "RECOVER")) return;
        Execute("Recovering partitions", false, (_, _) => T.Recover(dm.Number, sel, style));
    }

    private static void SurfaceScan(object s, RoutedEventArgs e)
    {
        var disks = LoadDisks();
        var d = new FormDialog("Surface scan", "Reads every sector of the target. Nothing is written; you can keep working, but the scan is slower while the disk is busy.", "Start scan", width: 520);
        var disk = DiskPicker(d, "Disk", "The disk to test. The system disk can be scanned too.", disks);
        var part = PartPicker(d, "What to scan", "The whole disk, or one partition (faster).", disk, includeNone: true);
        if (d.ShowDialog() != true) return;
        var dm = FormDialog.Selected<DiskModel>(disk)!;
        var p = FormDialog.Selected<PartModel>(part);
        ProgressDialog.Run("Surface scan", true, (dlg, prog, ct) =>
        {
            T.Log = dlg.AppendLog;
            try
            {
                var r = T.SurfaceScan(new(dm.Number, p?.Offset), prog, ct);
                if (r.BadSectors.Count > 0) throw new IOException($"{r.BadSectors.Count} unreadable sector(s) found. Back up this drive now.");
            }
            finally { T.Log = _ => { }; }
        });
    }

    private static void Fat32(object s, RoutedEventArgs e)
    {
        var disks = LoadDisks();
        var d = new FormDialog("Large FAT32 format", "Formats an existing partition as FAT32 with no 32 GiB limit. Create the partition first (filesystem 'None' is fine).", "Next", width: 520);
        var disk = DiskPicker(d, "Disk", "", disks, x => x.Style != PartitionStyle.Raw && !x.IsProtected);
        var part = PartPicker(d, "Partition", "Everything on it will be erased.", disk);
        var label = d.AddText("Label", "Up to 11 characters; stored in upper case.", "FAT32");
        var cl = d.AddCombo("Cluster size", "Default: 32 KiB above 32 GiB, smaller below. Devices sometimes require a specific size — check their manual.",
            new[] { 0, 4096, 8192, 16384, 32768, 65536 }, 0, c => c == 0 ? "Default" : Units.Format(c));
        d.Validate = () => label.Text.Length > 11 ? "Labels are at most 11 characters." : null;
        if (d.ShowDialog() != true) return;
        var dm = FormDialog.Selected<DiskModel>(disk)!;
        var p = FormDialog.Selected<PartModel>(part)!;
        int cluster = FormDialog.Selected<int>(cl);
        string lbl = label.Text;
        var plan = SafePlan(() => T.PlanFat32(dm.Number, p.Offset));
        if (plan == null || !Ask.DangerousPlan($"Format {p.DisplayName} as FAT32", plan, "FORMAT")) return;
        Execute("Formatting FAT32", false, (prog, _) => T.FormatFat32(dm.Number, p.Offset, lbl, cluster, prog));
    }

    private static void Wipe(object s, RoutedEventArgs e)
    {
        var disks = LoadDisks();
        var d = new FormDialog("Secure wipe", "Overwrites every sector of the target.", "Next", danger: true, width: 520);
        var disk = DiskPicker(d, "Disk", "The disk to wipe (or that holds the partition to wipe).", disks, x => !x.IsProtected);
        var part = PartPicker(d, "Target", "Wipe a single partition or the entire disk including its partition table.", disk, includeNone: true);
        var method = d.AddCombo("Method", "Hard drives: one overwrite pass is enough; three passes only satisfy old policies. SSDs: use TRIM — overwriting cannot reach the flash cells the drive keeps in reserve and only wears it.",
            new[] { DangerousTools.WipeMethod.Zero, DangerousTools.WipeMethod.Random, DangerousTools.WipeMethod.ThreePass, DangerousTools.WipeMethod.Trim }, DangerousTools.WipeMethod.Zero,
            m => m switch
            {
                DangerousTools.WipeMethod.Zero => "1 pass, zeros (hard drives)",
                DangerousTools.WipeMethod.Random => "1 pass, random data",
                DangerousTools.WipeMethod.ThreePass => "3 passes: zeros, random, zeros",
                _ => "SSD: TRIM (seconds, no wear)",
            });
        void PickDefault()
        {
            var dm = FormDialog.Selected<DiskModel>(disk);
            var want = dm != null && (dm.MediaType == "SSD" || dm.BusType == "NVMe") ? DangerousTools.WipeMethod.Trim : DangerousTools.WipeMethod.Zero;
            foreach (ComboBoxItem ci in method.Items) if (ci.Tag is DangerousTools.WipeMethod wm && wm == want) method.SelectedItem = ci;
        }
        disk.SelectionChanged += (_, _) => PickDefault();
        PickDefault();
        if (d.ShowDialog() != true) return;
        var dm = FormDialog.Selected<DiskModel>(disk)!;
        var p = FormDialog.Selected<PartModel>(part);
        var m = FormDialog.Selected<DangerousTools.WipeMethod>(method);
        var plan = SafePlan(() => T.PlanWipe(new(dm.Number, p?.Offset), m));
        if (plan == null || !Ask.DangerousPlan("Secure wipe", plan, $"WIPE DISK {dm.Number}")) return;
        Execute("Wiping", true, (prog, ct) => T.Wipe(new(dm.Number, p?.Offset), m, prog, ct));
    }

    private static void EditEntry(object s, RoutedEventArgs e)
    {
        var disks = LoadDisks();
        var pick = new FormDialog("Edit a partition table entry", "Choose the entry to edit.", "Next", width: 520);
        var disk = DiskPicker(pick, "Disk", "", disks, x => x.Style != PartitionStyle.Raw);
        var part = PartPicker(pick, "Partition", "", disk);
        if (pick.ShowDialog() != true) return;
        var dm = FormDialog.Selected<DiskModel>(disk)!;
        var p = FormDialog.Selected<PartModel>(part)!;
        LayoutEntry entry;
        DriveLayout layout;
        try
        {
            layout = T.ReadLayout(dm.Number);
            entry = layout.Used.First(x => x.StartingOffset == p.Offset).Clone();
        }
        catch (Exception ex) { Ask.Error("Cannot read the partition table", ex.Message); return; }

        var d = new FormDialog($"Edit entry — {p.DisplayName}", $"Start {Units.Format(entry.StartingOffset)}, length {Units.Format(entry.Length)}. Position and size are not editable here.", "Next", width: 540);
        TextBox? typeBox = null, idBox = null, attrBox = null, nameBox = null, byteBox = null;
        CheckBox? boot = null;
        if (layout.Style == 1)
        {
            var known = d.AddCombo<GptTypeInfo?>("Known types", "Pick a type to fill in its GUID below.", [null, .. PartitionTypes.Gpt], null, t => t?.Name ?? "(choose…)");
            typeBox = d.AddText("Type GUID", "Partition type GUID. Defines what the partition is for.", entry.GptType.ToString());
            known.SelectionChanged += (_, _) => { if (FormDialog.Selected<GptTypeInfo>(known) is { } t) typeBox.Text = t.Id.ToString(); };
            idBox = d.AddText("Unique partition GUID", "Identifies this partition. Boot loaders and Windows (volume GUID) may reference it — changing it can break boot entries.", entry.GptId.ToString());
            attrBox = d.AddText("Attributes (hex)", "Bit 0 = required by platform, bit 60 = read-only, 61 = shadow copy, 62 = hidden, 63 = no drive letter.", "0x" + entry.GptAttributes.ToString("X16"));
            nameBox = d.AddText("Name", "Partition name (up to 36 characters). Shown by Linux tools; Windows mostly ignores it.", entry.GptName);
        }
        else
        {
            byteBox = d.AddText("Type byte (hex)", "MBR partition type, e.g. 07 (NTFS/exFAT), 0C (FAT32), 83 (Linux), 27 (recovery).", entry.MbrType.ToString("X2"));
            boot = d.AddCheck("Boot indicator (active)", "Marks the partition the BIOS boots from. Only one per disk; others are cleared.", entry.BootIndicator);
        }
        d.Validate = () =>
        {
            try
            {
                if (layout.Style == 1)
                {
                    entry.GptType = Guid.Parse(typeBox!.Text.Trim());
                    entry.GptId = Guid.Parse(idBox!.Text.Trim());
                    entry.GptAttributes = ulong.Parse(attrBox!.Text.Trim().Replace("0x", "", StringComparison.OrdinalIgnoreCase), NumberStyles.HexNumber);
                    if (nameBox!.Text.Length > 36) return "Names are at most 36 characters.";
                    entry.GptName = nameBox.Text;
                }
                else
                {
                    entry.MbrType = byte.Parse(byteBox!.Text.Trim().Replace("0x", "", StringComparison.OrdinalIgnoreCase), NumberStyles.HexNumber);
                    if (entry.MbrType == 0) return "Type 00 means 'empty' — delete the partition instead.";
                    entry.BootIndicator = boot!.IsChecked == true;
                }
                return null;
            }
            catch (FormatException) { return "A GUID or hex value is not valid."; }
            catch (OverflowException) { return "A hex value is too large."; }
        };
        if (d.ShowDialog() != true) return;
        var plan = SafePlan(() => T.PlanEditEntry(dm.Number, p.Offset));
        if (plan == null || !Ask.DangerousPlan("Write partition table entry", plan, "EDIT")) return;
        Execute("Writing entry", false, (_, _) => T.WriteEntry(dm.Number, p.Offset, entry));
    }

    private static void RestoreTable(object s, RoutedEventArgs e)
    {
        var backups = Backups.ListTables();
        if (backups.Count == 0) { Ask.Info("No backups", "No partition table backups exist yet. They are created automatically before every dangerous operation."); return; }
        var disks = LoadDisks();
        var d = new FormDialog("Restore a partition table backup", "Writes a saved partition table back. Data inside partitions is not touched — this only restores where partitions are.", "Next", width: 600);
        var bk = d.AddCombo("Backup", "Newest first. The reason shows what operation it was taken before.", backups, backups[0], b => b.Display);
        var disk = DiskPicker(d, "Write to disk", "Usually the disk the backup came from. Disk numbers can change between restarts — check the name and size.", disks, x => !x.IsProtected);
        bk.SelectionChanged += (_, _) =>
        {
            var b = FormDialog.Selected<TableBackup>(bk);
            foreach (ComboBoxItem ci in disk.Items) if (ci.Tag is DiskModel dm && dm.Number == b?.DiskNumber) disk.SelectedItem = ci;
        };
        foreach (ComboBoxItem ci in disk.Items) if (ci.Tag is DiskModel dm && dm.Number == backups[0].DiskNumber) disk.SelectedItem = ci;
        if (d.ShowDialog() != true) return;
        var b = FormDialog.Selected<TableBackup>(bk)!;
        var target = FormDialog.Selected<DiskModel>(disk)!;
        var plan = SafePlan(() => T.PlanRestoreTable(b, target.Number));
        if (plan == null || !Ask.DangerousPlan("Restore partition table", plan, $"RESTORE DISK {target.Number}")) return;
        Execute("Restoring partition table", false, (_, _) => T.RestoreTable(b, target.Number));
    }

    private static void ResumeMove(object s, RoutedEventArgs e)
    {
        var journals = Backups.ListJournals();
        if (journals.Count == 0) { Ask.Info("Nothing to resume", "There are no interrupted moves."); return; }
        var d = new FormDialog("Resume an interrupted move", "Finishes copying from where the move stopped, then updates the partition table.", "Next", width: 600);
        var j = d.AddCombo("Interrupted move", "", journals, journals[0], x => x.Display);
        if (d.ShowDialog() != true) return;
        var jr = FormDialog.Selected<MoveJournal>(j)!;
        var plan = new ToolPlan();
        plan.Warnings.Add("Make sure the disk is the same one (same disk number, nothing changed on it since the interruption).");
        plan.Steps.Add($"Continue copying from chunk {jr.ChunksDone} of {jr.TotalChunks}.");
        plan.Steps.Add("Update the boot sector and the partition table entry.");
        if (!Ask.DangerousPlan("Resume move", plan, "RESUME")) return;
        Execute("Resuming move — do not interrupt", false, (prog, _) => T.ResumeMove(jr, prog));
    }
}
