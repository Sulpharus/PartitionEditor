using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PartitionEditor.Core;
using PartitionEditor.Raw;
using static PartitionEditor.Ui.ViewKit;

namespace PartitionEditor.Ui;

public sealed class VirtualDisksView : UserControl
{
    private readonly StackPanel _attached;

    public VirtualDisksView()
    {
        var page = Page("Virtual Disks", "A VHD or VHDX file behaves exactly like a physical disk once attached. Practise every operation here before touching a real drive.", out var scroller);
        Content = scroller;

        page.Children.Add(Callout("Tip: create a small VHDX, attach it, and try the whole workflow — including Dangerous Tools — on it. " +
                                  "If something goes wrong you only lose a test file. Attached virtual disks stay attached until you detach them or restart Windows.", "Callout.Info"));

        // ---- create
        page.Children.Add(Card("Create a virtual disk", "Creates a new, empty virtual disk file.", out var create));
        create.Children.Add(Label("File", "Where the .vhdx/.vhd file is stored. A dynamic file starts small and grows as data is written."));
        var path = new TextBox { Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PracticeDisk.vhdx") };
        create.Children.Add(Row(path, Button("Browse…", "Choose where to save the file.", (_, _) =>
        {
            var d = new SaveFileDialog { Filter = "VHDX (recommended)|*.vhdx|VHD (legacy, max 2 TiB)|*.vhd", FileName = Path.GetFileName(path.Text) };
            if (d.ShowDialog() == true) path.Text = d.FileName;
        })));
        create.Children.Add(Label("Size", "Maximum size of the virtual disk, e.g. 4 GiB or 100 GiB."));
        var size = new TextBox { Text = "4 GiB" };
        create.Children.Add(size);
        create.Children.Add(Label("Allocation", "Dynamic: file grows as needed (fast to create, saves space). Fixed: the whole size is written up front (slower to create, slightly faster, no surprises when the host drive fills up)."));
        var alloc = new ComboBox();
        alloc.Items.Add("Dynamic (grows as needed)");
        alloc.Items.Add("Fixed size (allocated now)");
        alloc.SelectedIndex = 0;
        create.Children.Add(alloc);
        create.Children.Add(Label("Logical sector size (VHDX only)", "512 bytes emulates most drives. 4096 bytes (4Kn) emulates native 4K drives — useful for testing how tools cope with 4K sectors."));
        var sector = new ComboBox();
        sector.Items.Add("512 bytes (standard)");
        sector.Items.Add("4096 bytes (4K native)");
        sector.SelectedIndex = 0;
        create.Children.Add(sector);
        var attachAfter = new CheckBox { Content = "Attach after creating", IsChecked = true, ToolTip = "Make the new disk appear in Disks & Partitions right away." };
        create.Children.Add(attachAfter);
        create.Children.Add(Button("Create", "Create the virtual disk file.", async (_, _) =>
        {
            if (!Units.TryParse(size.Text, out long bytes) || bytes < 3 * Units.MiB) { Ask.Error("Invalid size", "Enter a size like 4 GiB (at least 3 MiB)."); return; }
            var file = path.Text.Trim();
            if (File.Exists(file)) { Ask.Error("File exists", "Choose a file name that does not exist yet."); return; }
            if (!file.EndsWith(".vhdx", StringComparison.OrdinalIgnoreCase) && !file.EndsWith(".vhd", StringComparison.OrdinalIgnoreCase)) { Ask.Error("Invalid file", "The file must end in .vhdx or .vhd."); return; }
            bool fixedSize = alloc.SelectedIndex == 1;
            int ss = sector.SelectedIndex == 1 ? 4096 : 512;
            bool attach = attachAfter.IsChecked == true;
            int disk = -1;
            bool ok = ProgressDialog.Run("Creating virtual disk", false, (dlg, _, _) =>
            {
                dlg.AppendLog($"Creating {file} ({Units.Format(bytes)}, {(fixedSize ? "fixed" : "dynamic")}, {ss}-byte sectors)…");
                VirtualDisk.Create(file, Units.AlignUp(bytes, Units.MiB), fixedSize, ss);
                if (attach)
                {
                    disk = VirtualDisk.Attach(file, false);
                    dlg.AppendLog($"Attached as disk {disk}.");
                }
            });
            if (ok) { await RefreshDisks(); RefreshAttached(); }
        }, "Btn.Primary"));

        // ---- attach
        page.Children.Add(Card("Attach an existing file", "Mounts a .vhdx, .vhd or .iso file as a disk.", out var attachCard));
        var apath = new TextBox();
        attachCard.Children.Add(Row(apath, Button("Browse…", "Choose a virtual disk or ISO file.", (_, _) =>
        {
            var d = new OpenFileDialog { Filter = "Virtual disks and ISOs|*.vhdx;*.vhd;*.iso|All files|*.*" };
            if (d.ShowDialog() == true) apath.Text = d.FileName;
        })));
        var ro = new CheckBox { Content = "Read-only", ToolTip = "Attach without allowing any writes. ISO files are always read-only." };
        attachCard.Children.Add(ro);
        attachCard.Children.Add(Button("Attach", "Attach the file as a disk.", async (_, _) =>
        {
            var file = apath.Text.Trim();
            if (!File.Exists(file)) { Ask.Error("File not found", "Choose an existing file."); return; }
            bool readOnly = ro.IsChecked == true || file.EndsWith(".iso", StringComparison.OrdinalIgnoreCase);
            if (ProgressDialog.Run("Attaching", false, (dlg, _, _) => dlg.AppendLog($"Attached as disk {VirtualDisk.Attach(file, readOnly)}.")))
            { await RefreshDisks(); RefreshAttached(); }
        }, "Btn.Primary"));

        // ---- attached list
        page.Children.Add(Card("Attached virtual disks", "Detaching makes the disk disappear; the file and its contents stay.", out _attached));
        RefreshAttached();
    }

    private async void RefreshAttached()
    {
        while (_attached.Children.Count > 2) _attached.Children.RemoveAt(2);
        List<DiskModel> disks;
        try { disks = await Task.Run(() => App.Storage.GetDisks().Where(d => d.IsVirtual).ToList()); }
        catch (Exception ex) { _attached.Children.Add(new TextBlock { Text = ex.Message }); return; }
        if (disks.Count == 0)
            _attached.Children.Add(new TextBlock { Text = "No virtual disks are attached.", Style = Res<Style>("T.Muted") });
        foreach (var d in disks)
        {
            var file = d.Location ?? "";
            var text = new TextBlock { Text = $"Disk {d.Number} · {Units.Format(d.Size)} · {d.StyleDisplay}\n{file}", TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            var detach = Button("Detach", "Detach this virtual disk. Close any open files on it first.", async (_, _) =>
            {
                if (App.Queue.Items.Any(o => o.DiskNumber == d.Number)) { Ask.Error("Pending changes", "Apply or discard the pending changes for this disk first."); return; }
                if (!File.Exists(file)) { Ask.Error("Cannot detach", "Windows did not report the file path for this disk. Detach it from Disk Management instead."); return; }
                if (ProgressDialog.Run("Detaching", false, (_, _, _) => VirtualDisk.Detach(file))) { await RefreshDisks(); RefreshAttached(); }
            });
            _attached.Children.Add(new Border
            {
                BorderBrush = Res<System.Windows.Media.Brush>("B.Border"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 8, 0, 4),
                Child = Row(text, detach),
            });
        }
        _attached.Children.Add(Button("Refresh list", "Re-read attached virtual disks.", (_, _) => RefreshAttached()));
    }
}
