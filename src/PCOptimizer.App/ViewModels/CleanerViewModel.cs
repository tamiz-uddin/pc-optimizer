using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Controls;
using PCOptimizer.App.Services;
using PCOptimizer.Core;
using PCOptimizer.Core.Broker;
using PCOptimizer.Core.Cleaning;
using PCOptimizer.Core.Journal;

namespace PCOptimizer.App.ViewModels;

public sealed partial class CleanupRow : ObservableObject
{
    public CleanupRow(CleanupTarget target, Action onSelectionChanged)
    {
        Target = target;
        _onSelectionChanged = onSelectionChanged;
        IsSelected = target.SelectedByDefault;
        SizeText = target.RequiresElevation ? "Admin scan" : "Not scanned";
    }

    private readonly Action _onSelectionChanged;

    public CleanupTarget Target { get; }
    public string Name => Target.DisplayName;
    public string Description => Target.Description;
    public string Category => Target.Category;
    public bool NeedsAdmin => Target.RequiresElevation;
    public bool HasWarning => Target.Warning is not null;
    public string Warning => Target.Warning ?? "";
    public long LastMeasuredBytes { get; set; }

    [ObservableProperty] public partial bool IsSelected { get; set; }
    [ObservableProperty] public partial string SizeText { get; set; }

    partial void OnIsSelectedChanged(bool value) => _onSelectionChanged();
}

public sealed partial class CleanerViewModel : ObservableObject
{
    private readonly List<CleanupRow> _all = [];

    public CleanerViewModel()
    {
        foreach (var t in CleanupCatalog.Build())
        {
            var row = new CleanupRow(t, UpdateSelectionSummary);
            _all.Add(row);
        }
        SelectedCategory = "All";
        StatusText = "";
        StatusSeverity = InfoBarSeverity.Informational;
        SelectionSummary = "";
        ApplyCategoryFilter();
        UpdateSelectionSummary();
    }

    public ObservableCollection<CleanupRow> Targets { get; } = [];
    public IReadOnlyList<CleanupRow> AllTargets => _all;
    public string[] Categories { get; } = ["All", "System", "Browsers", "Developer"];

