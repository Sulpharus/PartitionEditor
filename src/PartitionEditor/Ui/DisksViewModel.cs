using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PartitionEditor.Core;

namespace PartitionEditor.Ui;

public sealed partial class DisksViewModel : ObservableObject
{
    private List<DiskModel> _real = [];

    public ObservableCollection<DiskModel> Disks { get; } = [];
    public ObservableCollection<MapSegment> Segments { get; } = [];
    public ObservableCollection<PartModel> ExtendedContainers { get; } = [];
    public ObservableCollection<PendingOperation> Pending => App.Queue.Items;

    [ObservableProperty] private DiskModel? _selectedDisk;      // real disk (list selection)
    [ObservableProperty] private DiskModel? _previewDisk;       // after pending operations
    [ObservableProperty] private MapSegment? _selectedSegment;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _busyText = "";
    [ObservableProperty] private string _statusText = "";

    public DisksViewModel()
    {
        App.Queue.Changed += () => Application.Current.Dispatcher.Invoke(OnQueueChanged);
    }

    public bool HasPending => Pending.Count > 0;
    public string ApplyText => Pending.Count == 0 ? "Apply" : $"Apply {Pending.Count} change{(Pending.Count == 1 ? "" : "s")}";

    private void OnQueueChanged()
    {
        OnPropertyChanged(nameof(HasPending));
        OnPropertyChanged(nameof(ApplyText));
        RebuildPreview();
        NotifyCommands();
    }

    // ------------------------------------------------------------------ loading

    [RelayCommand]
    public async Task RefreshAsync()
    {
        IsBusy = true;
        BusyText = "Reading disks…";
        try
        {
            var disks = await Task.Run(() =>
            {
                App.Storage.RescanHost();
                return App.Storage.GetDisks();
            });
            _real = disks;
            App.Queue.SetRealDisks(disks);
            int? keep = SelectedDisk?.Number;
            Disks.Clear();
            foreach (var d in disks) Disks.Add(d);
            SelectedDisk = Disks.FirstOrDefault(d => d.Number == keep) ?? Disks.FirstOrDefault(d => !d.IsProtected) ?? Disks.FirstOrDefault();
            var invalid = App.Queue.Validate();
            StatusText = invalid == null ? $"{disks.Count} disk(s) · refreshed {DateTime.Now:HH:mm:ss}" : "Some pending changes no longer fit the disks: " + invalid;
        }
        catch (Exception ex)
        {
            StatusText = "Could not read disks: " + ex.Message;
            Ask.Error("Could not read disks", ex.Message + "\n\nPartition Editor needs to run as administrator.");
        }
        finally { IsBusy = false; }
    }

    partial void OnSelectedDiskChanged(DiskModel? value) => RebuildPreview();

    private void RebuildPreview()
    {
        long? keepOffset = SelectedSegment?.Offset;
        Segments.Clear();
        ExtendedContainers.Clear();
        if (SelectedDisk == null) { PreviewDisk = null; return; }
        var preview = App.Queue.Preview(SelectedDisk);
        PreviewDisk = preview;
        var items = new List<MapSegment>();
        var ext = preview.Partitions.Where(p => p.IsExtended).ToList();
        foreach (var p in preview.Partitions)
        {
            if (p.IsExtended) { ExtendedContainers.Add(p); continue; }
            items.Add(new MapSegment { Partition = p, IsLogical = ext.Any(e => p.Offset >= e.Offset && p.End <= e.End) });
        }
        foreach (var f in preview.FreeRegions()) items.Add(new MapSegment { Free = f, IsLogical = f.InsideExtended });
        foreach (var s in items.OrderBy(s => s.Offset)) Segments.Add(s);
        SelectedSegment = Segments.FirstOrDefault(s => s.Offset == keepOffset) ?? Segments.FirstOrDefault();
        NotifyCommands();
    }

    partial void OnSelectedSegmentChanged(MapSegment? value) => NotifyCommands();
    partial void OnPreviewDiskChanged(DiskModel? value) => OnPropertyChanged(nameof(IsUninitialized));
    public bool IsUninitialized => PreviewDisk?.Style == PartitionStyle.Raw;

