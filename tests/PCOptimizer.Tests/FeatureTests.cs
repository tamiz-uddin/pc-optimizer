using System.Text;
using PCOptimizer.Core;
using PCOptimizer.Core.Apps;
using PCOptimizer.Core.Broker;
using PCOptimizer.Core.Cleaning;
using PCOptimizer.Core.Journal;
using PCOptimizer.Core.Processes;
using PCOptimizer.Core.Startup;
using PCOptimizer.Core.Storage;

namespace PCOptimizer.Tests;

public class BrokerProtocolV2Tests
{
    [Fact]
    public void RoundTripsTargetIdAndFlag()
    {
        var bytes = BrokerProtocol.Encode(new BrokerRequest(BrokerOperation.SetStartupItemState, "abc123", true));
        var req = BrokerProtocol.DecodeRequest(bytes.AsSpan(0, bytes.Length - 1));
        Assert.NotNull(req);
        Assert.Equal("abc123", req.TargetId);
        Assert.True(req.Enable);
    }

    [Theory]
    [InlineData("{\"Operation\":\"Ping\",\"TargetId\":\"..\\\\evil\",\"Version\":2}")]
    [InlineData("{\"Operation\":\"Ping\",\"TargetId\":\"a b\",\"Version\":2}")]
    [InlineData("{\"Operation\":\"Ping\",\"Version\":1}")]
    [InlineData("{\"Operation\":\"Ping\",\"Version\":3}")]
    public void RejectsBadTargetIdsAndOtherVersions(string json) =>
        Assert.Null(BrokerProtocol.DecodeRequest(Encoding.UTF8.GetBytes(json)));

    [Fact]
    public void RejectsOverlongTargetId() =>
        Assert.False(BrokerProtocol.IsValidTargetId(new string('a', 65)));

    [Fact]
    public async Task ReadsResponseLargerThanRequestLimit()
    {
        var response = new BrokerResponse(true, new string('x', 10_000));
        using var stream = new MemoryStream(BrokerProtocol.Encode(response));
        var line = await BrokerProtocol.ReadMessageAsync(stream, CancellationToken.None, BrokerProtocol.MaxResponseBytes);
        Assert.Equal(response.Message, BrokerProtocol.DecodeResponse(line)!.Message);
    }

    [Fact]
    public async Task RequestLimitStillApplies()
    {
        var big = Encoding.UTF8.GetBytes(new string('x', BrokerProtocol.MaxMessageBytes + 100) + "\n");
        using var stream = new MemoryStream(big);
        Assert.Null(await BrokerProtocol.ReadMessageAsync(stream, CancellationToken.None));
    }
}

public sealed class JournalTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pcopt-journal-").FullName;

    [Fact]
    public void AddsFindsAndMarksUndone()
    {
        var journal = new ChangeJournal(Path.Combine(_dir, "j.json"));
        var e = journal.Add("test", UndoKind.StartupApproved, new UndoData(Hive: "CurrentUser", KeyPath: StartupApproved.BasePath + @"\Run", ValueName: "x"), false);
        var loaded = new ChangeJournal(journal.FilePath).Find(e.Id);
        Assert.NotNull(loaded);
        Assert.Equal("x", loaded.Undo!.ValueName);
        journal.MarkUndone(e.Id);
        Assert.True(journal.Find(e.Id)!.Undone);
    }

    [Fact]
    public void CorruptFileIsTreatedAsEmpty()
    {
        string file = Path.Combine(_dir, "bad.json");
        File.WriteAllText(file, "{not json");
        Assert.Empty(new ChangeJournal(file).Load());
    }

    [Fact]
    public void UndoRefusesKeysOutsideStartupApproved()
    {
        var journal = new ChangeJournal(Path.Combine(_dir, "j2.json"));
        var e = journal.Add("evil", UndoKind.StartupApproved,
            new UndoData(Hive: "LocalMachine", KeyPath: @"SYSTEM\CurrentControlSet\Services\x", ValueName: "ImagePath", PreviousBase64: "AA=="), true);
        var (ok, _) = UndoExecutor.Undo(e, journal);
        Assert.False(ok);
    }

    [Fact]
    public void UndoRefusesBackupsOutsideBackupFolder()
    {
        var journal = new ChangeJournal(Path.Combine(_dir, "j3.json"));
        var e = journal.Add("evil", UndoKind.RegistryImport, new UndoData(BackupFile: Path.Combine(_dir, "x.reg")), false);
        Assert.False(UndoExecutor.Undo(e, journal).Ok);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);
}

