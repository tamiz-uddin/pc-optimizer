using PCOptimizer.Core;
using PCOptimizer.Core.Broker;
using PCOptimizer.Core.Journal;
using PCOptimizer.Core.Settings;

namespace PCOptimizer.App.Services;

/// <summary>App-wide services shared by pages and the background monitor.</summary>
public static class AppServices
{
    public static BrokerClient Broker { get; } = new(Path.Combine(AppContext.BaseDirectory, "broker", "PCOptimizer.Broker.exe"));

    public static ChangeJournal UserJournal { get; } = new(AppPaths.UserJournal);

    public static AppSettings Settings { get; private set; } = SettingsStore.Load();

    public static BackgroundMonitor Monitor { get; } = new();

    public static ProfileManager Profiles { get; } = new();

    public static void SaveSettings(AppSettings settings)
    {
        Settings = settings;
        SettingsStore.Save(settings);
    }

    private static bool _restorePointThisSession;

    /// <summary>
    /// Asks the broker for a restore point before the first admin-level change of the session.
    /// Returns a note for the user (empty when nothing worth saying happened).
    /// </summary>
    public static async Task<string> EnsureRestorePointAsync()
    {
        if (_restorePointThisSession) return "";
        var r = await Broker.SendAsync(BrokerOperation.CreateRestorePoint);
        if (r.Ok) _restorePointThisSession = true;
        return r.Message;
    }
}