    private void NotifyCommands()
    {
        foreach (var c in new IRelayCommand[]
                 {
                     NewPartitionCommand, DeletePartitionCommand, ResizePartitionCommand, FormatPartitionCommand, ChangeLetterCommand,
                     RenameCommand, PropertiesCommand, CheckFilesystemCommand, OptimizeCommand, OpenInExplorerCommand,
                     ConvertToNtfsCommand, MergeNextCommand, ExtendPastRecoveryCommand, RepairBootCommand,
                     InitializeDiskCommand, WipeTableCommand, ConvertEmptyCommand, ToggleOnlineCommand, ToggleReadOnlyCommand,
                     ApplyCommand, UndoCommand, ClearQueueCommand, SavePlanCommand,
                 })
            c.NotifyCanExecuteChanged();
    }

    private PartModel? Part => SelectedSegment?.Partition;
    private bool DiskWritable => PreviewDisk is { IsOffline: false, IsReadOnly: false };
    private bool HasLivePartition => Part is { IsPending: false } && SelectedDisk?.FindPartition(Part.Offset) != null;

    private void Queue(PendingOperation? op)
    {
        if (op == null) return;
        try { App.Queue.Add(op); }
        catch (Exception ex) { Ask.Error("Cannot queue this change", ex.Message); }
    }

    // ------------------------------------------------------------------ partition commands

    private bool CanNew() => DiskWritable && SelectedSegment?.IsFree == true;
    [RelayCommand(CanExecute = nameof(CanNew))]
    private void NewPartition() => Queue(PartitionDialogs.Create(PreviewDisk!, SelectedSegment!.Free!, App.Queue.PreviewUsedLetters()));

    private bool CanDelete() => DiskWritable && Part is { IsProtected: false };
    [RelayCommand(CanExecute = nameof(CanDelete))]
    private void DeletePartition()
    {
        var p = Part!;
        string warn = p.IsPending ? "" :
            $"All files on {p.DisplayName} ({Units.Format(p.Size)}, {p.FileSystemDisplay}) will be lost when you apply." +
            (p.GptType == PartitionTypes.Efi ? "\n\nThis is an EFI System Partition: operating systems on this disk may stop booting." : "") +
            (p.GptType == PartitionTypes.WinRecovery || p.MbrType == 0x27 ? "\n\nThis is the Windows Recovery partition: 'Reset this PC' and automatic repair will stop working unless WinRE is moved (reagentc)." : "");
        if (warn != "" && !Ask.Confirm("Delete partition?", warn, "Queue delete", danger: true)) return;
        Queue(new DeletePartitionOp { DiskNumber = p.DiskNumber, Offset = p.Offset, Name = p.DisplayName });
    }

    private bool CanResize() => DiskWritable && Part is { IsExtended: false } p && p.FileSystem?.ToUpperInvariant() is not ("FAT32" or "FAT" or "EXFAT");
    [RelayCommand(CanExecute = nameof(CanResize))]
    private void ResizePartition() => Queue(PartitionDialogs.Resize(PreviewDisk!, Part!));

    private bool CanFormat() => DiskWritable && Part is { IsProtected: false, IsExtended: false };
    [RelayCommand(CanExecute = nameof(CanFormat))]
    private void FormatPartition() => Queue(PartitionDialogs.Format(PreviewDisk!, Part!));

    private bool CanLetter() => DiskWritable && Part is { IsBoot: false, IsExtended: false };
    [RelayCommand(CanExecute = nameof(CanLetter))]
    private void ChangeLetter() => Queue(PartitionDialogs.Letter(Part!, App.Queue.PreviewUsedLetters()));

    private bool CanRename() => DiskWritable && Part is { FileSystem: not (null or "RAW") };
    [RelayCommand(CanExecute = nameof(CanRename))]
    private void Rename() => Queue(PartitionDialogs.Label(Part!));

    private bool CanProps() => DiskWritable && Part is { IsExtended: false };
    [RelayCommand(CanExecute = nameof(CanProps))]
    private void Properties() => Queue(PartitionDialogs.Properties(PreviewDisk!, Part!));

