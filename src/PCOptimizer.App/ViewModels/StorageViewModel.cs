using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using PCOptimizer.App.Services;
using PCOptimizer.Core;
using PCOptimizer.Core.Cleaning;
using PCOptimizer.Core.Intelligence;
using PCOptimizer.Core.Journal;
using PCOptimizer.Core.Monitoring;
using PCOptimizer.Core.Storage;

namespace PCOptimizer.App.ViewModels;

public sealed class FolderRow(FolderNode node, long parentSize)
{
    public FolderNode Node { get; } = node;
    public string Name => Node.Name;
    public string SizeText => ByteSize.Format(Node.Size);
    public double Percent => parentSize == 0 ? 0 : Node.Size * 100.0 / parentSize;
    public string PercentText => $"{Percent:0.0}%";
}

public sealed class FileRow(FileEntry file)
{
    public FileEntry File { get; } = file;
    public string Name => Path.GetFileName(File.Path);
    public string Folder => Path.GetDirectoryName(File.Path) ?? "";
    public string SizeText => ByteSize.Format(File.Size);
}

public sealed partial class DuplicateFileRow : ObservableObject
{
    public DuplicateFileRow(FileEntry file) { File = file; }
    public FileEntry File { get; }
    public string Path => File.Path;
    public string Modified => File.LastWriteUtc.ToLocalTime().ToString("d MMM yyyy HH:mm");
    [ObservableProperty] public partial bool IsSelected { get; set; }
}

public sealed class DuplicateGroupRow(DuplicateGroup group)
{
    public DuplicateGroup Group { get; } = group;
    public string Header => $"{Group.Files.Count} copies of {System.IO.Path.GetFileName(Group.Files[0].Path)} · {ByteSize.Format(Group.Size)} each · {ByteSize.Format(Group.Wasted)} reclaimable";
    public List<DuplicateFileRow> Files { get; } = group.Files.Select(f => new DuplicateFileRow(f)).ToList();
}

public sealed partial class RecommendationRow : ObservableObject
{
    public RecommendationRow(StorageRecommendation rec)
    {
        Item = rec;
        IsSelected = true;
    }

    public StorageRecommendation Item { get; }
    public string Category => Item.Category;
    public string Name => Item.Name;
    public string Path => Item.Path;
    public string Reason => Item.Reason;
    public string SizeText => ByteSize.Format(Item.Bytes);
    [ObservableProperty] public partial bool IsSelected { get; set; }
}

public sealed partial class StorageViewModel : ObservableObject
{
    private CancellationTokenSource? _cts;

