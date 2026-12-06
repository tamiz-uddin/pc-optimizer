using Microsoft.UI.Xaml.Controls;
using PCOptimizer.App.ViewModels;

namespace PCOptimizer.App.Views;

public sealed partial class DashboardPage : Page
{
    public DashboardViewModel ViewModel { get; } = new();

    public DashboardPage()
    {
        InitializeComponent();
        ViewModel.Sampled += (_, _) =>
        {
            CpuSpark.SetValues(ViewModel.CpuHistory);
            MemorySpark.SetValues(ViewModel.MemoryHistory);
        };
        Loaded += (_, _) => ViewModel.Start(DispatcherQueue);
        Unloaded += (_, _) => ViewModel.Stop();
    }
}
