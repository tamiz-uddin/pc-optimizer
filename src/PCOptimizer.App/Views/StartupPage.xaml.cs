using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PCOptimizer.App.Services;
using PCOptimizer.App.ViewModels;
using PCOptimizer.Core.AI;
using Windows.UI;

namespace PCOptimizer.App.Views;

public sealed partial class StartupPage : Page
{
    public StartupViewModel ViewModel { get; } = new();

    public StartupPage()
    {
        InitializeComponent();
        BootChart.AccentColor = Color.FromArgb(255, 245, 158, 11); // warm amber
        ViewModel.BootSeconds.CollectionChanged += (_, _) =>
        {
            var values = ViewModel.BootSeconds.ToList();
            BootChart.Maximum = values.Count == 0 ? 60 : Math.Max(10, values.Max() * 1.2);
            BootChart.SetValues(values);
        };
        Loaded += async (_, _) => await ViewModel.RefreshAsync();
    }

    private async void AskAi_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not StartupRow row) return;

        if (!AiAssistant.IsConfigured(AppServices.Settings))
        {
            if (await Ui.ConfirmAsync(XamlRoot, "AI Assistant is off", "Enable Local Ollama (100% offline) or add a Gemini API key in Settings to use Ask AI.", "Open Settings"))
                App.Window?.NavigateTo("settings");
            return;
        }

        AiTitle.Text = $"AI Startup Insight — {row.Name}";
        AiResponseView.Markdown = "*Analyzing startup entry…*";
        AiBusy.IsActive = true;
        AiPanel.Visibility = Visibility.Visible;

        var res = await AiAssistant.ExplainStartupItemAsync(AppServices.Settings, row.Item);
        AiBusy.IsActive = false;
        AiResponseView.Markdown = res.Text;
    }

    private void CloseAi_Click(object sender, RoutedEventArgs e) => AiPanel.Visibility = Visibility.Collapsed;
}
