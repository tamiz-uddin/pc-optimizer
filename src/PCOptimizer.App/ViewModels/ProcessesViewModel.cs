using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using PCOptimizer.App.Services;
using PCOptimizer.Core;
using PCOptimizer.Core.Performance;
using PCOptimizer.Core.Processes;

namespace PCOptimizer.App.ViewModels;

public sealed partial class ProcessRow : ObservableObject
{
    public ProcessRow(int pid, string name)
    {
        Pid = pid;
        Name = name;
        MemoryText = "";
        CpuText = "";
        GpuText = "";
        EcoText = "";
        TypeText = "Background";
    }

    public int Pid { get; }
    public string Name { get; }
    [ObservableProperty] public partial string MemoryText { get; set; }
    [ObservableProperty] public partial string CpuText { get; set; }
    [ObservableProperty] public partial string GpuText { get; set; }
    [ObservableProperty] public partial string EcoText { get; set; }
    [ObservableProperty] public partial bool IsEco { get; set; }
    [ObservableProperty] public partial string TypeText { get; set; }
    public bool HasWindow { get; set; }
}

public sealed partial class ProcessesViewModel : ObservableObject
{
    private DispatcherQueue? _dispatcher;
    private readonly SustainedUsageDetector _suggest = new(15, TimeSpan.FromSeconds(30));

    public ProcessesViewModel()
    {
        Filter = "";
        Summary = "";
        SystemLoadText = "";
        Suggestion = "";
        AnomalyMessage = "";
        SortBy = "Memory";
    }

    public ObservableCollection<ProcessRow> Processes { get; } = [];

    [ObservableProperty] public partial string Filter { get; set; }
    [ObservableProperty] public partial string Summary { get; set; }
    [ObservableProperty] public partial string SystemLoadText { get; set; }
    [ObservableProperty] public partial string SortBy { get; set; }
    [ObservableProperty] public partial string Suggestion { get; set; }
    [ObservableProperty] public partial bool HasSuggestion { get; set; }
    [ObservableProperty] public partial string AnomalyMessage { get; set; }
    [ObservableProperty] public partial bool HasAnomaly { get; set; }
    public ProcessInfo? SuggestedProcess { get; private set; }

    public string[] SortOptions { get; } = ["Memory", "CPU", "GPU", "Name"];

    partial void OnFilterChanged(string value) => Refresh();
    partial void OnSortByChanged(string value) => Refresh();

    public void Start(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
        AppServices.Monitor.Sampled += OnSampled;
        Refresh();
    }

    public void Stop() => AppServices.Monitor.Sampled -= OnSampled;

    private void OnSampled()
    {
        if (App.IsWindowVisible) _dispatcher?.TryEnqueue(Refresh);
    }

    private void Refresh()
    {
        var all = AppServices.Monitor.Latest;
        string filter = Filter.Trim();
        IEnumerable<ProcessInfo> q = all.Where(p => filter.Length == 0 || p.Name.Contains(filter, StringComparison.OrdinalIgnoreCase));
        q = SortBy switch
        {
            "CPU" => q.OrderByDescending(p => p.CpuPercent),
            "GPU" => q.OrderByDescending(p => p.GpuPercent),
            "Name" => q.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
            _ => q.OrderByDescending(p => p.WorkingSetBytes),
        };
        Sync(q.Take(150).ToList());
        int apps = all.Count(p => p.HasWindow);
        Summary = $"{all.Count} processes · {apps} foreground apps";
        if (AppServices.Monitor.LatestSystem is { } sys)
            SystemLoadText = $"CPU {sys.CpuPercent:0}%  ·  RAM {sys.Memory.UsedPercent:0}%";
        var leak = AppServices.Monitor.LatestAnomalies.FirstOrDefault();
        HasAnomaly = leak is not null;
        AnomalyMessage = leak?.Summary ?? "";
        UpdateSuggestion(all);
    }

    private void UpdateSuggestion(IReadOnlyList<ProcessInfo> all)
    {
        var hot = _suggest.Update(DateTime.Now, all.Where(p => !p.HasWindow && ProcessThrottler.CanThrottle(p.Name) && !EfficiencyState.IsOn(p.Pid)));
        var top = hot.OrderByDescending(p => p.CpuPercent).FirstOrDefault();
        SuggestedProcess = top;
        HasSuggestion = top is not null;
        Suggestion = top is null ? "" : $"{top.Name} is using {top.CpuPercent:0}% CPU in the background. Efficiency mode lowers its priority so foreground apps stay responsive.";
    }

    /// <summary>Updates rows in place (moves instead of re-creating) so the selection survives refreshes.</summary>
    private void Sync(List<ProcessInfo> shown)
    {
        var keep = shown.Select(p => p.Pid).ToHashSet();
        for (int i = Processes.Count - 1; i >= 0; i--)
            if (!keep.Contains(Processes[i].Pid)) Processes.RemoveAt(i);

        for (int i = 0; i < shown.Count; i++)
        {
            var info = shown[i];
            int index = IndexOf(info.Pid);
            ProcessRow row;
            if (index < 0)
            {
                row = new ProcessRow(info.Pid, info.Name);
                Processes.Insert(i, row);
            }
            else
            {
                row = Processes[index];
                if (index != i) Processes.Move(index, i);
            }
            bool eco = EfficiencyState.IsOn(info.Pid);
            row.MemoryText = ByteSize.Format(info.WorkingSetBytes);
            row.CpuText = $"{info.CpuPercent:0.0}%";
            row.GpuText = info.GpuPercent > 0 ? $"{info.GpuPercent:0.0}%" : "—";
            row.EcoText = eco ? "Eco" : "";
            row.IsEco = eco;
            row.HasWindow = info.HasWindow;
            row.TypeText = info.HasWindow ? "App" : "Background";
        }
    }

    private int IndexOf(int pid)
    {
        for (int i = 0; i < Processes.Count; i++)
            if (Processes[i].Pid == pid) return i;
        return -1;
    }

    public static string ToggleEfficiency(int pid, string name)
    {
        if (!ProcessThrottler.CanThrottle(name)) return $"{name} is a Windows component and is left alone.";
        bool on = !EfficiencyState.IsOn(pid);
        if (!ProcessThrottler.SetEfficiency(pid, on)) return $"Windows did not allow changing {name}.";
        EfficiencyState.Mark(pid, on);
        return on ? $"{name} is now in efficiency mode." : $"{name} is back to normal priority.";
    }

    /// <summary>
    /// Ends a process the current user owns. The UI is not elevated, so Windows itself
    /// blocks attempts on system or other users' processes. The name is re-checked to
    /// avoid killing a different process that reused the PID.
    /// </summary>
    public static string EndProcess(ProcessRow row)
    {
        try
        {
            using var p = Process.GetProcessById(row.Pid);
            if (!string.Equals(p.ProcessName, row.Name, StringComparison.OrdinalIgnoreCase))
                return $"{row.Name} has already exited.";
            p.Kill();
            return $"Ended {row.Name} (PID {row.Pid}).";
        }
        catch (ArgumentException) { return $"{row.Name} has already exited."; }
        catch (System.ComponentModel.Win32Exception) { return $"Windows did not allow ending {row.Name}."; }
        catch (InvalidOperationException) { return $"{row.Name} has already exited."; }
    }

    public static string? FilePathOf(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.MainModule?.FileName; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }
}