    public StorageViewModel()
    {
        foreach (var d in SystemMonitor.ReadDrives()) Locations.Add(d.Name + "\\");
        Locations.Add(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        Location = Locations.FirstOrDefault() ?? @"C:\";
        DuplicateFolder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        AdvisorFolder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Status = "";
        DuplicateStatus = "";
        AdvisorStatus = "Scans for stale node_modules/.venv/target folders and old large Downloads installers.";
        MinSize = MinSizes[1];
    }

    public ObservableCollection<string> Locations { get; } = [];
    public List<FolderNode> Breadcrumb { get; } = [];
    public ObservableCollection<string> BreadcrumbNames { get; } = [];
    public ObservableCollection<FolderRow> Children { get; } = [];
    public ObservableCollection<FileRow> LargestFiles { get; } = [];
    public ObservableCollection<DuplicateGroupRow> Duplicates { get; } = [];
    public ObservableCollection<RecommendationRow> Recommendations { get; } = [];
    public string[] MinSizes { get; } = ["100 KB", "1 MB", "10 MB", "100 MB"];

    [ObservableProperty] public partial string Location { get; set; }
    [ObservableProperty] public partial string Status { get; set; }
    [ObservableProperty] public partial bool IsScanning { get; set; }
    [ObservableProperty] public partial FolderNode? Current { get; set; }

    [ObservableProperty] public partial string DuplicateFolder { get; set; }
    [ObservableProperty] public partial string MinSize { get; set; }
    [ObservableProperty] public partial string DuplicateStatus { get; set; }
    [ObservableProperty] public partial bool IsFindingDuplicates { get; set; }

    [ObservableProperty] public partial string AdvisorFolder { get; set; }
    [ObservableProperty] public partial string AdvisorStatus { get; set; }
    [ObservableProperty] public partial bool IsAdvising { get; set; }

    public event Action? CurrentChanged;

    public async Task ScanAsync()
    {
        Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        IsScanning = true;
        Status = "Scanning…";
        var progress = new Progress<long>(bytes => Status = $"Scanning… {ByteSize.Format(bytes)} counted");
        try
        {
            string root = Location;
            var result = await Task.Run(() => StorageScanner.Scan(root, progress, ct), ct);
            LargestFiles.Clear();
            foreach (var f in result.LargestFiles) LargestFiles.Add(new FileRow(f));
            Open(result.Root);
            Status = $"{ByteSize.Format(result.Root.Size)} in {result.Root.FileCount:N0} files, scanned in {result.Elapsed.TotalSeconds:0.0} s." +
                     (result.InaccessibleFolders > 0 ? $" {result.InaccessibleFolders} folders could not be read." : "");
        }
        catch (OperationCanceledException) { Status = "Scan cancelled."; }
        finally { IsScanning = false; }
    }

    public void Cancel() => _cts?.Cancel();

    public void Open(FolderNode node)
    {
        Current = node;
        Breadcrumb.Clear();
        for (var n = node; n is not null; n = n.Parent) Breadcrumb.Insert(0, n);
        BreadcrumbNames.Clear();
        foreach (var n in Breadcrumb) BreadcrumbNames.Add(n.Name);
        Children.Clear();
        foreach (var c in node.Children.Take(200)) Children.Add(new FolderRow(c, node.Size));
        CurrentChanged?.Invoke();
    }

    public string RecycleFile(FileRow row)
    {
        if (!RecycleBin.Send([row.File.Path])) return "The file could not be moved to the Recycle Bin.";
        AppServices.UserJournal.Add($"Moved {Path.GetFileName(row.File.Path)} to the Recycle Bin", UndoKind.None, null, false);
        LargestFiles.Remove(row);
        return $"{row.Name} moved to the Recycle Bin.";
    }

    // ---------- Duplicates ----------

    public async Task FindDuplicatesAsync()
    {
        Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        IsFindingDuplicates = true;
        Duplicates.Clear();
        long min = MinSize switch { "100 KB" => 100 * 1024, "10 MB" => 10L << 20, "100 MB" => 100L << 20, _ => 1L << 20 };
        var progress = new Progress<string>(s => DuplicateStatus = s);
        try
        {
            string folder = DuplicateFolder;
            var groups = await Task.Run(() => DuplicateFinder.Find(folder, min, progress, ct), ct);
            foreach (var g in groups.Take(500)) Duplicates.Add(new DuplicateGroupRow(g));
            DuplicateStatus = groups.Count == 0
                ? "No duplicate files found."
                : $"{groups.Count} sets of duplicates. {ByteSize.Format(groups.Sum(g => g.Wasted))} could be freed.";
        }
        catch (OperationCanceledException) { DuplicateStatus = "Search cancelled."; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DirectoryNotFoundException) { DuplicateStatus = e.Message; }
        finally { IsFindingDuplicates = false; }
    }

    /// <summary>Selects every copy except the oldest in each set (the oldest is usually the original).</summary>
    public void SelectAllButOldest()
    {
        foreach (var g in Duplicates)
            for (int i = 0; i < g.Files.Count; i++) g.Files[i].IsSelected = i > 0;
    }

    public string RecycleSelectedDuplicates()
    {
        var chosen = Duplicates.SelectMany(g => g.Files.Where(f => f.IsSelected).Select(f => (g, f))).ToList();
        // Never remove every copy of a file.
        if (Duplicates.Any(g => g.Files.All(f => f.IsSelected))) return "Keep at least one copy in every set.";
        if (chosen.Count == 0) return "Nothing selected.";
        if (!RecycleBin.Send(chosen.Select(c => c.f.Path).ToList())) return "Some files could not be moved to the Recycle Bin.";
        long freed = chosen.Sum(c => c.f.File.Size);
        AppServices.UserJournal.Add($"Moved {chosen.Count} duplicate files ({ByteSize.Format(freed)}) to the Recycle Bin", UndoKind.None, null, false);
        var remaining = Duplicates
            .Select(g => new DuplicateGroup(g.Group.Size, g.Files.Where(f => !f.IsSelected).Select(f => f.File).ToList()))
            .Where(g => g.Files.Count > 1)
            .ToList();
        Duplicates.Clear();
        foreach (var g in remaining) Duplicates.Add(new DuplicateGroupRow(g));
        return $"{chosen.Count} files ({ByteSize.Format(freed)}) moved to the Recycle Bin. Restore them from there if needed.";
    }

    // ---------- Smart Advisor ----------

    public async Task RunAdvisorAsync()
    {
        Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        IsAdvising = true;
        Recommendations.Clear();
        var progress = new Progress<string>(s => AdvisorStatus = s);
        try
        {
            string root = AdvisorFolder;
            string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            var list = await Task.Run(() => SmartStorageAdvisor.Analyze(root, downloads, progress: progress, ct: ct), ct);
            foreach (var r in list.Take(200)) Recommendations.Add(new RecommendationRow(r));
            AdvisorStatus = list.Count == 0
                ? "Looking clean — no stale dev folders or old large Downloads found."
                : $"{list.Count} suggestion(s) found · {ByteSize.Format(list.Sum(r => r.Bytes))} safely reclaimable (via Recycle Bin).";
        }
        catch (OperationCanceledException) { AdvisorStatus = "Analysis cancelled."; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DirectoryNotFoundException) { AdvisorStatus = e.Message; }
        finally { IsAdvising = false; }
    }

    public string RecycleSelectedRecommendations()
    {
        var chosen = Recommendations.Where(r => r.IsSelected).ToList();
        if (chosen.Count == 0) return "Nothing selected.";
        if (!RecycleBin.Send(chosen.Select(c => c.Path).ToList())) return "Some items could not be moved to the Recycle Bin.";
        long freed = chosen.Sum(c => c.Item.Bytes);
        AppServices.UserJournal.Add($"Smart Advisor moved {chosen.Count} item(s) ({ByteSize.Format(freed)}) to the Recycle Bin", UndoKind.None, null, false);
        foreach (var c in chosen) Recommendations.Remove(c);
        AdvisorStatus = $"{chosen.Count} item(s) ({ByteSize.Format(freed)}) moved to the Recycle Bin.";
        return $"{chosen.Count} item(s) ({ByteSize.Format(freed)}) moved to the Recycle Bin. Restore them from there if needed.";
    }
}
