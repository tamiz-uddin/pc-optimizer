using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PCOptimizer.App.Services;
using PCOptimizer.App.ViewModels;

namespace PCOptimizer.App.Views;

public sealed partial class HistoryPage : Page
{
    public HistoryViewModel ViewModel { get; } = new();

    public HistoryPage()
    {
        InitializeComponent();
        Loaded += (_, _) => ViewModel.LoadUser();
    }

    private async void LoadMachine_Click(object sender, RoutedEventArgs e) => await ViewModel.LoadMachineAsync();

    private async void Undo_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not JournalRow row) return;
        if (!await Ui.ConfirmAsync(XamlRoot, "Undo this change?", row.Description, "Undo")) return;
        await ViewModel.UndoAsync(row);
    }
}
