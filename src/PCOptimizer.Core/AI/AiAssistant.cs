using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PCOptimizer.Core.Diagnostics;
using PCOptimizer.Core.Health;
using PCOptimizer.Core.Security;
using PCOptimizer.Core.Settings;
using PCOptimizer.Core.Startup;

namespace PCOptimizer.Core.AI;

public sealed record AiResult(bool Ok, string Text);

// ---- AOT-safe JSON DTOs ----

internal sealed record OllamaGenerateRequest(
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("prompt")] string Prompt,
    [property: JsonPropertyName("system")] string System,
    [property: JsonPropertyName("stream")] bool Stream = false);

internal sealed record OllamaGenerateResponse(
    [property: JsonPropertyName("response")] string? Response,
    [property: JsonPropertyName("error")] string? Error);

internal sealed record GeminiPart([property: JsonPropertyName("text")] string Text);
internal sealed record GeminiContent([property: JsonPropertyName("parts")] List<GeminiPart> Parts);
internal sealed record GeminiRequest(
    [property: JsonPropertyName("system_instruction")] GeminiContent? SystemInstruction,
    [property: JsonPropertyName("contents")] List<GeminiContent> Contents);

internal sealed record GeminiCandidate([property: JsonPropertyName("content")] GeminiContent? Content);
internal sealed record GeminiError([property: JsonPropertyName("message")] string? Message);
internal sealed record GeminiResponse(
    [property: JsonPropertyName("candidates")] List<GeminiCandidate>? Candidates,
    [property: JsonPropertyName("error")] GeminiError? Error);

