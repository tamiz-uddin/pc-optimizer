using System.Text.Json;

namespace PCOptimizer.Core.Settings;

public sealed record PerformanceProfile(
    string Id,
    string Name,
    Guid? PowerScheme,
    List<string> ThrottleApps,
    List<string> TriggerApps);

public sealed record AppSettings
{
    public bool KeepRunningInTray { get; init; } = true;
    public bool StartWithWindows { get; init; }
    public bool AlertLowDisk { get; init; } = true;
    public bool AlertRunawayProcess { get; init; } = true;
    public bool AlertMemoryPressure { get; init; } = true;
    public bool AlertPendingRestart { get; init; } = true;
    public bool ScheduledMaintenance { get; init; }
    public List<string> MaintenanceTargets { get; init; } = ["user-temp", "shader-cache"];
    public bool AutoSwitchProfiles { get; init; }
    public bool AutoEfficiencyMode { get; init; }
    public List<PerformanceProfile> Profiles { get; init; } = DefaultProfiles();

    // Opt-in AI Assistant ("Off" by default: zero network calls unless enabled by user).
    // Providers: "Off" | "BuiltIn" (100% offline heuristic) | "Ollama" | "Gemini" | "OpenAI"
    public string AiProvider { get; init; } = "Off";
    public string AiOllamaUrl { get; init; } = "http://localhost:11434";
    public string AiModel { get; init; } = "llama3.2";
    public string AiApiKeyProtected { get; init; } = "";
    public string AiOpenAiBaseUrl { get; init; } = "http://localhost:1234/v1";
    public string AiOpenAiKeyProtected { get; init; } = "";
    public string AiLanguage { get; init; } = "English"; // "English" | "Bangla"
    public string AgentAutonomyMode { get; init; } = "AskAll"; // "AskAll" | "AutoSafeReversible"

    public static List<PerformanceProfile> DefaultProfiles() =>
    [
        new("game", "Game", PowerPlans.HighPerformance, [], []),
        new("focus", "Focus", PowerPlans.Balanced, [], []),
        new("battery", "Battery saver", PowerPlans.PowerSaver, [], []),
    ];
}

public static class SettingsStore
{
    private static readonly Lock Gate = new();

    public static AppSettings Load(string? file = null)
    {
        file ??= AppPaths.SettingsFile;
        try
        {
            if (!File.Exists(file)) return new AppSettings();
            return JsonSerializer.Deserialize(File.ReadAllBytes(file), CoreJsonContext.Default.AppSettings) ?? new AppSettings();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return new AppSettings();
        }
    }

    public static void Save(AppSettings settings, string? file = null)
    {
        file ??= AppPaths.SettingsFile;
        lock (Gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            string temp = file + ".tmp";
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(settings, CoreJsonContext.Default.AppSettings));
            File.Move(temp, file, overwrite: true);
        }
    }
}

/// <summary>The built-in Windows power plan GUIDs.</summary>
public static class PowerPlans
{
    public static readonly Guid PowerSaver = new("a1841308-3541-4fab-bc81-f71556f20b4a");
    public static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    public static readonly Guid HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
}
