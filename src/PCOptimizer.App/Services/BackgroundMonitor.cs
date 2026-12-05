using PCOptimizer.Core;
using PCOptimizer.Core.Diagnostics;
using PCOptimizer.Core.Health;
using PCOptimizer.Core.Intelligence;
using PCOptimizer.Core.Monitoring;
using PCOptimizer.Core.Performance;
using PCOptimizer.Core.Processes;

namespace PCOptimizer.App.Services;

/// <summary>
/// One sampler for the whole app: feeds the Processes page, the 24-hour history, alerts,
/// automatic efficiency mode and automatic profile switching. Runs on a thread-pool timer.
/// </summary>
public sealed class BackgroundMonitor : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan AlertCooldown = TimeSpan.FromHours(6);

    private readonly ProcessSampler _sampler = new();
    private readonly SystemMonitor _system = new();
    private readonly SustainedUsageDetector _runaway = new(50, TimeSpan.FromMinutes(2));
    private readonly SustainedUsageDetector _background = new(10, TimeSpan.FromSeconds(60));
    private readonly MemoryLeakDetector _leaks = new();
    private readonly Dictionary<string, DateTime> _lastAlert = new();
    private readonly HashSet<int> _autoThrottled = new();
    private GpuSampler? _gpu;
    private Timer? _timer;
    private int _tick;
    private int _hiddenSkip;
    private int _running;
    private int _highCommitCount;

    public ProcessHistory History { get; } = new();

    /// <summary>Latest full process list (ordered by memory), with GPU % filled in.</summary>
    public IReadOnlyList<ProcessInfo> Latest { get; private set; } = [];

    /// <summary>Processes currently exhibiting sustained memory-leak growth.</summary>
    public IReadOnlyList<MemoryAnomaly> LatestAnomalies { get; private set; } = [];

    public SystemSnapshot? LatestSystem { get; private set; }

    /// <summary>Raised on a thread-pool thread after each sample.</summary>
    public event Action? Sampled;

    public void Start()
    {
        History.LoadFrom(AppPaths.ActivityHistory);
        _gpu ??= new GpuSampler();
        _timer ??= new Timer(_ => Tick(), null, TimeSpan.Zero, Interval);
    }

    public void Stop()
    {
        _timer?.Dispose();
        _timer = null;
        History.SaveTo(AppPaths.ActivityHistory);
    }

    private void Tick()
    {
        // Slow down to every ~6 s when hidden in the tray to keep background CPU/RAM tiny.
        if (!App.IsWindowVisible && (++_hiddenSkip % 2 != 0)) return;
        if (Interlocked.Exchange(ref _running, 1) == 1) return; // previous tick still running
        try
        {
            var now = DateTime.Now;
            var system = _system.Sample();
            // Skip PDH GPU counter queries while hidden in the tray to save CPU & allocations.
            var gpu = App.IsWindowVisible ? (_gpu?.Sample() ?? []) : [];
            var processes = _sampler.Sample(top: 1000)
                .Select(p => gpu.TryGetValue(p.Pid, out double g) ? p with { GpuPercent = g } : p)
                .ToList();
            Latest = processes;
            LatestSystem = system;
            _tick++;

            if (_tick % 3 == 0) History.Add(now, system.CpuPercent, system.Memory.UsedPercent, processes);

            var settings = AppServices.Settings;
            CheckRunaway(now, processes, settings.AlertRunawayProcess);
            if (_tick % 3 == 0) CheckMemoryLeaks(now, processes, settings.AlertMemoryPressure);
            if (settings.AutoEfficiencyMode) AutoEfficiency(now, processes);
            if (settings.AutoSwitchProfiles && _tick % 2 == 0) AppServices.Profiles.AutoSwitch(processes);
            if (_tick % 20 == 0) CheckAlerts(now, settings);

            Sampled?.Invoke();
        }
        catch (Exception e)
        {
            Log.Error("Background sample failed", e);
        }
        finally { Interlocked.Exchange(ref _running, 0); }
    }

    private void CheckRunaway(DateTime now, List<ProcessInfo> processes, bool enabled)
    {
        var hot = _runaway.Update(now, processes);
        if (!enabled) return;
        foreach (var p in hot)
            Alert($"runaway:{p.Name}", now, $"{p.Name} is using a lot of CPU",
                $"It has used over 50% of the CPU for more than 2 minutes. Open Processes to put it in efficiency mode or end it.");
    }

    private void CheckMemoryLeaks(DateTime now, List<ProcessInfo> processes, bool alertEnabled)
    {
        var leaks = _leaks.Update(now, processes);
        LatestAnomalies = leaks;
        if (!alertEnabled) return;
        foreach (var a in leaks)
            Alert($"leak:{a.Name}", now, $"Possible memory leak in {a.Name}", a.Summary);
    }

    private void AutoEfficiency(DateTime now, List<ProcessInfo> processes)
    {
        foreach (var p in _background.Update(now, processes.Where(p => !p.HasWindow)))
        {
            if (_autoThrottled.Contains(p.Pid) || !ProcessThrottler.CanThrottle(p.Name)) continue;
            if (ProcessThrottler.SetEfficiency(p.Pid, true))
            {
                _autoThrottled.Add(p.Pid);
                EfficiencyState.Mark(p.Pid, true);
                Log.Info($"Efficiency mode applied automatically to {p.Name}.");
            }
        }
    }

    private void CheckAlerts(DateTime now, Core.Settings.AppSettings s)
    {
        if (s.AlertLowDisk)
        {
            foreach (var d in SystemMonitor.ReadDrives())
            {
                if (d.TotalBytes > 0 && d.FreeBytes * 100.0 / d.TotalBytes < 10)
                    Alert($"disk:{d.Name}", now, $"Drive {d.Name} is almost full", $"Only {ByteSize.Format(d.FreeBytes)} left. Open PC Optimizer to free space.");
            }
        }

        if (s.AlertMemoryPressure)
        {
            var (limit, available) = SystemMonitor.ReadCommit();
            bool high = limit > 0 && (limit - available) * 100.0 / limit > 90;
            _highCommitCount = high ? _highCommitCount + 1 : 0;
            if (_highCommitCount >= 3)
                Alert("memory", now, "Memory is nearly exhausted", "Programs have reserved over 90% of RAM and page file. Close apps you are not using.");
        }

        if (s.AlertPendingRestart && HealthChecker.RestartPending() && TimeSpan.FromMilliseconds(Environment.TickCount64).TotalDays > 3)
            Alert("restart", now, "Restart to finish updates", "Windows has updates waiting for a restart.");
    }

    private void Alert(string key, DateTime now, string title, string body)
    {
        if (_lastAlert.TryGetValue(key, out var last) && now - last < AlertCooldown) return;
        _lastAlert[key] = now;
        Notifier.Show(title, body);
    }

    public void Dispose()
    {
        Stop();
        _gpu?.Dispose();
    }
}

/// <summary>Which processes this app has put in efficiency mode (for the UI).</summary>
public static class EfficiencyState
{
    private static readonly HashSet<int> Pids = new();
    private static readonly Lock Gate = new();

    public static void Mark(int pid, bool on)
    {
        lock (Gate) { if (on) Pids.Add(pid); else Pids.Remove(pid); }
    }

    public static bool IsOn(int pid)
    {
        lock (Gate) return Pids.Contains(pid);
    }
}
