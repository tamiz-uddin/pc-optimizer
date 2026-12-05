using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using PCOptimizer.Core;
using PCOptimizer.Core.AI;
using PCOptimizer.Core.Apps;
using PCOptimizer.Core.Broker;
using PCOptimizer.Core.Cleaning;
using PCOptimizer.Core.Diagnostics;
using PCOptimizer.Core.Health;
using PCOptimizer.Core.Intelligence;
using PCOptimizer.Core.Journal;
using PCOptimizer.Core.Monitoring;
using PCOptimizer.Core.Performance;
using PCOptimizer.Core.Settings;
using PCOptimizer.Core.Startup;

namespace PCOptimizer.App.Services;

public sealed record ActionExecutionResult(
    bool Ok,
    string Title,
    string Message,
    long BytesFreed = 0,
    string? UndoJournalEntryId = null,
    bool UndoRequiresElevation = false);

public sealed record TelemetrySnapshot(
    double CpuPercent,
    double MemoryPercent,
    long SystemDriveFreeBytes,
    string ActivePlan,
    string ActiveProfile);

/// <summary>
/// Executes 10 whitelisted read-only tools for the AI Agent loop and 14 safe user-approved
/// action tools (enforcing opaque IDs, protected lists, broker boundaries, and change journaling).
/// </summary>
public static class AgentExecutor
{
    private static readonly HashSet<string> AllowedPages = new(StringComparer.OrdinalIgnoreCase)
    {
        "dashboard", "agent", "health", "processes", "activity", "performance",
        "startup", "cleaner", "storage", "apps", "history", "settings",
    };

    // Opaque ID -> SmartStorageAdvisor item discovered during this session (no free-form paths ever accepted).
    private static readonly ConcurrentDictionary<string, StorageRecommendation> AdvisorItems = new(StringComparer.OrdinalIgnoreCase);