public class StartupTests
{
    [Fact]
    public void StartupApprovedEncoding()
    {
        Assert.True(StartupApproved.IsEnabled(null));
        Assert.True(StartupApproved.IsEnabled([0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]));
        Assert.True(StartupApproved.IsEnabled([0x06, 0, 0, 0]));
        Assert.False(StartupApproved.IsEnabled([0x03, 0, 0, 0]));
        Assert.False(StartupApproved.IsEnabled([0x07, 0, 0, 0]));

        var off = StartupApproved.Encode(false, new DateTime(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal(12, off.Length);
        Assert.False(StartupApproved.IsEnabled(off));
        Assert.NotEqual(0, BitConverter.ToInt64(off, 4));
        Assert.True(StartupApproved.IsEnabled(StartupApproved.Encode(true, DateTime.UtcNow)));
    }

    [Theory]
    [InlineData(StartupApproved.BasePath + @"\Run", true)]
    [InlineData(StartupApproved.BasePath + @"\..\Run", false)]
    [InlineData(@"Software\Microsoft\Windows\CurrentVersion\Run", false)]
    [InlineData(null, false)]
    public void OnlyStartupApprovedKeysAreAllowed(string? key, bool allowed) =>
        Assert.Equal(allowed, StartupApproved.IsAllowedKey(key));

    [Fact]
    public void IdsAreStableAndDistinct()
    {
        string a = StartupManager.MakeId(StartupSource.RunUser, "App", "c:\\app.exe");
        Assert.Equal(a, StartupManager.MakeId(StartupSource.RunUser, "App", "c:\\app.exe"));
        Assert.NotEqual(a, StartupManager.MakeId(StartupSource.RunMachine, "App", "c:\\app.exe"));
        Assert.True(BrokerProtocol.IsValidTargetId(a));
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\App\\app.exe\" --background", "C:\\Program Files\\App\\app.exe")]
    [InlineData("C:\\Program Files\\App\\app.exe --minimised", "C:\\Program Files\\App\\app.exe")]
    [InlineData("C:\\Tools\\tool.exe", "C:\\Tools\\tool.exe")]
    [InlineData("rundll32.exe shell32.dll,Control_RunDLL", "rundll32.exe")]
    public void ExtractsExecutable(string command, string expected) =>
        Assert.Equal(expected, CommandLine.ExtractExecutable(command));

    [Fact]
    public void ReadsEventDataByName()
    {
        const string xml = "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><EventData><Data Name='BootTime'>31234</Data><Data Name='Name'>x.exe</Data></EventData></Event>";
        var data = StartupManager.EventData(xml);
        Assert.Equal("31234", data["BootTime"]);
        Assert.Equal("x.exe", data["Name"]);
    }

    [Fact]
    public void AttachesLatestImpactByFileName()
    {
        var item = new StartupItem("id", StartupSource.RunUser, "X", "c:\\x\\x.exe", "c:\\x\\x.exe", null, null, true, false);
        var slow = new List<BootDegradation>
        {
            new(DateTimeOffset.Now.AddDays(-2), "X.EXE", "X", 900),
            new(DateTimeOffset.Now.AddDays(-1), "x.exe", "X", 2500),
        };
        Assert.Equal(2500, StartupManager.WithImpact([item], slow)[0].ImpactMs);
    }
}

public class StorageTests
{
    [Fact]
    public void TreemapFillsTheAreaWithoutOverlap()
    {
        double[] weights = [60, 30, 20, 10, 5, 3, 1];
        var rects = Treemap.Layout(weights, 0, 0, 400, 300);
        Assert.Equal(weights.Length, rects.Count);
        double area = rects.Sum(r => r.Width * r.Height);
        Assert.InRange(area, 400 * 300 - 1, 400 * 300 + 1);
        for (int i = 0; i < rects.Count; i++)
        for (int j = i + 1; j < rects.Count; j++)
        {
            var a = rects[i]; var b = rects[j];
            double ox = Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X);
            double oy = Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y);
            Assert.False(ox > 0.01 && oy > 0.01, $"rects {i} and {j} overlap");
        }
        // Area is proportional to weight.
        var r0 = rects.Single(r => r.Index == 0);
        Assert.InRange(r0.Width * r0.Height / (400 * 300), 60 / 129.0 - 0.001, 60 / 129.0 + 0.001);
    }

    [Fact]
    public void ScannerSumsSizesAndSkipsLinks()
    {
        var root = Directory.CreateTempSubdirectory("pcopt-scan-").FullName;
        var outside = Directory.CreateTempSubdirectory("pcopt-scan-out-").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(root, "a.bin"), new byte[1000]);
            var sub = Directory.CreateDirectory(Path.Combine(root, "sub")).FullName;
            File.WriteAllBytes(Path.Combine(sub, "b.bin"), new byte[500]);
            File.WriteAllBytes(Path.Combine(outside, "big.bin"), new byte[100_000]);
            try { Directory.CreateSymbolicLink(Path.Combine(root, "link"), outside); } catch (IOException) { } catch (UnauthorizedAccessException) { }

            var result = StorageScanner.Scan(root);
            Assert.Equal(1500, result.Root.Size);
            Assert.Equal(2, result.Root.FileCount);
            Assert.Equal("sub", result.Root.Children[0].Name);
        }
        finally
        {
            Directory.Delete(root, true);
            Directory.Delete(outside, true);
        }
    }

    [Fact]
    public void FindsDuplicatesButNotSameSizeDifferentContent()
    {
        var root = Directory.CreateTempSubdirectory("pcopt-dup-").FullName;
        try
        {
            var data = new byte[300_000];
            Random.Shared.NextBytes(data);
            File.WriteAllBytes(Path.Combine(root, "one.bin"), data);
            File.WriteAllBytes(Path.Combine(root, "two.bin"), data);
            var different = (byte[])data.Clone();
            different[150_000] ^= 0xFF; // differs only in the middle: partial hash matches, full hash must not
            File.WriteAllBytes(Path.Combine(root, "three.bin"), different);

            var groups = DuplicateFinder.Find(root, 1);
            var g = Assert.Single(groups);
            Assert.Equal(2, g.Files.Count);
            Assert.DoesNotContain(g.Files, f => f.Path.EndsWith("three.bin"));
            Assert.Equal(300_000, g.Wasted);
        }
        finally { Directory.Delete(root, true); }
    }
}