    private bool CanTool() => HasLivePartition && Part is { VolumePath: not null, FileSystem: not (null or "RAW") } && !HasPending;
    [RelayCommand(CanExecute = nameof(CanTool))]
    private void CheckFilesystem()
    {
        var p = Part!;
        var d = new FormDialog($"Check filesystem — {p.DisplayName}", "Runs Windows' chkdsk on the volume.", "Run");
        var scan = d.AddRadio("Scan only (online, safe)", "Looks for errors without changing anything. The volume stays usable. NTFS/ReFS scan online; FAT/exFAT run a read-only check.", "m", true);
        var fix = d.AddRadio("Scan and fix errors (/f)", "Repairs errors. The volume is dismounted while chkdsk runs: programs with open files on it lose their handles. For the Windows drive this is scheduled for the next restart.", "m");
        var bad = d.AddRadio("Also scan for bad sectors (/r) — slow", "Reads every sector and moves data away from unreadable ones. Takes hours on large hard drives.", "m");
        if (d.ShowDialog() != true) return;
        string args = (p.DriveLetter is { } l ? l + ":" : p.VolumePath!.TrimEnd('\\'));
        if (fix.IsChecked == true) args += " /f /x";
        else if (bad.IsChecked == true) args += " /r /x";
        else if (p.FileSystem is "NTFS" or "ReFS") args += " /scan";
        string mode = fix.IsChecked == true || bad.IsChecked == true ? "OfflineScanAndFix" : "Scan";
        int diskNo = p.DiskNumber; long off = p.Offset;
        ToolRunner.Run($"chkdsk {args}", "chkdsk.exe", args, log =>
        {
            if (bad.IsChecked == true) log("Note: the storage service has no bad-sector pass; running scan-and-fix only. Use Dangerous Tools › Surface scan for bad sectors.");
            log(mode == "Scan" ? "Scanning (read-only)…" : "Scanning and fixing (volume is dismounted meanwhile)…");
            return Core.StorageService.RepairStatusText(App.Storage.RepairVolume(diskNo, off, mode));
        });
    }

    [RelayCommand(CanExecute = nameof(CanTool))]
    private void Optimize()
    {
        var p = Part!;
        var d = new FormDialog($"Optimize — {p.DisplayName}", $"Media: {SelectedDisk!.MediaType}. Windows picks the right method if you choose 'Automatic'.", "Run");
        var auto = d.AddRadio("Automatic (recommended)", "TRIM on SSDs, defragmentation on hard drives — what Windows' scheduled optimization does.", "o", true);
        var trim = d.AddRadio("TRIM / retrim free space (SSD)", "Tells the SSD which blocks are free so it can erase them in the background. Keeps write speed up. Harmless and quick.", "o");
        var defrag = d.AddRadio("Defragment (hard drive)", "Rearranges files into contiguous blocks. Helps spinning hard drives; pointless and wearing for SSDs.", "o");
        var analyze = d.AddRadio("Analyze only", "Reports fragmentation without changing anything.", "o");
        if (d.ShowDialog() != true) return;
        string target = p.DriveLetter is { } l ? l + ":" : p.VolumePath!;
        string mode = trim.IsChecked == true ? "/L" : defrag.IsChecked == true ? "/D" : analyze.IsChecked == true ? "/A" : "/O";
        ToolRunner.Run($"defrag {target} {mode}", "defrag.exe", $"{target} {mode} /U /V");
    }

    // ------------------------------------------------------------------ guided repairs (run now, not queued)

    /// <summary>Runs a multi-step repair in a progress dialog with the engines' logs routed into it, then reloads the disks.</summary>
    private async void RunRepair(string title, bool cancellable, Action<ProgressDialog, IProgress<Raw.ToolProgress>, CancellationToken> work)
    {
        var (oldR, oldD) = (App.Repairs.Log, App.Dangerous.Log);
        try
        {
            ProgressDialog.Run(title, cancellable, (dlg, prog, ct) =>
            {
                App.Repairs.Log = dlg.AppendLog;
                App.Dangerous.Log = dlg.AppendLog;
                work(dlg, prog, ct);
            });
        }
        finally { (App.Repairs.Log, App.Dangerous.Log) = (oldR, oldD); }
        await RefreshAsync();
    }

    private static Raw.ToolPlan? SafePlan(Func<Raw.ToolPlan> f)
    {
        try { return f(); }
        catch (Exception ex) { Ask.Error("Cannot plan this", ex.Message); return null; }
    }

    private bool CanConvertNtfs() => CanTool() && Part is { FileSystem: "FAT32" or "FAT" };
    [RelayCommand(CanExecute = nameof(CanConvertNtfs))]
    private void ConvertToNtfs()
    {
        var p = Part!;
        var plan = SafePlan(() => App.Repairs.PlanConvertToNtfs(p));
        if (plan == null || !Ask.DangerousPlan($"Convert {p.DisplayName} to NTFS (keeps files)", plan, "CONVERT")) return;
        RunRepair($"Converting {p.DisplayName} to NTFS", true, (dlg, _, ct) =>
        {
            int rc = App.Repairs.ConvertToNtfs(p, dlg.AppendLog, ct);
            if (rc != 0) throw new InvalidOperationException($"convert.exe exited with code {rc}. Nothing was converted if it stopped before 'Conversion complete'.");
        });
    }

