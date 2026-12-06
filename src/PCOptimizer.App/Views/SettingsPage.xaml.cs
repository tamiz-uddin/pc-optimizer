using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PCOptimizer.App.Services;
using PCOptimizer.Core;

namespace PCOptimizer.App.Views;

public sealed partial class SettingsPage : Page
{
    private bool _loading = true;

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
        _loading = false;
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
