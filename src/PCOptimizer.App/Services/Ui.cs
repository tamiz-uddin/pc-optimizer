using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PCOptimizer.Core.Diagnostics;

namespace PCOptimizer.App.Services;

public static class Ui
{
    /// <summary>
    /// Opens the target of a health finding's action: an app page tag, an ms-settings / Defender URI,
    /// or one of a few fixed Windows tools. Targets come from this app's own code, never from data.
    /// </summary>
    public static async void RunAction(string? target)
    {
        if (string.IsNullOrEmpty(target)) return;
        try
        {
            if (target.StartsWith("ms-settings:", StringComparison.Ordinal) || target.StartsWith("windowsdefender:", StringComparison.Ordinal))
            {
                await Windows.System.Launcher.LaunchUriAsync(new Uri(target));
                return;
            }
            switch (target)
            {
                case "perfmon /rel":
                    Process.Start(new ProcessStartInfo(Tools.System32("perfmon.exe"), "/rel") { UseShellExecute = true })?.Dispose();
                    return;
                case "tpm.msc":
                    Process.Start(new ProcessStartInfo(Tools.System32("tpm.msc")) { UseShellExecute = true })?.Dispose();
                    return;
                default:
                    App.Window?.NavigateTo(target);
                    return;
            }
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or UriFormatException)
        {
            Log.Error("Could not open " + target, e);
        }
    }

    public static async Task<bool> ConfirmAsync(XamlRoot root, string title, string content, string primary)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = title,
            Content = new TextBlock { Text = content, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = primary,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    public static Task MessageAsync(XamlRoot root, string title, string content) =>
        new ContentDialog
        {
            XamlRoot = root,
            Title = title,
            Content = new TextBlock { Text = content, TextWrapping = TextWrapping.Wrap },
            CloseButtonText = "OK",
        }.ShowAsync().AsTask();

    public static void OpenFolder(string path)
    {
        try { Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { ArgumentList = { "/select,", path } })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