/// <summary>
/// Opt-in AI assistant supporting 100% local Ollama (localhost only) or user-supplied Gemini API key.
/// Disabled by default; all file paths are redacted before leaving the process.
/// </summary>
public static class AiAssistant
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(45) };

    public static bool IsConfigured(AppSettings s) =>
        s.AiProvider.Equals("BuiltIn", StringComparison.OrdinalIgnoreCase)
        || s.AiProvider.Equals("Ollama", StringComparison.OrdinalIgnoreCase)
        || (s.AiProvider.Equals("Gemini", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(SecretStore.Unprotect(s.AiApiKeyProtected)))
        || (s.AiProvider.Equals("OpenAI", StringComparison.OrdinalIgnoreCase) && AiAgent.IsValidOpenAiBaseUrl(s.AiOpenAiBaseUrl, out _));

    public static Task<AiResult> ExplainProcessAsync(
        AppSettings settings,
        string name,
        int pid,
        long workingSetBytes,
        double cpuPercent,
        double gpuPercent,
        string? filePath,
        bool hasWindow,
        CancellationToken ct = default)
    {
        string safePath = string.IsNullOrWhiteSpace(filePath) ? "(system or protected path)" : Log.Redact(filePath);
        string prompt =
            $"Analyze this running Windows process concisely:\n" +
            $"- Process: {name} (PID {pid})\n" +
            $"- Type: {(hasWindow ? "Foreground app" : "Background process")}\n" +
            $"- Memory: {ByteSize.Format(workingSetBytes)}, CPU: {cpuPercent:0.0}%, GPU: {gpuPercent:0.0}%\n" +
            $"- Path: {safePath}\n\n" +
            $"Give 3 short bullet points:\n" +
            $"1. What it is and who makes it.\n" +
            $"2. Whether this resource usage looks normal or suspicious.\n" +
            $"3. Safe recommendation (Leave alone / Put in Efficiency Mode / Safe to end).";

        return AskAsync(settings, SystemPrompt(settings), prompt, ct);
    }

    public static Task<AiResult> ExplainStartupItemAsync(AppSettings settings, StartupItem item, CancellationToken ct = default)
    {
        string safeCmd = Log.Redact(item.Command);
        string impact = item.ImpactMs is long ms ? $"{ms / 1000.0:0.0}s boot delay" : "Unknown boot delay";
        string signed = item.Signed switch { true => "Digitally signed", false => "NOT signed", null => "Signature not checked" };

        string prompt =
            $"Analyze this Windows startup entry concisely:\n" +
            $"- Name: {item.Name}\n" +
            $"- Source: {item.SourceText}\n" +
            $"- Publisher: {item.Publisher ?? "Unknown"} ({signed})\n" +
            $"- Boot impact: {impact}\n" +
            $"- Command: {safeCmd}\n\n" +
            $"Give 3 short bullet points:\n" +
            $"1. What this startup item does.\n" +
            $"2. Verdict: Safe to disable / Keep enabled / Investigate (if unsigned or unusual).\n" +
            $"3. What happens if the user turns it off.";

        return AskAsync(settings, SystemPrompt(settings), prompt, ct);
    }

    public static Task<AiResult> DiagnoseHealthAsync(AppSettings settings, IReadOnlyList<HealthFinding> findings, CancellationToken ct = default)
    {
        if (findings.Count == 0)
            return Task.FromResult(new AiResult(false, "Run a health check first so AI Doctor has findings to analyze."));

        var sb = new StringBuilder();
        sb.AppendLine("Diagnose these Windows PC health & security findings:");
        foreach (var f in findings)
            sb.AppendLine($"- [{f.Severity}] {f.Area}: {f.Title} — {Log.Redact(f.Detail)}");

        sb.AppendLine();
        sb.AppendLine("Respond concisely with:");
        sb.AppendLine("1. Overall plain-language summary (1-2 sentences).");
        sb.AppendLine("2. Top priority fixes in order (numbered list, practical steps, no snake-oil tweaks like registry cleaners or RAM cleaners).");

        return AskAsync(settings, SystemPrompt(settings), sb.ToString(), ct);
    }

    public static Task<AiResult> TestConnectionAsync(AppSettings settings, CancellationToken ct = default) =>
        AskAsync(settings, SystemPrompt(settings), "Reply in one short sentence confirming you are connected to PC Optimizer.", ct);

    internal static string SystemPrompt(AppSettings s)
    {
        string lang = s.AiLanguage.Equals("Bangla", StringComparison.OrdinalIgnoreCase)
            ? "Respond in clear, natural Bengali/Banglish (easy for a Windows user in Bangladesh to understand, keeping technical terms in English)."
            : "Respond in clear, concise plain English.";
        return "You are the built-in Windows systems assistant inside PC Optimizer 4. " +
               "Give accurate, practical, security-conscious advice. Never recommend registry cleaners, RAM cleaners, Prefetch deletion, or disabling critical Windows services. " +
               lang;
    }

    internal static bool IsLocalOllamaUrl(string url, out Uri? uri)
    {
        uri = null;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var parsed)) return false;
        if (parsed.Scheme is not ("http" or "https")) return false;
        if (!parsed.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) && parsed.Host != "127.0.0.1")
            return false;
        uri = parsed;
        return true;
    }

    private static async Task<AiResult> AskAsync(AppSettings settings, string system, string prompt, CancellationToken ct)
    {
        if (settings.AiProvider.Equals("Off", StringComparison.OrdinalIgnoreCase))
            return new AiResult(false, "AI Assistant is turned off. Enable Built-in Offline Agent, Local Ollama, Gemini, or OpenAI-compatible server in Settings.");

        if (settings.AiProvider.Equals("BuiltIn", StringComparison.OrdinalIgnoreCase))
            return new AiResult(true, "Built-in Offline Smart Agent is active (100% local, zero network calls). For detailed prose explanations of arbitrary processes, switch to Local Ollama, Gemini, or OpenAI-compatible in Settings.");

        try
        {
            if (settings.AiProvider.Equals("Ollama", StringComparison.OrdinalIgnoreCase))
                return await AskOllamaAsync(settings, system, prompt, ct).ConfigureAwait(false);
            if (settings.AiProvider.Equals("Gemini", StringComparison.OrdinalIgnoreCase))
                return await AskGeminiAsync(settings, system, prompt, ct).ConfigureAwait(false);
            if (settings.AiProvider.Equals("OpenAI", StringComparison.OrdinalIgnoreCase))
                return await AiAgent.CallOpenAiAsync(settings, system, prompt, jsonMode: false, ct).ConfigureAwait(false);
            return new AiResult(false, $"Unknown AI provider: {settings.AiProvider}");
        }
        catch (TaskCanceledException)
        {
            return new AiResult(false, "AI request timed out. Try again or check if the model is loaded.");
        }
        catch (HttpRequestException e)
        {
            Log.Error("AI HTTP request failed", e);
            return settings.AiProvider.Equals("Ollama", StringComparison.OrdinalIgnoreCase)
                ? new AiResult(false, "Could not reach Ollama on localhost. Make sure Ollama is running (ollama serve).")
                : new AiResult(false, "Could not reach the Gemini API. Check your internet connection.");
        }
        catch (Exception e)
        {
            Log.Error("AI request failed", e);
            return new AiResult(false, $"AI error: {e.Message}");
        }
    }

    private static async Task<AiResult> AskOllamaAsync(AppSettings settings, string system, string prompt, CancellationToken ct)
    {
        if (!IsLocalOllamaUrl(settings.AiOllamaUrl, out var baseUri) || baseUri is null)
            return new AiResult(false, "Ollama URL must point to localhost or 127.0.0.1 for security.");

        string model = string.IsNullOrWhiteSpace(settings.AiModel) ? "llama3.2" : settings.AiModel.Trim();
        var endpoint = new Uri(baseUri, "/api/generate");
        var payload = new OllamaGenerateRequest(model, prompt, system, Stream: false);
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(payload, CoreJsonContext.Default.OllamaGenerateRequest);

        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new ByteArrayContent(body),
        };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        using var res = await Http.SendAsync(req, ct).ConfigureAwait(false);
        string raw = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var parsed = ParseOllama(raw);
        if (!res.IsSuccessStatusCode)
            return new AiResult(false, parsed?.Error ?? $"Ollama returned HTTP {(int)res.StatusCode}. Check if model '{model}' is pulled.");

        return !string.IsNullOrWhiteSpace(parsed?.Response)
            ? new AiResult(true, parsed.Response.Trim())
            : new AiResult(false, parsed?.Error ?? "Ollama returned an empty response.");
    }

    private static async Task<AiResult> AskGeminiAsync(AppSettings settings, string system, string prompt, CancellationToken ct)
    {
        string apiKey = SecretStore.Unprotect(settings.AiApiKeyProtected).Trim();
        if (string.IsNullOrWhiteSpace(apiKey))
            return new AiResult(false, "No Gemini API key saved. Add your API key in Settings.");

        string model = string.IsNullOrWhiteSpace(settings.AiModel) ? "gemini-2.5-flash" : settings.AiModel.Trim();
        if (!model.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_'))
            return new AiResult(false, "Invalid Gemini model name.");

        string url = $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent";
        var payload = new GeminiRequest(
            new GeminiContent([new GeminiPart(system)]),
            [new GeminiContent([new GeminiPart(prompt)])]);
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(payload, CoreJsonContext.Default.GeminiRequest);

        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new ByteArrayContent(body),
        };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        // Send API key via header rather than URL query string so it never appears in logs.
        req.Headers.Add("x-goog-api-key", apiKey);

        using var res = await Http.SendAsync(req, ct).ConfigureAwait(false);
        string raw = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var parsed = ParseGemini(raw);
        if (!res.IsSuccessStatusCode)
            return new AiResult(false, parsed?.Error?.Message ?? $"Gemini API returned HTTP {(int)res.StatusCode}.");

        string? text = parsed?.Candidates?.FirstOrDefault()?.Content?.Parts?.FirstOrDefault()?.Text;
        return !string.IsNullOrWhiteSpace(text)
            ? new AiResult(true, text.Trim())
            : new AiResult(false, "Gemini returned an empty response.");
    }

    internal static OllamaGenerateResponse? ParseOllama(string json)
    {
        try { return JsonSerializer.Deserialize(json, CoreJsonContext.Default.OllamaGenerateResponse); }
        catch (JsonException) { return null; }
    }

    internal static GeminiResponse? ParseGemini(string json)
    {
        try { return JsonSerializer.Deserialize(json, CoreJsonContext.Default.GeminiResponse); }
        catch (JsonException) { return null; }
    }
}
