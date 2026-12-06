using System.Collections.Concurrent;
using System.IO.Enumeration;

namespace PCOptimizer.Core.Storage;

public sealed class FolderNode(string name, string fullPath, FolderNode? parent)
{
    public string Name { get; } = name;
    public string FullPath { get; } = fullPath;
    public FolderNode? Parent { get; } = parent;
    public long Size { get; internal set; }
    public long FilesSize { get; internal set; }
    public int FileCount { get; internal set; }
    public List<FolderNode> Children { get; } = [];
}

public sealed record FileEntry(string Path, long Size, DateTime LastWriteUtc);

public sealed record ScanResult(FolderNode Root, IReadOnlyList<FileEntry> LargestFiles, int InaccessibleFolders, TimeSpan Elapsed);

/// <summary>
/// Fast folder-size scan. Links (junctions, symlinks) are skipped, top-level folders are scanned
/// in parallel, and nothing is kept between scans.
/// </summary>
public static class StorageScanner
{
    private const long LargeFileThreshold = 50L * 1024 * 1024;
    private const int LargestFilesKept = 100;

    private static readonly EnumerationOptions Options = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        ReturnSpecialDirectories = false,
    };

    public static ScanResult Scan(string rootPath, IProgress<long>? progress = null, CancellationToken ct = default)
    {
        var started = DateTime.UtcNow;
        string full = Path.GetFullPath(rootPath);
        var root = new FolderNode(full, full, null);
        var large = new ConcurrentBag<FileEntry>();
        int errors = 0;
        long scanned = 0;

        var topDirs = ScanLevel(root, large, ref errors, ref scanned);
        Parallel.ForEach(topDirs, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount / 2) }, child =>
        {
            int localErrors = 0;
            long localScanned = 0;
            var stack = new Stack<FolderNode>();
            stack.Push(child);
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var node = stack.Pop();
                foreach (var sub in ScanLevel(node, large, ref localErrors, ref localScanned)) stack.Push(sub);
                if (localScanned > 256L * 1024 * 1024)
                {
                    progress?.Report(Interlocked.Add(ref scanned, localScanned));
                    localScanned = 0;
                }
            }
            Interlocked.Add(ref scanned, localScanned);
            Interlocked.Add(ref errors, localErrors);
        });

        ComputeTotals(root);
        progress?.Report(root.Size);
        var largest = large.OrderByDescending(f => f.Size).Take(LargestFilesKept).ToList();
        return new ScanResult(root, largest, errors, DateTime.UtcNow - started);
    }

    private static List<FolderNode> ScanLevel(FolderNode node, ConcurrentBag<FileEntry> large, ref int errors, ref long scanned)
    {
        var dirs = new List<FolderNode>();
        try
        {
            var entries = new FileSystemEnumerable<(string Name, bool IsDir, long Length, DateTime Written)>(node.FullPath,
                (ref FileSystemEntry e) => (e.FileName.ToString(), e.IsDirectory, e.Length, e.LastWriteTimeUtc.UtcDateTime), Options);
            foreach (var (name, isDir, length, written) in entries)
            {
                if (isDir)
                {
                    var child = new FolderNode(name, Path.Combine(node.FullPath, name), node);
                    node.Children.Add(child);
                    dirs.Add(child);
                }
                else
                {
                    node.FilesSize += length;
                    node.FileCount++;
                    scanned += length;
                    if (length >= LargeFileThreshold) large.Add(new FileEntry(Path.Combine(node.FullPath, name), length, written));
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { errors++; }
        return dirs;
    }

    private static void ComputeTotals(FolderNode root)
    {
        // Post-order without recursion (trees can be deep).
        var stack = new Stack<(FolderNode Node, bool Visited)>();
        stack.Push((root, false));
        while (stack.Count > 0)
        {
            var (node, visited) = stack.Pop();
            if (visited)
            {
                node.Size = node.FilesSize + node.Children.Sum(c => c.Size);
                node.FileCount += node.Children.Sum(c => c.FileCount);
                node.Children.Sort((a, b) => b.Size.CompareTo(a.Size));
                continue;
            }
            stack.Push((node, true));
            foreach (var c in node.Children) stack.Push((c, false));
        }
    }
}

public readonly record struct TreemapRect(int Index, double X, double Y, double Width, double Height);

/// <summary>Squarified treemap layout (Bruls, Huizing, van Wijk 2000).</summary>
public static class Treemap
{
    /// <param name="weights">Non-negative weights, ideally sorted descending.</param>
    public static List<TreemapRect> Layout(IReadOnlyList<double> weights, double x, double y, double width, double height)
    {
        var result = new List<TreemapRect>();
        double total = weights.Where(w => w > 0).Sum();
        if (total <= 0 || width <= 0 || height <= 0) return result;

        double scale = width * height / total;
        var items = weights.Select((w, i) => (Index: i, Area: Math.Max(0, w) * scale)).Where(t => t.Area > 0).ToList();

        int start = 0;
        while (start < items.Count)
        {
            double shortSide = Math.Min(width, height);
            int end = start + 1;
            double rowArea = items[start].Area;
            double worst = Worst(items, start, end, rowArea, shortSide);
            while (end < items.Count)
            {
                double nextArea = rowArea + items[end].Area;
                double nextWorst = Worst(items, start, end + 1, nextArea, shortSide);
                if (nextWorst > worst) break;
                rowArea = nextArea;
                worst = nextWorst;
                end++;
            }

            // Lay the row along the short side.
            bool horizontal = width >= height; // row stacks vertically in a column on the left
            double thickness = rowArea / shortSide;
            double offset = 0;
            for (int i = start; i < end; i++)
            {
                double length = items[i].Area / thickness;
                result.Add(horizontal
                    ? new TreemapRect(items[i].Index, x, y + offset, thickness, length)
                    : new TreemapRect(items[i].Index, x + offset, y, length, thickness));
                offset += length;
            }
            if (horizontal) { x += thickness; width -= thickness; }
            else { y += thickness; height -= thickness; }
            start = end;
        }
        return result;
    }

    private static double Worst(List<(int Index, double Area)> items, int start, int end, double rowArea, double side)
    {
        double max = 0, min = double.MaxValue;
        for (int i = start; i < end; i++)
        {
            max = Math.Max(max, items[i].Area);
            min = Math.Min(min, items[i].Area);
        }
        double s2 = side * side, r2 = rowArea * rowArea;
        return Math.Max(s2 * max / r2, r2 / (s2 * min));
    }
}
