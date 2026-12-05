using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using PCOptimizer.Core.Diagnostics;
using PCOptimizer.Core.Settings;

namespace PCOptimizer.Core.AI;

/// <summary>
/// 100% offline, zero-LLM smart heuristic agent for "BuiltIn" provider mode.
/// Classifies user goals, runs real local read-only inspection tools, analyzes real tool
/// measurements, and generates grounded, safe proposed actions + follow-ups.
/// </summary>
public static partial class OfflineSmartAgent
{
    public static async Task<AgentRunResult> RunAsync(
        AppSettings settings,
        string userGoal,
        Func<AgentToolCall, CancellationToken, Task<string>> executeReadTool,
        IProgress<string>? statusProgress = null,
        CancellationToken ct = default)
    {
        bool bn = settings.AiLanguage.Equals("Bangla", StringComparison.OrdinalIgnoreCase);
        string goal = userGoal.ToLowerInvariant();
        var traces = new List<AgentToolTrace>();
        var actions = new List<AgentProposedAction>();
        var outputs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Choose inspection tools based on user goal keywords (English + Banglish).
        var planTools = SelectReadTools(goal);

        foreach (string tool in planTools)
        {
            ct.ThrowIfCancellationRequested();
            string label = AiAgent.FormatToolLabel(tool);
            statusProgress?.Report($"Running inspection tool: {label}…");
            var sw = Stopwatch.StartNew();
            string result = await executeReadTool(new AgentToolCall(tool), ct).ConfigureAwait(false);
            sw.Stop();
            outputs[tool] = result;
            traces.Add(new AgentToolTrace(tool, label, sw.ElapsedMilliseconds, FirstLine(result), true));
        }

        var sb = new StringBuilder();
        var followUps = new List<string>();

        if (ContainsAny(goal, "game", "gaming", "fps", "valorant", "cyberpunk"))
        {
            sb.AppendLine(bn
                ? "Gaming-er jonno live process ar power status check korechi:"
                : "Inspected your live processes and power state for gaming:");
            AddLineSummary(sb, outputs, "get_system_status");
            actions.Add(AiAgent.NormalizeAction(new("activate_profile", "game", null,
                bn ? "Game Profile on koro" : "Activate Game Profile",
                bn ? "High Performance power scheme + background throttling on korbe." : "Switches to High Performance power plan and throttles configured background apps.")));
            ProposeBusyBackgroundThrottles(outputs, actions, bn);
            followUps.AddRange(["Scan & clean safe junk caches", "Audit startup items slowing boot", "Turn off Game profile"]);
        }
        else if (ContainsAny(goal, "battery", "charge", "power saver"))
        {
            sb.AppendLine(bn
                ? "Battery saving-er jonno system status check korechi:"
                : "Checked your system load and power plan for battery optimization:");
            AddLineSummary(sb, outputs, "get_system_status");
            actions.Add(AiAgent.NormalizeAction(new("activate_profile", "battery", null,
                bn ? "Battery Saver Profile on koro" : "Activate Battery Saver Profile",
                bn ? "Power Saver scheme on kore battery life barabe." : "Switches to Power Saver scheme and reduces background CPU draw.")));
            ProposeBusyBackgroundThrottles(outputs, actions, bn);
            followUps.AddRange(["Run full hardware health check", "Diagnose slow PC & optimize"]);
        }
        else if (ContainsAny(goal, "clean", "junk", "cache", "space", "storage", "disk", "khali", "node_modules", "download"))
        {
            sb.AppendLine(bn
                ? "Safe caches ar stale storage folders scan korechi:"
                : "Scanned safe cleanup caches and stale storage folders:");
            ProposeCleanupTargets(outputs, actions, bn);
            ProposeAdvisorItems(outputs, actions, bn);
            if (ContainsAny(goal, "dns", "network", "internet"))
                actions.Add(AiAgent.NormalizeAction(new("flush_dns", null, null,
                    bn ? "DNS cache flush koro" : "Flush DNS cache",
                    bn ? "Windows DNS resolver refresh korbe." : "Refreshes Windows DNS resolver cache.")));
            if (actions.Count == 0)
                sb.AppendLine(bn ? "Boro kono safe junk paowa jay ni — storage besh clean ache!" : "Your caches and folders already look very clean — no large safe targets found.");
            else
                sb.AppendLine(bn
                    ? $"{actions.Count}ta safe cleanup action ready korechi. Niche review kore Approve dao."
                    : $"Prepared {actions.Count} safe cleanup action(s) below based on actual disk measurements.");
            followUps.AddRange(["Check for outdated apps", "Audit startup items slowing boot"]);
        }
        else if (ContainsAny(goal, "startup", "boot", "slow start"))
        {
            sb.AppendLine(bn
                ? "Startup apps, scheduled tasks ar third-party services audit korechi:"
                : "Audited your enabled startup entries, tasks, and third-party services:");
            ProposeStartupDisables(outputs, actions, bn);
            if (actions.Count == 0)
                sb.AppendLine(bn ? "Kono suspicious ba unsigned enabled startup item paowa jay ni." : "No unsigned or obvious unnecessary startup items were found.");
            else
                sb.AppendLine(bn
                    ? $"{actions.Count}ta enabled startup item disable korar jonno propose korechi (History theke 1-click undo kora jabe)."
                    : $"Found {actions.Count} startup candidate(s) you can safely disable (reversible in History).");
            followUps.AddRange(["Open Startup page", "Diagnose slow PC & optimize"]);
        }
        else if (ContainsAny(goal, "update", "winget", "outdated", "upgrade"))
        {
            sb.AppendLine(bn
                ? "Installed apps-er jonno winget updates check korechi:"
                : "Checked winget for available software updates:");
            ProposeWingetUpgrades(outputs, actions, bn);
            if (actions.Count == 0)
                sb.AppendLine(bn ? "Winget-e kono pending update paowa jay ni (ba winget install kora nai)." : "All winget-tracked apps appear up to date (or winget is unavailable).");
            else
                sb.AppendLine(bn
                    ? $"{actions.Count}ta app update available ache. Niche select kore upgrade korte paro."
                    : $"Found {actions.Count} available app update(s) ready to install silently via winget.");
            followUps.AddRange(["Scan & clean safe junk caches", "Run health & security check"]);
        }
        else if (ContainsAny(goal, "undo", "rollback", "revert", "history"))
        {
            sb.AppendLine(bn
                ? "Recent reversible changes check korechi:"
                : "Checked your recent reversible change history:");
            ProposeLatestUndo(outputs, actions, bn);
            if (actions.Count == 0)
                sb.AppendLine(bn ? "Undo korar moto kono recent reversible change nai." : "No recent undoable entries were found in your user journal.");
            followUps.AddRange(["Open History page", "Diagnose slow PC & optimize"]);
        }
        else
        {
            // General full tune-up / slow PC / health diagnosis
            sb.AppendLine(bn
                ? "PC-r live CPU, RAM, processes, health ar caches inspect korechi:"
                : "Inspected your live CPU, RAM, processes, health findings, and safe caches:");
            AddLineSummary(sb, outputs, "get_system_status");
            AddHealthWarnings(sb, outputs);
            ProposeBusyBackgroundThrottles(outputs, actions, bn);
            ProposeCleanupTargets(outputs, actions, bn, maxTargets: 3);
            if (ContainsAny(goal, "health", "security", "smart", "disk", "hardware"))
            {
                actions.Add(AiAgent.NormalizeAction(new("run_full_hardware_health", null, null,
                    bn ? "Full Hardware Health Check (SMART, Battery, TPM)" : "Run Full Hardware Health Check",
                    bn ? "Disk SMART wear/temp, battery health, BitLocker ar TPM check korbe." : "Reads disk SMART health, battery wear, BitLocker, and TPM via admin broker.")));
            }
            if (actions.Count == 0)
                sb.AppendLine(bn ? "System besh healthy ebong smooth cholche! Konodin heavy lag hole abar bolbe." : "Your system looks healthy and responsive right now — no urgent interventions required.");
            followUps.AddRange(["Reclaim stale dev & Downloads space", "Check for outdated apps", "Audit startup items slowing boot"]);
        }

        return new AgentRunResult(true, sb.ToString().Trim(), traces, actions.Take(8).ToList(), followUps.Distinct().Take(3).ToList());
    }

