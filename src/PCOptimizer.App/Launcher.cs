using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

internal static class RootLauncher
{
    [STAThread]
    private static int Main(string[] args)
    {
        string root = AppDomain.CurrentDomain.BaseDirectory;
        string[] candidates =
        {
            Path.Combine(root, @"v4\src\PCOptimizer.App\bin\Release\net10.0-windows10.0.19041.0\win-x64\PCOptimizer.App.exe"),
            Path.Combine(root, @"v4\src\PCOptimizer.App\bin\Debug\net10.0-windows10.0.19041.0\win-x64\PCOptimizer.App.exe"),
            Path.Combine(root, @"v4\artifacts\publish\PCOptimizer.App.exe"),
        };

        // Compare the compiled .dll timestamp (apphost .exe is often not rewritten on incremental builds).
        string target = candidates
            .Where(File.Exists)
            .OrderByDescending(BuildTimestampUtc)
            .FirstOrDefault();

        if (target == null)
            return 1;

        var psi = new ProcessStartInfo
        {
            FileName = target,
            WorkingDirectory = Path.GetDirectoryName(target),
            Arguments = string.Join(" ", args.Select(QuoteArg)),
            UseShellExecute = false,
        };

        using (Process.Start(psi)) { }
        return 0;
    }

    private static DateTime BuildTimestampUtc(string exePath)
    {
        string dll = Path.ChangeExtension(exePath, ".dll");
        return File.Exists(dll) ? File.GetLastWriteTimeUtc(dll) : File.GetLastWriteTimeUtc(exePath);
    }

    private static string QuoteArg(string arg)
    {
        if (string.IsNullOrEmpty(arg)) return "\"\"";
        if (arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return arg;
        return "\"" + arg.Replace("\"", "\\\"") + "\"";
    }
}
