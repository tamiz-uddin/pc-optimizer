using System.IO.Enumeration;
using System.IO.Hashing;

namespace PCOptimizer.Core.Storage;

public sealed record DuplicateGroup(long Size, IReadOnlyList<FileEntry> Files)
{
    public long Wasted => Size * (Files.Count - 1);
}

/// <summary>
/// Finds identical files: group by size, then by a hash of the first and last 64 KB, then by a
/// full-content hash (XxHash128). Links are skipped; files under %windir% and Program Files are never scanned.
/// </summary>
public static class DuplicateFinder
{
    private const int EdgeBytes = 64 * 1024;

    private static readonly string[] Excluded =
    [
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
    ];

    public static List<DuplicateGroup> Find(string root, long minSize, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System };
        var files = new FileSystemEnumerable<FileEntry>(Path.GetFullPath(root),
            (ref FileSystemEntry e) => new FileEntry(e.ToFullPath(), e.Length, e.LastWriteTimeUtc.UtcDateTime), options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory && e.Length >= minSize,
            ShouldRecursePredicate = (ref FileSystemEntry e) => !IsExcluded(e.ToFullPath()),
        };

        progress?.Report("Listing files…");
        var bySize = new Dictionary<long, List<FileEntry>>();
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            if (!bySize.TryGetValue(f.Size, out var list)) bySize[f.Size] = list = [];
            list.Add(f);
        }

        var candidates = bySize.Values.Where(l => l.Count > 1).ToList();
        var groups = new List<DuplicateGroup>();
        int done = 0;
        foreach (var sameSize in candidates)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report($"Comparing files ({++done} of {candidates.Count} size groups)…");
            foreach (var partial in GroupBy(sameSize, PartialHash).Where(g => g.Count > 1))
            {
                var fullGroups = sameSize[0].Size <= 2 * EdgeBytes
                    ? new List<List<FileEntry>> { partial }
                    : GroupBy(partial, f => FullHash(f, ct));
                foreach (var g in fullGroups.Where(g => g.Count > 1))
                    groups.Add(new DuplicateGroup(g[0].Size, g.OrderBy(f => f.LastWriteUtc).ToList()));
            }
        }
        return groups.OrderByDescending(g => g.Wasted).ToList();
    }

    private static bool IsExcluded(string path) =>
        Excluded.Any(e => !string.IsNullOrEmpty(e) && path.StartsWith(e, StringComparison.OrdinalIgnoreCase));

    private static List<List<FileEntry>> GroupBy(IEnumerable<FileEntry> files, Func<FileEntry, UInt128?> hash)
    {
        var map = new Dictionary<UInt128, List<FileEntry>>();
        foreach (var f in files)
        {
            if (hash(f) is not UInt128 h) continue; // unreadable: leave it out
            if (!map.TryGetValue(h, out var list)) map[h] = list = [];
            list.Add(f);
        }
        return map.Values.ToList();
    }

    internal static UInt128? PartialHash(FileEntry f)
    {
        try
        {
            using var stream = new FileStream(f.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.RandomAccess);
            var hasher = new XxHash128();
            var buffer = new byte[EdgeBytes];
            int read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            hasher.Append(buffer.AsSpan(0, read));
            if (stream.Length > EdgeBytes)
            {
                stream.Seek(-Math.Min(EdgeBytes, stream.Length - EdgeBytes), SeekOrigin.End);
                read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
                hasher.Append(buffer.AsSpan(0, read));
            }
            return hasher.GetCurrentHashAsUInt128();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static UInt128? FullHash(FileEntry f, CancellationToken ct)
    {
        try
        {
            using var stream = new FileStream(f.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1024 * 1024, FileOptions.SequentialScan);
            var hasher = new XxHash128();
            var buffer = new byte[1024 * 1024];
            int read;
            while ((read = stream.Read(buffer)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                hasher.Append(buffer.AsSpan(0, read));
            }
            return hasher.GetCurrentHashAsUInt128();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
