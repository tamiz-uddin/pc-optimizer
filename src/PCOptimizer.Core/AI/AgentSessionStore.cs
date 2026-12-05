using System.Text.Json;
using PCOptimizer.Core.Diagnostics;

namespace PCOptimizer.Core.AI;

public sealed record SavedAgentMessage(
    bool IsUser,
    string Timestamp,
    string Text,
    List<AgentToolTrace>? Traces = null);

public sealed record SavedAgentSession(
    string Id,
    string Title,
    DateTimeOffset UpdatedAt,
    List<SavedAgentMessage> Messages);

/// <summary>
/// Persists recent AI Agent chat sessions locally in %LocalAppData%\PCOptimizer\agent-sessions.json.
/// Keeps at most 20 sessions (40 messages each) and redacts user paths.
/// </summary>
public sealed class AgentSessionStore(string filePath)
{
    private const int MaxSessions = 20;
    private const int MaxMessagesPerSession = 40;
    private readonly Lock _lock = new();

    public List<SavedAgentSession> LoadAll()
    {
        lock (_lock) return ReadUnlocked();
    }

    public void Upsert(SavedAgentSession session)
    {
        var sanitized = session with
        {
            Title = Log.Redact(session.Title),
            Messages = session.Messages
                .TakeLast(MaxMessagesPerSession)
                .Select(m => m with { Text = Log.Redact(m.Text) })
                .ToList(),
        };

        lock (_lock)
        {
            var list = ReadUnlocked();
            list.RemoveAll(s => s.Id == sanitized.Id);
            list.Insert(0, sanitized);
            if (list.Count > MaxSessions)
                list.RemoveRange(MaxSessions, list.Count - MaxSessions);
            WriteUnlocked(list);
        }
    }

    public void Delete(string id)
    {
        lock (_lock)
        {
            var list = ReadUnlocked();
            if (list.RemoveAll(s => s.Id == id) > 0)
                WriteUnlocked(list);
        }
    }

    private List<SavedAgentSession> ReadUnlocked()
    {
        try
        {
            if (!File.Exists(filePath)) return [];
            return JsonSerializer.Deserialize(File.ReadAllBytes(filePath), CoreJsonContext.Default.ListSavedAgentSession) ?? [];
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private void WriteUnlocked(List<SavedAgentSession> sessions)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            string tmp = filePath + ".tmp";
            File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(sessions, CoreJsonContext.Default.ListSavedAgentSession));
            File.Move(tmp, filePath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
