using Microsoft.Win32;
using PCOptimizer.Core.Diagnostics;
using PCOptimizer.Core.Journal;
using PCOptimizer.Core.Startup;

namespace PCOptimizer.Core.Apps;

public sealed record InstalledApp(
    string Id,
    string Name,
    string? Publisher,
    string? Version,
    long? SizeBytes,
    string? InstallLocation,
    string UninstallCommand,
    bool PerUser);

public enum LeftoverKind { Folder, RegistryKey }

public sealed record Leftover(LeftoverKind Kind, string Path, long Bytes);

/// <summary>Desktop apps registered under the Uninstall keys (HKLM 64/32-bit and HKCU).</summary>
public static class InstalledApps
{
    private const string Uninstall = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string Uninstall32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";

    public static List<InstalledApp> List()
    {
        var apps = new Dictionary<string, InstalledApp>(StringComparer.OrdinalIgnoreCase);
        Read(RegistryHive.LocalMachine, Uninstall, false, apps);
        Read(RegistryHive.LocalMachine, Uninstall32, false, apps);
        Read(RegistryHive.CurrentUser, Uninstall, true, apps);
        return apps.Values.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static void Read(RegistryHive hive, string path, bool perUser, Dictionary<string, InstalledApp> into)
    {
        using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var key = root.OpenSubKey(path);
        if (key is null) return;
        foreach (string sub in key.GetSubKeyNames())
        {
            using var k = key.OpenSubKey(sub);
            if (k is null) continue;
            string? name = k.GetValue("DisplayName") as string;
            string? uninstall = (k.GetValue("QuietUninstallString") ?? k.GetValue("UninstallString")) as string;
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(uninstall)) continue;
            if (k.GetValue("SystemComponent") is int sc && sc == 1) continue;
            if (k.GetValue("ParentKeyName") is not null) continue; // updates and patches
            long? size = k.GetValue("EstimatedSize") is int kb ? kb * 1024L : null;
            string id = StableId.For($"{hive}|{path}|{sub}");
            // Prefer the interactive uninstaller: quiet strings can remove things without showing what.
            string command = (k.GetValue("UninstallString") as string) ?? uninstall;
            into.TryAdd(name + "|" + (k.GetValue("DisplayVersion") as string), new InstalledApp(id, name.Trim(),
                (k.GetValue("Publisher") as string)?.Trim(), k.GetValue("DisplayVersion") as string, size,
                k.GetValue("InstallLocation") as string, command, perUser));
        }
    }

