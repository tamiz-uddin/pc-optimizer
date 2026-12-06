namespace PCOptimizer.Core.Processes;

public sealed record HistoryPoint(DateTime Time, double TotalCpu, double MemoryPercent, IReadOnlyList<ProcessInfo> Top);

/// <summary>In-memory ring buffer of the heaviest processes over time (24 h at one point per 10 s).</summary>
public sealed class ProcessHistory(int capacity = 8640)
{
    private readonly HistoryPoint?[] _items = new HistoryPoint?[capacity];
    private readonly Lock _lock = new();
    private int _next;
    private int _count;

    public int Capacity { get; } = capacity;

    public void Add(DateTime time, double totalCpu, double memPercent, IEnumerable<ProcessInfo> processes)
    {
        var list = processes.ToList();
        // Keep the 10 busiest by CPU plus the 5 largest by memory.
        var top = list.OrderByDescending(p => p.CpuPercent).Take(10)
            .Concat(list.OrderByDescending(p => p.WorkingSetBytes).Take(5))
            .DistinctBy(p => p.Pid).ToList();
        lock (_lock)
        {
            _items[_next] = new HistoryPoint(time, totalCpu, memPercent, top);
            _next = (_next + 1) % Capacity;
            _count = Math.Min(_count + 1, Capacity);
        }
    }

    /// <summary>Oldest first.</summary>
    public List<HistoryPoint> Snapshot()
    {
        lock (_lock)
        {
            var result = new List<HistoryPoint>(_count);
            int start = (_next - _count + Capacity) % Capacity;
            for (int i = 0; i < _count; i++) result.Add(_items[(start + i) % Capacity]!);
            return result;
        }
    }
}

/// <summary>Flags processes that stay above a CPU threshold for a sustained period.</summary>
public sealed class SustainedUsageDetector(double thresholdPercent, TimeSpan duration)
{
    private readonly Dictionary<int, DateTime> _since = new();

    /// <returns>Processes that have now been above the threshold for at least the duration.</returns>
    public List<ProcessInfo> Update(DateTime now, IEnumerable<ProcessInfo> processes)
    {
        var hot = new List<ProcessInfo>();
        var seen = new HashSet<int>();
        foreach (var p in processes)
        {
            if (p.CpuPercent < thresholdPercent) continue;
            seen.Add(p.Pid);
            if (!_since.TryGetValue(p.Pid, out var start)) _since[p.Pid] = start = now;
            if (now - start >= duration) hot.Add(p);
        }
        foreach (int pid in _since.Keys.Where(k => !seen.Contains(k)).ToList()) _since.Remove(pid);
        return hot;
    }
}