    internal static List<string> SelectReadTools(string goal)
    {
        if (ContainsAny(goal, "game", "gaming", "fps"))
            return ["get_system_status", "get_top_processes"];
        if (ContainsAny(goal, "battery", "charge", "power saver"))
            return ["get_system_status", "get_top_processes"];
        if (ContainsAny(goal, "clean", "junk", "cache", "space", "storage", "disk", "khali", "node_modules", "download"))
            return ["scan_cleanup_targets", "analyze_storage_advisor"];
        if (ContainsAny(goal, "startup", "boot", "slow start"))
            return ["list_startup_items"];
        if (ContainsAny(goal, "update", "winget", "outdated", "upgrade"))
            return ["list_winget_updates"];
        if (ContainsAny(goal, "undo", "rollback", "revert", "history"))
            return ["list_recent_history"];
        if (ContainsAny(goal, "spike", "activity", "away"))
            return ["get_system_status", "get_activity_spikes", "get_top_processes"];
        return ["get_system_status", "get_top_processes", "run_health_check", "scan_cleanup_targets"];
    }

    private static bool ContainsAny(string text, params string[] terms) =>
        terms.Any(t => text.Contains(t, StringComparison.OrdinalIgnoreCase));

    private static string FirstLine(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "Done";
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        string first = lines[0].Trim();
        return first.Length > 90 ? first[..87] + "…" : first;
    }

