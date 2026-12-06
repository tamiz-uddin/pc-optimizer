using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using PCOptimizer.App.Services;
using PCOptimizer.Core.Broker;
using PCOptimizer.Core.Journal;

namespace PCOptimizer.App.ViewModels;

public sealed class JournalRow(JournalEntry entry)
{
    public JournalEntry Entry { get; } = entry;
    public string Description => Entry.Description;
    public string When => Entry.Time.ToLocalTime().ToString("d MMM yyyy, HH:mm");
    public string Scope => Entry.Elevated ? "Administrator change" : "Your account";
    public bool CanUndo => Entry.Kind != UndoKind.None && !Entry.Undone;
    public string State => Entry.Undone ? "Undone" : Entry.Kind == UndoKind.None ? "Can't be undone automatically" : "";
}

public sealed partial class HistoryViewModel : ObservableObject
{
    private List<JournalEntry> _machine = [];

    public HistoryViewModel() => Status = "";

    public ObservableCollection<JournalRow> Entries { get; } = [];

    [ObservableProperty] public partial string Status { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }

    public void LoadUser() => Publish();

    public async Task LoadMachineAsync()
    {
        IsBusy = true;
        try
        {
            var r = await AppServices.Broker.SendAsync(BrokerOperation.ListJournal);
            _machine = r.Journal ?? [];
            Status = r.Ok && r.Message != "ok" ? r.Message : "";
            Publish();
        }
        catch (Exception e) when (e is IOException or FileNotFoundException) { Status = e.Message; }
        finally { IsBusy = false; }
    }

    private void Publish()
    {
        Entries.Clear();
        foreach (var e in AppServices.UserJournal.Load().Concat(_machine).OrderByDescending(e => e.Time))
            Entries.Add(new JournalRow(e));
        if (Entries.Count == 0) Status = "No changes yet.";
    }

    public async Task UndoAsync(JournalRow row)
    {
        IsBusy = true;
        try
        {
            if (row.Entry.Elevated)
            {
                var r = await AppServices.Broker.SendAsync(new BrokerRequest(BrokerOperation.UndoJournalEntry, row.Entry.Id));
                Status = r.Message;
                await LoadMachineAsync();
            }
            else
            {
                var (_, message) = await Task.Run(() => UndoExecutor.Undo(row.Entry, AppServices.UserJournal));
                Status = message;
                Publish();
            }
        }
        catch (Exception e) when (e is IOException or FileNotFoundException) { Status = e.Message; }
        finally { IsBusy = false; }
    }
}