public sealed class FolderCleanerHardeningTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("pcopt-harden-").FullName;

    [Fact]
    public void DeletesReadOnlyAndLongPathFiles()
    {
        File.WriteAllText(Path.Combine(_root, "ro.txt"), "x");
        File.SetAttributes(Path.Combine(_root, "ro.txt"), FileAttributes.ReadOnly);

        string deep = _root;
        while (deep.Length < 300) deep = Path.Combine(deep, new string('d', 40));
        Directory.CreateDirectory(deep);
        File.WriteAllBytes(Path.Combine(deep, "deep.bin"), new byte[10]);

        var r = FolderCleaner.EmptyFolder(_root);
        Assert.Equal(0, r.Failures);
        Assert.Equal(2, r.FilesDeleted);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_root));
    }

    [Fact]
    public void SkipsFilesInUse()
    {
        string path = Path.Combine(_root, "locked.bin");
        File.WriteAllBytes(path, new byte[10]);
        File.WriteAllBytes(Path.Combine(_root, "free.bin"), new byte[10]);
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var r = FolderCleaner.EmptyFolder(_root);
            Assert.Equal(1, r.Failures);
            Assert.Equal(1, r.FilesDeleted);
        }
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void MeasureMatchesContents()
    {
        File.WriteAllBytes(Path.Combine(_root, "a"), new byte[123]);
        Directory.CreateDirectory(Path.Combine(_root, "s"));
        File.WriteAllBytes(Path.Combine(_root, "s", "b"), new byte[7]);
        Assert.Equal(130, FolderCleaner.MeasureBytes(_root));
    }

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }
}

public class AppsTests
{
    private const string Table = """
        Name                       Id                         Version      Available    Source
        ---------------------------------------------------------------------------------------
        Mozilla Firefox (x64 en)   Mozilla.Firefox            131.0        132.0.1      winget
        7-Zip 24.07 (x64)          7zip.7zip                  24.07        24.08        winget
        Truncated Thing            Some.Very.Long.Package.Id… 1.0          2.0          winget
        2 upgrades available.
        """;

    [Fact]
    public void ParsesWingetTableAndDropsTruncatedIds()
    {
        var list = Winget.ParseTable(Table);
        Assert.Equal(2, list.Count);
        Assert.Equal("Mozilla.Firefox", list[0].Id);
        Assert.Equal("132.0.1", list[0].Available);
        Assert.Equal("7-Zip 24.07 (x64)", list[1].Name);
    }

