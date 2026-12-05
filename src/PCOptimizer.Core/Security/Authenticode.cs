using System.Diagnostics;
using System.Runtime.InteropServices;
using static PCOptimizer.Core.Interop.Native;

namespace PCOptimizer.Core.Security;

public static unsafe class Authenticode
{
    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    /// <summary>
    /// True when the file has a valid embedded Authenticode signature that chains to a trusted
    /// root. No network access (revocation is not checked; URL retrieval is cache-only).
    /// Catalog-signed Windows files report false here; callers treat files under %windir% separately.
    /// </summary>
    public static bool IsSigned(string path)
    {
        if (!File.Exists(path)) return false;
        nint pathPtr = Marshal.StringToHGlobalUni(path);
        try
        {
            var file = new WINTRUST_FILE_INFO { cbStruct = (uint)sizeof(WINTRUST_FILE_INFO), pcwszFilePath = pathPtr };
            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)sizeof(WINTRUST_DATA),
                dwUIChoice = WTD_UI_NONE,
                fdwRevocationChecks = WTD_REVOKE_NONE,
                dwUnionChoice = WTD_CHOICE_FILE,
                pFile = (nint)(&file),
                dwStateAction = WTD_STATEACTION_VERIFY,
                dwProvFlags = WTD_CACHE_ONLY_URL_RETRIEVAL,
            };
            Guid action = GenericVerifyV2;
            int result = WinVerifyTrust(-1, &action, &data); // INVALID_HANDLE_VALUE: no UI
            data.dwStateAction = WTD_STATEACTION_CLOSE;
            WinVerifyTrust(-1, &action, &data);
            return result == 0;
        }
        finally { Marshal.FreeHGlobal(pathPtr); }
    }

    /// <summary>Company name from the version resource. Display only: it is not verified.</summary>
    public static string? CompanyName(string path)
    {
        try { return File.Exists(path) ? FileVersionInfo.GetVersionInfo(path).CompanyName?.Trim() : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static bool IsUnderWindows(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string windows = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.Windows)).TrimEnd('\\') + "\\";
        try
        {
            string full = Path.GetFullPath(path);
            return full.StartsWith(windows, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