    private static void AddLineSummary(StringBuilder sb, Dictionary<string, string> outputs, string key)
    {
        if (!outputs.TryGetValue(key, out string? text)) return;
        foreach (string line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(4))
            sb.AppendLine("• " + line.Trim());
    }

    private static void AddHealthWarnings(StringBuilder sb, Dictionary<string, string> outputs)
    {
        if (!outputs.TryGetValue("run_health_check", out string? text)) return;
        var warns = text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(l => l.Contains("[Critical]", StringComparison.OrdinalIgnoreCase) || l.Contains("[Warning]", StringComparison.OrdinalIgnoreCase))
            .Take(3)
            .ToList();
        foreach (string w in warns) sb.AppendLine("• " + w.TrimStart('-', ' '));
    }

    private static void ProposeBusyBackgroundThrottles(Dictionary<string, string> outputs, List<AgentProposedAction> actions, bool bn)
    {
        if (!outputs.TryGetValue("get_top_processes", out string? text)) return;
        foreach (string line in text.Split('\n'))
        {
            if (!line.Contains("(Background", StringComparison.OrdinalIgnoreCase) || line.Contains("ProtectedWindows") || line.Contains("Eco=On")) continue;
            var m = ProcessLineRegex().Match(line);
            if (!m.Success) continue;
            double cpu = double.TryParse(m.Groups["cpu"].Value, System.Globalization.CultureInfo.InvariantCulture, out double c) ? c : 0;
            if (cpu < 5.0) continue;
            string name = m.Groups["name"].Value;
            actions.Add(AiAgent.NormalizeAction(new("throttle_process", m.Groups["pid"].Value, "on",
                bn ? $"{name}-ke Efficiency Mode-e dao" : $"Put {name} in Efficiency Mode",
                bn ? $"Background-e {cpu:0.0}% CPU use korche; throttle korle foreground app smooth thakbe." : $"Using {cpu:0.0}% CPU in the background; throttling keeps foreground apps responsive.")));
            if (actions.Count >= 4) break;
        }
    }

    private static void ProposeCleanupTargets(Dictionary<string, string> outputs, List<AgentProposedAction> actions, bool bn, int maxTargets = 4)
    {
        if (!outputs.TryGetValue("scan_cleanup_targets", out string? text)) return;
        int added = 0;
        foreach (string line in text.Split('\n'))
        {
            if (line.Contains("[Admin/UAC") || line.Contains("recycle-bin", StringComparison.OrdinalIgnoreCase)) continue;
            var m = CleanupLineRegex().Match(line);
            if (!m.Success) continue;
            string id = m.Groups["id"].Value;
            string display = m.Groups["name"].Value;
            string size = m.Groups["size"].Value;
            if (size.EndsWith(" B", StringComparison.Ordinal) || size.StartsWith("0 ", StringComparison.Ordinal)) continue;
            actions.Add(AiAgent.NormalizeAction(new("clean_user_target", id, null,
                bn ? $"Clean {display} ({size})" : $"Clean {display} ({size})",
                bn ? $"Safe user cache theke {size} space free korbe." : $"Safely reclaims {size} from {display}.")));
            if (++added >= maxTargets) break;
        }
    }

    private static void ProposeAdvisorItems(Dictionary<string, string> outputs, List<AgentProposedAction> actions, bool bn)
    {
        if (!outputs.TryGetValue("analyze_storage_advisor", out string? text)) return;
        int added = 0;
        foreach (string line in text.Split('\n'))
        {
            var m = AdvisorLineRegex().Match(line);
            if (!m.Success) continue;
            string id = m.Groups["id"].Value;
            string name = m.Groups["name"].Value;
            string size = m.Groups["size"].Value;
            actions.Add(AiAgent.NormalizeAction(new("recycle_advisor_item", id, null,
                bn ? $"Recycle {name} ({size})" : $"Move {name} to Recycle Bin ({size})",
                bn ? $"Stale folder/installer Recycle Bin-e pathabe (restore kora jabe)." : $"Moves untouched stale item ({size}) safely to the Recycle Bin.")));
            if (++added >= 3) break;
        }
    }

