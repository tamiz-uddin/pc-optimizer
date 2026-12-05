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

public sealed record AgentTurnResponse(
    [property: JsonPropertyName("thought")] string? Thought,
    [property: JsonPropertyName("toolCalls")] List<AgentToolCall>? ToolCalls,
    [property: JsonPropertyName("proposedActions")] List<AgentProposedAction>? ProposedActions,
    [property: JsonPropertyName("reply")] string? Reply);

public sealed record AgentMessage(string Role, string Content);

public sealed record AgentRunResult(
    bool Ok,
    string Reply,
    List<string> ToolsExecuted,
    List<AgentProposedAction> ProposedActions);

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

public static class AiAgent
{
    public const int MaxToolRounds = 4;

    public static readonly HashSet<string> ReadOnlyTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "get_system_status",
        "get_top_processes",
        "run_health_check",
        "scan_cleanup_targets",
        "list_startup_items",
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
            return new AgentRunResult(false, "AI Assistant is turned off. Enable Local Ollama or Gemini API in Settings first.", [], []);

        var toolsUsed = new List<string>();
        var scratchpad = new StringBuilder();
        if (history.Count > 0)
        {
            scratchpad.AppendLine("Recent conversation:");
            foreach (var m in history.TakeLast(6))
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
                return new AgentRunResult(false, raw.Text, toolsUsed, []);

            var turn = ParseTurn(raw.Text);
            if (turn is null)
                return new AgentRunResult(true, raw.Text.Trim(), toolsUsed, []);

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
                    statusProgress?.Report($"Running inspection tool: {FormatToolLabel(call.Tool)}…");
                    string output = await executeReadTool(call, ct).ConfigureAwait(false);
                    toolsUsed.Add(FormatToolLabel(call.Tool));
                    scratchpad.AppendLine($"[{call.Tool}]: {Log.Redact(output)}");
                }
                scratchpad.AppendLine("Now using these real measurements, either call another inspection tool if truly needed, or provide your final reply and concrete proposedActions with empty toolCalls.");
                continue;
            }

            var actions = (turn.ProposedActions ?? [])
                .Where(a => !string.IsNullOrWhiteSpace(a.Tool) && ActionTools.Contains(a.Tool))
                .Select(NormalizeAction)
                .Take(8)
                .ToList();

            string reply = string.IsNullOrWhiteSpace(turn.Reply)
                ? (actions.Count > 0 ? "I inspected your PC and prepared the recommended actions below. Review and approve the ones you want me to execute." : "Inspection completed.")
                : turn.Reply.Trim();

            return new AgentRunResult(true, reply, toolsUsed, actions);
        }

        return new AgentRunResult(true, "Finished inspecting your PC. Let me know if you want me to run a specific action.", toolsUsed, []);
    }

    internal static AgentProposedAction NormalizeAction(AgentProposedAction a)
    {
        string title = string.IsNullOrWhiteSpace(a.Title) ? FormatToolLabel(a.Tool) : a.Title.Trim();
        string risk = a.Tool.ToLowerInvariant() switch
        {
            "clean_system_target" or "flush_dns" => "Admin (UAC)",
            "end_process" => "Caution",
            "set_startup_item" or "activate_profile" or "set_power_plan" or "throttle_process" => "Reversible",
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
        "clean_user_target" => "Clean User Cache",
        "clean_system_target" => "Clean System Target",
        "flush_dns" => "Flush DNS Cache",
        "throttle_process" => "Efficiency Mode",
        "end_process" => "End Process",
        "activate_profile" => "Performance Profile",
        "set_power_plan" => "Power Plan",
        "set_startup_item" => "Startup Toggle",
        "navigate_page" => "Open Page",
        _ => tool,
    };

    internal static string BuildAgentSystemPrompt(AppSettings s)
    {
        string lang = s.AiLanguage.Equals("Bangla", StringComparison.OrdinalIgnoreCase)
            ? "Write 'reply', 'title', and 'reason' in clear natural Bengali/Banglish (keep technical terms/IDs in English)."
            : "Write 'reply', 'title', and 'reason' in crisp, concise plain English.";

        return $$"""
            You are the autonomous Windows PC Optimizer AI Agent. You can inspect this PC using read-only tools and propose safe, concrete actions that the user approves and executes with one click.

            ALWAYS respond with ONLY a single valid JSON object matching this exact schema:
            {
              "thought": "brief internal reasoning",
              "toolCalls": [ { "tool": "read_tool_name", "arg": "optional" } ],
              "proposedActions": [
                { "tool": "action_tool_name", "arg": "primary_arg", "arg2": "optional_second_arg", "title": "Short action title", "reason": "Why this helps", "risk": "Safe|Reversible|Caution|Admin (UAC)" }
              ],
              "reply": "Clear explanation to the user grounded in the real measurements."
            }

            READ-ONLY INSPECTION TOOLS (put in toolCalls when you need real PC data first):
            - get_system_status: live CPU %, RAM %, Commit %, uptime, drives, active power plan, active profile, memory leaks.
            - get_top_processes: top 15 running processes (PID, Name, CPU %, RAM, GPU %, App/Background, Eco).
            - run_health_check: drives, pending restart, memory pressure, crashes, Defender, Firewall, Secure Boot, SMBv1, UAC.
            - scan_cleanup_targets: measures safe user caches & returns exact target IDs and sizes.
            - list_startup_items: lists startup apps/tasks/services with ID, Name, Enabled, Signed, NeedsAdmin.

            ACTION TOOLS (put in proposedActions ONLY after inspecting, with exact IDs/values from tool results):
            - clean_user_target: arg = exact target ID from scan_cleanup_targets (e.g. "user-temp", "shader-cache", "crash-dumps", "browser-cache", "dev-npm", "dev-nuget-http", "dev-pip", "dev-gradle", "dev-cargo"). Never include "recycle-bin" unless user explicitly asked.
            - clean_system_target: arg = one of "windows-temp", "windows-update", "delivery-optimisation", "error-reports". (Needs UAC)
            - flush_dns: no arg needed. Flushes Windows DNS cache. (Needs UAC)
            - throttle_process: arg = process name (e.g. "OneDrive") or PID, arg2 = "on" or "off". Applies Windows 11 Efficiency Mode. Never target critical Windows components.
            - end_process: arg = exact PID from get_top_processes, arg2 = exact process name. Only propose for clearly stuck/runaway user apps.
            - activate_profile: arg = "game", "focus", "battery", or "off".
            - set_power_plan: arg = "high_performance", "balanced", or "power_saver".
            - set_startup_item: arg = exact Id from list_startup_items, arg2 = "disable" or "enable".
            - navigate_page: arg = one of "dashboard", "health", "processes", "activity", "performance", "startup", "cleaner", "storage", "apps", "history", "settings".

            RULES:
            1. Always inspect first with toolCalls before proposing actions (unless user explicitly asked a direct action like "flush dns" or "activate game profile").
            2. When returning your final answer, set "toolCalls": [].
            3. Never invent fake numbers, PIDs, or startup IDs — use only values returned by tools.
            4. Never recommend registry cleaners, RAM cleaners, or disabling Windows security/Defender/Firewall.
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

    internal static string ExtractJsonObject(string raw)
    {
        string s = raw.Trim();
        int start = s.IndexOf('{');
        int end = s.LastIndexOf('}');
        return start >= 0 && end > start ? s[start..(end + 1)] : s;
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
                : new AiResult(false, "Could not reach the Gemini API. Check your internet connection.");
        }
        catch (Exception e)
        {
            Log.Error("AI Agent error", e);
            return new AiResult(false, $"AI Agent error: {e.Message}");
        }
    }
}