    public static TelemetrySnapshot CaptureMetricsSnapshot()
    {
        var sys = AppServices.Monitor.LatestSystem;
        var mem = sys?.Memory ?? SystemMonitor.Memory();
        string sysDrive = (Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\").TrimEnd('\\');
        long free = SystemMonitor.ReadDrives().FirstOrDefault(d => d.Name.Equals(sysDrive, StringComparison.OrdinalIgnoreCase))?.FreeBytes ?? 0;
        string plan = PowerPlanManager.List().FirstOrDefault(p => p.Active)?.Name ?? "Balanced";
        string profile = AppServices.Profiles.ActiveId ?? "Standard";
        return new TelemetrySnapshot(sys?.CpuPercent ?? 0, mem.UsedPercent, free, plan, profile);
    }

    public static string FormatVerificationDelta(TelemetrySnapshot before, TelemetrySnapshot after, long totalBytesFreed)
    {
        var parts = new List<string>();
        if (totalBytesFreed > 0) parts.Add($"Freed {ByteSize.Format(totalBytesFreed)}");
        long driveGain = after.SystemDriveFreeBytes - before.SystemDriveFreeBytes;
        if (totalBytesFreed == 0 && driveGain > 1024 * 1024) parts.Add($"System drive +{ByteSize.Format(driveGain)} free");
        if (Math.Abs(after.MemoryPercent - before.MemoryPercent) >= 1.0)
            parts.Add($"RAM {before.MemoryPercent:0}% → {after.MemoryPercent:0}%");
        if (!string.Equals(before.ActivePlan, after.ActivePlan, StringComparison.OrdinalIgnoreCase))
            parts.Add($"Power: {before.ActivePlan} → {after.ActivePlan}");
        if (!string.Equals(before.ActiveProfile, after.ActiveProfile, StringComparison.OrdinalIgnoreCase))
            parts.Add($"Profile: {before.ActiveProfile} → {after.ActiveProfile}");
        return parts.Count == 0 ? $"Verified: CPU {after.CpuPercent:0}% · RAM {after.MemoryPercent:0}%" : "Verified impact: " + string.Join(" · ", parts);
    }

    // ---------- 10 Read-Only Inspection Tools ----------

    public static Task<string> ExecuteReadToolAsync(AgentToolCall call, CancellationToken ct) =>
        call.Tool.ToLowerInvariant() switch
        {
            "get_system_status" => Task.Run(ReadSystemStatus, ct),
            "get_top_processes" => Task.Run(ReadTopProcesses, ct),
            "run_health_check" => Task.Run(ReadHealthCheck, ct),
            "scan_cleanup_targets" => Task.Run(ScanCleanupTargets, ct),
            "list_startup_items" => Task.Run(ReadStartupItems, ct),
            "get_activity_spikes" => Task.Run(ReadActivitySpikes, ct),
            "analyze_storage_advisor" => Task.Run(() => ReadStorageAdvisor(ct), ct),
            "list_winget_updates" => Task.Run(ReadWingetUpdates, ct),
            "list_installed_apps" => Task.Run(() => ReadInstalledApps(call.Arg), ct),
            "list_recent_history" => Task.Run(ReadRecentHistory, ct),
            _ => Task.FromResult($"Tool '{call.Tool}' is not an allowed read-only tool."),
        };

    private static string ReadSystemStatus()
    {
        var sb = new StringBuilder();
        var sys = AppServices.Monitor.LatestSystem;
        var mem = sys?.Memory ?? SystemMonitor.Memory();
        var (limit, avail) = SystemMonitor.ReadCommit();
        double commitPct = limit > 0 ? (limit - avail) * 100.0 / limit : 0;
        var up = TimeSpan.FromMilliseconds(Environment.TickCount64);

        sb.AppendLine($"CPU: {(sys is not null ? $"{sys.CpuPercent:0.0}%" : "sampling")}");
        sb.AppendLine($"RAM: {mem.UsedPercent:0.0}% ({ByteSize.Format((long)mem.UsedBytes)} / {ByteSize.Format((long)mem.TotalBytes)}), Commit: {commitPct:0.0}%");
        sb.AppendLine($"Uptime: {up.Days}d {up.Hours}h {up.Minutes}m");

        var activePlan = PowerPlanManager.List().FirstOrDefault(p => p.Active)?.Name ?? "Unknown";
        sb.AppendLine($"Power plan: {activePlan}; Active profile: {AppServices.Profiles.ActiveId ?? "none"}");

        foreach (var d in SystemMonitor.ReadDrives())
            sb.AppendLine($"Drive {d.Name}: {ByteSize.Format(d.FreeBytes)} free of {ByteSize.Format(d.TotalBytes)} ({d.UsedPercent:0}% used)");

        var leaks = AppServices.Monitor.LatestAnomalies;
        if (leaks.Count > 0)
            foreach (var a in leaks) sb.AppendLine($"Memory leak warning: {a.Summary}");

        return sb.ToString().Trim();
    }

    private static string ReadTopProcesses()
    {
        var all = AppServices.Monitor.Latest;
        if (all.Count == 0) return "No process sample available yet.";

        var top = all.OrderByDescending(p => p.CpuPercent).Take(8)
            .Concat(all.OrderByDescending(p => p.WorkingSetBytes).Take(8))
            .DistinctBy(p => p.Pid)
            .Take(15)
            .ToList();

        var sb = new StringBuilder();
        sb.AppendLine($"Total running processes: {all.Count}");
        foreach (var p in top)
        {
            string type = p.HasWindow ? "App" : "Background";
            string eco = EfficiencyState.IsOn(p.Pid) ? ", Eco=On" : "";
            string prot = ProcessThrottler.CanThrottle(p.Name) ? "" : ", ProtectedWindows";
            sb.AppendLine($"- PID={p.Pid} Name={p.Name} CPU={p.CpuPercent:0.0}% RAM={ByteSize.Format(p.WorkingSetBytes)} GPU={p.GpuPercent:0.0}% ({type}{eco}{prot})");
        }
        return sb.ToString().Trim();
    }

    private static string ReadHealthCheck()
    {
        var basics = HealthChecker.CheckBasics();
        var sec = HealthChecker.SecurityFindings(HealthChecker.ReadUserSecurity(), null);
        var sb = new StringBuilder();
        foreach (var f in basics.Concat(sec))
            sb.AppendLine($"- [{f.Severity}] {f.Area}: {f.Title}" + (string.IsNullOrEmpty(f.Detail) ? "" : $" ({f.Detail})"));
        return sb.ToString().Trim();
    }

    private static string ScanCleanupTargets()
    {
        var sb = new StringBuilder();
        foreach (var t in CleanupCatalog.Build())
        {
            if (t.RequiresElevation)
            {
                if (t.Id is "windows-temp" or "windows-update" or "delivery-optimisation" or "error-reports")
                    sb.AppendLine($"- ID={t.Id} ({t.DisplayName}) [Admin/UAC target]");
                continue;
            }
            if (t.Id == CleanupCatalog.RecycleBinId)
            {
                var (bytes, items) = RecycleBin.Query();
                sb.AppendLine($"- ID={t.Id} (Recycle Bin): {ByteSize.Format(bytes)} ({items} items) [do not clean unless explicitly requested]");
                continue;
            }
            long size = t.Paths.Sum(FolderCleaner.MeasureBytes);
            if (size > 0)
                sb.AppendLine($"- ID={t.Id} ({t.DisplayName}, {t.Category}): {ByteSize.Format(size)}");
        }
        return sb.Length == 0 ? "No reclaimable user caches found." : sb.ToString().Trim();
    }

    private static string ReadStartupItems()
    {
        var items = StartupManager.ScanAll().Take(35).ToList();
        if (items.Count == 0) return "No startup items found.";
        var sb = new StringBuilder();
        foreach (var i in items)
        {
            string state = i.Enabled ? "Enabled" : "Disabled";
            string sig = i.Signed switch { true => "Signed", false => "Unsigned", null => "UnknownSig" };
            string admin = i.RequiresElevation ? "Admin" : "User";
            sb.AppendLine($"- Id={i.Id} Name={i.Name} State={state} Source={i.SourceText} Publisher={i.Publisher ?? "Unknown"} ({sig}, {admin})");
        }
        return sb.ToString().Trim();
    }

    private static string ReadActivitySpikes()
    {
        var points = AppServices.Monitor.History.Snapshot();
        if (points.Count == 0) return "No 24-hour activity history recorded yet.";
        var spikes = SpikeAnalyzer.FindSpikes(points);
        if (spikes.Count == 0) return $"Analyzed {points.Count} recorded points; no major CPU spikes detected.";

        var sb = new StringBuilder();
        sb.AppendLine($"Found {spikes.Count} notable CPU spike(s) across {points.Count} samples:");
        foreach (var s in spikes)
            sb.AppendLine($"- {s.Time:HH:mm:ss}: {s.Summary}");
        return sb.ToString().Trim();
    }

    private static string ReadStorageAdvisor(CancellationToken ct)
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string downloads = Path.Combine(profile, "Downloads");
        var list = SmartStorageAdvisor.Analyze(profile, downloads, ct: ct).Take(15).ToList();
        AdvisorItems.Clear();
        if (list.Count == 0) return "No stale developer folders or old large Downloads found.";

        var sb = new StringBuilder();
        sb.AppendLine($"Found {list.Count} stale storage suggestion(s) totaling {ByteSize.Format(list.Sum(r => r.Bytes))}:");
        foreach (var item in list)
        {
            string id = StableId.For(item.Path);
            AdvisorItems[id] = item;
            sb.AppendLine($"- Id={id} Name={item.Name} Size={ByteSize.Format(item.Bytes)} Category={item.Category} AgeDays={item.DaysUntouched}");
        }
        return sb.ToString().Trim();
    }

