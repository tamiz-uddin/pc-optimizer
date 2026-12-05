using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using PCOptimizer.App.Services;
using PCOptimizer.Core;
using PCOptimizer.Core.Monitoring;
using PCOptimizer.Core.Performance;
using Windows.UI;

namespace PCOptimizer.App.ViewModels;

public sealed partial class DriveRow : ObservableObject
{
    public DriveRow(string name)
    {
        Name = name;
        Label = "Local Disk";
        Detail = "";
        PercentText = "0%";
        BarBrush = new SolidColorBrush(Color.FromArgb(255, 59, 130, 246));
    }

    public string Name { get; }
    [ObservableProperty] public partial string Label { get; set; }
    [ObservableProperty] public partial string Detail { get; set; }
    [ObservableProperty] public partial double UsedPercent { get; set; }
    [ObservableProperty] public partial string PercentText { get; set; }
    [ObservableProperty] public partial Brush BarBrush { get; set; }
}

public sealed partial class DashboardViewModel : ObservableObject
{
    private const int HistoryLength = 60;
    private readonly SystemMonitor _monitor = new();
    private readonly List<double> _cpuHistory = new(Enumerable.Repeat(0.0, HistoryLength));
    private readonly List<double> _memHistory = new(Enumerable.Repeat(0.0, HistoryLength));
    private Dictionary<Guid, string>? _powerPlanNames;
    private DispatcherQueueTimer? _timer;
    private int _tick;

    public DashboardViewModel()
    {
        CpuText = "--";
        MemoryText = "--";
        MemoryDetail = "";
        CommitDetail = "";
        UptimeText = "";
        CpuDetail = $"{Environment.ProcessorCount} logical processors";
        ProcessCountText = "--";
        TopProcessText = "Sampling…";
        ActivePlanText = "Detecting…";
        ActiveProfileText = "None";
        AnomalySummary = "";
    }

    public event EventHandler? Sampled;

    public IReadOnlyList<double> CpuHistory => _cpuHistory;
    public IReadOnlyList<double> MemoryHistory => _memHistory;
    public ObservableCollection<DriveRow> Drives { get; } = [];

    [ObservableProperty] public partial double CpuPercent { get; set; }
    [ObservableProperty] public partial double MemoryPercent { get; set; }
    [ObservableProperty] public partial string CpuText { get; set; }
    [ObservableProperty] public partial string CpuDetail { get; set; }
    [ObservableProperty] public partial string MemoryText { get; set; }
    [ObservableProperty] public partial string MemoryDetail { get; set; }
    [ObservableProperty] public partial string CommitDetail { get; set; }
    [ObservableProperty] public partial string UptimeText { get; set; }
    [ObservableProperty] public partial string ProcessCountText { get; set; }
    [ObservableProperty] public partial string TopProcessText { get; set; }
    [ObservableProperty] public partial string ActivePlanText { get; set; }
    [ObservableProperty] public partial string ActiveProfileText { get; set; }
    [ObservableProperty] public partial bool HasAnomaly { get; set; }
    [ObservableProperty] public partial string AnomalySummary { get; set; }

    public void Start(DispatcherQueue dispatcher)
    {
        _timer ??= dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(1);
        _timer.Tick += OnTick;
        _timer.Start();
        Sample();
        RefreshDrives();
        RefreshPulse();
    }

    public void Stop()
    {
        if (_timer is null) return;
        _timer.Stop();
        _timer.Tick -= OnTick;
    }

    private void OnTick(DispatcherQueueTimer sender, object args)
    {
        _tick++;
        // Hidden or minimised: sample every 5 s instead of every second, and skip drive polling.
        if (!App.IsWindowVisible && _tick % 5 != 0) return;
        Sample();
        if (_tick % 3 == 0) RefreshPulse();
        if (App.IsWindowVisible && _tick % 10 == 0) RefreshDrives();
    }

