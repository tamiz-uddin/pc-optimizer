using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Media;
using PCOptimizer.App.Services;
using PCOptimizer.Core;
using PCOptimizer.Core.AI;
using PCOptimizer.Core.Journal;
using Windows.UI;

namespace PCOptimizer.App.ViewModels;

public sealed class AgentTraceRow
{
    public AgentTraceRow(AgentToolTrace trace)
    {
        Label = trace.Label;
        TimingText = $"{trace.DurationMs} ms";
        Summary = trace.Summary;
    }

    public string Label { get; }
    public string TimingText { get; }
    public string Summary { get; }
}

public sealed partial class AgentActionRow : ObservableObject
{
    public AgentActionRow(AgentProposedAction action)
    {
        Action = action;
        IsSelected = !action.Risk.Equals("Caution", StringComparison.OrdinalIgnoreCase);
        ToolLabel = AiAgent.FormatToolLabel(action.Tool);
        ResultText = "";
        RiskBrush = new SolidColorBrush(action.Risk switch
        {
            "Admin (UAC)" => Color.FromArgb(255, 245, 158, 11),
            "Caution" => Color.FromArgb(255, 232, 72, 85),
            "Reversible" => Color.FromArgb(255, 59, 130, 246),
            _ => Color.FromArgb(255, 34, 197, 94),
        });
    }

    public AgentProposedAction Action { get; }
    public string Title => Action.Title;
    public string Reason => Action.Reason;
    public string Risk => Action.Risk;
    public string ToolLabel { get; }
    public Brush RiskBrush { get; }

    public string? UndoJournalEntryId { get; set; }

    [ObservableProperty] public partial bool IsSelected { get; set; }
    [ObservableProperty] public partial bool IsExecuted { get; set; }
    [ObservableProperty] public partial bool HasResult { get; set; }
    [ObservableProperty] public partial string ResultText { get; set; }
    [ObservableProperty] public partial bool CanUndo { get; set; }
}

public sealed partial class AgentEntryRow : ObservableObject
{
    public AgentEntryRow(
        bool isUser,
        string text,
        List<AgentToolTrace>? traces = null,
        List<AgentProposedAction>? actions = null,
        List<string>? followUps = null,
        string? timestamp = null)
    {
        IsUser = isUser;
        IsAssistant = !isUser;
        Timestamp = timestamp ?? DateTime.Now.ToString("HH:mm");
        Text = text;

        Traces = new ObservableCollection<AgentTraceRow>((traces ?? []).Select(t => new AgentTraceRow(t)));
        HasTraces = Traces.Count > 0;
        long totalMs = (traces ?? []).Sum(t => t.DurationMs);
        TraceHeader = HasTraces ? $"Execution trace · {Traces.Count} tool(s) · {totalMs} ms" : "";

        Actions = new ObservableCollection<AgentActionRow>((actions ?? []).Select(a => new AgentActionRow(a)));
        HasActions = Actions.Count > 0;

        FollowUps = new ObservableCollection<string>(followUps ?? []);
        HasFollowUps = FollowUps.Count > 0;

        VerificationText = "";
        ExecutionSummary = "";
        CanExecute = HasActions;
    }

    public bool IsUser { get; }
    public bool IsAssistant { get; }
    public string Timestamp { get; }
    public string Text { get; }
    public ObservableCollection<AgentTraceRow> Traces { get; }
    public bool HasTraces { get; }
    public string TraceHeader { get; }
    public ObservableCollection<AgentActionRow> Actions { get; }
    public bool HasActions { get; }
    public ObservableCollection<string> FollowUps { get; }
    public bool HasFollowUps { get; }

    [ObservableProperty] public partial bool IsExecuting { get; set; }
    [ObservableProperty] public partial bool CanExecute { get; set; }
    [ObservableProperty] public partial string ExecutionSummary { get; set; }
    [ObservableProperty] public partial bool HasExecutionSummary { get; set; }
    [ObservableProperty] public partial string VerificationText { get; set; }
    [ObservableProperty] public partial bool HasVerification { get; set; }
}

public sealed partial class AgentViewModel : ObservableObject
{
    private readonly AgentSessionStore _store = new(AppPaths.AgentSessions);
    private readonly List<AgentMessage> _history = [];
    private CancellationTokenSource? _cts;
    private string _sessionId = Guid.NewGuid().ToString("N");
    private string _sessionTitle = "New session";

