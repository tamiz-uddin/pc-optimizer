namespace PCOptimizer.Core.Monitoring;

/// <summary>Raw system time counters as returned by GetSystemTimes (100 ns ticks).</summary>
public readonly record struct CpuTimes(ulong Idle, ulong Kernel, ulong User);

/// <summary>
/// Turns two successive <see cref="CpuTimes"/> samples into a usage percentage.
/// Kernel time includes idle time, so busy = (kernel + user) - idle.
/// </summary>
public sealed class CpuUsageCalculator
{
    private CpuTimes? _previous;

    /// <returns>Usage between 0 and 100, or 0 for the first sample.</returns>
    public double Next(CpuTimes current)
    {
        var previous = _previous;
        _previous = current;
        if (previous is null) return 0;
        return Compute(previous.Value, current);
    }

    public static double Compute(CpuTimes previous, CpuTimes current)
    {
        // Counters only grow; a smaller value means a wrap or a bad sample.
        if (current.Idle < previous.Idle || current.Kernel < previous.Kernel || current.User < previous.User)
            return 0;

        ulong idle = current.Idle - previous.Idle;
        ulong total = (current.Kernel - previous.Kernel) + (current.User - previous.User);
        if (total == 0 || idle > total) return 0;

        return Math.Round((total - idle) * 100.0 / total, 1);
    }
}
