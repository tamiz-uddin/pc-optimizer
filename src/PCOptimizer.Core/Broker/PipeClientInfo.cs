using Microsoft.Win32.SafeHandles;
using Windows.Win32;

namespace PCOptimizer.Core.Broker;

public static class PipeClientInfo
{
    /// <returns>The process id at the other end of a connected server pipe, or null.</returns>
    public static int? GetClientProcessId(SafePipeHandle pipe) =>
        PInvoke.GetNamedPipeClientProcessId(pipe, out uint pid) ? (int)pid : null;
}
