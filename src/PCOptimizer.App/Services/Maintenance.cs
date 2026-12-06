using Microsoft.Win32;
using PCOptimizer.Core;
using PCOptimizer.Core.Cleaning;
using PCOptimizer.Core.Diagnostics;
using PCOptimizer.Core.Journal;
using PCOptimizer.Core.Settings;

namespace PCOptimizer.App.Services;

/// <summary>
/// Headless cleanup run by the per-user scheduled task (PCOptimizer.App.exe --maintenance).
/// Only targets that don't need admin rights are cleaned, so it never shows a UAC prompt.
/// </summary>
public static class Maintenance
{
    public const string TaskName = "PC Optimizer maintenance";

    public static int Run()
    {
        Log.Initialise(AppPaths.UserLogs);
        var settings = SettingsStore.Load();
        var targets = CleanupCatalog.Build()
            .Where(t => !t.RequiresElevation && t.Id != CleanupCatalog.RecycleBinId && settings.MaintenanceTargets.Contains(t.Id));

        var total = CleanResult.Empty;
        foreach (var t in targets)
            foreach (var p in t.Paths) total += FolderCleaner.EmptyFolder(p);

        string message = $"Scheduled cleanup: {ByteSize.Format(total.BytesFreed)} freed ({total.FilesDeleted} files).";
        new ChangeJournal(AppPaths.UserJournal).Add(message, UndoKind.None, null, false);
        Log.Info(message);
        return 0;
    }

    /// <summary>Creates or removes the weekly task (runs as the user, only while signed in).</summary>
    public static (bool Ok, string Message) SetScheduled(bool on)
    {
        string exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "PCOptimizer.App.exe");
        var r = on
            ? Tools.Run(Tools.System32("schtasks.exe"),
                ["/Create", "/F", "/SC", "WEEKLY", "/D", "SUN", "/ST", "11:00", "/TN", TaskName, "/TR", $"\"{exe}\" --maintenance"],
                TimeSpan.FromSeconds(30))
            : Tools.Run(Tools.System32("schtasks.exe"), ["/Delete", "/F", "/TN", TaskName], TimeSpan.FromSeconds(30));
        bool ok = r.Ok || (!on && r.ExitCode == 1); // deleting a task that doesn't exist is fine
        return (ok, ok ? (on ? "Weekly cleanup scheduled for Sundays at 11 am." : "Weekly cleanup removed.") : "Task Scheduler refused the change.");
    }

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "PCOptimizer";

    public static void SetStartWithWindows(bool on)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        if (on) key.SetValue(RunValue, $"\"{Environment.ProcessPath}\" --tray");
        else key.DeleteValue(RunValue, throwOnMissingValue: false);
    }
}
