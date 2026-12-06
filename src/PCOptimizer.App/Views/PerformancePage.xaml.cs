using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PCOptimizer.App.ViewModels;

namespace PCOptimizer.App.Views;

public sealed partial class PerformancePage : Page
{
    public PerformanceViewModel ViewModel { get; } = new();

    public PerformancePage() => InitializeComponent();

    private void Toggle_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is ProfileRow row) ViewModel.Toggle(row);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.Save();
        ViewModel.Status = "Profiles saved.";
    }
}