    [Fact]
    public void ParsesTableAfterSpinnerOutput()
    {
        string withSpinner = "   - \r   \\ \r" + Table;
        Assert.Equal(2, Winget.ParseTable(withSpinner).Count);
    }

    [Theory]
    [InlineData("Mozilla.Firefox", true)]
    [InlineData("Microsoft.VisualStudioCode", true)]
    [InlineData("bad id", false)]
    [InlineData("x;calc", false)]
    [InlineData("--source", true)] // harmless: always passed after --id as a separate argument
    public void ValidatesIds(string id, bool ok) => Assert.Equal(ok, Winget.IsValidId(id));

    [Theory]
    [InlineData("Foo Bar 2.1 (x64)", "Foo Bar")]
    [InlineData("Notepad++ (64-bit x64)", "Notepad++")]
    [InlineData("VLC media player", "VLC media player")]
    public void CleansAppNames(string name, string expected) => Assert.Equal(expected, InstalledApps.CleanName(name));

    [Theory]
    [InlineData("Contoso, Inc.", "Contoso")]
    [InlineData("Fabrikam Pty Ltd", "Fabrikam")]
    public void CleansPublishers(string pub, string expected) => Assert.Equal(expected, InstalledApps.CleanPublisher(pub));

    [Fact]
    public void GenericNamesAreNeverLeftovers()
    {
        // "Microsoft" exists under AppData on every PC; it must never be offered for deletion.
        Assert.DoesNotContain(InstalledApps.FindLeftovers("Microsoft", "Microsoft Corporation"), l => l.Path.EndsWith("Microsoft", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(InstalledApps.FindLeftovers("Go", null)); // too short
    }

    [Fact]
    public void SplitsUninstallCommands()
    {
        var parts = CommandLine.Split("\"C:\\Program Files\\App\\unins000.exe\" /SILENT");
        Assert.Equal(("C:\\Program Files\\App\\unins000.exe", "/SILENT"), parts);
    }
}

public class ProcessTests
{
    [Theory]
    [InlineData("pid_1234_luid_0x00000000_0x0000D1E8_phys_0_eng_0_engtype_3D", 1234, "3D")]
    [InlineData("pid_8_luid_0x0_0x1_phys_0_eng_3_engtype_VideoDecode", 8, "VideoDecode")]
    public void ParsesGpuInstanceNames(string instance, int pid, string engine) =>
        Assert.Equal((pid, engine), GpuSampler.ParseInstance(instance));

    [Fact]
    public void IgnoresNonProcessInstances() => Assert.Null(GpuSampler.ParseInstance("_Total"));

    [Fact]
    public void SustainedDetectorNeedsTheFullDuration()
    {
        var d = new SustainedUsageDetector(50, TimeSpan.FromMinutes(2));
        var t0 = new DateTime(2026, 12, 6, 10, 0, 0);
        var hot = new ProcessInfo(1, "busy", 0, 90);
        Assert.Empty(d.Update(t0, [hot]));
        Assert.Empty(d.Update(t0.AddSeconds(90), [hot]));
        Assert.Single(d.Update(t0.AddMinutes(2), [hot]));
        // A dip resets the clock.
        Assert.Empty(d.Update(t0.AddMinutes(3), [hot with { CpuPercent = 10 }]));
        Assert.Empty(d.Update(t0.AddMinutes(4), [hot]));
    }

    [Fact]
    public void HistoryRingBufferKeepsNewestInOrder()
    {
        var h = new ProcessHistory(capacity: 3);
        var t0 = DateTime.Now;
        for (int i = 0; i < 5; i++) h.Add(t0.AddSeconds(i), i, 0, [new ProcessInfo(i, "p", 0, i)]);
        var snap = h.Snapshot();
        Assert.Equal([2.0, 3.0, 4.0], snap.Select(p => p.TotalCpu));
    }

    [Fact]
    public void WindowsComponentsAreNeverThrottled()
    {
        Assert.False(PCOptimizer.Core.Performance.ProcessThrottler.CanThrottle("csrss"));
        Assert.False(PCOptimizer.Core.Performance.ProcessThrottler.CanThrottle("explorer"));
        Assert.True(PCOptimizer.Core.Performance.ProcessThrottler.CanThrottle("OneDrive"));
    }
}
