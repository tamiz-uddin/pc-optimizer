using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PCOptimizer.App.Views;
using Windows.Graphics;

namespace PCOptimizer.App;

public sealed partial class MainWindow : Window
{
    private static readonly Dictionary<string, Type> Pages = new()
    {
        ["dashboard"] = typeof(DashboardPage),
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
        AppWindow.Resize(new SizeInt32(1240, 840));
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico"));

        App.IsWindowVisible = true;
        VisibilityChanged += (_, e) => App.IsWindowVisible = e.Visible;

        Nav.SelectedItem = Nav.MenuItems[0];
    }

    /// <summary>Navigates to a page by tag ("cleaner", "processes", ...), selecting it in the menu.</summary>
    public void NavigateTo(string tag)
    {
        var item = Nav.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => (string)i.Tag == tag);
        if (item is not null) Nav.SelectedItem = item;
    }

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        Type page = args.IsSettingsSelected
            ? typeof(SettingsPage)
            : Pages.GetValueOrDefault((args.SelectedItem as NavigationViewItem)?.Tag as string ?? "", typeof(DashboardPage));

        if (ContentFrame.CurrentSourcePageType != page)
            ContentFrame.Navigate(page);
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
