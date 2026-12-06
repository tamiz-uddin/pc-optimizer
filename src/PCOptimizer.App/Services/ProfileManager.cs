using PCOptimizer.Core.Diagnostics;
using PCOptimizer.Core.Journal;
using PCOptimizer.Core.Performance;
using PCOptimizer.Core.Processes;
using PCOptimizer.Core.Settings;

namespace PCOptimizer.App.Services;

/// <summary>
/// Performance profiles: a power plan plus apps to put in efficiency mode. Turning a profile off
/// restores exactly what was there before.
/// </summary>
public sealed class ProfileManager
{
    private readonly Lock _lock = new();
    private Guid? _previousScheme;
    private List<string> _throttled = [];
    private bool _autoActivated;

    public string? ActiveId { get; private set; }

    public event Action? Changed;

    public string Activate(PerformanceProfile profile, bool automatic = false)
    {
        lock (_lock)
        {
            if (ActiveId is not null) DeactivateUnlocked();
            _previousScheme = PowerPlanManager.GetActive();
            string note = "";
            if (profile.PowerScheme is Guid scheme && scheme != _previousScheme)
            {
                if (PowerPlanManager.SetActive(scheme))
                {
                    AppServices.UserJournal.Add($"Switched power plan for the {profile.Name} profile", UndoKind.PowerScheme,
                        new UndoData(PreviousGuid: _previousScheme), false);
                }
                else note = " The power plan isn't available on this PC.";
            }
            _throttled = profile.ThrottleApps.ToList();
            int count = ProcessThrottler.SetEfficiencyByName(_throttled, true);
            ActiveId = profile.Id;
            _autoActivated = automatic;
            Log.Info($"Profile {profile.Name} on.");
            Changed?.Invoke();
            return $"{profile.Name} profile is on. {count} app(s) put in efficiency mode.{note}";
        }
    }

    public string Deactivate()
    {
        lock (_lock)
        {
            if (ActiveId is null) return "No profile is on.";
            DeactivateUnlocked();
            Changed?.Invoke();
            return "Profile turned off and previous settings restored.";
        }
    }

    private void DeactivateUnlocked()
    {
        if (_previousScheme is Guid g) PowerPlanManager.SetActive(g);
        ProcessThrottler.SetEfficiencyByName(_throttled, false);
        _throttled = [];
        _previousScheme = null;
        ActiveId = null;
        _autoActivated = false;
    }

    /// <summary>Turns a profile on while one of its trigger apps runs, and off when they all exit.</summary>
    public void AutoSwitch(IReadOnlyList<ProcessInfo> processes)
    {
        var running = processes.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var profile = AppServices.Settings.Profiles.FirstOrDefault(p =>
            p.TriggerApps.Any(t => running.Contains(Path.GetFileNameWithoutExtension(t))));

        if (profile is not null && ActiveId != profile.Id && (ActiveId is null || _autoActivated))
        {
            string msg = Activate(profile, automatic: true);
            Notifier.Show($"{profile.Name} profile on", msg);
        }
        else if (profile is null && ActiveId is not null && _autoActivated)
        {
            Deactivate();
        }
    }
}
