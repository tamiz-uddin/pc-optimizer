using System.Runtime.InteropServices;
using System.Text;
using static PCOptimizer.Core.Interop.Native;

namespace PCOptimizer.Core.Security;

/// <summary>
/// Encrypts and decrypts user secrets (such as an opt-in AI API key) using Windows DPAPI
/// (CryptProtectData / CryptUnprotectData) scoped to the current Windows user account.
/// Zero external packages and Native AOT compatible.
/// </summary>
public static unsafe partial class SecretStore
{
    private const uint CryptProtectUiForbidden = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB
    {
        public uint cbData;
        public nint pbData;
    }

    public static string Protect(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext)) return "";
        byte[] raw = Encoding.UTF8.GetBytes(plaintext);
        fixed (byte* pIn = raw)
        {
            var input = new DATA_BLOB { cbData = (uint)raw.Length, pbData = (nint)pIn };
            if (!CryptProtectData(&input, null, null, 0, 0, CryptProtectUiForbidden, out var output))
                return "";
            try
            {
                byte[] encrypted = new byte[output.cbData];
                Marshal.Copy(output.pbData, encrypted, 0, (int)output.cbData);
                return Convert.ToBase64String(encrypted);
            }
            finally
            {
                LocalFree(output.pbData);
            }
        }
    }

    public static string Unprotect(string? protectedBase64)
    {
        if (string.IsNullOrWhiteSpace(protectedBase64)) return "";
        byte[] encrypted;
        try { encrypted = Convert.FromBase64String(protectedBase64); }
        catch (FormatException) { return ""; }
        if (encrypted.Length == 0) return "";

        fixed (byte* pIn = encrypted)
        {
            var input = new DATA_BLOB { cbData = (uint)encrypted.Length, pbData = (nint)pIn };
            if (!CryptUnprotectData(&input, 0, null, 0, 0, CryptProtectUiForbidden, out var output))
                return "";
            try
            {
                byte[] raw = new byte[output.cbData];
                Marshal.Copy(output.pbData, raw, 0, (int)output.cbData);
                return Encoding.UTF8.GetString(raw);
            }
            finally
            {
                LocalFree(output.pbData);
            }
        }
    }

    [LibraryImport("crypt32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptProtectData(
        DATA_BLOB* pDataIn,
        string? szDataDescr,
        DATA_BLOB* pOptionalEntropy,
        nint pvReserved,
        nint pPromptStruct,
        uint dwFlags,
        out DATA_BLOB pDataOut);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptUnprotectData(
        DATA_BLOB* pDataIn,
        nint ppszDataDescr,
        DATA_BLOB* pOptionalEntropy,
        nint pvReserved,
        nint pPromptStruct,
        uint dwFlags,
        out DATA_BLOB pDataOut);
}
