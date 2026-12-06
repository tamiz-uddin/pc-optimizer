using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PCOptimizer.App.Services;
using PCOptimizer.App.ViewModels;

namespace PCOptimizer.App.Views;

public sealed partial class ProcessesPage : Page
{
    public ProcessesViewModel ViewModel { get; } = new();

    public ProcessesPage()
    {
        InitializeComponent();
        Loaded += (_, _) => ViewModel.Start(DispatcherQueue);
        Unloaded += (_, _) => ViewModel.Stop();
    }

    private async void EndProcess_Click(object sender, RoutedEventArgs e)
    {
        if (ProcessList.SelectedItem is not ProcessRow row) return;
        if (!await Ui.ConfirmAsync(XamlRoot, $"End {row.Name}?", "Unsaved work in this app will be lost.", "End process")) return;
        await Ui.MessageAsync(XamlRoot, "End process", ProcessesViewModel.EndProcess(row));
    }

    private async void Efficiency_Click(object sender, RoutedEventArgs e)
    {
        if (ProcessList.SelectedItem is not ProcessRow row) return;
        await Ui.MessageAsync(XamlRoot, "Efficiency mode", ProcessesViewModel.ToggleEfficiency(row.Pid, row.Name));
    }

    private async void ApplySuggestion_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SuggestedProcess is not { } p) return;
        await Ui.MessageAsync(XamlRoot, "Efficiency mode", ProcessesViewModel.ToggleEfficiency(p.Pid, p.Name));
    }

    private void OpenLocation_Click(object sender, RoutedEventArgs e)
    {
        if (ProcessList.SelectedItem is ProcessRow row && ProcessesViewModel.FilePathOf(row.Pid) is { } path) Ui.OpenFolder(path);
    }
}
