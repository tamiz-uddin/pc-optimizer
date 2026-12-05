using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PCOptimizer.App.Services;
using PCOptimizer.Core;
using PCOptimizer.Core.AI;
using PCOptimizer.Core.Cleaning;
using PCOptimizer.Core.Security;

namespace PCOptimizer.App.Views;

public sealed partial class SettingsPage : Page
{
    private bool _loading = true;
    private bool _apiKeyDirty;

    public SettingsPage()
    {
        InitializeComponent();
        var s = AppServices.Settings;
        TrayToggle.IsOn = s.KeepRunningInTray;
        StartToggle.IsOn = s.StartWithWindows;
        DiskToggle.IsOn = s.AlertLowDisk;
        RunawayToggle.IsOn = s.AlertRunawayProcess;
        MemoryToggle.IsOn = s.AlertMemoryPressure;
        RestartToggle.IsOn = s.AlertPendingRestart;
        ScheduleToggle.IsOn = s.ScheduledMaintenance;

        var targets = s.MaintenanceTargets.ToHashSet(StringComparer.OrdinalIgnoreCase);
        MaintUserTemp.IsChecked = targets.Contains(CleanupCatalog.UserTempId);
        MaintShaderCache.IsChecked = targets.Contains(CleanupCatalog.ShaderCacheId);
        MaintCrashDumps.IsChecked = targets.Contains("crash-dumps");
        MaintBrowserCache.IsChecked = targets.Contains(CleanupCatalog.BrowserCacheId);

        SelectByTag(AiProviderBox, s.AiProvider);
        SelectByTag(AiLanguageBox, s.AiLanguage);
        AiModelBox.Text = s.AiModel;
        AiOllamaUrlBox.Text = s.AiProvider == "OpenAI" ? s.AiOpenAiBaseUrl : s.AiOllamaUrl;
        UpdateAiPanelVisibility(s.AiProvider);
        _loading = false;
    }

    private static void SelectByTag(ComboBox box, string tag)
    {
        foreach (var item in box.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            {
                box.SelectedItem = item;
                return;
            }
        }
        if (box.Items.Count > 0) box.SelectedIndex = 0;
    }

