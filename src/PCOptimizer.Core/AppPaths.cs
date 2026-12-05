namespace PCOptimizer.Core;

/// <summary>Where the app and the broker keep their files.</summary>
public static class AppPaths
{
    /// <summary>Per-user data: settings, the user change journal, logs, registry backups.</summary>
    public static string UserData { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCOptimizer");

    /// <summary>Machine data written only by the elevated broker. Must be admin-only (see SecureFolder).</summary>
    public static string MachineData { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PCOptimizer");

    public static string SettingsFile => Path.Combine(UserData, "settings.json");
    public static string UserJournal => Path.Combine(UserData, "journal.json");
    public static string ActivityHistory => Path.Combine(UserData, "activity.json");
    public static string AgentSessions => Path.Combine(UserData, "agent-sessions.json");
    public static string UserLogs => Path.Combine(UserData, "logs");
    public static string Backups => Path.Combine(UserData, "backups");
    public static string MachineJournal => Path.Combine(MachineData, "journal.json");
    public static string MachineLogs => Path.Combine(MachineData, "logs");
}
