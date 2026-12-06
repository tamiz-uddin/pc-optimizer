using Windows.Win32;
using Windows.Win32.System.SystemInformation;
using FILETIME = System.Runtime.InteropServices.ComTypes.FILETIME;

namespace PCOptimizer.Core.Monitoring;

public sealed record MemorySnapshot(ulong TotalBytes, ulong AvailableBytes)
{
    public ulong UsedBytes => TotalBytes - AvailableBytes;
    public double UsedPercent => TotalBytes == 0 ? 0 : Math.Round(UsedBytes * 100.0 / TotalBytes, 1);
}

public sealed record DriveSnapshot(string Name, string Label, long TotalBytes, long FreeBytes)
{
    public long UsedBytes => TotalBytes - FreeBytes;
    public double UsedPercent => TotalBytes == 0 ? 0 : Math.Round(UsedBytes * 100.0 / TotalBytes, 1);
}

public sealed record SystemSnapshot(double CpuPercent, MemorySnapshot Memory, TimeSpan Uptime);

/// <summary>
/// Cheap system sampling using direct Win32 calls (no WMI), safe to call once a second.
/// </summary>
public sealed class SystemMonitor
{
    private readonly CpuUsageCalculator _cpu = new();

    public SystemSnapshot Sample() =>
        new(_cpu.Next(ReadCpuTimes()), ReadMemory(), TimeSpan.FromMilliseconds(Environment.TickCount64));

    public static IReadOnlyList<DriveSnapshot> ReadDrives()
    {
        var list = new List<DriveSnapshot>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                list.Add(new DriveSnapshot(d.Name.TrimEnd('\\'), d.VolumeLabel, d.TotalSize, d.AvailableFreeSpace));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return list;
    }

    private static unsafe CpuTimes ReadCpuTimes()
    {
        FILETIME idle, kernel, user;
        if (!PInvoke.GetSystemTimes(&idle, &kernel, &user))
            return default;
        return new CpuTimes(ToUlong(idle), ToUlong(kernel), ToUlong(user));
    }

    private static MemorySnapshot ReadMemory()
    {
        var status = new MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MEMORYSTATUSEX>() };
        return PInvoke.GlobalMemoryStatusEx(ref status)
            ? new MemorySnapshot(status.ullTotalPhys, status.ullAvailPhys)
            : new MemorySnapshot(0, 0);
    }

    /// <summary>Commit charge: how much of RAM + page file is promised to programs.</summary>
    public static (ulong Limit, ulong Available) ReadCommit()
    {
        var status = new MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MEMORYSTATUSEX>() };
        return PInvoke.GlobalMemoryStatusEx(ref status) ? (status.ullTotalPageFile, status.ullAvailPageFile) : (0, 0);
    }

    public static MemorySnapshot Memory() => ReadMemory();

    private static ulong ToUlong(FILETIME ft) => ((ulong)(uint)ft.dwHighDateTime << 32) | (uint)ft.dwLowDateTime;
}
