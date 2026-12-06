using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace PCOptimizer.Core.Processes;

public sealed record ProcessInfo(int Pid, string Name, long WorkingSetBytes, double CpuPercent)
{
    /// <summary>True if the process owns a visible top-level window (foreground app rather than background).</summary>
    public bool HasWindow { get; init; }
    public double GpuPercent { get; init; }
}

/// <summary>
/// Samples running processes and computes per-process CPU % from the change in
/// processor time between calls. Processes the current user cannot open report 0 % CPU.
/// </summary>
public sealed class ProcessSampler
{
    private Dictionary<int, TimeSpan> _lastCpu = new();
    private long _lastTimestamp;

    /// <param name="top">How many to return, ordered by memory use.</param>
    public IReadOnlyList<ProcessInfo> Sample(int top = 50)
    {
        long now = Stopwatch.GetTimestamp();
        double elapsedMs = _lastTimestamp == 0 ? 0 : Stopwatch.GetElapsedTime(_lastTimestamp, now).TotalMilliseconds;
        int cores = Environment.ProcessorCount;
        var cpuNow = new Dictionary<int, TimeSpan>();
        var result = new List<ProcessInfo>();
        var windowed = WindowedProcesses.Get();

        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    double cpu = 0;
                    try
                    {
                        var total = p.TotalProcessorTime;
                        cpuNow[p.Id] = total;
                        if (elapsedMs > 0 && _lastCpu.TryGetValue(p.Id, out var before))
                            cpu = Math.Clamp((total - before).TotalMilliseconds / (elapsedMs * cores) * 100.0, 0, 100);
                    }
                    catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }

                    result.Add(new ProcessInfo(p.Id, p.ProcessName, p.WorkingSet64, Math.Round(cpu, 1)) { HasWindow = windowed.Contains(p.Id) });
                }
                catch (InvalidOperationException) { } // exited while enumerating
            }
        }

        _lastCpu = cpuNow;
        _lastTimestamp = now;
        return result.OrderByDescending(x => x.WorkingSetBytes).Take(top).ToList();
    }
}

/// <summary>PIDs that own at least one visible top-level window (one EnumWindows pass).</summary>
public static unsafe partial class WindowedProcesses
{
    [ThreadStatic] private static HashSet<int>? _collect;

    public static HashSet<int> Get()
    {
        var set = new HashSet<int>();
        _collect = set;
        try { EnumWindows(&Callback, 0); }
        finally { _collect = null; }
        return set;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Callback(nint hwnd, nint lParam)
    {
        if (IsWindowVisible(hwnd) != 0 && GetWindow(hwnd, 4 /* GW_OWNER */) == 0)
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            _collect?.Add((int)pid);
        }
        return 1;
    }

    [LibraryImport("user32.dll")]
    private static partial int EnumWindows(delegate* unmanaged[Stdcall]<nint, nint, int> callback, nint lParam);

    [LibraryImport("user32.dll")]
    private static partial int IsWindowVisible(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial nint GetWindow(nint hwnd, uint cmd);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hwnd, out uint pid);
}
