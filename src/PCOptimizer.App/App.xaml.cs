using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using PCOptimizer.App.Services;
using PCOptimizer.Core;
using PCOptimizer.Core.Diagnostics;

namespace PCOptimizer.App;

public partial class App : Application
{
    private MainWindow? _window;
    private TrayIcon? _tray;
    private bool _exiting;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            Log.Error("Unhandled UI exception", e.Exception);
            e.Handled = true; // keep the app (and the tray) alive; the failing view shows partially
        };
    }

    public static DispatcherQueue? UiQueue { get; private set; }

    /// <summary>True while the main window is visible; live views slow down when it is not.</summary>
    public static bool IsWindowVisible { get; set; }

    public static MainWindow? Window => (Current as App)?._window;

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        UiQueue = DispatcherQueue.GetForCurrentThread();
        Log.Initialise(AppPaths.UserLogs);
        Log.Info("App started.");

        // Keep running after the window closes when tray mode is on.
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;

        Notifier.Initialise();
        AppServices.Monitor.Start();
        _tray = new TrayIcon(ShowWindow, ExitApp);

        bool startHidden = Environment.GetCommandLineArgs().Contains("--tray");
        if (!startHidden) ShowWindow();
    }

    public void ShowWindow()
    {
        if (_window is null)
        {
            _window = new MainWindow();
            _window.Closed += (_, _) =>
            {
                _window = null;
                IsWindowVisible = false;
                if (!_exiting && !AppServices.Settings.KeepRunningInTray) ExitApp();
            };
        }
        _window.Activate();
        _window.BringToFront();
    }

    public void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        Log.Info("App exiting.");
        if (AppServices.Profiles.ActiveId is not null)
            AppServices.Profiles.Deactivate();
        AppServices.Monitor.Stop();
        _tray?.Dispose();
        _tray = null;
        _window?.Close();
        Exit();
    }
}
