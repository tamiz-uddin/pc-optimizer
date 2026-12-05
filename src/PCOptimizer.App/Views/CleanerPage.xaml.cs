using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PCOptimizer.App.Services;
using PCOptimizer.App.ViewModels;

namespace PCOptimizer.App.Views;

public sealed partial class CleanerPage : Page
{
    public CleanerViewModel ViewModel { get; } = new();

    public CleanerPage() => InitializeComponent();

    private async void Clean_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsBusy) return;
        var selected = ViewModel.AllTargets.Where(t => t.IsSelected).ToList();
        if (selected.Count == 0) return;

        var warned = ViewModel.SelectedWithWarnings.ToList();
        string body = $"{selected.Count} location(s) will be cleaned. Cleaned files can't be restored.";
        if (warned.Count > 0)
            body += "\n\n" + string.Join("\n", warned.Select(w => $"• {w.Name}: {w.Warning}"));
        if (!await Ui.ConfirmAsync(XamlRoot, "Clean selected items?", body, "Clean")) return;

        await ViewModel.CleanAsync();
    }
}
