using System.Windows;
using System.Windows.Threading;
using PartitionEditor.Core;
using PartitionEditor.Raw;

namespace PartitionEditor;

public partial class App : Application
{
    // Singletons shared by every view.
    public static StorageService Storage { get; } = new();
    public static OperationQueue Queue { get; } = new();
    public static DangerousTools Dangerous { get; } = new(Storage);
    public static Repairs Repairs { get; } = new(Storage, Dangerous);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance); // OEM code page for chkdsk/defrag output
        Theme.ThemeManager.Initialize();

        if (Cli.Handles(e.Args))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Shutdown(Cli.Run(e.Args));
            return;
        }

        if (e.Args.Contains("--selftest", StringComparer.OrdinalIgnoreCase))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            int code = SelfTest.Run(e.Args);
            Shutdown(code);
            return;
        }

        // Intro animation, skipped for automation (--snapshot), on request (--nosplash) and when Windows animations are off.
        bool splash = SystemParameters.ClientAreaAnimation &&
                      !e.Args.Any(a => a.Equals("--snapshot", StringComparison.OrdinalIgnoreCase) || a.Equals("--nosplash", StringComparison.OrdinalIgnoreCase));
        if (!splash) { ShowMain(); return; }

        ShutdownMode = ShutdownMode.OnExplicitShutdown; // the splash must not count as the main window
        // Debug aid: --splash-frames <dir> renders the intro every 0.1 s to PNGs, then exits.
        int fi = Array.FindIndex(e.Args, a => a.Equals("--splash-frames", StringComparison.OrdinalIgnoreCase));
        if (fi >= 0 && fi + 1 < e.Args.Length) Branding.SplashWindow.FramesDir = e.Args[fi + 1];
        Branding.SplashWindow.Run(new Branding.PartitionEditorLogo(), () =>
        {
            ShowMain();
            ShutdownMode = ShutdownMode.OnMainWindowClose;
        });
    }

    private void ShowMain()
    {
        var w = new MainWindow();
        MainWindow = w;
        w.Show();
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(e.Exception.Message, "Unexpected error", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
