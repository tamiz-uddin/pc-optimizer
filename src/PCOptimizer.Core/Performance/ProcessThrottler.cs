using System.Diagnostics;
using static PCOptimizer.Core.Interop.Native;

namespace PCOptimizer.Core.Performance;

/// <summary>
/// Windows 11 "efficiency mode": EcoQoS execution-speed throttling plus idle priority, the same
/// combination Task Manager applies. Works on the user's own processes without admin rights.
/// On Windows 10 the throttling call may be ignored; the priority change still applies.
/// </summary>
public static unsafe class ProcessThrottler
{
    private static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "csrss", "wininit", "winlogon", "services", "lsass", "smss", "dwm",
        "explorer", "svchost", "fontdrvhost", "Registry", "MemCompression", "audiodg",
        "PCOptimizer.App", "PCOptimizer.Broker",
    };

    public static bool CanThrottle(string processName) => !Protected.Contains(processName);

    public static bool SetEfficiency(int pid, bool on)
    {
        string name;
        try { using var p = Process.GetProcessById(pid); name = p.ProcessName; }
        catch (ArgumentException) { return false; }
        if (!CanThrottle(name)) return false;

        using var handle = OpenProcess(PROCESS_SET_INFORMATION | PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (handle.IsInvalid) return false;

        var state = new PROCESS_POWER_THROTTLING_STATE
        {
            Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION,
            ControlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
            StateMask = on ? PROCESS_POWER_THROTTLING_EXECUTION_SPEED : 0,
        };
        bool throttled = SetProcessInformation(handle, ProcessPowerThrottling, &state, (uint)sizeof(PROCESS_POWER_THROTTLING_STATE));
        bool priority = SetPriorityClass(handle, on ? IDLE_PRIORITY_CLASS : NORMAL_PRIORITY_CLASS);
        return throttled || priority;
    }

    public static int SetEfficiencyByName(IEnumerable<string> exeNames, bool on)
    {
        int count = 0;
        foreach (string exe in exeNames)
        {
            string name = Path.GetFileNameWithoutExtension(exe);
            foreach (var p in Process.GetProcessesByName(name))
            {
                using (p) if (SetEfficiency(p.Id, on)) count++;
            }
        }
        return count;
    }
}
