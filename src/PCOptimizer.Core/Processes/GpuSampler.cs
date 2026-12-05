using System.Runtime.InteropServices;
using static PCOptimizer.Core.Interop.Native;

namespace PCOptimizer.Core.Processes;

/// <summary>
/// GPU use per process from the "GPU Engine" performance counters (the same source Task Manager
/// uses). Instance names look like "pid_1234_luid_0x0_0x1_phys_0_eng_0_engtype_3D". For each
/// process the busiest engine type is reported.
/// </summary>
public sealed unsafe class GpuSampler : IDisposable
{
    private nint _query;
    private nint _counter;
    private bool _primed;
    private byte[] _buffer = [];

    public GpuSampler()
    {
        if (PdhOpenQuery(null, 0, out _query) != 0) { _query = 0; return; }
        if (PdhAddEnglishCounter(_query, @"\GPU Engine(*)\Utilization Percentage", 0, out _counter) != 0) _counter = 0;
    }

    public bool Available => _query != 0 && _counter != 0;

    /// <summary>Returns GPU % per PID. The first call primes the counters and returns an empty map.</summary>
    public Dictionary<int, double> Sample()
    {
        var result = new Dictionary<int, double>();
        if (!Available || PdhCollectQueryData(_query) != 0) return result;
        if (!_primed) { _primed = true; return result; }

        uint size = 0;
        uint rc = PdhGetFormattedCounterArray(_counter, PDH_FMT_DOUBLE, ref size, out uint count, null);
        if (rc != PDH_MORE_DATA || size == 0) return result;
        if (_buffer.Length < size) _buffer = new byte[size];
        fixed (byte* b = _buffer)
        {
            if (PdhGetFormattedCounterArray(_counter, PDH_FMT_DOUBLE, ref size, out count, b) != 0) return result;
            var perEngine = new Dictionary<(int Pid, string Engine), double>();
            for (int i = 0; i < count; i++)
            {
                // PDH_FMT_COUNTERVALUE_ITEM_W: LPWSTR name; PDH_FMT_COUNTERVALUE { DWORD status; (pad) double value; }
                byte* item = b + i * 24;
                string? name = Marshal.PtrToStringUni(*(nint*)item);
                uint status = *(uint*)(item + 8);
                double value = *(double*)(item + 16);
                if (status != 0 || name is null || ParseInstance(name) is not { } key) continue;
                perEngine[key] = perEngine.GetValueOrDefault(key) + value;
            }
            foreach (var ((pid, _), value) in perEngine)
                result[pid] = Math.Min(100, Math.Max(result.GetValueOrDefault(pid), Math.Round(value, 1)));
        }
        return result;
    }

    internal static (int Pid, string Engine)? ParseInstance(string instance)
    {
        if (!instance.StartsWith("pid_", StringComparison.Ordinal)) return null;
        int end = instance.IndexOf('_', 4);
        if (end < 0 || !int.TryParse(instance.AsSpan(4, end - 4), out int pid)) return null;
        int eng = instance.LastIndexOf("engtype_", StringComparison.Ordinal);
        return (pid, eng >= 0 ? instance[(eng + 8)..] : "");
    }

    public void Dispose()
    {
        if (_query != 0) { PdhCloseQuery(_query); _query = 0; }
    }
}
