namespace PCOptimizer.Core.Startup;

public enum StartupSource
{
    RunUser,
    RunMachine,
    RunMachine32,
    StartupFolderUser,
    StartupFolderCommon,
    ScheduledTask,
    Service,
}

public sealed record StartupItem(
    string Id,
    StartupSource Source,
    string Name,
    string Command,
    string? ExecutablePath,
    string? Publisher,
    bool? Signed,
    bool Enabled,
    bool RequiresElevation)
{
    public long? ImpactMs { get; init; }

    public string SourceText => Source switch
    {
        StartupSource.RunUser => "Registry (this user)",
        StartupSource.RunMachine => "Registry (all users)",
        StartupSource.RunMachine32 => "Registry (all users, 32-bit)",
        StartupSource.StartupFolderUser => "Startup folder (this user)",
        StartupSource.StartupFolderCommon => "Startup folder (all users)",
        StartupSource.ScheduledTask => "Scheduled task",
        StartupSource.Service => "Service",
        _ => Source.ToString(),
    };
}

/// <summary>One boot, from Diagnostics-Performance event 100.</summary>
public sealed record BootRecord(DateTimeOffset Time, long BootMs, long MainPathMs);

/// <summary>An app that slowed a boot, from Diagnostics-Performance event 101.</summary>
public sealed record BootDegradation(DateTimeOffset Time, string FileName, string FriendlyName, long DegradationMs);
