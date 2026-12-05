using PCOptimizer.Core.Performance;
using PCOptimizer.Core.Processes;

namespace PCOptimizer.Core.Intelligence;

public sealed record MemoryAnomaly(
    int Pid,
    string Name,
    long StartBytes,
    long CurrentBytes,
    long GrowthBytes,
    TimeSpan ObservedFor)
{
    public string Summary =>
        $"{Name} (PID {Pid}) grew by +{ByteSize.Format(GrowthBytes)} over {Math.Max(1, (int)ObservedFor.TotalMinutes)} min ({ByteSize.Format(StartBytes)} → {ByteSize.Format(CurrentBytes)}).";
}

/// <summary>
/// 100% offline memory-leak & sustained RAM-growth detector. Tracks per-PID working-set history
/// and flags non-system processes that climb steadily over time.
/// </summary>
public sealed class MemoryLeakDetector(
    long minGrowthBytes = 150L * 1024 * 1024,
    int minSamples = 8,
    TimeSpan? minDuration = null)
{
    private const int MaxSamplesPerProcess = 40;
    private readonly TimeSpan _minDuration = minDuration ?? TimeSpan.FromMinutes(3);
    private readonly Dictionary<int, ProcessTrack> _tracks = new();

    private sealed class ProcessTrack(string name)
    {
        public string Name { get; } = name;
        public List<(DateTime Time, long Bytes)> Samples { get; } = [];
    }

    public List<MemoryAnomaly> Update(DateTime now, IEnumerable<ProcessInfo> processes)
    {
        var seen = new HashSet<int>();
        var anomalies = new List<MemoryAnomaly>();

        foreach (var p in processes)
        {
            if (p.Pid <= 4 || !ProcessThrottler.CanThrottle(p.Name)) continue;
            seen.Add(p.Pid);

            if (!_tracks.TryGetValue(p.Pid, out var track) || !track.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase))
            {
                track = new ProcessTrack(p.Name);
                _tracks[p.Pid] = track;
            }

            // Record at most once every ~20 s so the window spans ~13 minutes cleanly.
            if (track.Samples.Count == 0 || (now - track.Samples[^1].Time) >= TimeSpan.FromSeconds(20))
            {
                track.Samples.Add((now, p.WorkingSetBytes));
                if (track.Samples.Count > MaxSamplesPerProcess)
                    track.Samples.RemoveAt(0);
            }

            if (TryDetect(p.Pid, track) is { } anomaly)
                anomalies.Add(anomaly);
        }

        foreach (int dead in _tracks.Keys.Where(k => !seen.Contains(k)).ToList())
            _tracks.Remove(dead);

        return anomalies.OrderByDescending(a => a.GrowthBytes).ToList();
    }

    private MemoryAnomaly? TryDetect(int pid, ProcessTrack track)
    {
        var samples = track.Samples;
        if (samples.Count < minSamples) return null;

        var first = samples[0];
        var last = samples[^1];
        var elapsed = last.Time - first.Time;
        if (elapsed < _minDuration) return null;

        long growth = last.Bytes - first.Bytes;
        if (growth < minGrowthBytes) return null;

        // Require mostly upward progression (not a single one-off burst that dropped back).
        int steps = samples.Count - 1;
        int nonDecreasing = 0;
        for (int i = 1; i < samples.Count; i++)
        {
            if (samples[i].Bytes >= samples[i - 1].Bytes - (4L * 1024 * 1024))
                nonDecreasing++;
        }

        double upwardRatio = (double)nonDecreasing / steps;
        if (upwardRatio < 0.7) return null;

        return new MemoryAnomaly(pid, track.Name, first.Bytes, last.Bytes, growth, elapsed);
    }
}
