using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PCOptimizer.App.Services;
using PCOptimizer.App.ViewModels;
using Windows.Storage.Pickers;

namespace PCOptimizer.App.Views;

public sealed partial class HealthPage : Page
{
    public HealthViewModel ViewModel { get; } = new();

    public HealthPage()
    {
        InitializeComponent();
        Loaded += async (_, _) => { if (ViewModel.Findings.Count == 0) await ViewModel.RunBasicAsync(); };
    }

    private async void Basic_Click(object sender, RoutedEventArgs e) => await ViewModel.RunBasicAsync();
    private async void Full_Click(object sender, RoutedEventArgs e) => await ViewModel.RunFullAsync();

    private void Action_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is FindingRow row) Ui.RunAction(row.Finding.ActionTarget);
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (App.Window is not { } window) return;
        var picker = new FileSavePicker { SuggestedFileName = $"PC health {DateTime.Now:yyyy-MM-dd}" };
        picker.FileTypeChoices.Add("Text file", [".txt"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;
        await File.WriteAllTextAsync(file.Path, ViewModel.BuildReport());
        await Ui.MessageAsync(XamlRoot, "Health report", $"Saved to {file.Path}.");
    }
}