    [ObservableProperty] public partial string SelectedCategory { get; set; }
    [ObservableProperty] public partial string SelectionSummary { get; set; }
    [ObservableProperty] public partial string StatusText { get; set; }
    [ObservableProperty] public partial InfoBarSeverity StatusSeverity { get; set; }
    [ObservableProperty] public partial bool IsStatusOpen { get; set; }
    [ObservableProperty] public partial string ProgressText { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand), nameof(ScanAdminCommand), nameof(FlushDnsCommand))]
    public partial bool IsBusy { get; set; }

    partial void OnSelectedCategoryChanged(string value) => ApplyCategoryFilter();

    private void ApplyCategoryFilter()
    {
        Targets.Clear();
        foreach (var r in _all.Where(r => SelectedCategory == "All" || r.Category == SelectedCategory))
            Targets.Add(r);
    }

    private void UpdateSelectionSummary()
    {
        var selected = _all.Where(r => r.IsSelected).ToList();
        long knownBytes = selected.Sum(r => r.LastMeasuredBytes);
        SelectionSummary = knownBytes > 0
            ? $"{selected.Count} selected · {ByteSize.Format(knownBytes)} reclaimable"
            : $"{selected.Count} selected";
    }

    private bool CanRun() => !IsBusy;

    public IEnumerable<CleanupRow> SelectedWithWarnings => _all.Where(t => t.IsSelected && t.HasWarning);

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task ScanAsync()
    {
        IsBusy = true;
        try
        {
            long total = 0;
            foreach (var row in _all.Where(r => !r.NeedsAdmin))
            {
                row.SizeText = "Scanning…";
                long bytes = row.Target.Id == CleanupCatalog.RecycleBinId
                    ? RecycleBin.Query().Bytes
                    : await Task.Run(() => row.Target.Paths.Sum(FolderCleaner.MeasureBytes));
                row.LastMeasuredBytes = bytes;
                total += bytes;
                row.SizeText = ByteSize.Format(bytes);
            }
            UpdateSelectionSummary();
            Show($"Found {ByteSize.Format(total)} in your own files and caches. Use \"Scan system files\" for Windows locations.", InfoBarSeverity.Informational);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task ScanAdminAsync()
    {
        IsBusy = true;
        try
        {
            foreach (var row in _all.Where(r => r.NeedsAdmin)) row.SizeText = "Scanning…";
            var r = await AppServices.Broker.SendAsync(BrokerOperation.MeasureSystemTargets);
            if (!r.Ok || r.Sizes is null) { Show(r.Message, InfoBarSeverity.Warning); return; }
            foreach (var row in _all.Where(t => t.NeedsAdmin))
            {
                var size = r.Sizes.FirstOrDefault(s => s.Id == row.Target.Id);
                row.LastMeasuredBytes = size is { Exists: true } ? size.Bytes : 0;
                row.SizeText = size is null ? "" : row.Target.Id == "component-store" ? "Ask DISM" : !size.Exists ? "Not present" : ByteSize.Format(size.Bytes);
            }
            UpdateSelectionSummary();
            Show($"System locations hold {ByteSize.Format(r.Sizes.Sum(s => s.Bytes))}.", InfoBarSeverity.Informational);
        }
        catch (Exception e) when (e is IOException or FileNotFoundException) { Show(e.Message, InfoBarSeverity.Error); }
        finally { IsBusy = false; }
    }

    /// <summary>Called by the page after the user confirmed any warnings.</summary>
    public async Task CleanAsync()
    {
        IsBusy = true;
        try
        {
            long freed = 0;
            int skipped = 0;
            var notes = new List<string>();

            foreach (var row in _all.Where(r => r.IsSelected).ToList())
            {
                ProgressText = $"Cleaning {row.Name}…";
                if (row.Target.Operation is BrokerOperation op)
                {
                    var res = await AppServices.Broker.SendAsync(op);
                    if (!res.Ok) { notes.Add(res.Message); row.SizeText = "Not cleaned"; continue; }
                    freed += res.BytesFreed;
                }
                else if (row.Target.Id == CleanupCatalog.RecycleBinId)
                {
                    long before = RecycleBin.Query().Bytes;
                    RecycleBin.Empty();
                    freed += before;
                    AppServices.UserJournal.Add($"Emptied the Recycle Bin ({ByteSize.Format(before)})", UndoKind.None, null, false);
                }
                else
                {
                    var res = await Task.Run(() => row.Target.Paths.Aggregate(CleanResult.Empty, (acc, p) => acc + FolderCleaner.EmptyFolder(p)));
                    freed += res.BytesFreed;
                    skipped += res.Failures;
                    AppServices.UserJournal.Add($"Cleaned {row.Name}: {ByteSize.Format(res.BytesFreed)}", UndoKind.None, null, false);
                }
                row.LastMeasuredBytes = 0;
                row.SizeText = "Cleaned";
            }

            UpdateSelectionSummary();
            string message = $"Freed {ByteSize.Format(freed)}." + (skipped > 0 ? $" {skipped} items were in use and skipped." : "");
            if (notes.Count > 0) message += " " + string.Join(" ", notes);
            Show(message, notes.Count > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success);
        }
        catch (Exception e) when (e is IOException or FileNotFoundException or UnauthorizedAccessException)
        {
            Show(e.Message, InfoBarSeverity.Error);
        }
        finally
        {
            ProgressText = "";
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task FlushDnsAsync()
    {
        IsBusy = true;
        try
        {
            var res = await AppServices.Broker.SendAsync(BrokerOperation.FlushDns);
            Show(res.Message, res.Ok ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
        }
        catch (Exception e) when (e is IOException or FileNotFoundException)
        {
            Show(e.Message, InfoBarSeverity.Error);
        }
        finally { IsBusy = false; }
    }

    private void Show(string text, InfoBarSeverity severity)
    {
        StatusText = text;
        StatusSeverity = severity;
        IsStatusOpen = true;
    }
}
