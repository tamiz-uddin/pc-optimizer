using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace PCOptimizer.Core.Diagnostics;

public sealed record ToolResult(int ExitCode, string Output, string Error, bool TimedOut)
{
    public bool Ok => !TimedOut && ExitCode == 0;
}

/// <summary>
/// Runs Windows tools from System32 with fixed, argument-list based command lines (no shell,
/// so nothing in an argument is ever interpreted as a command).
/// </summary>
public static class Tools
{
    public static string System32(string exe) => Path.Combine(Environment.SystemDirectory, exe);

    public static string PowerShellExe => Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

    public static ToolResult Run(string exe, IEnumerable<string> args, TimeSpan timeout)
    {
        var psi = new ProcessStartInfo(exe)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeout))
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            return new ToolResult(-1, "", "Timed out.", true);
        }
        return new ToolResult(p.ExitCode, stdout.Result, stderr.Result, false);
    }

    /// <summary>
    /// Runs a compile-time constant PowerShell script. Scripts must never be built from user
    /// or file data; pass data through the script's own fixed logic instead.
    /// </summary>
    public static ToolResult PowerShell(string constantScript, TimeSpan timeout)
    {
        // Force UTF-8 output so JSON with non-ASCII names survives.
        string script = "[Console]::OutputEncoding = [Text.Encoding]::UTF8; $ProgressPreference = 'SilentlyContinue'; " + constantScript;
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        return Run(PowerShellExe, ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", encoded], timeout);
    }
}

public static class StableId
{
    /// <summary>A short, stable, opaque ID: the first 16 bytes of SHA-256, in lowercase hex.</summary>
    public static string For(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 16));
}