    private PartModel? NextPartition() => SelectedDisk is { } d && Part is { } p
        ? d.Partitions.Where(x => !x.IsExtended && x.Offset >= p.End).OrderBy(x => x.Offset).FirstOrDefault() : null;

    private bool CanMerge() => HasLivePartition && !HasPending && Part is { FileSystem: "NTFS" or "ReFS" } && NextPartition() is { IsProtected: false } n && !Repairs.IsRecovery(n);
    [RelayCommand(CanExecute = nameof(CanMerge))]
    private void MergeNext()
    {
        var a = Part!; var b = NextPartition()!;
        var d = new FormDialog($"Merge {b.DisplayName} into {a.DisplayName}",
            $"The files on {b.DisplayName} are copied into a folder on {a.DisplayName}; then {b.DisplayName} is deleted and {a.DisplayName} grows over its space.", "Next");
        string defName = "Merged from " + (b.DriveLetter is { } l ? l + " drive" : b.Label is { Length: > 0 } lb ? lb : "partition " + b.PartitionNumber);
        var folder = d.AddText("Folder for the copied files", $"Created at the top of {a.DisplayName}.", defName);
        var verify = d.AddCheck("Verify every file with SHA-256 (recommended)", "Reads every copy back and compares checksums before anything is deleted. Roughly doubles the time.", true);
        d.Validate = () => folder.Text.Trim().Length == 0 || folder.Text.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ? "Enter a valid folder name." : null;
        if (d.ShowDialog() != true) return;
        var plan = SafePlan(() => App.Repairs.PlanMerge(a.DiskNumber, a.Offset, b.Offset));
        if (plan == null || !Ask.DangerousPlan($"Merge {b.DisplayName} into {a.DisplayName}", plan, "MERGE")) return;
        string name = folder.Text.Trim(); bool hash = verify.IsChecked == true;
        RunRepair("Merging partitions", true, (dlg, prog, ct) =>
        {
            var r = App.Repairs.Merge(a.DiskNumber, a.Offset, b.Offset, name, hash, prog, ct);
            dlg.AppendLog($"Merged: {r.Files} files, {Units.Format(r.Bytes)}" + (r.Skipped > 0 ? $", {r.Skipped} links skipped (see above)." : "."));
        });
    }

    private bool CanExtendPastRecovery() => HasLivePartition && !HasPending && SelectedDisk is { } d && Part is { } p && Repairs.HasRecoveryBlock(d, p);
    [RelayCommand(CanExecute = nameof(CanExtendPastRecovery))]
    private void ExtendPastRecovery()
    {
        var p = Part!; var disk = SelectedDisk!;
        Repairs.RecoveryMethod method;
        if (disk.IsProtected) method = Repairs.RecoveryMethod.Recreate;
        else
        {
            var d = new FormDialog($"Extend {p.DisplayName} past the recovery partition",
                "Windows can only grow a partition into free space directly after it — and the recovery partition is in the way.", "Next");
            var move = d.AddRadio("Move the recovery partition to the end (keeps its contents)", "A raw sector copy. Recommended for any disk other than the running Windows' disk.", "m", true);
            d.AddRadio("Delete it and create an empty one at the end", "Its contents are lost — only if you don't need that disk's recovery tools.", "m");
            if (d.ShowDialog() != true) return;
            method = move.IsChecked == true ? Repairs.RecoveryMethod.MoveRaw : Repairs.RecoveryMethod.Recreate;
        }
        var plan = SafePlan(() => App.Repairs.PlanExtendPastRecovery(p.DiskNumber, p.Offset, method));
        if (plan == null || !Ask.DangerousPlan($"Extend {p.DisplayName} past the recovery partition", plan, "EXTEND")) return;
        RunRepair($"Extending {p.DisplayName}", false, (_, prog, _) => App.Repairs.ExtendPastRecovery(p.DiskNumber, p.Offset, method, prog));
    }

