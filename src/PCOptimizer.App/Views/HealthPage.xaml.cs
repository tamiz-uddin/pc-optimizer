using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PCOptimizer.App.Services;
using PCOptimizer.App.ViewModels;
using PCOptimizer.Core.AI;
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

    private async void AiDoctor_Click(object sender, RoutedEventArgs e)
    {
        if (!AiAssistant.IsConfigured(AppServices.Settings))
        {
            if (await Ui.ConfirmAsync(XamlRoot, "AI Assistant is off", "Enable Local Ollama (100% offline) or add a Gemini API key in Settings to use AI Doctor.", "Open Settings"))
                App.Window?.NavigateTo("settings");
            return;
        }

        if (ViewModel.Findings.Count == 0) await ViewModel.RunBasicAsync();

        AiDoctorView.Markdown = "*Analyzing health & security findings…*";
        AiDoctorBusy.IsActive = true;
        AiDoctorPanel.Visibility = Visibility.Visible;

        var findings = ViewModel.Findings.Select(f => f.Finding).ToList();
        var res = await AiAssistant.DiagnoseHealthAsync(AppServices.Settings, findings);
        AiDoctorBusy.IsActive = false;
        AiDoctorView.Markdown = res.Text;
    }

    private void CloseAiDoctor_Click(object sender, RoutedEventArgs e) => AiDoctorPanel.Visibility = Visibility.Collapsed;

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (App.Window is not { } window) return;
        var picker = new FileSavePicker { SuggestedFileName = $"PC-Health-{DateTime.Now:yyyy-MM-dd}" };
        picker.FileTypeChoices.Add("HTML Report", [".html"]);
        picker.FileTypeChoices.Add("Plain Text", [".txt"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;
        string content = file.Path.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
            ? ViewModel.BuildHtmlReport()
            : ViewModel.BuildReport();
        await File.WriteAllTextAsync(file.Path, content);
        await Ui.MessageAsync(XamlRoot, "Health report", $"Saved to {file.Path}.");
    }
}
