using Microsoft.UI.Xaml.Controls;
using PCOptimizer.App.ViewModels;

namespace PCOptimizer.App.Views;

public sealed partial class StartupPage : Page
{
    public StartupViewModel ViewModel { get; } = new();

    public StartupPage()
    {
        InitializeComponent();
        ViewModel.BootSeconds.CollectionChanged += (_, _) =>
        {
            var values = ViewModel.BootSeconds.ToList();
            BootChart.Maximum = values.Count == 0 ? 60 : values.Max() * 1.2;
            BootChart.SetValues(values);
        };
        Loaded += async (_, _) => await ViewModel.RefreshAsync();
    }
}
