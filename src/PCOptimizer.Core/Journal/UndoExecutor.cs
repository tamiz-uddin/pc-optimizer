using Microsoft.Win32;
using PCOptimizer.Core.Diagnostics;
using PCOptimizer.Core.Performance;
using PCOptimizer.Core.Startup;

namespace PCOptimizer.Core.Journal;

/// <summary>
/// Reverses a journal entry. Each kind re-checks its own data (allowed keys, service names, file
/// locations) even though it comes from a trusted journal: defence in depth.
/// </summary>
public static class UndoExecutor
{
    public static (bool Ok, string Message) Undo(JournalEntry entry, ChangeJournal journal)
    {
        if (entry.Undone) return (false, "Already undone.");
        var u = entry.Undo;
        (bool ok, string message) = entry.Kind switch
        {
            UndoKind.StartupApproved => RestoreApproved(u),
            UndoKind.ScheduledTask => RestoreTask(u),
            UndoKind.ServiceStartType => RestoreService(u),
            UndoKind.PowerScheme => u?.PreviousGuid is Guid g && PowerPlanManager.SetActive(g) ? (true, "Power plan restored.") : (false, "Could not restore the power plan."),
            UndoKind.RegistryImport => RestoreRegistry(u),
            _ => (false, "This change can't be undone automatically."),
        };
        if (ok) journal.MarkUndone(entry.Id);
        Log.Info($"Undo {entry.Kind} {entry.Id}: {(ok ? "ok" : "failed")}");
        return (ok, message);
    }

    private static (bool, string) RestoreApproved(UndoData? u)
    {
        if (u is null || !StartupApproved.IsAllowedKey(u.KeyPath) || string.IsNullOrEmpty(u.ValueName)) return (false, "Invalid undo data.");
        if (!Enum.TryParse(u.Hive, out RegistryHive hive) || hive is not (RegistryHive.CurrentUser or RegistryHive.LocalMachine)) return (false, "Invalid undo data.");
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var key = root.CreateSubKey(u.KeyPath!, writable: true);
            if (u.PreviousBase64 is null) key.DeleteValue(u.ValueName, throwOnMissingValue: false);
            else key.SetValue(u.ValueName, Convert.FromBase64String(u.PreviousBase64), RegistryValueKind.Binary);
            return (true, $"Restored {u.ValueName}.");
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or FormatException)
        {
            return (false, "Windows refused the change.");
        }
    }

    private static (bool, string) RestoreTask(UndoData? u)
    {
        if (u?.Name is not { Length: > 1 } name || !name.StartsWith('\\')) return (false, "Invalid undo data.");
        var r = Tools.Run(Tools.System32("schtasks.exe"), ["/Change", "/TN", name, u.PreviousEnabled ? "/ENABLE" : "/DISABLE"], TimeSpan.FromSeconds(30));
        return r.Ok ? (true, $"Restored {name}.") : (false, "Task Scheduler refused the change.");
    }

    private static (bool, string) RestoreService(UndoData? u)
    {
        if (u?.Name is not { Length: > 0 } name || name.Any(ch => !(char.IsLetterOrDigit(ch) || ch is '_' or '-' or '.' or '$' or ' ')))
            return (false, "Invalid undo data.");
        return StartupManager.SetServiceStart(name, u.PreviousStartType ?? "") ? (true, $"Restored {name}.") : (false, "Could not change the service.");
    }

    private static (bool, string) RestoreRegistry(UndoData? u)
    {
        // Registry backups are only for the user's own hive and live in the user's backup folder.
        if (u?.BackupFile is not { } file) return (false, "Invalid undo data.");
        string full = Path.GetFullPath(file);
        if (!full.StartsWith(AppPaths.Backups + "\\", StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) return (false, "The backup file is missing.");
        string text = File.ReadAllText(full);
        if (text.Contains("[HKEY_LOCAL_MACHINE", StringComparison.OrdinalIgnoreCase)) return (false, "Backup is not for this user's registry.");
        var r = Tools.Run(Tools.System32("reg.exe"), ["import", full], TimeSpan.FromSeconds(30));
        return r.Ok ? (true, "Registry key restored.") : (false, "Could not import the backup.");
    }
}