    private bool CanRepairBoot() => HasLivePartition && !HasPending && Part is { VolumePath: not null } p &&
                                    (p.GptType == PartitionTypes.Efi || (SelectedDisk?.Style == PartitionStyle.Mbr && p.FileSystem is "NTFS" or "FAT32"));
    [RelayCommand(CanExecute = nameof(CanRepairBoot))]
    private void RepairBoot()
    {
        var p = Part!; var disk = SelectedDisk!;
        var wins = Repairs.FindWindowsInstallations(Disks);
        var d = new FormDialog($"Repair boot files on {p.DisplayName}",
            "Writes fresh Windows boot files and a new boot menu (bcdboot) — the standard fix for 'no bootable device', 'BOOTMGR is missing' " +
            "or a missing boot menu after cloning, converting MBR⇄GPT or moving partitions.", "Next");
        // Prefer the Windows that lives on the same disk as the boot partition (the usual case after cloning).
        var sameDisk = disk.Partitions.Where(x => x.DriveLetter != null).Select(x => char.ToUpperInvariant(x.DriveLetter!.Value)).ToHashSet();
        var win = d.AddCombo("Windows to boot", "The Windows installation the new boot menu should start. Usually the Windows folder on the same disk.",
            wins, wins.FirstOrDefault(w => sameDisk.Contains(char.ToUpperInvariant(w[0]))) ?? wins.FirstOrDefault());
        bool efi = p.GptType == PartitionTypes.Efi;
        var fw = d.AddCombo("Firmware", "UEFI for GPT disks with an EFI partition (all modern PCs); BIOS for MBR disks with an active partition; Both writes both sets.",
            new[] { Repairs.Firmware.UEFI, Repairs.Firmware.BIOS, Repairs.Firmware.ALL }, efi ? Repairs.Firmware.UEFI : Repairs.Firmware.BIOS,
            x => x switch { Repairs.Firmware.UEFI => "UEFI", Repairs.Firmware.BIOS => "BIOS (legacy)", _ => "Both" });
        d.Validate = () => FormDialog.Selected<string>(win) == null ? "No Windows installation with a drive letter was found. Give the Windows partition a letter first." : null;
        if (d.ShowDialog() != true) return;
        string w = FormDialog.Selected<string>(win)!; var f = FormDialog.Selected<Repairs.Firmware>(fw);
        var plan = SafePlan(() => App.Repairs.PlanBootRepair(p.DiskNumber, p.Offset, w, f));
        if (plan == null || !Ask.DangerousPlan("Repair boot files", plan, "REPAIR")) return;
        RunRepair("Repairing boot files", false, (_, _, _) => App.Repairs.RepairBoot(p.DiskNumber, p.Offset, w, f));
    }