    public AgentViewModel()
    {
        PromptText = "";
        BusyStatus = "";
        ProviderBadge = "";
        AutonomyMode = AppServices.Settings.AgentAutonomyMode == "AutoSafeReversible"
            ? "Auto-run Safe & Reversible"
            : "Ask before every action";
        RefreshProvider();
        LoadLatestSession();
    }

    public ObservableCollection<AgentEntryRow> Messages { get; } = [];
    public string[] AutonomyOptions { get; } = ["Ask before every action", "Auto-run Safe & Reversible"];

    [ObservableProperty] public partial string PromptText { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial string BusyStatus { get; set; }
    [ObservableProperty] public partial string ProviderBadge { get; set; }
    [ObservableProperty] public partial bool IsAiConfigured { get; set; }
    [ObservableProperty] public partial bool ShowOffBanner { get; set; }
    [ObservableProperty] public partial bool ShowStarterPrompts { get; set; } = true;
    [ObservableProperty] public partial string AutonomyMode { get; set; }

    partial void OnAutonomyModeChanged(string value)
    {
        string mode = value.StartsWith("Auto", StringComparison.OrdinalIgnoreCase) ? "AutoSafeReversible" : "AskAll";
        if (AppServices.Settings.AgentAutonomyMode != mode)
            AppServices.SaveSettings(AppServices.Settings with { AgentAutonomyMode = mode });
    }

    public void RefreshProvider()
    {
        var s = AppServices.Settings;
        IsAiConfigured = AiAssistant.IsConfigured(s);
        ShowOffBanner = !IsAiConfigured;
        ProviderBadge = s.AiProvider switch
        {
            "BuiltIn" => "Offline Smart Agent",
            "Ollama" => $"Ollama · {s.AiModel}",
            "Gemini" when IsAiConfigured => $"Gemini · {s.AiModel}",
            "Gemini" => "Gemini · Missing API key",
            "OpenAI" when IsAiConfigured => $"OpenAI · {s.AiModel}",
            "OpenAI" => "OpenAI · Invalid URL",
            _ => "AI Off — Click to setup",
        };
    }

    public void EnableBuiltInOffline()
    {
        AppServices.SaveSettings(AppServices.Settings with { AiProvider = "BuiltIn" });
        RefreshProvider();
    }

    public void NewSession()
    {
        Cancel();
        _sessionId = Guid.NewGuid().ToString("N");
        _sessionTitle = "New session";
        Messages.Clear();
        _history.Clear();
        ShowStarterPrompts = true;
        BusyStatus = "";
    }

    public void Cancel() => _cts?.Cancel();

    public async Task SendAsync(string? overridePrompt = null)
    {
        string goal = (overridePrompt ?? PromptText).Trim();
        if (string.IsNullOrEmpty(goal) || IsBusy) return;

        RefreshProvider();
        if (!IsAiConfigured)
        {
            // Automatically offer the 100% offline Built-in agent or Settings.
            Messages.Add(new AgentEntryRow(false, "AI Assistant is turned off. Click \"Enable Offline Agent\" above for instant zero-setup local intelligence, or open Settings to connect Ollama / Gemini / OpenAI."));
            ShowStarterPrompts = false;
            return;
        }

        if (Messages.Count == 0)
            _sessionTitle = goal.Length > 48 ? goal[..45] + "…" : goal;

        PromptText = "";
        ShowStarterPrompts = false;
        Messages.Add(new AgentEntryRow(true, goal));
        _history.Add(new AgentMessage("user", goal));

        IsBusy = true;
        BusyStatus = "Agent is planning…";
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        var progress = new Progress<string>(s => BusyStatus = s);

        try
        {
            var result = await AiAgent.RunAsync(
                AppServices.Settings,
                _history,
                goal,
                AgentExecutor.ExecuteReadToolAsync,
                progress,
                ct);

            var assistantRow = new AgentEntryRow(false, result.Reply, result.Traces, result.ProposedActions, result.FollowUps);
            Messages.Add(assistantRow);
            _history.Add(new AgentMessage("assistant", result.Reply));

            // In AutoSafeReversible mode, automatically execute safe/reversible actions while keeping Caution/Admin gated.
            if (AppServices.Settings.AgentAutonomyMode == "AutoSafeReversible" && assistantRow.HasActions)
            {
                var autoRows = assistantRow.Actions.Where(r => AiAgent.IsSafeForAutoExecution(r.Action)).ToList();
                if (autoRows.Count > 0)
                {
                    BusyStatus = $"Auto-executing {autoRows.Count} safe action(s)…";
                    await RunActionRowsAsync(assistantRow, autoRows, isAuto: true);
                }
            }

            PersistSession();
        }
        catch (OperationCanceledException)
        {
            Messages.Add(new AgentEntryRow(false, "Agent run was cancelled."));
        }
        finally
        {
            BusyStatus = "";
            IsBusy = false;
        }
    }

    public Task ExecuteApprovedAsync(AgentEntryRow entry)
    {
        var chosen = entry.Actions.Where(a => a.IsSelected && !a.IsExecuted).ToList();
        return RunActionRowsAsync(entry, chosen, isAuto: false);
    }

    private async Task RunActionRowsAsync(AgentEntryRow entry, List<AgentActionRow> rows, bool isAuto)
    {
        if (entry.IsExecuting) return;
        if (rows.Count == 0)
        {
            entry.ExecutionSummary = "Select at least one pending action to run.";
            entry.HasExecutionSummary = true;
            return;
        }

        entry.IsExecuting = true;
        var before = await Task.Run(AgentExecutor.CaptureMetricsSnapshot);
        int succeeded = 0;
        long totalFreed = 0;
        var summaryParts = new List<string>();

        try
        {
            foreach (var row in rows)
            {
                var res = await AgentExecutor.ExecuteActionAsync(row.Action, CancellationToken.None);
                row.IsExecuted = true;
                row.IsSelected = false;
                row.ResultText = (res.Ok ? "✓ " : "✕ ") + res.Message;
                row.HasResult = true;
                if (res.Ok)
                {
                    succeeded++;
                    totalFreed += res.BytesFreed;
                    if (!string.IsNullOrEmpty(res.UndoJournalEntryId))
                    {
                        row.UndoJournalEntryId = res.UndoJournalEntryId;
                        row.CanUndo = true;
                    }
                }
                summaryParts.Add($"{row.Title}: {res.Message}");
            }

            var after = await Task.Run(AgentExecutor.CaptureMetricsSnapshot);
            entry.VerificationText = AgentExecutor.FormatVerificationDelta(before, after, totalFreed);
            entry.HasVerification = true;

            bool remaining = entry.Actions.Any(a => !a.IsExecuted);
            entry.CanExecute = remaining;
            string prefix = isAuto ? "Auto-executed" : "Executed";
            entry.ExecutionSummary = remaining
                ? $"{prefix} {succeeded}/{rows.Count} safe action(s). Review remaining Caution/Admin items below."
                : $"{prefix} {succeeded}/{rows.Count} action(s). Reversible changes can be undone inline or in History.";
            entry.HasExecutionSummary = true;

            _history.Add(new AgentMessage("system", $"{prefix} actions: " + string.Join("; ", summaryParts)));
            PersistSession();
        }
        finally
        {
            entry.IsExecuting = false;
        }
    }

    public async Task UndoActionRowAsync(AgentActionRow row)
    {
        if (!row.CanUndo || string.IsNullOrEmpty(row.UndoJournalEntryId)) return;
        var entry = AppServices.UserJournal.Find(row.UndoJournalEntryId);
        if (entry is null)
        {
            row.CanUndo = false;
            return;
        }

        var (ok, msg) = await Task.Run(() => UndoExecutor.Undo(entry, AppServices.UserJournal));
        if (ok)
        {
            row.CanUndo = false;
            row.ResultText = $"↺ Undone: {msg}";
        }
        else
        {
            row.ResultText = $"✕ Undo failed: {msg}";
        }
    }

    public static void SetAllSelection(AgentEntryRow entry, bool selected)
    {
        foreach (var a in entry.Actions.Where(a => !a.IsExecuted))
            a.IsSelected = selected;
    }

    private void PersistSession()
    {
        if (Messages.Count == 0) return;
        var saved = new SavedAgentSession(
            _sessionId,
            _sessionTitle,
            DateTimeOffset.Now,
            Messages.Select(m => new SavedAgentMessage(m.IsUser, m.Timestamp, m.Text)).ToList());
        _store.Upsert(saved);
    }

    private void LoadLatestSession()
    {
        var latest = _store.LoadAll().FirstOrDefault();
        if (latest is null || latest.Messages.Count == 0) return;
        _sessionId = latest.Id;
        _sessionTitle = latest.Title;
        foreach (var m in latest.Messages)
        {
            Messages.Add(new AgentEntryRow(m.IsUser, m.Text, m.Traces, timestamp: m.Timestamp));
            _history.Add(new AgentMessage(m.IsUser ? "user" : "assistant", m.Text));
        }
        ShowStarterPrompts = Messages.Count == 0;
    }
}
