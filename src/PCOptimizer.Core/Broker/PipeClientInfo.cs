using Microsoft.Win32.SafeHandles;
using PCOptimizer.Core.Interop;
using Windows.Win32;

namespace PCOptimizer.Core.Broker;

public static unsafe class PipeClientInfo
{
    /// <returns>The process id at the other end of a connected server pipe, or null.</returns>
    public static int? GetClientProcessId(SafePipeHandle pipe) =>
        PInvoke.GetNamedPipeClientProcessId(pipe, out uint pid) ? (int)pid : null;

    /// <summary>
    /// Reads the client executable path from the kernel (QueryFullProcessImageNameW) instead of
    /// the target process's user-mode PEB (Process.MainModule), preventing PEB path spoofing.
    /// </summary>
    public static string? GetProcessImagePath(int pid)
    {
        if (pid <= 0) return null;
        using var handle = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (handle.IsInvalid) return null;

        uint size = 1024;
        var buffer = new char[size];
        fixed (char* ptr = buffer)
        {
            if (!Native.QueryFullProcessImageName(handle, 0, ptr, ref size) || size == 0)
                return null;
            return new string(ptr, 0, (int)size);
        }
    }
}
