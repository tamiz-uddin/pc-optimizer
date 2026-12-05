using System.Diagnostics.Eventing.Reader;
using System.ServiceProcess;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Win32;
using PCOptimizer.Core.Diagnostics;
using PCOptimizer.Core.Journal;
using PCOptimizer.Core.Security;

namespace PCOptimizer.Core.Startup;

internal sealed record TaskInfo(string Path, string Name, string State, string Execute, string Arguments);

/// <summary>Lists startup entries from every place Windows starts programs, and switches them on or off.</summary>
public static class StartupManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunKey32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";

    public static List<StartupItem> ScanAll(bool includeTasks = true, bool includeServices = true)
    {
        // Kick off slower providers in parallel while reading fast Run keys & Startup folders.
        Task<List<StartupItem>>? tasksJob = includeTasks ? Task.Run(() => ScanTasks().ToList()) : null;
        Task<List<StartupItem>>? servicesJob = includeServices ? Task.Run(() => ScanServices().ToList()) : null;

        var items = new List<StartupItem>();
        items.AddRange(ScanRun(RegistryHive.CurrentUser, RunKey, StartupSource.RunUser));
        items.AddRange(ScanRun(RegistryHive.LocalMachine, RunKey, StartupSource.RunMachine));
        items.AddRange(ScanRun(RegistryHive.LocalMachine, RunKey32, StartupSource.RunMachine32));
        items.AddRange(ScanFolder(Environment.GetFolderPath(Environment.SpecialFolder.Startup), StartupSource.StartupFolderUser));
        items.AddRange(ScanFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), StartupSource.StartupFolderCommon));

        if (tasksJob is not null) items.AddRange(tasksJob.GetAwaiter().GetResult());
        if (servicesJob is not null) items.AddRange(servicesJob.GetAwaiter().GetResult());
        return items;
    }

    /// <summary>Items only an administrator can change. The broker re-scans these to resolve an ID.</summary>
    public static List<StartupItem> ScanMachine() => ScanAll().Where(i => i.RequiresElevation).ToList();

    public static string MakeId(StartupSource source, string name, string command) =>
        StableId.For($"{source}|{name}|{command}");

    // ---------- Registry Run keys ----------

    private static IEnumerable<StartupItem> ScanRun(RegistryHive hive, string keyPath, StartupSource source)
    {
        var result = new List<StartupItem>();
        using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var key = root.OpenSubKey(keyPath);
        if (key is null) return result;
        using var approved = root.OpenSubKey(StartupApproved.KeyFor(source));

        foreach (string name in key.GetValueNames())
        {
            if (string.IsNullOrEmpty(name)) continue;
            string command = key.GetValue(name)?.ToString() ?? "";
            bool enabled = StartupApproved.IsEnabled(approved?.GetValue(name) as byte[]);
            result.Add(Describe(source, name, command, enabled, StartupApproved.IsMachineHive(source)));
        }
        return result;
    }

    // ---------- Startup folders ----------

    private static IEnumerable<StartupItem> ScanFolder(string folder, StartupSource source)
    {
        var result = new List<StartupItem>();
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return result;
        var hive = StartupApproved.IsMachineHive(source) ? RegistryHive.LocalMachine : RegistryHive.CurrentUser;
        using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var approved = root.OpenSubKey(StartupApproved.KeyFor(source));

        foreach (var file in new DirectoryInfo(folder).EnumerateFiles())
        {
            if (file.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
            if (file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            bool enabled = StartupApproved.IsEnabled(approved?.GetValue(file.Name) as byte[]);
            var item = Describe(source, file.Name, file.FullName, enabled, StartupApproved.IsMachineHive(source));
            result.Add(item);
        }
        return result;
    }

    // ---------- Scheduled tasks ----------

    private const string TaskScript = """
        $tasks = Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object {
            $_.TaskPath -notlike '\Microsoft\*' -and
            ($_.Triggers | Where-Object { $_.CimClass.CimClassName -in @('MSFT_TaskLogonTrigger','MSFT_TaskBootTrigger') })
        }
        $out = @($tasks | ForEach-Object {
            $a = @($_.Actions)[0]
            [pscustomobject]@{ Path = [string]$_.TaskPath; Name = [string]$_.TaskName; State = [string]$_.State; Execute = [string]$a.Execute; Arguments = [string]$a.Arguments }
        })
        ConvertTo-Json -InputObject $out -Compress
        """;

    private static IEnumerable<StartupItem> ScanTasks()
    {
        var run = Tools.PowerShell(TaskScript, TimeSpan.FromSeconds(30));
        if (!run.Ok || string.IsNullOrWhiteSpace(run.Output)) return [];
        List<TaskInfo>? tasks;
        try { tasks = JsonSerializer.Deserialize(run.Output.Trim(), CoreJsonContext.Default.ListTaskInfo); }
        catch (JsonException) { return []; }

        return (tasks ?? []).Select(t =>
        {
            string fullName = t.Path + t.Name;
            string command = string.IsNullOrEmpty(t.Arguments) ? t.Execute : $"{t.Execute} {t.Arguments}";
            bool enabled = !t.State.Equals("Disabled", StringComparison.OrdinalIgnoreCase);
            return Describe(StartupSource.ScheduledTask, fullName, command, enabled, elevated: true);
        }).ToList();
    }

    // ---------- Services ----------

    // Built-in deny list of critical Windows & security services that must never be offered or modified.
    private static readonly HashSet<string> ProtectedServices = new(StringComparer.OrdinalIgnoreCase)
    {
        "WinDefend", "WdNisSvc", "Sense", "SecurityHealthService", "mpssvc", "BFE",
        "RpcSs", "RpcEptMapper", "DcomLaunch", "LSM", "EventLog", "PlugPlay", "Power",
        "ProfSvc", "SamSs", "Schedule", "SystemEventsBroker", "UserManager", "CryptSvc",
        "wuauserv", "UsoSvc", "WaaSMedicSvc", "TrustedInstaller", "BITS", "Dhcp", "Dnscache",
        "LanmanWorkstation", "LanmanServer", "Netman", "NlaSvc", "nsi", "TermService",
        "VaultSvc", "Winmgmt", "AudioSrv", "AudioEndpointBuilder", "CoreMessagingRegistrar",
        "BrokerInfrastructure", "StateRepository", "DeviceInstall", "FontCache",
        "TimeBrokerSvc", "W32Time", "gpsvc", "KeyIso", "Netlogon", "NcbService",
    };

    public static bool IsProtectedService(string serviceName) => ProtectedServices.Contains(serviceName);

    private static IEnumerable<StartupItem> ScanServices()
    {
        var result = new List<StartupItem>();
        ServiceController[] services;
        try { services = ServiceController.GetServices(); }
        catch (InvalidOperationException) { return result; }

        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        foreach (var svc in services)
        {
            using (svc)
            {
                if (IsProtectedService(svc.ServiceName)) continue;

                ServiceStartMode mode;
                try { mode = svc.StartType; }
                catch (InvalidOperationException) { continue; }
                if (mode is not (ServiceStartMode.Automatic or ServiceStartMode.Manual)) continue;

                using var key = root.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{svc.ServiceName}");
                string image = key?.GetValue("ImagePath", "", RegistryValueOptions.None)?.ToString() ?? "";
                string? exe = CommandLine.ExtractExecutable(image);
                // Windows' own services live under %windir%; this list is for third-party ones.
                if (exe is null || Authenticode.IsUnderWindows(exe)) continue;

                var item = Describe(StartupSource.Service, svc.ServiceName, image, mode == ServiceStartMode.Automatic, elevated: true);
                result.Add(item with { Name = $"{svc.DisplayName} ({svc.ServiceName})" , Id = MakeId(StartupSource.Service, svc.ServiceName, image) });
            }
        }
        return result;
    }

    public static string ServiceNameOf(StartupItem item)
    {
        // Name is "Display (ServiceName)".
        int open = item.Name.LastIndexOf('(');
        return open >= 0 && item.Name.EndsWith(')') ? item.Name[(open + 1)..^1] : item.Name;
    }

    // ---------- Shared ----------

    private static StartupItem Describe(StartupSource source, string name, string command, bool enabled, bool elevated)
    {
        string? exe = CommandLine.ExtractExecutable(command);
        string? publisher = null;
        bool? signed = null;
        if (exe is not null && File.Exists(exe) && !exe.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            publisher = Authenticode.CompanyName(exe);
            signed = Authenticode.IsUnderWindows(exe) ? true : Authenticode.IsSigned(exe);
        }
        return new StartupItem(MakeId(source, name, command), source, name, command, exe, publisher, signed, enabled, elevated);
    }

    // ---------- Changing ----------

    /// <summary>
    /// Switches an item on or off and records how to undo it. Run-key and Startup-folder items
    /// use StartupApproved (reversible, nothing removed). Machine items require an elevated caller.
    /// </summary>
    public static (bool Ok, string Message) SetEnabled(StartupItem item, bool enabled, ChangeJournal journal)
    {
        string verb = enabled ? "Enabled" : "Disabled";
        try
        {
            switch (item.Source)
            {
                case StartupSource.ScheduledTask:
                {
                    var r = Tools.Run(Tools.System32("schtasks.exe"), ["/Change", "/TN", item.Name, enabled ? "/ENABLE" : "/DISABLE"], TimeSpan.FromSeconds(30));
                    if (!r.Ok) return (false, $"Task Scheduler refused the change ({r.ExitCode}).");
                    journal.Add($"{verb} startup task {item.Name}", UndoKind.ScheduledTask, new UndoData(Name: item.Name, PreviousEnabled: item.Enabled), item.RequiresElevation);
                    return (true, $"{verb} {item.Name}.");
                }
                case StartupSource.Service:
                {
                    string service = ServiceNameOf(item);
                    var r = SetServiceStart(service, enabled ? "auto" : "demand");
                    if (!r) return (false, "The service start type could not be changed.");
                    journal.Add($"Set service {service} to {(enabled ? "Automatic" : "Manual")}", UndoKind.ServiceStartType,
                        new UndoData(Name: service, PreviousStartType: item.Enabled ? "auto" : "demand"), true);
                    return (true, $"{service} now starts {(enabled ? "automatically" : "only when needed")}.");
                }
                default:
                {
                    var hive = StartupApproved.IsMachineHive(item.Source) ? RegistryHive.LocalMachine : RegistryHive.CurrentUser;
                    string keyPath = StartupApproved.KeyFor(item.Source);
                    using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                    using var key = root.CreateSubKey(keyPath, writable: true);
                    byte[]? previous = key.GetValue(item.Name) as byte[];
                    key.SetValue(item.Name, StartupApproved.Encode(enabled, DateTime.UtcNow), RegistryValueKind.Binary);
                    journal.Add($"{verb} startup item {item.Name}", UndoKind.StartupApproved,
                        new UndoData(Hive: hive.ToString(), KeyPath: keyPath, ValueName: item.Name,
                            PreviousBase64: previous is null ? null : Convert.ToBase64String(previous)), item.RequiresElevation);
                    return (true, $"{verb} {item.Name}.");
                }
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            Log.Error("Startup change failed", e);
            return (false, "Windows refused the change.");
        }
    }

    internal static bool SetServiceStart(string service, string mode)
    {
        if (mode is not ("auto" or "demand") || IsProtectedService(service)) return false;
        var r = Tools.Run(Tools.System32("sc.exe"), ["config", service, "start=", mode], TimeSpan.FromSeconds(30));
        return r.Ok;
    }

    // ---------- Boot performance ----------

    private const string PerfLog = "Microsoft-Windows-Diagnostics-Performance/Operational";

    /// <summary>Reads boot times (event 100) and apps that slowed boot (event 101). May need admin rights.</summary>
    public static (List<BootRecord> Boots, List<BootDegradation> Degradations) ReadBootPerformance(int maxBoots = 30)
    {
        var boots = new List<BootRecord>();
        var slow = new List<BootDegradation>();
        var query = new EventLogQuery(PerfLog, PathType.LogName, "*[System[(EventID=100 or EventID=101)]]") { ReverseDirection = true };
        using var reader = new EventLogReader(query);
        for (EventRecord? record = reader.ReadEvent(); record is not null; record = reader.ReadEvent())
        {
            using (record)
            {
                var data = EventData(record.ToXml());
                var time = record.TimeCreated is { } t ? new DateTimeOffset(t) : DateTimeOffset.MinValue;
                if (record.Id == 100 && boots.Count < maxBoots)
                    boots.Add(new BootRecord(time, Long(data, "BootTime"), Long(data, "MainPathBootTime")));
                else if (record.Id == 101 && slow.Count < 200)
                    slow.Add(new BootDegradation(time, data.GetValueOrDefault("Name") ?? "", data.GetValueOrDefault("FriendlyName") ?? "", Long(data, "DegradationTime")));
            }
            if (boots.Count >= maxBoots && slow.Count >= 200) break;
        }
        return (boots, slow);
    }

    /// <summary>Attaches the most recent boot delay recorded for each item's executable.</summary>
    public static List<StartupItem> WithImpact(IEnumerable<StartupItem> items, IReadOnlyList<BootDegradation> slow)
    {
        var latest = slow.GroupBy(s => s.FileName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(s => s.Time).First().DegradationMs, StringComparer.OrdinalIgnoreCase);
        return items.Select(i => i.ExecutablePath is { } exe && latest.TryGetValue(Path.GetFileName(exe), out long ms)
            ? i with { ImpactMs = ms } : i).ToList();
    }

    internal static Dictionary<string, string> EventData(string xml)
    {
        var doc = XDocument.Parse(xml);
        return doc.Descendants().Where(e => e.Name.LocalName == "Data" && e.Attribute("Name") is not null)
            .GroupBy(e => e.Attribute("Name")!.Value)
            .ToDictionary(g => g.Key, g => g.First().Value);
    }

    private static long Long(Dictionary<string, string> data, string key) =>
        data.TryGetValue(key, out var v) && long.TryParse(v, out long n) ? n : 0;
}

public static class CommandLine
{
    /// <summary>Best-effort executable path from a command line (env vars expanded).</summary>
    public static string? ExtractExecutable(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        string c = Environment.ExpandEnvironmentVariables(command.Trim());
        if (c.StartsWith(@"\??\", StringComparison.Ordinal)) c = c[4..];
        if (c.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
            c = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + c[11..];
        else if (c.StartsWith(@"System32\", StringComparison.OrdinalIgnoreCase) || c.StartsWith(@"SysWOW64\", StringComparison.OrdinalIgnoreCase))
            c = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), c);

        if (c.StartsWith('"'))
        {
            int end = c.IndexOf('"', 1);
            return end > 1 ? c[1..end] : null;
        }

        foreach (var ext in new[] { ".exe", ".lnk", ".bat", ".cmd", ".com" })
        {
            int i = c.IndexOf(ext, StringComparison.OrdinalIgnoreCase);
            if (i > 0 && (i + ext.Length == c.Length || c[i + ext.Length] == ' '))
                return c[..(i + ext.Length)];
        }

        int space = c.IndexOf(' ');
        return space > 0 ? c[..space] : c;
    }

    /// <summary>Splits an uninstall command line into executable and arguments.</summary>
    public static (string Exe, string Args)? Split(string? command)
    {
        string? exe = ExtractExecutable(command);
        if (exe is null) return null;
        string c = Environment.ExpandEnvironmentVariables(command!.Trim());
        int idx = c.IndexOf(exe, StringComparison.OrdinalIgnoreCase);
        string rest = idx >= 0 ? c[(idx + exe.Length)..] : "";
        return (exe, rest.TrimStart('"').Trim());
    }
}
