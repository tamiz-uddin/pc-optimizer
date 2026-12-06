using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using PCOptimizer.Core;
using PCOptimizer.Core.Monitoring;

namespace PCOptimizer.App.ViewModels;

public sealed partial class DriveRow : ObservableObject
{
    public DriveRow(string name)
    {
        Name = name;
        Detail = "";
    }

    public string Name { get; }
    [ObservableProperty] public partial string Detail { get; set; }
    [ObservableProperty] public partial double UsedPercent { get; set; }
}

public sealed partial class DashboardViewModel : ObservableObject
{
    private const int HistoryLength = 60;
    private readonly SystemMonitor _monitor = new();
    private readonly List<double> _cpuHistory = new(Enumerable.Repeat(0.0, HistoryLength));
    private readonly List<double> _memHistory = new(Enumerable.Repeat(0.0, HistoryLength));
    private DispatcherQueueTimer? _timer;
    private int _tick;

    public DashboardViewModel()
    {
        CpuText = "--";
        MemoryText = "--";
        MemoryDetail = "";
        UptimeText = "";
        CpuDetail = $"{Environment.ProcessorCount} logical processors";
    }

    public event EventHandler? Sampled;

    public IReadOnlyList<double> CpuHistory => _cpuHistory;
    public IReadOnlyList<double> MemoryHistory => _memHistory;
    public ObservableCollection<DriveRow> Drives { get; } = [];

    [ObservableProperty] public partial string CpuText { get; set; }
    [ObservableProperty] public partial string CpuDetail { get; set; }
    [ObservableProperty] public partial string MemoryText { get; set; }
    [ObservableProperty] public partial string MemoryDetail { get; set; }
    [ObservableProperty] public partial string UptimeText { get; set; }

    public void Start(DispatcherQueue dispatcher)
    {
        _timer ??= dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(1);
        _timer.Tick += OnTick;
        _timer.Start();
        Sample();
        RefreshDrives();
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
        // Hidden or minimised: sample every 5 s instead of every second.
        if (!App.IsWindowVisible && _tick % 5 != 0) return;
        Sample();
        if (_tick % 10 == 0) RefreshDrives();
    }

    private void Sample()
    {
        var s = _monitor.Sample();
        Push(_cpuHistory, s.CpuPercent);
        Push(_memHistory, s.Memory.UsedPercent);

        CpuText = $"{s.CpuPercent:0}%";
        MemoryText = $"{s.Memory.UsedPercent:0}%";
        MemoryDetail = $"{ByteSize.Format((long)s.Memory.UsedBytes)} of {ByteSize.Format((long)s.Memory.TotalBytes)} in use";
        UptimeText = $"Up {s.Uptime.Days}d {s.Uptime.Hours}h {s.Uptime.Minutes}m";
        Sampled?.Invoke(this, EventArgs.Empty);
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
            string label = string.IsNullOrWhiteSpace(d.Label) ? "Local disk" : d.Label;
            row.Detail = $"{label} · {ByteSize.Format(d.FreeBytes)} free of {ByteSize.Format(d.TotalBytes)}";
            row.UsedPercent = d.UsedPercent;
        }
    }

    private static void Push(List<double> history, double value)
    {
        history.RemoveAt(0);
        history.Add(value);
    }
}
