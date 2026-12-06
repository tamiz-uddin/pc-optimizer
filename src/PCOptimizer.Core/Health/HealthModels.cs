namespace PCOptimizer.Core.Health;

public sealed record DiskHealth(string Name, string MediaType, string HealthStatus, long SizeBytes, int? WearPercent, int? TemperatureC, long? ReadErrors);

public sealed record MachineSecurity(bool? BitLockerOnSystemDrive, bool? TpmPresent, bool? TpmReady, bool? SecureBoot);

public sealed record BatteryHealth(long DesignCapacity, long FullChargeCapacity);

/// <summary>Health data that needs admin rights to read; collected by the broker.</summary>
public sealed record MachineHealth(List<DiskHealth> Disks, MachineSecurity Security, BatteryHealth? Battery);

public enum Severity { Good, Info, Warning, Critical }

public sealed record HealthFinding(string Area, Severity Severity, string Title, string Detail, string? ActionText = null, string? ActionTarget = null);

public sealed record UserSecurity(bool? DefenderRealtime, int? DefenderSignatureAgeDays, bool? FirewallAllOn, bool? SecureBoot, bool? Smb1ClientInstalled, bool? UacEnabled, bool? AutoUpdatesDisabledByPolicy);
