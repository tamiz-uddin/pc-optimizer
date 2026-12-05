using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PCOptimizer.App.ViewModels;
using Windows.UI;

namespace PCOptimizer.App.Views;

public sealed partial class DashboardPage : Page
{
    public DashboardViewModel ViewModel { get; } = new();

    public DashboardPage()
    {
        InitializeComponent();
        CpuSpark.AccentColor = Color.FromArgb(255, 59, 130, 246);      // electric blue
        MemorySpark.AccentColor = Color.FromArgb(255, 168, 85, 247);   // vibrant violet

        ViewModel.Sampled += (_, _) =>
        {
            CpuSpark.SetValues(ViewModel.CpuHistory);
            MemorySpark.SetValues(ViewModel.MemoryHistory);
        };
        Loaded += (_, _) => ViewModel.Start(DispatcherQueue);
        Unloaded += (_, _) => ViewModel.Stop();
    }

    private void QuickNav_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string tag)
            App.Window?.NavigateTo(tag);
    }
}
