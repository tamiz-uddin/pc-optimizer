using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Media;
using PCOptimizer.App.Services;
using PCOptimizer.Core.AI;
using Windows.UI;

namespace PCOptimizer.App.ViewModels;

public sealed partial class AgentActionRow : ObservableObject
{
    public AgentActionRow(AgentProposedAction action)
    {
        Action = action;
        // Pre-select safe/reversible actions; leave Caution (like End Process) unchecked for explicit opt-in.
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

    [ObservableProperty] public partial bool IsSelected { get; set; }
    [ObservableProperty] public partial bool HasResult { get; set; }
    [ObservableProperty] public partial string ResultText { get; set; }
}

public sealed partial class AgentEntryRow : ObservableObject
{
    public AgentEntryRow(bool isUser, string text, List<string>? toolsUsed = null, List<AgentProposedAction>? actions = null)
    {
        IsUser = isUser;
        IsAssistant = !isUser;
        Sender = isUser ? "You" : "PC Optimizer AI Agent";
        Timestamp = DateTime.Now.ToString("HH:mm");
        Text = text;
        ToolsSummary = toolsUsed is { Count: > 0 } ? "Tools used: " + string.Join(" · ", toolsUsed.Distinct()) : "";
        HasTools = ToolsSummary.Length > 0;
        Actions = new ObservableCollection<AgentActionRow>((actions ?? []).Select(a => new AgentActionRow(a)));
        HasActions = Actions.Count > 0;
        ExecutionSummary = "";
        CanExecute = HasActions;
    }

    public bool IsUser { get; }
    public bool IsAssistant { get; }
    public string Sender { get; }
    public string Timestamp { get; }
    public string Text { get; }
    public string ToolsSummary { get; }
    public bool HasTools { get; }
    public bool HasActions { get; }
    public ObservableCollection<AgentActionRow> Actions { get; }

    [ObservableProperty] public partial bool IsExecuting { get; set; }
    [ObservableProperty] public partial bool CanExecute { get; set; }
    [ObservableProperty] public partial string ExecutionSummary { get; set; }
    [ObservableProperty] public partial bool HasExecutionSummary { get; set; }
}

public sealed partial class AgentViewModel : ObservableObject
{
    private readonly List<AgentMessage> _history = [];
    private CancellationTokenSource? _cts;

    public AgentViewModel()
    {
        PromptText = "";
        BusyStatus = "";
        ProviderBadge = "";
        RefreshProvider();
    }

    public ObservableCollection<AgentEntryRow> Messages { get; } = [];

    [ObservableProperty] public partial string PromptText { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial string BusyStatus { get; set; }
    [ObservableProperty] public partial string ProviderBadge { get; set; }
    [ObservableProperty] public partial bool IsAiConfigured { get; set; }
    [ObservableProperty] public partial bool ShowStarterPrompts { get; set; } = true;

    public void RefreshProvider()
    {
        var s = AppServices.Settings;
        IsAiConfigured = AiAssistant.IsConfigured(s);
        ProviderBadge = s.AiProvider switch
        {
            "Ollama" => $"Ollama · {s.AiModel}",
            "Gemini" when IsAiConfigured => $"Gemini · {s.AiModel}",
            "Gemini" => "Gemini · Missing API key",
            _ => "AI Off — Click to configure",
        };
    }

    public void Clear()
    {
        Cancel();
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
            Messages.Add(new AgentEntryRow(false, "AI Assistant is currently off or missing an API key. Open Settings → AI Assistant to enable Local Ollama (100% offline) or Google Gemini API."));
            ShowStarterPrompts = false;
            return;
        }

        PromptText = "";
        ShowStarterPrompts = false;
        Messages.Add(new AgentEntryRow(true, goal));
        _history.Add(new AgentMessage("user", goal));

        IsBusy = true;
        BusyStatus = "Agent is starting…";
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

            Messages.Add(new AgentEntryRow(false, result.Reply, result.ToolsExecuted, result.ProposedActions));
            _history.Add(new AgentMessage("assistant", result.Reply));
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

    public async Task ExecuteApprovedAsync(AgentEntryRow entry)
    {
        if (entry.IsExecuting || !entry.CanExecute) return;
        var chosen = entry.Actions.Where(a => a.IsSelected).ToList();
        if (chosen.Count == 0)
        {
            entry.ExecutionSummary = "Select at least one action checkbox to run.";
            entry.HasExecutionSummary = true;
            return;
        }

        entry.IsExecuting = true;
        entry.CanExecute = false;
        int succeeded = 0;
        var summaryParts = new List<string>();

        try
        {
            foreach (var row in chosen)
            {
                var res = await AgentExecutor.ExecuteActionAsync(row.Action, CancellationToken.None);
                row.ResultText = (res.Ok ? "✓ " : "✕ ") + res.Message;
                row.HasResult = true;
                if (res.Ok) succeeded++;
                summaryParts.Add($"{row.Title}: {res.Message}");
            }

            entry.ExecutionSummary = $"Completed {succeeded} of {chosen.Count} approved action(s). Reversible changes can be undone on the History page.";
            entry.HasExecutionSummary = true;
            _history.Add(new AgentMessage("system", "Executed actions: " + string.Join("; ", summaryParts)));
        }
        finally
        {
            entry.IsExecuting = false;
        }
    }
}