    /// <summary>Runs the app's own uninstaller (it shows its own UI and UAC prompt if needed).</summary>
    public static bool StartUninstall(InstalledApp app)
    {
        var parts = CommandLine.Split(app.UninstallCommand);
        if (parts is null) return false;
        var (exe, args) = parts.Value;
        if (Path.GetFileName(exe).Equals("MsiExec.exe", StringComparison.OrdinalIgnoreCase))
        {
            exe = Tools.System32("msiexec.exe");
            args = args.Replace("/I{", "/X{", StringComparison.OrdinalIgnoreCase); // some entries say "install" to show maintenance UI
        }
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, args) { UseShellExecute = true });
            p?.WaitForExit();
            return true;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    // ---------- Leftovers ----------

    /// <summary>Folder and key names that are never treated as an app's leftovers.</summary>
    private static readonly HashSet<string> NeverLeftover = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Windows", "Google", "Mozilla", "Apple", "Intel", "NVIDIA", "NVIDIA Corporation", "AMD", "Adobe",
        "Packages", "Programs", "Temp", "Common Files", "Classes", "Policies", "Wow6432Node", "Software",
        "Local", "LocalLow", "Roaming", "Application Data", "Publishers", "Python", "Java", "Oracle", "PCOptimizer",
    };

    /// <summary>
    /// Looks for folders and HKCU keys named after an app that is no longer installed. Only exact
    /// name matches under the usual per-user locations are considered, and generic names are excluded.
    /// </summary>
    public static List<Leftover> FindLeftovers(string appName, string? publisher)
    {
        var result = new List<Leftover>();
        var names = new List<string>();
        string clean = CleanName(appName);
        if (clean.Length >= 4 && !NeverLeftover.Contains(clean)) names.Add(clean);
        string? pub = publisher is null ? null : CleanPublisher(publisher);

        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        };
        foreach (string root in roots)
        {
            foreach (string n in names)
            {
                AddFolder(Path.Combine(root, n), result);
                if (pub is not null && pub.Length >= 3 && !NeverLeftover.Contains(pub)) AddFolder(Path.Combine(root, pub, n), result);
            }
        }

        using var hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        foreach (string n in names)
        {
            AddKey(hkcu, $@"Software\{n}", result);
            if (pub is not null && pub.Length >= 3 && !NeverLeftover.Contains(pub)) AddKey(hkcu, $@"Software\{pub}\{n}", result);
        }
        return result;
    }

    internal static string CleanName(string name)
    {
        // "Foo Bar 2.1 (x64)" -> "Foo Bar"
        string s = name;
        int paren = s.IndexOf('(');
        if (paren > 0) s = s[..paren];
        var words = s.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .TakeWhile(w => !(char.IsDigit(w[0]) || w.StartsWith('v') && w.Length > 1 && char.IsDigit(w[1])));
        return string.Join(' ', words).Trim();
    }

    internal static string CleanPublisher(string publisher)
    {
        string s = publisher.Trim().TrimEnd('.');
        foreach (string suffix in new[] { " Pty Ltd", ", Inc", " Inc", " LLC", " Ltd", " Corporation", " Corp", " GmbH" })
            if (s.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) s = s[..^suffix.Length];
        return s.Trim().TrimEnd(',');
    }

    private static void AddFolder(string path, List<Leftover> into)
    {
        var info = new DirectoryInfo(path);
        if (!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
        if (into.Any(l => l.Path.Equals(path, StringComparison.OrdinalIgnoreCase))) return;
        into.Add(new Leftover(LeftoverKind.Folder, path, Cleaning.FolderCleaner.MeasureBytes(path)));
    }

    private static void AddKey(RegistryKey hkcu, string path, List<Leftover> into)
    {
        using var key = hkcu.OpenSubKey(path);
        if (key is not null) into.Add(new Leftover(LeftoverKind.RegistryKey, @"HKEY_CURRENT_USER\" + path, 0));
    }

    /// <summary>
    /// Removes leftovers: folders go to the Recycle Bin; registry keys are exported to a .reg
    /// backup first and journaled so they can be restored.
    /// </summary>
    public static (int Removed, int Failed) RemoveLeftovers(IEnumerable<Leftover> leftovers, ChangeJournal journal)
    {
        int removed = 0, failed = 0;
        foreach (var l in leftovers)
        {
            if (l.Kind == LeftoverKind.Folder)
            {
                if (Cleaning.RecycleBin.Send([l.Path])) { removed++; journal.Add($"Moved {Log.Redact(l.Path)} to the Recycle Bin", UndoKind.None, null, false); }
                else failed++;
                continue;
            }

            const string prefix = @"HKEY_CURRENT_USER\";
            if (!l.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) { failed++; continue; }
            Directory.CreateDirectory(AppPaths.Backups);
            string backup = Path.Combine(AppPaths.Backups, $"{DateTime.Now:yyyyMMdd-HHmmss}-{StableId.For(l.Path)[..8]}.reg");
            var export = Tools.Run(Tools.System32("reg.exe"), ["export", l.Path, backup, "/y"], TimeSpan.FromSeconds(30));
            if (!export.Ok) { failed++; continue; }
            try
            {
                using var hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
                hkcu.DeleteSubKeyTree(l.Path[prefix.Length..], throwOnMissingSubKey: false);
                journal.Add($"Deleted registry key {l.Path}", UndoKind.RegistryImport, new UndoData(BackupFile: backup), false);
                removed++;
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException or ArgumentException) { failed++; }
        }
        return (removed, failed);
    }
}
