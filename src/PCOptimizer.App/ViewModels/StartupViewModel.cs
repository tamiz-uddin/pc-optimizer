using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Controls;
using PCOptimizer.App.Services;
using PCOptimizer.Core.Broker;
using PCOptimizer.Core.Startup;

namespace PCOptimizer.App.ViewModels;

public sealed partial class StartupRow : ObservableObject
{
    public StartupRow(StartupItem item)
    {
        Item = item;
        IsEnabled = item.Enabled;
    }

    public StartupItem Item { get; set; }
    public string Name => Item.Name;
    public string Publisher => Item.Publisher ?? "Unknown publisher";
    public string Source => Item.SourceText;
    public string Command => Item.Command;
    public bool NeedsAdmin => Item.RequiresElevation;
    public string SignedText => Item.Signed switch { true => "Signed", false => "Not signed", null => "" };
    public bool IsUnsigned => Item.Signed == false;
    public string ImpactText => Item.ImpactMs is long ms ? $"Slowed boot by {ms / 1000.0:0.0} s" : "";
    public bool HasImpact => Item.ImpactMs is not null;
    public double ImpactBar => Math.Min(100, (Item.ImpactMs ?? 0) / 100.0); // 10 s = full bar

    [ObservableProperty] public partial bool IsEnabled { get; set; }
}

public sealed partial class StartupViewModel : ObservableObject
{
    private List<StartupRow> _all = [];
    private List<BootDegradation> _slow = [];
    private bool _suppress;

    public StartupViewModel()
    {
        StatusText = "";
        BootSummary = "Boot times are recorded by Windows. Reading them needs administrator permission.";
        Filter = "All";
    }

    public ObservableCollection<StartupRow> Items { get; } = [];
    public ObservableCollection<double> BootSeconds { get; } = [];
    public string[] Filters { get; } = ["All", "Enabled", "High impact", "Not signed", "Needs admin"];

    [ObservableProperty] public partial string Filter { get; set; }
    [ObservableProperty] public partial string StatusText { get; set; }
    [ObservableProperty] public partial InfoBarSeverity StatusSeverity { get; set; }
    [ObservableProperty] public partial bool IsStatusOpen { get; set; }
    [ObservableProperty] public partial string BootSummary { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand), nameof(LoadBootImpactCommand))]
    public partial bool IsBusy { get; set; }

    partial void OnFilterChanged(string value) => ApplyFilter();

    private bool CanRun() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanRun))]
    public async Task RefreshAsync()
    {
        IsBusy = true;
        try
        {
            var items = await Task.Run(() => StartupManager.ScanAll());
            if (_slow.Count > 0) items = StartupManager.WithImpact(items, _slow);
            foreach (var r in _all) r.PropertyChanged -= OnRowChanged;
            _all = items.OrderByDescending(i => i.ImpactMs ?? -1).ThenBy(i => i.Source).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(i => new StartupRow(i)).ToList();
            foreach (var r in _all) r.PropertyChanged += OnRowChanged;
            ApplyFilter();
        }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task LoadBootImpactAsync()
    {
        IsBusy = true;
        try
        {
            var r = await AppServices.Broker.SendAsync(BrokerOperation.ReadBootPerformance);
            if (!r.Ok || r.Boots is null) { Show(r.Message, InfoBarSeverity.Warning); return; }
            _slow = r.Degradations ?? [];
            BootSeconds.Clear();
            foreach (var b in r.Boots.AsEnumerable().Reverse()) BootSeconds.Add(b.BootMs / 1000.0);
            BootSummary = r.Boots.Count == 0
                ? "Windows has no boot records yet (the Diagnostics-Performance log may be turned off)."
                : $"Last boot took {r.Boots[0].BootMs / 1000.0:0.0} s. Average of the last {r.Boots.Count}: {r.Boots.Average(b => b.BootMs) / 1000.0:0.0} s. " +
                  $"{_slow.Select(s => s.FileName).Distinct(StringComparer.OrdinalIgnoreCase).Count()} apps have been recorded slowing a boot.";
        }
        catch (Exception e) when (e is IOException or FileNotFoundException) { Show(e.Message, InfoBarSeverity.Error); }
        finally { IsBusy = false; }
        await RefreshAsync();
    }

    private void ApplyFilter()
    {
        Items.Clear();
        foreach (var r in _all.Where(r => Filter switch
        {
            "Enabled" => r.IsEnabled,
            "High impact" => r.Item.ImpactMs >= 1000,
            "Not signed" => r.IsUnsigned,
            "Needs admin" => r.NeedsAdmin,
            _ => true,
        })) Items.Add(r);
    }

    private async void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_suppress || e.PropertyName != nameof(StartupRow.IsEnabled) || sender is not StartupRow row) return;
        bool wanted = row.IsEnabled;
        bool ok;
        string message;
        IsBusy = true;
        try
        {
            if (!row.NeedsAdmin)
            {
                (ok, message) = await Task.Run(() => StartupManager.SetEnabled(row.Item, wanted, AppServices.UserJournal));
            }
            else
            {
                string rp = await AppServices.EnsureRestorePointAsync();
                var r = await AppServices.Broker.SendAsync(new BrokerRequest(BrokerOperation.SetStartupItemState, row.Item.Id, wanted));
                ok = r.Ok;
                message = r.Ok && rp.Length > 0 ? $"{r.Message} {rp}" : r.Message;
            }
        }
        catch (Exception ex) when (ex is IOException or FileNotFoundException)
        {
            ok = false;
            message = ex.Message;
        }
        finally { IsBusy = false; }

        if (ok)
        {
            row.Item = row.Item with { Enabled = wanted };
        }
        else
        {
            _suppress = true;
            row.IsEnabled = !wanted;
            _suppress = false;
        }
        Show(message + (ok ? " You can undo this on the History page." : ""), ok ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
    }

    private void Show(string text, InfoBarSeverity severity)
    {
        StatusText = text;
        StatusSeverity = severity;
        IsStatusOpen = true;
    }
}
