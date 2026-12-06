using System.Text.Json;

namespace PCOptimizer.Core.Journal;

public enum UndoKind
{
    /// <summary>Nothing to undo automatically (e.g. files sent to the Recycle Bin: restore them there).</summary>
    None,
    /// <summary>Restore a StartupApproved registry value (or delete it if there was none).</summary>
    StartupApproved,
    /// <summary>Enable or disable a scheduled task again.</summary>
    ScheduledTask,
    /// <summary>Put a service's start type back.</summary>
    ServiceStartType,
    /// <summary>Switch back to a previous power plan.</summary>
    PowerScheme,
    /// <summary>Re-import a .reg backup taken before a registry key was deleted.</summary>
    RegistryImport,
}

/// <summary>Everything needed to reverse one change. Only the fields for the given kind are set.</summary>
public sealed record UndoData(
    string? Hive = null,
    string? KeyPath = null,
    string? ValueName = null,
    string? PreviousBase64 = null,
    string? Name = null,
    bool PreviousEnabled = false,
    string? PreviousStartType = null,
    Guid? PreviousGuid = null,
    string? BackupFile = null);

public sealed record JournalEntry(
    string Id,
    DateTimeOffset Time,
    string Description,
    UndoKind Kind,
    UndoData? Undo,
    bool Elevated,
    bool Undone = false);

/// <summary>
/// Append-only list of changes with what is needed to reverse them. The app keeps one in
/// %LocalAppData% for its own changes; the broker keeps a separate one in an admin-only
/// folder for elevated changes and never takes undo data from the app.
/// </summary>
public sealed class ChangeJournal(string filePath)
{
    private const int MaxEntries = 500;
    private readonly Lock _lock = new();

    public string FilePath { get; } = filePath;

    public IReadOnlyList<JournalEntry> Load()
    {
        lock (_lock) return ReadUnlocked();
    }

    public JournalEntry Add(string description, UndoKind kind, UndoData? undo, bool elevated)
    {
        var entry = new JournalEntry(Guid.NewGuid().ToString("N"), DateTimeOffset.Now, description, kind, undo, elevated);
        lock (_lock)
        {
            var list = ReadUnlocked().ToList();
            list.Add(entry);
            if (list.Count > MaxEntries) list.RemoveRange(0, list.Count - MaxEntries);
            WriteUnlocked(list);
        }
        return entry;
    }

    public JournalEntry? Find(string id)
    {
        lock (_lock) return ReadUnlocked().FirstOrDefault(e => e.Id == id);
    }

    public void MarkUndone(string id)
    {
        lock (_lock)
        {
            var list = ReadUnlocked().Select(e => e.Id == id ? e with { Undone = true } : e).ToList();
            WriteUnlocked(list);
        }
    }

    private List<JournalEntry> ReadUnlocked()
    {
        try
        {
            if (!File.Exists(FilePath)) return [];
            using var stream = File.OpenRead(FilePath);
            return JsonSerializer.Deserialize(stream, CoreJsonContext.Default.ListJournalEntry) ?? [];
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private void WriteUnlocked(List<JournalEntry> list)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        string temp = FilePath + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(list, CoreJsonContext.Default.ListJournalEntry));
        File.Move(temp, FilePath, overwrite: true);
    }
}
