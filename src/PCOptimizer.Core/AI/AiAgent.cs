using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PCOptimizer.Core.Diagnostics;
using PCOptimizer.Core.Security;
using PCOptimizer.Core.Settings;

namespace PCOptimizer.Core.AI;

public sealed record AgentToolCall(
    [property: JsonPropertyName("tool")] string Tool,
    [property: JsonPropertyName("arg")] string? Arg = null);

public sealed record AgentProposedAction(
    [property: JsonPropertyName("tool")] string Tool,
    [property: JsonPropertyName("arg")] string? Arg = null,
    [property: JsonPropertyName("arg2")] string? Arg2 = null,
    [property: JsonPropertyName("title")] string Title = "",
    [property: JsonPropertyName("reason")] string Reason = "",
    [property: JsonPropertyName("risk")] string Risk = "Safe");

public sealed record AgentToolTrace(
    string Tool,
    string Label,
    long DurationMs,
    string Summary,
    bool Ok);

public sealed record AgentTurnResponse(
    [property: JsonPropertyName("thought")] string? Thought,
    [property: JsonPropertyName("toolCalls")] List<AgentToolCall>? ToolCalls,
    [property: JsonPropertyName("proposedActions")] List<AgentProposedAction>? ProposedActions,
    [property: JsonPropertyName("followUps")] List<string>? FollowUps,
    [property: JsonPropertyName("reply")] string? Reply);

public sealed record AgentMessage(string Role, string Content);

public sealed record AgentRunResult(
    bool Ok,
    string Reply,
    List<AgentToolTrace> Traces,
    List<AgentProposedAction> ProposedActions,
    List<string> FollowUps);

// JSON-mode request DTOs (AOT-safe)
internal sealed record OllamaJsonRequest(
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("prompt")] string Prompt,
    [property: JsonPropertyName("system")] string System,
    [property: JsonPropertyName("format")] string Format = "json",
    [property: JsonPropertyName("stream")] bool Stream = false);

internal sealed record GeminiGenerationConfig(
    [property: JsonPropertyName("responseMimeType")] string ResponseMimeType = "application/json");

internal sealed record GeminiJsonRequest(
    [property: JsonPropertyName("system_instruction")] GeminiContent? SystemInstruction,
    [property: JsonPropertyName("contents")] List<GeminiContent> Contents,
    [property: JsonPropertyName("generationConfig")] GeminiGenerationConfig GenerationConfig);

internal sealed record OpenAiMessage(
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("content")] string Content);

internal sealed record OpenAiResponseFormat(
    [property: JsonPropertyName("type")] string Type = "json_object");

internal sealed record OpenAiChatRequest(
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("messages")] List<OpenAiMessage> Messages,
    [property: JsonPropertyName("response_format")] OpenAiResponseFormat? ResponseFormat = null);

internal sealed record OpenAiChoice(
    [property: JsonPropertyName("message")] OpenAiMessage? Message);

internal sealed record OpenAiError(
    [property: JsonPropertyName("message")] string? Message);

internal sealed record OpenAiChatResponse(
    [property: JsonPropertyName("choices")] List<OpenAiChoice>? Choices,
    [property: JsonPropertyName("error")] OpenAiError? Error);

/// <summary>
/// Multi-step AI Agent engine supporting Built-in Offline Smart Agent, Local Ollama,
/// Google Gemini API, and OpenAI-compatible servers (LM Studio, OpenRouter, OpenAI, Groq).
/// Strictly limited to whitelisted tools; never runs arbitrary shell commands or free-form paths.
/// </summary>
public static class AiAgent
{
    public const int MaxToolRounds = 6;

