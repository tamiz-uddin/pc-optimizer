using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using PCOptimizer.App.Services;
using PCOptimizer.Core;
using PCOptimizer.Core.Apps;

namespace PCOptimizer.App.ViewModels;

public sealed partial class UpdateRow : ObservableObject
{
    public UpdateRow(AppUpdate update) { Update = update; Status = ""; }
    public AppUpdate Update { get; }
    public string Name => Update.Name;
    public string Versions => $"{Update.Version} → {Update.Available}";
    public string Id => Update.Id;
    [ObservableProperty] public partial string Status { get; set; }
    [ObservableProperty] public partial bool IsWorking { get; set; }
}

public sealed class AppRow(InstalledApp app)
{
    public InstalledApp App { get; } = app;
    public string Name => App.Name;
    public string Details => string.Join(" · ", new[] { App.Publisher, App.Version, App.SizeBytes is long s ? ByteSize.Format(s) : null, App.PerUser ? "This user only" : null }
        .Where(x => !string.IsNullOrWhiteSpace(x)));
}

public sealed partial class LeftoverRow : ObservableObject
{
    public LeftoverRow(Leftover leftover) { Leftover = leftover; IsSelected = true; }
    public Leftover Leftover { get; }
    public string Path => Leftover.Path;
    public string Detail => Leftover.Kind == LeftoverKind.Folder ? $"Folder · {ByteSize.Format(Leftover.Bytes)}" : "Registry key (a backup is saved first)";
    [ObservableProperty] public partial bool IsSelected { get; set; }
}

public sealed partial class AppsViewModel : ObservableObject
{
    private List<AppRow> _allApps = [];

    public AppsViewModel()
    {
        UpdateStatus = "";
        AppFilter = "";
        AppStatus = "";
    }

    public ObservableCollection<UpdateRow> Updates { get; } = [];
    public ObservableCollection<AppRow> Apps { get; } = [];
    public ObservableCollection<LeftoverRow> Leftovers { get; } = [];

    [ObservableProperty] public partial string UpdateStatus { get; set; }
    [ObservableProperty] public partial bool IsCheckingUpdates { get; set; }
    [ObservableProperty] public partial bool AgreementsAccepted { get; set; }
    [ObservableProperty] public partial string AppFilter { get; set; }
    [ObservableProperty] public partial string AppStatus { get; set; }
    [ObservableProperty] public partial bool IsWorking { get; set; }

    partial void OnAppFilterChanged(string value) => ApplyFilter();

    public async Task CheckUpdatesAsync()
    {
        IsCheckingUpdates = true;
        UpdateStatus = "Asking winget for updates…";
        try
        {
            var list = await Task.Run(Winget.ListUpgrades);
            Updates.Clear();
            if (list is null) { UpdateStatus = "winget (App Installer) is not installed. Get it from the Microsoft Store."; return; }
            foreach (var u in list) Updates.Add(new UpdateRow(u));
            UpdateStatus = list.Count == 0 ? "Everything winget knows about is up to date." : $"{list.Count} update(s) available.";
        }
        finally { IsCheckingUpdates = false; }
    }

    public async Task UpgradeAsync(UpdateRow row)
    {
        if (!AgreementsAccepted) { row.Status = "Tick the agreement box first."; return; }
        row.IsWorking = true;
        row.Status = "Updating…";
        var r = await Task.Run(() => Winget.Upgrade(row.Id));
        row.IsWorking = false;
        row.Status = r.Ok ? "Updated" : r.TimedOut ? "Timed out" : $"Failed ({r.ExitCode})";
        if (r.Ok) AppServices.UserJournal.Add($"Updated {row.Name} to {row.Update.Available}", Core.Journal.UndoKind.None, null, false);
    }

    public async Task UpgradeAllAsync()
    {
        foreach (var row in Updates.Where(u => u.Status != "Updated").ToList()) await UpgradeAsync(row);
    }

    public async Task LoadAppsAsync()
    {
        IsWorking = true;
        try
        {
            var apps = await Task.Run(InstalledApps.List);
            _allApps = apps.Select(a => new AppRow(a)).ToList();
            ApplyFilter();
            AppStatus = $"{apps.Count} desktop apps installed.";
        }
        finally { IsWorking = false; }
    }

    private void ApplyFilter()
    {
        Apps.Clear();
        foreach (var a in _allApps.Where(a => AppFilter.Length == 0 || a.Name.Contains(AppFilter, StringComparison.OrdinalIgnoreCase)
                 || (a.App.Publisher?.Contains(AppFilter, StringComparison.OrdinalIgnoreCase) ?? false)))
            Apps.Add(a);
    }

    /// <summary>Runs the app's own uninstaller, then looks for leftovers if it's gone.</summary>
    public async Task UninstallAsync(AppRow row)
    {
        IsWorking = true;
        Leftovers.Clear();
        try
        {
            AppStatus = $"Waiting for {row.Name}'s uninstaller…";
            bool started = await Task.Run(() => InstalledApps.StartUninstall(row.App));
            if (!started) { AppStatus = "The uninstaller could not be started."; return; }

            var stillThere = (await Task.Run(InstalledApps.List)).Any(a => a.Id == row.App.Id);
            if (stillThere) { AppStatus = $"{row.Name} is still installed (the uninstaller may have been cancelled)."; return; }

            var found = await Task.Run(() => InstalledApps.FindLeftovers(row.App.Name, row.App.Publisher));
            foreach (var l in found) Leftovers.Add(new LeftoverRow(l));
            AppStatus = found.Count == 0 ? $"{row.Name} was removed. No leftovers found." : $"{row.Name} was removed. {found.Count} leftover(s) found below.";
        }
        finally
        {
            IsWorking = false;
            await LoadAppsAsync();
        }
    }

    public string RemoveLeftovers()
    {
        var chosen = Leftovers.Where(l => l.IsSelected).Select(l => l.Leftover).ToList();
        if (chosen.Count == 0) return "Nothing selected.";
        var (removed, failed) = InstalledApps.RemoveLeftovers(chosen, AppServices.UserJournal);
        Leftovers.Clear();
        return $"{removed} leftover(s) removed" + (failed > 0 ? $", {failed} could not be removed." : ".") + " Folders are in the Recycle Bin; registry keys can be restored from History.";
    }
}