    private string SelectedProvider() => (AiProviderBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "Off";
    private string SelectedLanguage() => (AiLanguageBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "English";

    private void UpdateAiPanelVisibility(string provider)
    {
        var s = AppServices.Settings;
        bool offOrBuiltIn = provider is "Off" or "BuiltIn";
        bool ollama = provider == "Ollama";
        bool gemini = provider == "Gemini";
        bool openAi = provider == "OpenAI";

        bool hasSavedKey = gemini
            ? !string.IsNullOrWhiteSpace(s.AiApiKeyProtected)
            : openAi && !string.IsNullOrWhiteSpace(s.AiOpenAiKeyProtected);

        AiConfigPanel.Visibility = offOrBuiltIn ? Visibility.Collapsed : Visibility.Visible;
        AiOllamaUrlBox.Visibility = ollama || openAi ? Visibility.Visible : Visibility.Collapsed;
        AiOllamaUrlBox.Header = openAi ? "OpenAI-compatible base URL" : "Ollama localhost URL";
        AiOllamaUrlBox.PlaceholderText = openAi ? "http://localhost:1234/v1 or https://api.openai.com/v1" : "http://localhost:11434";

        AiApiKeyBox.Visibility = gemini || openAi ? Visibility.Visible : Visibility.Collapsed;
        AiApiKeyBox.Header = openAi ? "Bearer API key (optional for local LM Studio; encrypted via DPAPI)" : "Gemini API key (stored encrypted via DPAPI)";
        AiApiKeyBox.PlaceholderText = hasSavedKey ? "Key saved securely (enter new key to replace)" : "Paste API key…";
        AiClearKeyButton.Visibility = (gemini || openAi) && hasSavedKey ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AiProvider_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        string provider = SelectedProvider();
        var s = AppServices.Settings;

        if (provider == "Gemini" && (string.IsNullOrWhiteSpace(AiModelBox.Text) || AiModelBox.Text is "llama3.2" or "gpt-4o-mini"))
            AiModelBox.Text = "gemini-2.5-flash";
        else if (provider == "Ollama" && (string.IsNullOrWhiteSpace(AiModelBox.Text) || AiModelBox.Text.StartsWith("gemini", StringComparison.OrdinalIgnoreCase) || AiModelBox.Text == "gpt-4o-mini"))
            AiModelBox.Text = "llama3.2";
        else if (provider == "OpenAI" && (string.IsNullOrWhiteSpace(AiModelBox.Text) || AiModelBox.Text is "llama3.2" or "gemini-2.5-flash"))
            AiModelBox.Text = "gpt-4o-mini";

        if (provider == "Ollama") AiOllamaUrlBox.Text = s.AiOllamaUrl;
        else if (provider == "OpenAI") AiOllamaUrlBox.Text = s.AiOpenAiBaseUrl;

        AiApiKeyBox.Password = "";
        _apiKeyDirty = false;
        SaveAiSettings();
        UpdateAiPanelVisibility(provider);
    }

    private void AiApiKey_Changed(object sender, RoutedEventArgs e)
    {
        if (!_loading) _apiKeyDirty = true;
    }

    private void AiSettingsChanged(object sender, RoutedEventArgs e)
    {
        if (!_loading) SaveAiSettings();
    }

    private void AiSave_Click(object sender, RoutedEventArgs e)
    {
        SaveAiSettings();
        AiStatusText.Text = "AI settings saved.";
    }

    private void SaveAiSettings()
    {
        var old = AppServices.Settings;
        string provider = SelectedProvider();
        string geminiKey = old.AiApiKeyProtected;
        string openAiKey = old.AiOpenAiKeyProtected;

        if (_apiKeyDirty && !string.IsNullOrWhiteSpace(AiApiKeyBox.Password))
        {
            string cipher = SecretStore.Protect(AiApiKeyBox.Password.Trim());
            if (provider == "Gemini") geminiKey = cipher;
            else if (provider == "OpenAI") openAiKey = cipher;
            AiApiKeyBox.Password = "";
            _apiKeyDirty = false;
        }

        string ollamaUrl = provider == "Ollama" && !string.IsNullOrWhiteSpace(AiOllamaUrlBox.Text)
            ? AiOllamaUrlBox.Text.Trim()
            : old.AiOllamaUrl;
        string openAiUrl = provider == "OpenAI" && !string.IsNullOrWhiteSpace(AiOllamaUrlBox.Text)
            ? AiOllamaUrlBox.Text.Trim()
            : old.AiOpenAiBaseUrl;

        AppServices.SaveSettings(old with
        {
            AiProvider = provider,
            AiLanguage = SelectedLanguage(),
            AiModel = AiModelBox.Text.Trim(),
            AiOllamaUrl = ollamaUrl,
            AiOpenAiBaseUrl = openAiUrl,
            AiApiKeyProtected = geminiKey,
            AiOpenAiKeyProtected = openAiKey,
        });
        UpdateAiPanelVisibility(provider);
    }

    private void AiClearKey_Click(object sender, RoutedEventArgs e)
    {
        AiApiKeyBox.Password = "";
        _apiKeyDirty = false;
        string provider = SelectedProvider();
        AppServices.SaveSettings(provider == "OpenAI"
            ? AppServices.Settings with { AiOpenAiKeyProtected = "" }
            : AppServices.Settings with { AiApiKeyProtected = "" });
        UpdateAiPanelVisibility(provider);
        AiStatusText.Text = "Saved API key cleared.";
    }

    private async void AiTest_Click(object sender, RoutedEventArgs e)
    {
        SaveAiSettings();
        AiProgress.IsActive = true;
        AiTestButton.IsEnabled = false;
        AiStatusText.Text = "Testing AI connection…";
        try
        {
            var res = await AiAssistant.TestConnectionAsync(AppServices.Settings);
            AiStatusText.Text = res.Ok ? $"Connected: {res.Text}" : res.Text;
        }
        finally
        {
            AiProgress.IsActive = false;
            AiTestButton.IsEnabled = true;
        }
    }

    private void Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var old = AppServices.Settings;
        AppServices.SaveSettings(old with
        {
            KeepRunningInTray = TrayToggle.IsOn,
            StartWithWindows = StartToggle.IsOn,
            AlertLowDisk = DiskToggle.IsOn,
            AlertRunawayProcess = RunawayToggle.IsOn,
            AlertMemoryPressure = MemoryToggle.IsOn,
            AlertPendingRestart = RestartToggle.IsOn,
        });
        if (old.StartWithWindows != StartToggle.IsOn) Maintenance.SetStartWithWindows(StartToggle.IsOn);
    }

    private void MaintenanceTargetsChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var list = new List<string>();
        if (MaintUserTemp.IsChecked == true) list.Add(CleanupCatalog.UserTempId);
        if (MaintShaderCache.IsChecked == true) list.Add(CleanupCatalog.ShaderCacheId);
        if (MaintCrashDumps.IsChecked == true) list.Add("crash-dumps");
        if (MaintBrowserCache.IsChecked == true) list.Add(CleanupCatalog.BrowserCacheId);
        AppServices.SaveSettings(AppServices.Settings with { MaintenanceTargets = list });
    }

    private async void Schedule_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool on = ScheduleToggle.IsOn;
        var (ok, message) = await Task.Run(() => Maintenance.SetScheduled(on));
        ScheduleText.Text = message;
        if (ok) AppServices.SaveSettings(AppServices.Settings with { ScheduledMaintenance = on });
        else
        {
            _loading = true;
            ScheduleToggle.IsOn = !on;
            _loading = false;
        }
    }

    private void OpenLogs_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.UserLogs);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AppPaths.UserLogs) { UseShellExecute = true })?.Dispose();
    }
}
