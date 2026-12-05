using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using PCOptimizer.App.Services;
using PCOptimizer.App.Views;
using Windows.Graphics;
using Windows.UI;

namespace PCOptimizer.App;

public sealed partial class MainWindow : Window
{
    private static readonly Dictionary<string, Type> Pages = new()
    {
        ["dashboard"] = typeof(DashboardPage),
        ["agent"] = typeof(AgentPage),
        ["health"] = typeof(HealthPage),
        ["processes"] = typeof(ProcessesPage),
        ["activity"] = typeof(ActivityPage),
        ["performance"] = typeof(PerformancePage),
        ["startup"] = typeof(StartupPage),
        ["cleaner"] = typeof(CleanerPage),
        ["storage"] = typeof(StoragePage),
        ["apps"] = typeof(AppsPage),
        ["history"] = typeof(HistoryPage),
    };

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.Resize(new SizeInt32(1320, 880));
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico"));

        App.IsWindowVisible = true;
        VisibilityChanged += (_, e) => App.IsWindowVisible = e.Visible;

        AppServices.Monitor.Sampled += OnMonitorSampled;
        AppServices.Profiles.Changed += OnProfileChanged;
        Closed += (_, _) =>
        {
            AppServices.Monitor.Sampled -= OnMonitorSampled;
            AppServices.Profiles.Changed -= OnProfileChanged;
        };

        UpdateTitleStatus();
        Nav.SelectedItem = Nav.MenuItems.OfType<NavigationViewItem>().First();
    }

    private void OnMonitorSampled()
    {
        if (App.IsWindowVisible) DispatcherQueue.TryEnqueue(UpdateTitleStatus);
    }

    private void OnProfileChanged() => DispatcherQueue.TryEnqueue(UpdateTitleStatus);

    private void UpdateTitleStatus()
    {
        if (AppServices.Monitor.LatestSystem is { } sys)
        {
            TitleCpuText.Text = $"CPU {sys.CpuPercent:0}%";
            TitleMemText.Text = $"RAM {sys.Memory.UsedPercent:0}%";
            double peak = Math.Max(sys.CpuPercent, sys.Memory.UsedPercent);
            StatusDot.Fill = new SolidColorBrush(
                peak >= 90 ? Color.FromArgb(255, 232, 72, 85) :
                peak >= 75 ? Color.FromArgb(255, 245, 166, 35) :
                Color.FromArgb(255, 34, 197, 94));
        }

        string? activeId = AppServices.Profiles.ActiveId;
        if (activeId is not null)
        {
            string name = AppServices.Settings.Profiles.FirstOrDefault(p => p.Id == activeId)?.Name ?? activeId;
            TitleProfileText.Text = name;
            TitleProfilePill.Visibility = Visibility.Visible;
        }
        else
        {
            TitleProfilePill.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>Navigates to a page by tag ("cleaner", "processes", ...), selecting it in the menu.</summary>
    public void NavigateTo(string tag)
    {
        if (tag == "settings")
        {
            Nav.SelectedItem = Nav.SettingsItem;
            return;
        }
        var item = Nav.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => (string)i.Tag == tag);
        if (item is not null) Nav.SelectedItem = item;
    }

    private void OpenAgentShortcut_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        NavigateTo("agent");
        args.Handled = true;
    }

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        Type page = args.IsSettingsSelected
            ? typeof(SettingsPage)
            : Pages.GetValueOrDefault((args.SelectedItem as NavigationViewItem)?.Tag as string ?? "", typeof(DashboardPage));

        if (ContentFrame.CurrentSourcePageType != page)
            ContentFrame.Navigate(page, null, new EntranceNavigationTransitionInfo());
    }

    public void BringToFront()
    {
        nint hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        ShowWindow(hwnd, 9 /* SW_RESTORE */);
        SetForegroundWindow(hwnd);
    }

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hwnd, int cmd);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hwnd);
}
