using System.IO.Enumeration;
using PCOptimizer.Core.Cleaning;

namespace PCOptimizer.Core.Intelligence;

public sealed record StorageRecommendation(
    string Category,
    string Name,
    string Path,
    long Bytes,
    int DaysUntouched,
    string Reason,
    bool IsDirectory);

/// <summary>
/// Offline smart storage advisor: detects stale developer build/dependency folders
/// (node_modules, .venv, target, bin, obj) and old large installers/archives in Downloads.
/// Never follows symlinks/junctions and never touches Windows or Program Files.
/// </summary>
public static class SmartStorageAdvisor
{
    private static readonly HashSet<string> BuildFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", ".venv", "venv", "target", "__pycache__", ".pytest_cache", ".mypy_cache", ".next", ".nuxt",
    };

    private static readonly HashSet<string> InstallerExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msix", ".iso", ".img", ".zip", ".7z", ".rar", ".cab", ".dmg",
    };

    private static readonly string[] ExcludedRoots =
    [
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
    ];

    public static List<StorageRecommendation> Analyze(
        string scanRoot,
        string? downloadsFolder = null,
        int staleFolderDays = 30,
        long minFolderBytes = 25L * 1024 * 1024,
        int staleDownloadDays = 14,
        long minDownloadBytes = 20L * 1024 * 1024,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var results = new List<StorageRecommendation>();
        var now = DateTime.UtcNow;

        if (!string.IsNullOrWhiteSpace(downloadsFolder) && Directory.Exists(downloadsFolder))
        {
            progress?.Report("Checking Downloads for old installers & archives…");
            ScanDownloads(downloadsFolder, now, staleDownloadDays, minDownloadBytes, results, ct);
        }

        if (!string.IsNullOrWhiteSpace(scanRoot) && Directory.Exists(scanRoot))
        {
            progress?.Report("Scanning for stale build & dependency folders…");
            ScanStaleBuildFolders(Path.GetFullPath(scanRoot), now, staleFolderDays, minFolderBytes, results, progress, ct);
        }

        return results.OrderByDescending(r => r.Bytes).ToList();
    }

    private static void ScanDownloads(
        string downloadsFolder,
        DateTime now,
        int staleDays,
        long minBytes,
        List<StorageRecommendation> results,
        CancellationToken ct)
    {
        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
        };

        try
        {
            var files = new FileSystemEnumerable<(string Path, string Name, long Len, DateTime Written)>(
                downloadsFolder,
                (ref FileSystemEntry e) => (e.ToFullPath(), e.FileName.ToString(), e.Length, e.LastWriteTimeUtc.UtcDateTime),
                opts)
            {
                ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory && e.Length >= minBytes,
            };

            foreach (var f in files)
            {
                ct.ThrowIfCancellationRequested();
                string ext = Path.GetExtension(f.Name);
                if (!InstallerExtensions.Contains(ext)) continue;
                int ageDays = (int)(now - f.Written).TotalDays;
                if (ageDays < staleDays) continue;

                results.Add(new StorageRecommendation(
                    "Old Download",
                    f.Name,
                    f.Path,
                    f.Len,
                    ageDays,
                    $"{ext.TrimStart('.').ToUpperInvariant()} file in Downloads untouched for {ageDays} days.",
                    IsDirectory: false));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void ScanStaleBuildFolders(
        string root,
        DateTime now,
        int staleDays,
        long minBytes,
        List<StorageRecommendation> results,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
        };

        var stack = new Stack<(string Path, int Depth)>();
        stack.Push((root, 0));
        int visited = 0;

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (dir, depth) = stack.Pop();
            if (depth > 6 || IsExcluded(dir)) continue;

            if (++visited % 200 == 0)
                progress?.Report($"Scanned {visited:N0} folders ({results.Count} suggestions found)…");

            try
            {
                var subdirs = new FileSystemEnumerable<(string FullPath, string Name, DateTime Written)>(
                    dir,
                    (ref FileSystemEntry e) => (e.ToFullPath(), e.FileName.ToString(), e.LastWriteTimeUtc.UtcDateTime),
                    opts)
                {
                    ShouldIncludePredicate = (ref FileSystemEntry e) => e.IsDirectory,
                };

                foreach (var sub in subdirs)
                {
                    ct.ThrowIfCancellationRequested();
                    if (sub.Name.StartsWith('.') && !BuildFolderNames.Contains(sub.Name)) continue;

                    if (BuildFolderNames.Contains(sub.Name))
                    {
                        // Check parent project modification age as well so active projects aren't flagged.
                        DateTime parentWrite = SafeLastWriteUtc(dir);
                        DateTime effectiveWrite = sub.Written > parentWrite ? sub.Written : parentWrite;
                        int ageDays = (int)(now - effectiveWrite).TotalDays;
                        if (ageDays < staleDays) continue;

                        long bytes = FolderCleaner.MeasureBytes(sub.FullPath);
                        if (bytes < minBytes) continue;

                        string project = Path.GetFileName(dir);
                        results.Add(new StorageRecommendation(
                            "Stale Dev Folder",
                            $"{project}\\{sub.Name}",
                            sub.FullPath,
                            bytes,
                            ageDays,
                            $"Re-installable dependencies untouched for {ageDays} days.",
                            IsDirectory: true));
                        continue; // don't recurse into node_modules/.venv
                    }

                    stack.Push((sub.FullPath, depth + 1));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static DateTime SafeLastWriteUtc(string path)
    {
        try { return Directory.GetLastWriteTimeUtc(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return DateTime.MinValue; }
    }

    private static bool IsExcluded(string path) =>
        ExcludedRoots.Any(e => !string.IsNullOrEmpty(e) && path.StartsWith(e, StringComparison.OrdinalIgnoreCase));
}