    private static string ReadWingetUpdates()
    {
        var updates = Winget.ListUpgrades();
        if (updates is null) return "winget is not installed or timed out.";
        if (updates.Count == 0) return "All winget-tracked apps are up to date.";

        var sb = new StringBuilder();
        sb.AppendLine($"Found {updates.Count} available winget update(s):");
        foreach (var u in updates.Take(20))
            sb.AppendLine($"- Id={u.Id} Name={u.Name} Version={u.Version} -> {u.Available}");
        return sb.ToString().Trim();
    }

    private static string ReadInstalledApps(string? filter)
    {
        var apps = InstalledApps.List();
        IEnumerable<InstalledApp> query = apps;
        if (!string.IsNullOrWhiteSpace(filter))
            query = query.Where(a => a.Name.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase)
                || (a.Publisher?.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase) ?? false));

        var shown = query.OrderByDescending(a => a.SizeBytes ?? 0).Take(25).ToList();
        if (shown.Count == 0) return "No matching installed desktop apps found.";
        var sb = new StringBuilder();
        sb.AppendLine($"Total installed desktop apps: {apps.Count} (showing {shown.Count}):");
        foreach (var a in shown)
            sb.AppendLine($"- {a.Name} ({a.Version ?? "?"}) by {a.Publisher ?? "Unknown"} · {(a.SizeBytes is long s ? ByteSize.Format(s) : "size unknown")}");
        return sb.ToString().Trim();
    }

    private static string ReadRecentHistory()
    {
        var entries = AppServices.UserJournal.Load().OrderByDescending(e => e.Time).Take(15).ToList();
        if (entries.Count == 0) return "No recent user changes in Change Journal.";
        var sb = new StringBuilder();
        foreach (var e in entries)
        {
            bool reversible = e.Kind != UndoKind.None && !e.Undone;
            sb.AppendLine($"- Id={e.Id} Desc={e.Description} Reversible={reversible} Undone={e.Undone}");
        }
        return sb.ToString().Trim();
    }

    // ---------- 14 User-Approved Action Tools ----------

    public static async Task<ActionExecutionResult> ExecuteActionAsync(AgentProposedAction action, CancellationToken ct)
    {
        try
        {
            return action.Tool.ToLowerInvariant() switch
            {
                "clean_user_target" => await Task.Run(() => CleanUserTarget(action), ct),
                "clean_system_target" => await CleanSystemTargetAsync(action, ct),
                "flush_dns" => await FlushDnsAsync(action, ct),
                "throttle_process" => await Task.Run(() => ThrottleProcess(action), ct),
                "end_process" => await Task.Run(() => EndProcess(action), ct),
                "activate_profile" => await Task.Run(() => ActivateProfile(action), ct),
                "set_power_plan" => await Task.Run(() => SetPowerPlan(action), ct),
                "set_startup_item" => await SetStartupItemAsync(action, ct),
                "navigate_page" => NavigatePage(action),
                "recycle_advisor_item" => await Task.Run(() => RecycleAdvisorItem(action), ct),
                "upgrade_app" => await Task.Run(() => UpgradeApp(action), ct),
                "undo_history_entry" => await UndoHistoryEntryAsync(action, ct),
                "create_restore_point" => await CreateRestorePointAsync(action, ct),
                "run_full_hardware_health" => await RunFullHardwareHealthAsync(action, ct),
                _ => new ActionExecutionResult(false, action.Title, $"Unsupported action tool '{action.Tool}'."),
            };
        }
        catch (Exception e)
        {
            Log.Error($"AI Agent action {action.Tool} failed", e);
            return new ActionExecutionResult(false, action.Title, e.Message);
        }
    }

    private static ActionExecutionResult CleanUserTarget(AgentProposedAction action)
    {
        string id = action.Arg?.Trim() ?? "";
        var target = CleanupCatalog.Build().FirstOrDefault(t =>
            t.Id.Equals(id, StringComparison.OrdinalIgnoreCase) && !t.RequiresElevation && t.Id != CleanupCatalog.RecycleBinId);
        if (target is null)
            return new ActionExecutionResult(false, action.Title, $"'{id}' is not a valid safe user cleanup target.");

        var res = target.Paths.Aggregate(CleanResult.Empty, (acc, p) => acc + FolderCleaner.EmptyFolder(p));
        AppServices.UserJournal.Add($"AI Agent cleaned {target.DisplayName}: {ByteSize.Format(res.BytesFreed)}", UndoKind.None, null, false);
        string skipped = res.Failures > 0 ? $" ({res.Failures} in use skipped)" : "";
        return new ActionExecutionResult(true, action.Title, $"Freed {ByteSize.Format(res.BytesFreed)} from {target.DisplayName} ({res.FilesDeleted} files{skipped}).", res.BytesFreed);
    }

    private static async Task<ActionExecutionResult> CleanSystemTargetAsync(AgentProposedAction action, CancellationToken ct)
    {
        string id = action.Arg?.Trim().ToLowerInvariant() ?? "";
        BrokerOperation? op = id switch
        {
            "windows-temp" => BrokerOperation.CleanWindowsTemp,
            "windows-update" => BrokerOperation.CleanWindowsUpdateCache,
            "delivery-optimisation" => BrokerOperation.CleanDeliveryOptimisation,
            "error-reports" => BrokerOperation.CleanSystemErrorReports,
            _ => null,
        };
        if (op is null)
            return new ActionExecutionResult(false, action.Title, $"System target '{id}' is not permitted via AI Agent (run it manually from Cleaner).");

        var res = await AppServices.Broker.SendAsync(op.Value, ct);
        return new ActionExecutionResult(res.Ok, action.Title, res.Message, res.BytesFreed);
    }

    private static async Task<ActionExecutionResult> FlushDnsAsync(AgentProposedAction action, CancellationToken ct)
    {
        var res = await AppServices.Broker.SendAsync(BrokerOperation.FlushDns, ct);
        return new ActionExecutionResult(res.Ok, action.Title, res.Message);
    }

    private static ActionExecutionResult ThrottleProcess(AgentProposedAction action)
    {
        string target = action.Arg?.Trim() ?? "";
        bool enable = !string.Equals(action.Arg2?.Trim(), "off", StringComparison.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(target))
            return new ActionExecutionResult(false, action.Title, "No process name or PID provided.");

        if (int.TryParse(target, out int pid))
        {
            string name;
            try { using var p = Process.GetProcessById(pid); name = p.ProcessName; }
            catch (ArgumentException) { return new ActionExecutionResult(false, action.Title, $"Process PID {pid} is no longer running."); }

            if (!ProcessThrottler.CanThrottle(name))
                return new ActionExecutionResult(false, action.Title, $"{name} is a protected Windows component and cannot be throttled.");
            bool ok = ProcessThrottler.SetEfficiency(pid, enable);
            if (ok) EfficiencyState.Mark(pid, enable);
            return new ActionExecutionResult(ok, action.Title, ok
                ? $"{name} (PID {pid}) {(enable ? "put in Efficiency Mode" : "restored to normal priority")}."
                : $"Windows did not allow changing {name}.");
        }

        string procName = Path.GetFileNameWithoutExtension(target);
        if (!ProcessThrottler.CanThrottle(procName))
            return new ActionExecutionResult(false, action.Title, $"{procName} is a protected Windows component and cannot be throttled.");

        int count = ProcessThrottler.SetEfficiencyByName([procName], enable);
        foreach (var p in Process.GetProcessesByName(procName))
        {
            using (p) EfficiencyState.Mark(p.Id, enable);
        }
        return count > 0
            ? new ActionExecutionResult(true, action.Title, $"{count} instance(s) of {procName} {(enable ? "put in Efficiency Mode" : "restored to normal priority")}.")
            : new ActionExecutionResult(false, action.Title, $"No throttleable running process named '{procName}' was found.");
    }

    private static ActionExecutionResult EndProcess(AgentProposedAction action)
    {
        if (!int.TryParse(action.Arg?.Trim(), out int pid) || string.IsNullOrWhiteSpace(action.Arg2))
            return new ActionExecutionResult(false, action.Title, "Ending a process requires both an exact PID and process name.");

        string expectedName = Path.GetFileNameWithoutExtension(action.Arg2.Trim());
        if (!ProcessThrottler.CanThrottle(expectedName))
            return new ActionExecutionResult(false, action.Title, $"{expectedName} is a protected Windows component and will not be ended.");

        try
        {
            using var p = Process.GetProcessById(pid);
            if (!string.Equals(p.ProcessName, expectedName, StringComparison.OrdinalIgnoreCase))
                return new ActionExecutionResult(false, action.Title, $"{expectedName} (PID {pid}) has already exited.");
            p.Kill();
            AppServices.UserJournal.Add($"AI Agent ended process {expectedName} (PID {pid})", UndoKind.None, null, false);
            return new ActionExecutionResult(true, action.Title, $"Ended {expectedName} (PID {pid}).");
        }
        catch (ArgumentException) { return new ActionExecutionResult(false, action.Title, $"{expectedName} has already exited."); }
        catch (System.ComponentModel.Win32Exception) { return new ActionExecutionResult(false, action.Title, $"Windows did not allow ending {expectedName}."); }
        catch (InvalidOperationException) { return new ActionExecutionResult(false, action.Title, $"{expectedName} has already exited."); }
    }

    private static ActionExecutionResult ActivateProfile(AgentProposedAction action)
    {
        string id = action.Arg?.Trim().ToLowerInvariant() ?? "";
        if (id is "off" or "none" or "deactivate")
        {
            string msg = AppServices.Profiles.Deactivate();
            return new ActionExecutionResult(true, action.Title, msg);
        }

        var profile = AppServices.Settings.Profiles.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (profile is null)
            return new ActionExecutionResult(false, action.Title, $"Profile '{id}' was not found.");

        string result = AppServices.Profiles.Activate(profile);
        var lastEntry = AppServices.UserJournal.Load().LastOrDefault(e => e.Kind == UndoKind.PowerScheme && !e.Undone);
        return new ActionExecutionResult(true, action.Title, result, 0, lastEntry?.Id);
    }

    private static ActionExecutionResult SetPowerPlan(AgentProposedAction action)
    {
        string key = action.Arg?.Trim().ToLowerInvariant() ?? "";
        (Guid? guid, string label) = key switch
        {
            "high_performance" or "high" => ((Guid?)PowerPlans.HighPerformance, "High performance"),
            "balanced" => ((Guid?)PowerPlans.Balanced, "Balanced"),
            "power_saver" or "saver" or "battery" => ((Guid?)PowerPlans.PowerSaver, "Power saver"),
            _ => ((Guid?)null, ""),
        };
        if (guid is null)
            return new ActionExecutionResult(false, action.Title, $"Unknown power plan '{key}'.");

        Guid? previous = PowerPlanManager.GetActive();
        if (!PowerPlanManager.SetActive(guid.Value))
            return new ActionExecutionResult(false, action.Title, $"Could not activate {label} (it may not exist on this PC).");

        string? undoId = null;
        if (previous is Guid prev && prev != guid.Value)
        {
            var entry = AppServices.UserJournal.Add($"AI Agent switched power plan to {label}", UndoKind.PowerScheme, new UndoData(PreviousGuid: prev), false);
            undoId = entry.Id;
        }

        return new ActionExecutionResult(true, action.Title, $"Power plan set to {label}.", 0, undoId);
    }

    private static async Task<ActionExecutionResult> SetStartupItemAsync(AgentProposedAction action, CancellationToken ct)
    {
        string id = action.Arg?.Trim() ?? "";
        if (!BrokerProtocol.IsValidTargetId(id))
            return new ActionExecutionResult(false, action.Title, "Invalid startup item ID.");

        bool enable = string.Equals(action.Arg2?.Trim(), "enable", StringComparison.OrdinalIgnoreCase);
        var item = await Task.Run(() => StartupManager.ScanAll().FirstOrDefault(i => i.Id == id), ct);
        if (item is null)
            return new ActionExecutionResult(false, action.Title, "That startup item was not found on this PC.");

        if (!item.RequiresElevation)
        {
            var (ok, msg) = await Task.Run(() => StartupManager.SetEnabled(item, enable, AppServices.UserJournal), ct);
            string? undoId = ok ? AppServices.UserJournal.Load().LastOrDefault(e => !e.Undone)?.Id : null;
            return new ActionExecutionResult(ok, action.Title, msg, 0, undoId);
        }

        string rp = await AppServices.EnsureRestorePointAsync();
        var r = await AppServices.Broker.SendAsync(new BrokerRequest(BrokerOperation.SetStartupItemState, item.Id, enable), ct);
        string full = r.Ok && rp.Length > 0 ? $"{r.Message} {rp}" : r.Message;
        return new ActionExecutionResult(r.Ok, action.Title, full);
    }

    private static ActionExecutionResult RecycleAdvisorItem(AgentProposedAction action)
    {
        string id = action.Arg?.Trim() ?? "";
        // Security: only recycle an opaque ID discovered by analyze_storage_advisor (never arbitrary paths).
        if (!BrokerProtocol.IsValidTargetId(id) || !AdvisorItems.TryRemove(id, out var item))
            return new ActionExecutionResult(false, action.Title, "That storage suggestion expired or is invalid. Re-run storage analysis first.");

        if (!RecycleBin.Send([item.Path]))
            return new ActionExecutionResult(false, action.Title, $"Could not move {item.Name} to the Recycle Bin.");

        AppServices.UserJournal.Add($"AI Agent moved {item.Name} ({ByteSize.Format(item.Bytes)}) to Recycle Bin", UndoKind.None, null, false);
        return new ActionExecutionResult(true, action.Title, $"Moved {item.Name} ({ByteSize.Format(item.Bytes)}) to the Recycle Bin.", item.Bytes);
    }

    private static ActionExecutionResult UpgradeApp(AgentProposedAction action)
    {
        string id = action.Arg?.Trim() ?? "";
        if (!Winget.IsValidId(id))
            return new ActionExecutionResult(false, action.Title, "Invalid winget package ID.");

        var r = Winget.Upgrade(id);
        if (r.Ok) AppServices.UserJournal.Add($"AI Agent updated {id} via winget", UndoKind.None, null, false);
        return new ActionExecutionResult(r.Ok, action.Title, r.Ok ? $"Updated {id} successfully." : r.TimedOut ? "winget timed out." : $"winget exited with code {r.ExitCode}.");
    }

    private static async Task<ActionExecutionResult> UndoHistoryEntryAsync(AgentProposedAction action, CancellationToken ct)
    {
        string id = action.Arg?.Trim() ?? "";
        if (!BrokerProtocol.IsValidTargetId(id))
            return new ActionExecutionResult(false, action.Title, "Invalid journal entry ID.");

        var userEntry = AppServices.UserJournal.Find(id);
        if (userEntry is not null)
        {
            var (ok, msg) = await Task.Run(() => UndoExecutor.Undo(userEntry, AppServices.UserJournal), ct);
            return new ActionExecutionResult(ok, action.Title, msg);
        }

        var r = await AppServices.Broker.SendAsync(new BrokerRequest(BrokerOperation.UndoJournalEntry, id), ct);
        return new ActionExecutionResult(r.Ok, action.Title, r.Message);
    }

    private static async Task<ActionExecutionResult> CreateRestorePointAsync(AgentProposedAction action, CancellationToken ct)
    {
        var r = await AppServices.Broker.SendAsync(BrokerOperation.CreateRestorePoint, ct);
        return new ActionExecutionResult(r.Ok, action.Title, r.Message);
    }

    private static async Task<ActionExecutionResult> RunFullHardwareHealthAsync(AgentProposedAction action, CancellationToken ct)
    {
        var r = await AppServices.Broker.SendAsync(BrokerOperation.ReadMachineHealth, ct);
        if (!r.Ok || r.Health is null)
            return new ActionExecutionResult(false, action.Title, r.Message);

        var findings = HealthChecker.MachineFindings(r.Health);
        string summary = findings.Count == 0
            ? "Hardware health check completed."
            : string.Join(" · ", findings.Select(f => $"{f.Area}: {f.Title}"));
        return new ActionExecutionResult(true, action.Title, summary);
    }

    private static ActionExecutionResult NavigatePage(AgentProposedAction action)
    {
        string tag = action.Arg?.Trim().ToLowerInvariant() ?? "";
        if (!AllowedPages.Contains(tag))
            return new ActionExecutionResult(false, action.Title, $"Unknown page '{tag}'.");

        App.UiQueue?.TryEnqueue(() => App.Window?.NavigateTo(tag));
        return new ActionExecutionResult(true, action.Title, $"Opened the {tag} page.");
    }
}