    private bool CanOpen() => Part is { IsPending: false } p && (p.DriveLetter != null || p.VolumePath != null) && p.FileSystem is not (null or "RAW");
    [RelayCommand(CanExecute = nameof(CanOpen))]
    private void OpenInExplorer()
    {
        var p = Part!;
        var path = p.DriveLetter is { } l ? l + ":\\" : p.VolumePath!;
        try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true }); }
        catch (Exception ex) { Ask.Error("Could not open", ex.Message); }
    }

    // ------------------------------------------------------------------ disk commands

    private bool CanInit() => PreviewDisk is { Style: PartitionStyle.Raw, IsOffline: false };
    [RelayCommand(CanExecute = nameof(CanInit))]
    private void InitializeDisk() => Queue(PartitionDialogs.Initialize(PreviewDisk!));

    private bool CanWipe() => PreviewDisk is { IsProtected: false, IsOffline: false } d && d.Style != PartitionStyle.Raw;
    [RelayCommand(CanExecute = nameof(CanWipe))]
    private void WipeTable()
    {
        var disk = PreviewDisk!;
        var d = new FormDialog($"Wipe disk {disk.Number}", $"{disk.FriendlyName}, {Units.Format(disk.Size)}. Removes every partition. The disk becomes uninitialized.", "Queue wipe", danger: true);
        d.AddInfo($"All {disk.Partitions.Count} partition(s) and their data will be lost when you apply.", "Callout.Danger");
        var zero = d.AddCheck("Also overwrite every sector with zeros", "Makes the old data unrecoverable by normal recovery tools (SSDs: see Wiki › Secure erase). Takes as long as writing the whole disk.", false);
        var typed = d.AddText($"Type  DISK {disk.Number}  to confirm", "Makes sure you picked the right disk.");
        d.Validate = () => typed.Text.Trim().Equals($"DISK {disk.Number}", StringComparison.OrdinalIgnoreCase) ? null : $"Type DISK {disk.Number}.";
        if (d.ShowDialog() == true) Queue(new ClearDiskOp { DiskNumber = disk.Number, ZeroOut = zero.IsChecked == true });
    }

    private bool CanConvertEmpty() => PreviewDisk is { Style: not PartitionStyle.Raw, IsOffline: false } d && d.Partitions.Count == 0;
    [RelayCommand(CanExecute = nameof(CanConvertEmpty))]
    private void ConvertEmpty()
    {
        var d = PreviewDisk!;
        var to = d.Style == PartitionStyle.Gpt ? PartitionStyle.Mbr : PartitionStyle.Gpt;
        if (Ask.Confirm("Convert partition style", $"Convert empty disk {d.Number} from {d.StyleDisplay} to {(to == PartitionStyle.Gpt ? "GPT" : "MBR")}?\n\nTo convert a disk that has partitions without losing data, use Dangerous Tools › Convert MBR ⇄ GPT.", "Queue"))
            Queue(new ConvertEmptyDiskOp { DiskNumber = d.Number, Style = to });
    }

    private bool CanOnline() => PreviewDisk is { IsProtected: false };
    [RelayCommand(CanExecute = nameof(CanOnline))]
    private void ToggleOnline() => Queue(new DiskOnlineOp { DiskNumber = PreviewDisk!.Number, Online = PreviewDisk.IsOffline });

    [RelayCommand(CanExecute = nameof(CanOnline))]
    private void ToggleReadOnly() => Queue(new DiskReadOnlyOp { DiskNumber = PreviewDisk!.Number, ReadOnly = !PreviewDisk.IsReadOnly });

    [RelayCommand]
    private void DiskDetails() { if (SelectedDisk != null) PartitionDialogs.Health(SelectedDisk); }

    // ------------------------------------------------------------------ queue

    private bool CanApply() => HasPending && !IsBusy;
    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyAsync()
    {
        var invalid = App.Queue.Validate();
        if (invalid != null) { Ask.Error("Pending changes are no longer valid", invalid + "\n\nUndo or clear the affected changes."); return; }
        var d = new FormDialog("Apply pending changes", "These operations run in order. Windows performs them; the first failure stops the rest.", "Apply now",
            danger: Pending.Any(o => o.DestroysData), width: 540);
        int n = 1;
        foreach (var op in Pending)
        {
            var t = d.AddMuted($"{n++}. {op.Display}" + (op.Detail != "" ? $"\n     {op.Detail}" : ""));
            t.FontSize = 12.5;
            if (op.DestroysData) t.Foreground = ColorKeyToBrush.Get("Danger");
        }
        if (Pending.Any(o => o.DestroysData)) d.AddInfo("Operations in red erase data.", "Callout.Danger");
        if (Pending.Any(o => o is ResizePartitionOp)) d.AddInfo("Resizing is safe but not instant. Do not close the program or switch off the computer until it finishes.", "Callout.Warning");
        if (d.ShowDialog() != true) return;
        ProgressDialog.Run("Applying changes", false, (dlg, _, _) =>
        {
            var (_, err) = App.Queue.Execute(App.Storage, dlg.AppendLog);
            if (err != null) throw err;
        });
        await RefreshAsync();
    }

    private bool CanUndo() => HasPending;
    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo() => App.Queue.Undo();

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void ClearQueue()
    {
        if (Ask.Confirm("Discard all pending changes?", "Nothing has been written yet, so nothing is lost on disk.", "Discard")) App.Queue.Clear();
    }

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void SavePlan()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "Partition plan (*.json)|*.json", FileName = "partition-plan.json" };
        if (dlg.ShowDialog() != true) return;
        try
        {
            File.WriteAllText(dlg.FileName, PlanFile.Serialize(App.Queue.Items, $"Saved {DateTime.Now:yyyy-MM-dd HH:mm} from Partition Editor"));
            Ask.Info("Plan saved", $"Run it later (as administrator) with:\n\nPartitionEditor.exe --apply \"{dlg.FileName}\"          (check only)\nPartitionEditor.exe --apply \"{dlg.FileName}\" --yes    (run)\n\nDisk numbers must still match.");
        }
        catch (Exception ex) { Ask.Error("Could not save the plan", ex.Message); }
    }

    [RelayCommand]
    private void RemovePending(PendingOperation op)
    {
        try { App.Queue.Remove(op); }
        catch (Exception ex) { Ask.Error("Cannot remove", "Later changes depend on this one: " + ex.Message); }
    }
}
