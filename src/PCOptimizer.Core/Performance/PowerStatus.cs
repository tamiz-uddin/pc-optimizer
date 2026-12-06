using System.Runtime.InteropServices;

namespace PCOptimizer.Core.Performance;

public static partial class PowerStatus
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

    /// <summary>True when on mains power (or on a desktop without a battery).</summary>
    public static bool OnMains() => !GetSystemPowerStatus(out var s) || s.ACLineStatus != 0;

    public static bool HasBattery() => GetSystemPowerStatus(out var s) && (s.BatteryFlag & 128) == 0 && s.BatteryFlag != 255;
}
