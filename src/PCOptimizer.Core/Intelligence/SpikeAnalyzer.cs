using PCOptimizer.Core.Processes;

namespace PCOptimizer.Core.Intelligence;

public sealed record ActivitySpike(
    int PointIndex,
    DateTime Time,
    double PeakCpu,
    double MemoryPercent,
    string TopProcess,
    double TopProcessCpu,
    string Summary);

/// <summary>
/// Offline spike analyzer for the 24-hour Activity timeline. Clusters high-load bursts and
/// identifies the primary process responsible for each peak so users can jump straight to it.
/// </summary>
public static class SpikeAnalyzer
{
    public static List<ActivitySpike> FindSpikes(IReadOnlyList<HistoryPoint> points, double minCpuThreshold = 45, int maxSpikes = 6)
    {
        if (points.Count == 0) return [];

        var sortedCpu = points.Select(p => p.TotalCpu).OrderBy(x => x).ToList();
        double median = sortedCpu[sortedCpu.Count / 2];
        double threshold = Math.Max(minCpuThreshold, Math.Min(85, median * 2.0 + 15));

        var peaks = new List<ActivitySpike>();
        int i = 0;
        while (i < points.Count)
        {
            if (points[i].TotalCpu < threshold) { i++; continue; }

            // Find the local peak inside this contiguous high-CPU burst.
            int bestIdx = i;
            while (i < points.Count && points[i].TotalCpu >= threshold * 0.8)
            {
                if (points[i].TotalCpu > points[bestIdx].TotalCpu) bestIdx = i;
                i++;
            }

            var p = points[bestIdx];
            var culprit = p.Top.OrderByDescending(x => x.CpuPercent).FirstOrDefault();
            string procName = culprit?.Name ?? "System";
            double procCpu = culprit?.CpuPercent ?? 0;
            string summary = culprit is not null && procCpu > 0
                ? $"CPU peaked at {p.TotalCpu:0}% (led by {procName} at {procCpu:0.0}%)"
                : $"CPU peaked at {p.TotalCpu:0}% (RAM {p.MemoryPercent:0}%)";

            peaks.Add(new ActivitySpike(bestIdx, p.Time, p.TotalCpu, p.MemoryPercent, procName, procCpu, summary));
        }

        return peaks.OrderByDescending(s => s.PeakCpu).Take(maxSpikes).OrderByDescending(s => s.Time).ToList();
    }
}