    private void Sample()
    {
        var s = _monitor.Sample();
        Push(_cpuHistory, s.CpuPercent);
        Push(_memHistory, s.Memory.UsedPercent);

        CpuPercent = s.CpuPercent;
        MemoryPercent = s.Memory.UsedPercent;
        CpuText = $"{s.CpuPercent:0}%";
        MemoryText = $"{s.Memory.UsedPercent:0}%";
        MemoryDetail = $"{ByteSize.Format((long)s.Memory.UsedBytes)} / {ByteSize.Format((long)s.Memory.TotalBytes)} RAM";

        var (limit, avail) = SystemMonitor.ReadCommit();
        if (limit > 0)
        {
            double commitPct = (limit - avail) * 100.0 / limit;
            CommitDetail = $"Commit {commitPct:0}% ({ByteSize.Format((long)(limit - avail))} / {ByteSize.Format((long)limit)})";
        }

        UptimeText = $"Uptime {s.Uptime.Days}d {s.Uptime.Hours}h {s.Uptime.Minutes}m";
        Sampled?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshPulse()
    {
        var procs = AppServices.Monitor.Latest;
        ProcessCountText = procs.Count > 0 ? $"{procs.Count:N0} running" : "--";
        var top = procs.OrderByDescending(p => p.CpuPercent).FirstOrDefault();
        TopProcessText = top is not null && top.CpuPercent > 0
            ? $"{top.Name} ({top.CpuPercent:0.0}% CPU)"
            : procs.FirstOrDefault() is { } memTop
                ? $"{memTop.Name} ({ByteSize.Format(memTop.WorkingSetBytes)})"
                : "Idle";

        // Cache power plan friendly names once; only call cheap GetActive() on ticks.
        if (PowerPlanManager.GetActive() is Guid activeGuid)
        {
            if (_powerPlanNames is null || !_powerPlanNames.TryGetValue(activeGuid, out string? name))
            {
                _powerPlanNames = PowerPlanManager.List().ToDictionary(p => p.Id, p => p.Name);
                _powerPlanNames.TryGetValue(activeGuid, out name);
            }
            ActivePlanText = name ?? "Balanced";
        }
        else
        {
            ActivePlanText = "Balanced";
        }

        string? profileId = AppServices.Profiles.ActiveId;
        ActiveProfileText = profileId is null
            ? "Standard"
            : AppServices.Settings.Profiles.FirstOrDefault(p => p.Id == profileId)?.Name ?? profileId;

        var leak = AppServices.Monitor.LatestAnomalies.FirstOrDefault();
        HasAnomaly = leak is not null;
        AnomalySummary = leak?.Summary ?? "";
    }

    private void RefreshDrives()
    {
        var drives = SystemMonitor.ReadDrives();
        for (int i = Drives.Count - 1; i >= 0; i--)
            if (!drives.Any(d => d.Name == Drives[i].Name)) Drives.RemoveAt(i);

        foreach (var d in drives)
        {
            var row = Drives.FirstOrDefault(r => r.Name == d.Name);
            if (row is null) { row = new DriveRow(d.Name); Drives.Add(row); }
            row.Label = string.IsNullOrWhiteSpace(d.Label) ? "Local Disk" : d.Label;
            row.Detail = $"{ByteSize.Format(d.FreeBytes)} free of {ByteSize.Format(d.TotalBytes)}";
            row.UsedPercent = d.UsedPercent;
            row.PercentText = $"{d.UsedPercent:0}% used";
            row.BarBrush = new SolidColorBrush(
                d.UsedPercent >= 90 ? Color.FromArgb(255, 232, 72, 85) :
                d.UsedPercent >= 80 ? Color.FromArgb(255, 245, 166, 35) :
                Color.FromArgb(255, 59, 130, 246));
        }
    }

    private static void Push(List<double> history, double value)
    {
        history.RemoveAt(0);
        history.Add(value);
    }
}
