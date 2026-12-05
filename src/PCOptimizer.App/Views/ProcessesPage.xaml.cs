using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PCOptimizer.App.Services;
using PCOptimizer.App.ViewModels;
using PCOptimizer.Core.AI;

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

    private async void AskAi_Click(object sender, RoutedEventArgs e)
    {
        if (ProcessList.SelectedItem is not ProcessRow row)
        {
            await Ui.MessageAsync(XamlRoot, "Ask AI", "Select a process from the list first.");
            return;
        }

        if (!AiAssistant.IsConfigured(AppServices.Settings))
        {
            if (await Ui.ConfirmAsync(XamlRoot, "AI Assistant is off", "Enable Local Ollama (100% offline) or add a Gemini API key in Settings to use Ask AI.", "Open Settings"))
                App.Window?.NavigateTo("settings");
            return;
        }

        var latest = AppServices.Monitor.Latest.FirstOrDefault(p => p.Pid == row.Pid);
        string? path = ProcessesViewModel.FilePathOf(row.Pid);

        AiTitle.Text = $"AI Insight — {row.Name} (PID {row.Pid})";
        AiResponseView.Markdown = "*Analyzing process…*";
        AiBusy.IsActive = true;
        AiPanel.Visibility = Visibility.Visible;

        var res = await AiAssistant.ExplainProcessAsync(
            AppServices.Settings,
            row.Name,
            row.Pid,
            latest?.WorkingSetBytes ?? 0,
            latest?.CpuPercent ?? 0,
            latest?.GpuPercent ?? 0,
            path,
            row.HasWindow);

        AiBusy.IsActive = false;
        AiResponseView.Markdown = res.Text;
    }

    private void CloseAi_Click(object sender, RoutedEventArgs e) => AiPanel.Visibility = Visibility.Collapsed;
}
