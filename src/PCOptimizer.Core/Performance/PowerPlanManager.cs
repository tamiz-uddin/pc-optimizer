using System.Runtime.InteropServices;
using static PCOptimizer.Core.Interop.Native;

namespace PCOptimizer.Core.Performance;

public sealed record PowerPlan(Guid Id, string Name, bool Active);

/// <summary>Lists and switches Windows power plans. Switching does not need admin rights.</summary>
public static unsafe class PowerPlanManager
{
    public static Guid? GetActive()
    {
        if (PowerGetActiveScheme(0, out nint ptr) != 0) return null;
        try { return *(Guid*)ptr; }
        finally { LocalFree(ptr); }
    }

    public static bool SetActive(Guid id) => PowerSetActiveScheme(0, &id) == 0;

    public static List<PowerPlan> List()
    {
        var result = new List<PowerPlan>();
        Guid? active = GetActive();
        for (uint i = 0; ; i++)
        {
            Guid g;
            uint size = (uint)sizeof(Guid);
            uint rc = PowerEnumerate(0, null, null, ACCESS_SCHEME, i, (byte*)&g, ref size);
            if (rc == ERROR_NO_MORE_ITEMS || rc != 0) break;
            result.Add(new PowerPlan(g, FriendlyName(g), g == active));
        }
        return result;
    }

    private static string FriendlyName(Guid scheme)
    {
        uint size = 0;
        if (PowerReadFriendlyName(0, &scheme, null, null, null, ref size) != 0 || size == 0) return scheme.ToString();
        var buffer = new byte[size];
        fixed (byte* b = buffer)
        {
            if (PowerReadFriendlyName(0, &scheme, null, null, b, ref size) != 0) return scheme.ToString();
            return Marshal.PtrToStringUni((nint)b) ?? scheme.ToString();
        }
    }
}