    public static readonly HashSet<string> ReadOnlyTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "get_system_status",
        "get_top_processes",
        "run_health_check",
        "scan_cleanup_targets",
        "list_startup_items",
        "get_activity_spikes",
        "analyze_storage_advisor",
        "list_winget_updates",
        "list_installed_apps",
        "list_recent_history",
    };

    public static readonly HashSet<string> ActionTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "clean_user_target",
        "clean_system_target",
        "flush_dns",
        "throttle_process",
        "end_process",
        "activate_profile",
        "set_power_plan",
        "set_startup_item",
        "navigate_page",
        "recycle_advisor_item",
        "upgrade_app",
        "undo_history_entry",
        "create_restore_point",
        "run_full_hardware_health",
    };

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    public static async Task<AgentRunResult> RunAsync(
        AppSettings settings,
        IReadOnlyList<AgentMessage> history,
        string userGoal,
        Func<AgentToolCall, CancellationToken, Task<string>> executeReadTool,
        IProgress<string>? statusProgress = null,
        CancellationToken ct = default)
    {
        if (settings.AiProvider.Equals("Off", StringComparison.OrdinalIgnoreCase))
            return new AgentRunResult(false, "AI Assistant is turned off. Enable Built-in Offline Agent, Local Ollama, Gemini, or OpenAI-compatible server in Settings.", [], [], []);

        if (settings.AiProvider.Equals("BuiltIn", StringComparison.OrdinalIgnoreCase))
            return await OfflineSmartAgent.RunAsync(settings, userGoal, executeReadTool, statusProgress, ct).ConfigureAwait(false);

        var traces = new List<AgentToolTrace>();
        var scratchpad = new StringBuilder();
        if (history.Count > 0)
        {
            scratchpad.AppendLine("Recent conversation:");
            foreach (var m in history.TakeLast(8))
                scratchpad.AppendLine($"[{m.Role}]: {m.Content}");
            scratchpad.AppendLine();
        }
        scratchpad.AppendLine($"User goal: {userGoal}");

        string systemPrompt = BuildAgentSystemPrompt(settings);

        for (int round = 1; round <= MaxToolRounds; round++)
        {
            ct.ThrowIfCancellationRequested();
            statusProgress?.Report(round == 1 ? "Agent is planning…" : $"Agent is analyzing tool results (step {round})…");

            var raw = await CallJsonModelAsync(settings, systemPrompt, scratchpad.ToString(), ct).ConfigureAwait(false);
            if (!raw.Ok)
                return new AgentRunResult(false, raw.Text, traces, [], []);

            var turn = ParseTurn(raw.Text);
            if (turn is null)
                return new AgentRunResult(true, raw.Text.Trim(), traces, [], []);

            var validReadCalls = (turn.ToolCalls ?? [])
                .Where(c => !string.IsNullOrWhiteSpace(c.Tool) && ReadOnlyTools.Contains(c.Tool))
                .Take(4)
                .ToList();

            if (validReadCalls.Count > 0 && round < MaxToolRounds)
            {
                scratchpad.AppendLine();
                scratchpad.AppendLine($"--- Tool results (round {round}) ---");
                foreach (var call in validReadCalls)
                {
                    ct.ThrowIfCancellationRequested();
                    string label = FormatToolLabel(call.Tool);
                    statusProgress?.Report($"Running inspection tool: {label}…");
                    var sw = Stopwatch.StartNew();
                    string output = await executeReadTool(call, ct).ConfigureAwait(false);
                    sw.Stop();

                    string redacted = Log.Redact(output);
                    string preview = redacted.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "Done";
                    if (preview.Length > 100) preview = preview[..97] + "…";
                    traces.Add(new AgentToolTrace(call.Tool, label, sw.ElapsedMilliseconds, preview, true));
                    scratchpad.AppendLine($"[{call.Tool}]: {redacted}");
                }
                scratchpad.AppendLine("Using these real PC measurements, either call another read-only tool if genuinely needed, or return your final reply, proposedActions, and followUps with empty toolCalls.");
                continue;
            }

            var actions = (turn.ProposedActions ?? [])
                .Where(a => !string.IsNullOrWhiteSpace(a.Tool) && ActionTools.Contains(a.Tool))
                .Select(NormalizeAction)
                .Take(8)
                .ToList();

            var followUps = (turn.FollowUps ?? [])
                .Where(f => !string.IsNullOrWhiteSpace(f))
                .Select(f => f.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(3)
                .ToList();

            string reply = string.IsNullOrWhiteSpace(turn.Reply)
                ? (actions.Count > 0 ? "I inspected your PC and prepared the recommended actions below. Review and approve the ones you want me to execute." : "Inspection completed.")
                : turn.Reply.Trim();

            return new AgentRunResult(true, reply, traces, actions, followUps);
        }

        return new AgentRunResult(true, "Finished inspecting your PC. Let me know if you want me to run a specific action.", traces, [], []);
    }

    public static bool IsSafeForAutoExecution(AgentProposedAction action) =>
        action.Risk is "Safe" or "Reversible"
        && action.Tool.ToLowerInvariant() is "clean_user_target" or "throttle_process" or "activate_profile" or "set_power_plan" or "navigate_page";

    internal static AgentProposedAction NormalizeAction(AgentProposedAction a)
    {
        string title = string.IsNullOrWhiteSpace(a.Title) ? FormatToolLabel(a.Tool) : a.Title.Trim();
        string risk = a.Tool.ToLowerInvariant() switch
        {
            "clean_system_target" or "flush_dns" or "create_restore_point" or "run_full_hardware_health" => "Admin (UAC)",
            "end_process" or "upgrade_app" => "Caution",
            "set_startup_item" or "activate_profile" or "set_power_plan" or "throttle_process" or "undo_history_entry" => "Reversible",
            _ => string.IsNullOrWhiteSpace(a.Risk) ? "Safe" : a.Risk.Trim(),
        };
        return a with { Tool = a.Tool.Trim(), Title = title, Risk = risk, Reason = a.Reason?.Trim() ?? "" };
    }

    public static string FormatToolLabel(string tool) => tool.ToLowerInvariant() switch
    {
        "get_system_status" => "System Status",
        "get_top_processes" => "Top Processes",
        "run_health_check" => "Health & Security Check",
        "scan_cleanup_targets" => "Cleanup Scan",
        "list_startup_items" => "Startup Items",
        "get_activity_spikes" => "24h Activity Spikes",
        "analyze_storage_advisor" => "Smart Storage Advisor",
        "list_winget_updates" => "Winget App Updates",
        "list_installed_apps" => "Installed Apps",
        "list_recent_history" => "Change History",
        "clean_user_target" => "Clean User Cache",
        "clean_system_target" => "Clean System Target",
        "flush_dns" => "Flush DNS Cache",
        "throttle_process" => "Efficiency Mode",
        "end_process" => "End Process",
        "activate_profile" => "Performance Profile",
        "set_power_plan" => "Power Plan",
        "set_startup_item" => "Startup Toggle",
        "navigate_page" => "Open Page",
        "recycle_advisor_item" => "Recycle Stale Item",
        "upgrade_app" => "Upgrade App (winget)",
        "undo_history_entry" => "Undo Change",
        "create_restore_point" => "System Restore Point",
        "run_full_hardware_health" => "Hardware & Security Check",
        _ => tool,
    };

    internal static string BuildAgentSystemPrompt(AppSettings s)
    {
        string lang = s.AiLanguage.Equals("Bangla", StringComparison.OrdinalIgnoreCase)
            ? "Write 'reply', 'title', 'reason', and 'followUps' in clear natural Bengali/Banglish (keep technical terms/IDs in English)."
            : "Write 'reply', 'title', 'reason', and 'followUps' in crisp, concise plain English.";

        return $$"""
            You are the autonomous Windows PC Optimizer AI Agent. You can inspect this PC using 10 read-only tools and propose safe, concrete actions from 14 whitelisted action tools.

            ALWAYS respond with ONLY a single valid JSON object matching this exact schema:
            {
              "thought": "brief internal reasoning",
              "toolCalls": [ { "tool": "read_tool_name", "arg": "optional" } ],
              "proposedActions": [
                { "tool": "action_tool_name", "arg": "primary_arg", "arg2": "optional_second_arg", "title": "Short action title", "reason": "Why this helps", "risk": "Safe|Reversible|Caution|Admin (UAC)" }
              ],
              "followUps": ["Optional short follow-up suggestion 1", "Optional follow-up 2"],
              "reply": "Clear explanation to the user grounded in the real measurements."
            }

            READ-ONLY INSPECTION TOOLS (call in toolCalls when you need real PC data first):
            - get_system_status: live CPU %, RAM %, Commit %, uptime, drives, active power plan, active profile, memory leaks.
            - get_top_processes: top 15 running processes (PID, Name, CPU %, RAM, GPU %, App/Background, Eco).
            - run_health_check: drives, pending restart, memory pressure, crashes, Defender, Firewall, Secure Boot, SMBv1, UAC.
            - scan_cleanup_targets: measures safe user caches & returns exact target IDs and sizes.
            - list_startup_items: lists startup apps/tasks/services with Id, Name, State, Signed, Admin.
            - get_activity_spikes: detects recent 24-hour CPU spikes and culprit processes.
            - analyze_storage_advisor: finds stale node_modules/.venv/target folders and old large Downloads installers (returns opaque Id + size).
            - list_winget_updates: checks winget for outdated apps (returns exact package Id + versions).
            - list_installed_apps: arg = optional search filter. Lists installed desktop apps.
            - list_recent_history: lists recent user journal changes with Id and Reversible=True/False.

            ACTION TOOLS (put in proposedActions ONLY after inspecting, using exact IDs/values returned by tools):
            - clean_user_target: arg = exact target ID from scan_cleanup_targets (e.g. "user-temp", "shader-cache", "crash-dumps", "browser-cache", "dev-npm", "dev-nuget-http", "dev-pip", "dev-gradle", "dev-cargo").
            - clean_system_target: arg = one of "windows-temp", "windows-update", "delivery-optimisation", "error-reports". (Admin UAC)
            - flush_dns: flushes Windows DNS cache. (Admin UAC)
            - throttle_process: arg = process name or PID, arg2 = "on" or "off". Applies EcoQoS Efficiency Mode.
            - end_process: arg = exact PID, arg2 = exact process name. Only for genuinely stuck/runaway user apps.
            - activate_profile: arg = "game", "focus", "battery", or "off".
            - set_power_plan: arg = "high_performance", "balanced", or "power_saver".
            - set_startup_item: arg = exact Id from list_startup_items, arg2 = "disable" or "enable".
            - recycle_advisor_item: arg = exact opaque Id from analyze_storage_advisor (moves to Recycle Bin).
            - upgrade_app: arg = exact package Id from list_winget_updates.
            - undo_history_entry: arg = exact Id from list_recent_history.
            - create_restore_point: creates a Windows System Restore Point. (Admin UAC)
            - run_full_hardware_health: runs SMART disk health, battery wear, BitLocker & TPM check. (Admin UAC)
            - navigate_page: arg = one of "dashboard", "agent", "health", "processes", "activity", "performance", "startup", "cleaner", "storage", "apps", "history", "settings".

            RULES:
            1. Always inspect first with toolCalls before proposing actions (unless user explicitly requested a direct action like "flush dns" or "activate game profile").
            2. In your final response, set "toolCalls": [] and include 2-3 helpful short "followUps".
            3. Never invent fake numbers, PIDs, package IDs, advisor IDs, or startup IDs — use ONLY values returned by tools.
            4. Never recommend registry cleaners, RAM cleaners, Prefetch deletion, or disabling Defender/Firewall.
            5. {{lang}}
            """;
    }

    internal static AgentTurnResponse? ParseTurn(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string json = ExtractJsonObject(raw);
        try
        {
            return JsonSerializer.Deserialize(json, CoreJsonContext.Default.AgentTurnResponse);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static OpenAiChatResponse? ParseOpenAi(string json)
    {
        try { return JsonSerializer.Deserialize(json, CoreJsonContext.Default.OpenAiChatResponse); }
        catch (JsonException) { return null; }
    }

    internal static string ExtractJsonObject(string raw)
    {
        string s = raw.Trim();
        int start = s.IndexOf('{');
        int end = s.LastIndexOf('}');
        return start >= 0 && end > start ? s[start..(end + 1)] : s;
    }

    internal static bool IsValidOpenAiBaseUrl(string url, out Uri? uri)
    {
        uri = null;
        if (!Uri.TryCreate(url.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var parsed)) return false;
        if (parsed.Scheme is not ("http" or "https")) return false;
        uri = parsed;
        return true;
    }

    private static async Task<AiResult> CallJsonModelAsync(AppSettings settings, string system, string prompt, CancellationToken ct)
    {
        try
        {
            if (settings.AiProvider.Equals("Ollama", StringComparison.OrdinalIgnoreCase))
            {
                if (!AiAssistant.IsLocalOllamaUrl(settings.AiOllamaUrl, out var baseUri) || baseUri is null)
                    return new AiResult(false, "Ollama URL must point to localhost or 127.0.0.1.");

                string model = string.IsNullOrWhiteSpace(settings.AiModel) ? "llama3.2" : settings.AiModel.Trim();
                var endpoint = new Uri(baseUri, "/api/generate");
                var payload = new OllamaJsonRequest(model, prompt, system, Format: "json", Stream: false);
                byte[] body = JsonSerializer.SerializeToUtf8Bytes(payload, CoreJsonContext.Default.OllamaJsonRequest);

                using var req = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new ByteArrayContent(body) };
                req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

                using var res = await Http.SendAsync(req, ct).ConfigureAwait(false);
                string raw = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var parsed = AiAssistant.ParseOllama(raw);
                if (!res.IsSuccessStatusCode)
                    return new AiResult(false, parsed?.Error ?? $"Ollama HTTP {(int)res.StatusCode}.");
                return !string.IsNullOrWhiteSpace(parsed?.Response)
                    ? new AiResult(true, parsed.Response)
                    : new AiResult(false, "Ollama returned an empty response.");
            }

            if (settings.AiProvider.Equals("Gemini", StringComparison.OrdinalIgnoreCase))
            {
                string apiKey = SecretStore.Unprotect(settings.AiApiKeyProtected).Trim();
                if (string.IsNullOrWhiteSpace(apiKey))
                    return new AiResult(false, "No Gemini API key saved. Add your key in Settings.");

                string model = string.IsNullOrWhiteSpace(settings.AiModel) ? "gemini-2.5-flash" : settings.AiModel.Trim();
                if (!model.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_'))
                    return new AiResult(false, "Invalid Gemini model name.");

                string url = $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent";
                var payload = new GeminiJsonRequest(
                    new GeminiContent([new GeminiPart(system)]),
                    [new GeminiContent([new GeminiPart(prompt)])],
                    new GeminiGenerationConfig("application/json"));
                byte[] body = JsonSerializer.SerializeToUtf8Bytes(payload, CoreJsonContext.Default.GeminiJsonRequest);

                using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new ByteArrayContent(body) };
                req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                req.Headers.Add("x-goog-api-key", apiKey);

                using var res = await Http.SendAsync(req, ct).ConfigureAwait(false);
                string raw = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var parsed = AiAssistant.ParseGemini(raw);
                if (!res.IsSuccessStatusCode)
                    return new AiResult(false, parsed?.Error?.Message ?? $"Gemini API HTTP {(int)res.StatusCode}.");

                string? text = parsed?.Candidates?.FirstOrDefault()?.Content?.Parts?.FirstOrDefault()?.Text;
                return !string.IsNullOrWhiteSpace(text)
                    ? new AiResult(true, text)
                    : new AiResult(false, "Gemini returned an empty response.");
            }

            if (settings.AiProvider.Equals("OpenAI", StringComparison.OrdinalIgnoreCase))
                return await CallOpenAiAsync(settings, system, prompt, jsonMode: true, ct).ConfigureAwait(false);

            return new AiResult(false, $"Unsupported AI provider: {settings.AiProvider}");
        }
        catch (TaskCanceledException)
        {
            return new AiResult(false, "AI Agent request timed out or was cancelled.");
        }
        catch (HttpRequestException e)
        {
            Log.Error("AI Agent HTTP error", e);
            return settings.AiProvider.Equals("Ollama", StringComparison.OrdinalIgnoreCase)
                ? new AiResult(false, "Could not connect to Ollama on localhost. Make sure Ollama is running.")
                : new AiResult(false, "Could not reach the configured AI endpoint. Check your URL or internet connection.");
        }
        catch (Exception e)
        {
            Log.Error("AI Agent error", e);
            return new AiResult(false, $"AI Agent error: {e.Message}");
        }
    }

    internal static async Task<AiResult> CallOpenAiAsync(AppSettings settings, string system, string prompt, bool jsonMode, CancellationToken ct)
    {
        if (!IsValidOpenAiBaseUrl(settings.AiOpenAiBaseUrl, out var baseUri) || baseUri is null)
            return new AiResult(false, "Invalid OpenAI-compatible base URL (expected e.g. http://localhost:1234/v1 or https://api.openai.com/v1).");

        string model = string.IsNullOrWhiteSpace(settings.AiModel) ? "gpt-4o-mini" : settings.AiModel.Trim();
        var endpoint = new Uri(baseUri, "chat/completions");
        var payload = new OpenAiChatRequest(
            model,
            [new OpenAiMessage("system", system), new OpenAiMessage("user", prompt)],
            jsonMode ? new OpenAiResponseFormat("json_object") : null);
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(payload, CoreJsonContext.Default.OpenAiChatRequest);

        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new ByteArrayContent(body) };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        string key = SecretStore.Unprotect(settings.AiOpenAiKeyProtected).Trim();
        if (!string.IsNullOrWhiteSpace(key))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);

        using var res = await Http.SendAsync(req, ct).ConfigureAwait(false);
        string raw = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var parsed = ParseOpenAi(raw);
        if (!res.IsSuccessStatusCode)
            return new AiResult(false, parsed?.Error?.Message ?? $"OpenAI endpoint returned HTTP {(int)res.StatusCode}.");

        string? text = parsed?.Choices?.FirstOrDefault()?.Message?.Content;
        return !string.IsNullOrWhiteSpace(text)
            ? new AiResult(true, text.Trim())
            : new AiResult(false, "The AI endpoint returned an empty response.");
    }
}