    private static void ProposeStartupDisables(Dictionary<string, string> outputs, List<AgentProposedAction> actions, bool bn)
    {
        if (!outputs.TryGetValue("list_startup_items", out string? text)) return;
        foreach (string line in text.Split('\n'))
        {
            if (!line.Contains("State=Enabled", StringComparison.OrdinalIgnoreCase)) continue;
            if (!line.Contains("Unsigned", StringComparison.OrdinalIgnoreCase)) continue;
            var m = StartupLineRegex().Match(line);
            if (!m.Success) continue;
            string id = m.Groups["id"].Value;
            string name = m.Groups["name"].Value;
            actions.Add(AiAgent.NormalizeAction(new("set_startup_item", id, "disable",
                bn ? $"Disable startup: {name}" : $"Disable unsigned startup: {name}",
                bn ? "Unsigned startup entry; disable korle boot fast hobe ebong History theke undo kora jabe." : "Unsigned startup entry slowing boot; reversible from History.")));
            if (actions.Count >= 4) break;
        }
    }

    private static void ProposeWingetUpgrades(Dictionary<string, string> outputs, List<AgentProposedAction> actions, bool bn)
    {
        if (!outputs.TryGetValue("list_winget_updates", out string? text)) return;
        foreach (string line in text.Split('\n'))
        {
            var m = WingetLineRegex().Match(line);
            if (!m.Success) continue;
            string id = m.Groups["id"].Value;
            string name = m.Groups["name"].Value;
            string ver = m.Groups["ver"].Value;
            actions.Add(AiAgent.NormalizeAction(new("upgrade_app", id, null,
                bn ? $"Update {name} ({ver})" : $"Update {name} ({ver})",
                bn ? "winget diye latest version install korbe." : "Upgrades package silently via winget.")));
            if (actions.Count >= 4) break;
        }
    }

    private static void ProposeLatestUndo(Dictionary<string, string> outputs, List<AgentProposedAction> actions, bool bn)
    {
        if (!outputs.TryGetValue("list_recent_history", out string? text)) return;
        foreach (string line in text.Split('\n'))
        {
            if (!line.Contains("Reversible=True", StringComparison.OrdinalIgnoreCase)) continue;
            var m = HistoryLineRegex().Match(line);
            if (!m.Success) continue;
            string id = m.Groups["id"].Value;
            string desc = m.Groups["desc"].Value;
            actions.Add(AiAgent.NormalizeAction(new("undo_history_entry", id, null,
                bn ? $"Undo: {desc}" : $"Undo: {desc}",
                bn ? "Ager state-e fire jabe." : "Reverts this change using your local Change Journal.")));
            if (actions.Count >= 2) break;
        }
    }

    [GeneratedRegex(@"PID=(?<pid>\d+)\s+Name=(?<name>\S+)\s+CPU=(?<cpu>[0-9.]+)%")]
    private static partial Regex ProcessLineRegex();

    [GeneratedRegex(@"ID=(?<id>[a-zA-Z0-9_-]+)\s+\((?<name>[^,)]+)[^)]*\):\s+(?<size>[0-9.]+\s+\w+)")]
    private static partial Regex CleanupLineRegex();

    [GeneratedRegex(@"Id=(?<id>[a-zA-Z0-9]+)\s+Name=(?<name>.+?)\s+Size=(?<size>[0-9.]+\s+\w+)")]
    private static partial Regex AdvisorLineRegex();

    [GeneratedRegex(@"Id=(?<id>[a-zA-Z0-9]+)\s+Name=(?<name>.+?)\s+State=Enabled")]
    private static partial Regex StartupLineRegex();

    [GeneratedRegex(@"Id=(?<id>[a-zA-Z0-9._+-]+)\s+Name=(?<name>.+?)\s+Version=(?<ver>\S+\s*->\s*\S+)")]
    private static partial Regex WingetLineRegex();

    [GeneratedRegex(@"Id=(?<id>[a-zA-Z0-9]+)\s+Desc=(?<desc>.+?)\s+Reversible=True")]
    private static partial Regex HistoryLineRegex();
}
