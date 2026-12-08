using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using PartitionEditor.Ui;

namespace PartitionEditor;

public partial class MainWindow : Window
{
    private readonly DisksView _disks = new();
    private VirtualDisksView? _virtual;
    private WikiView? _wiki;
    private DangerousView? _danger;

    public MainWindow()
    {
        InitializeComponent();
        bool admin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
        AdminText.Text = admin ? "Running as administrator" : "Not running as administrator — changes will fail. Restart with 'Run as administrator'.";
        if (!admin) AdminText.Foreground = ColorKeyToBrush.Get("Danger");
        VersionText.Text = "v" + typeof(App).Assembly.GetName().Version?.ToString(3);
        Host.Content = _disks;
        ThemeToggle.IsChecked = Theme.ThemeManager.IsDark;
        // Hooked after the initial state so building the window doesn't trigger a switch. Checked/Unchecked
        // (not Click) so mouse, keyboard and accessibility tools all work.
        ThemeToggle.Checked += ThemeToggle_Changed;
        ThemeToggle.Unchecked += ThemeToggle_Changed;
        Action onQueue = () => Dispatcher.Invoke(UpdatePendingBadge);
        App.Queue.Changed += onQueue;
        Closed += (_, _) => App.Queue.Changed -= onQueue;
        UpdatePendingBadge(); // a rebuilt window starts with the queue as it was
        Loaded += async (_, _) =>
        {
            // Optional start page: PartitionEditor.exe --page wiki|virtual|danger
            var args = Environment.GetCommandLineArgs();
            int i = Array.FindIndex(args, a => a.Equals("--page", StringComparison.OrdinalIgnoreCase));
            if (i >= 0 && i + 1 < args.Length)
                (args[i + 1].ToLowerInvariant() switch { "wiki" => NavWiki, "virtual" => NavVirtual, "danger" => NavDanger, _ => NavDisks }).IsChecked = true;
            await _disks.Vm.RefreshAsync();
            // Debug aid: --snapshot file.png renders the window to a PNG (works even when the screen is locked) and exits.
            int s = Array.FindIndex(args, a => a.Equals("--snapshot", StringComparison.OrdinalIgnoreCase));
            if (s >= 0 && s + 1 < args.Length)
            {
                await Task.Delay(1500);
                SaveSnapshot(args[s + 1]);
                App.Queue.Clear();
                Close();
            }
        };
        Closing += (_, e) =>
        {
            if (!_replaced && App.Queue.Items.Count > 0 &&
                !Ask.Confirm("Discard pending changes?", $"{App.Queue.Items.Count} change(s) have not been applied and will be lost. Nothing has been written to disk.", "Quit anyway"))
                e.Cancel = true;
        };
    }

    public void SaveSnapshot(string path)
    {
        UpdateLayout();
        var root = (FrameworkElement)Content;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)(root.ActualWidth * dpi.DpiScaleX), (int)(root.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, System.Windows.Media.PixelFormats.Pbgra32);
        // Paint the window background first: the content itself is transparent where the window shows through.
        var dv = new System.Windows.Media.DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var area = new Rect(0, 0, root.ActualWidth, root.ActualHeight);
            dc.DrawRectangle(Background, null, area);
            dc.DrawRectangle(new System.Windows.Media.VisualBrush(root), null, area);
        }
        bmp.Render(dv);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private void UpdatePendingBadge()
    {
        int n = App.Queue.Items.Count;
        PendingBadge.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        PendingText.Text = $"{n} pending change{(n == 1 ? "" : "s")} — not yet applied";
    }

    /// <summary>Called by other views after they changed disks directly, so the disk list is current.</summary>
    public async Task RefreshDisksAsync() => await _disks.Vm.RefreshAsync();

    public void ShowWiki(string pageId)
    {
        NavWiki.IsChecked = true;
        _wiki?.Open(pageId);
    }

    private bool _replaced;

    /// <summary>Switches theme by rebuilding this window with the new palette: same place, size and page; the queue is app-wide and survives.</summary>
    private void ThemeToggle_Changed(object sender, RoutedEventArgs e) =>
        Dispatcher.BeginInvoke(SwitchTheme, System.Windows.Threading.DispatcherPriority.Background);

    private void SwitchTheme()
    {
        if (_replaced || (ThemeToggle.IsChecked == true) == Theme.ThemeManager.IsDark) return;
        Theme.ThemeManager.Set(ThemeToggle.IsChecked == true);
        var nw = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual };
        var r = RestoreBounds.IsEmpty ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        (nw.Left, nw.Top, nw.Width, nw.Height) = (r.Left, r.Top, r.Width, r.Height);
        nw.WindowState = WindowState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
        RadioButton cur = NavVirtual.IsChecked == true ? nw.NavVirtual : NavWiki.IsChecked == true ? nw.NavWiki : NavDanger.IsChecked == true ? nw.NavDanger : nw.NavDisks;
        cur.IsChecked = true;
        Application.Current.MainWindow = nw;
        nw.Show();
        _replaced = true;
        Close();
        nw.Activate();
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (Host == null) return;
        if (sender == NavDisks) Host.Content = _disks;
        else if (sender == NavVirtual) Host.Content = _virtual ??= new VirtualDisksView();
        else if (sender == NavWiki) Host.Content = _wiki ??= new WikiView();
        else if (sender == NavDanger) Host.Content = _danger ??= new DangerousView();
    }
}
