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

    [Fact]
    public void ExpandsRelativeSystem32ServicePaths()
    {
        string? exe = CommandLine.ExtractExecutable(@"System32\svchost.exe -k netsvcs");
        Assert.NotNull(exe);
        Assert.True(PCOptimizer.Core.Security.Authenticode.IsUnderWindows(exe));
    }

    [Fact]
    public void ProtectsCriticalWindowsServices()
    {
        Assert.True(StartupManager.IsProtectedService("WinDefend"));
        Assert.True(StartupManager.IsProtectedService("RpcSs"));
        Assert.False(StartupManager.IsProtectedService("ThirdPartyUpdater"));
        Assert.False(StartupManager.SetServiceStart("WinDefend", "demand"));
    }

    [Fact]
    public void KernelProcessImagePathMatchesCurrentProcess()
    {
        string? path = PipeClientInfo.GetProcessImagePath(Environment.ProcessId);
        Assert.NotNull(path);
        Assert.True(File.Exists(path));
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

public class IntelligenceAndAiTests
{
    [Fact]
    public void MemoryLeakDetectorFlagsSteadyGrowthOnly()
    {
        var detector = new PCOptimizer.Core.Intelligence.MemoryLeakDetector(
            minGrowthBytes: 100L * 1024 * 1024,
            minSamples: 5,
            minDuration: TimeSpan.FromMinutes(2));

        var t0 = new DateTime(2026, 12, 6, 10, 0, 0);
        List<PCOptimizer.Core.Intelligence.MemoryAnomaly> last = [];
        for (int i = 0; i < 6; i++)
        {
            var leaky = new ProcessInfo(500, "LeakyApp", (100L + i * 35L) * 1024 * 1024, 5);
            var steady = new ProcessInfo(501, "SteadyApp", 200L * 1024 * 1024, 1);
            var protectedSys = new ProcessInfo(502, "explorer", (100L + i * 50L) * 1024 * 1024, 1);
            last = detector.Update(t0.AddSeconds(i * 30), [leaky, steady, protectedSys]);
        }

        var anomaly = Assert.Single(last);
        Assert.Equal("LeakyApp", anomaly.Name);
        Assert.True(anomaly.GrowthBytes >= 100L * 1024 * 1024);
    }

    [Fact]
    public void SpikeAnalyzerIdentifiesPeaksAndCulprit()
    {
        var t0 = new DateTime(2026, 12, 6, 10, 0, 0);
        var points = new List<HistoryPoint>
        {
            new(t0, 8, 40, [new ProcessInfo(1, "idleApp", 10, 2)]),
            new(t0.AddSeconds(10), 10, 40, [new ProcessInfo(1, "idleApp", 10, 3)]),
            new(t0.AddSeconds(20), 82, 55, [new ProcessInfo(2, "Compiler", 500, 68)]),
            new(t0.AddSeconds(30), 65, 52, [new ProcessInfo(2, "Compiler", 500, 50)]),
            new(t0.AddSeconds(40), 12, 41, [new ProcessInfo(1, "idleApp", 10, 4)]),
        };

        var spikes = PCOptimizer.Core.Intelligence.SpikeAnalyzer.FindSpikes(points);
        var s = Assert.Single(spikes);
        Assert.Equal(2, s.PointIndex);
        Assert.Equal("Compiler", s.TopProcess);
        Assert.Equal(82, s.PeakCpu);
    }

    [Fact]
    public void SmartStorageAdvisorFindsStaleBuildFolderAndOldDownload()
    {
        string root = Directory.CreateTempSubdirectory("pcopt-adv-").FullName;
        string dl = Directory.CreateTempSubdirectory("pcopt-dl-").FullName;
        try
        {
            string oldProj = Directory.CreateDirectory(Path.Combine(root, "OldProject")).FullName;
            string staleNm = Directory.CreateDirectory(Path.Combine(oldProj, "node_modules")).FullName;
            string nmFile = Path.Combine(staleNm, "pkg.bin");
            File.WriteAllBytes(nmFile, new byte[4096]);
            var oldDate = DateTime.UtcNow.AddDays(-60);
            Directory.SetLastWriteTimeUtc(staleNm, oldDate);
            Directory.SetLastWriteTimeUtc(oldProj, oldDate);

            string oldIso = Path.Combine(dl, "ubuntu-old.iso");
            File.WriteAllBytes(oldIso, new byte[4096]);
            File.SetLastWriteTimeUtc(oldIso, DateTime.UtcNow.AddDays(-30));

            string freshZip = Path.Combine(dl, "fresh.zip");
            File.WriteAllBytes(freshZip, new byte[4096]);

            var recs = PCOptimizer.Core.Intelligence.SmartStorageAdvisor.Analyze(
                root, dl, staleFolderDays: 30, minFolderBytes: 1024, staleDownloadDays: 14, minDownloadBytes: 1024);

            Assert.Equal(2, recs.Count);
            Assert.Contains(recs, r => r.Category == "Stale Dev Folder" && r.Path == staleNm);
            Assert.Contains(recs, r => r.Category == "Old Download" && r.Path == oldIso);
        }
        finally
        {
            Directory.Delete(root, true);
            Directory.Delete(dl, true);
        }
    }

    [Fact]
    public void SecretStoreEncryptsAndRoundTripsWithDpapi()
    {
        const string secret = "AIzaSy-test-key-123456";
        string cipher = PCOptimizer.Core.Security.SecretStore.Protect(secret);
        Assert.False(string.IsNullOrEmpty(cipher));
        Assert.DoesNotContain(secret, cipher);
        Assert.Equal(secret, PCOptimizer.Core.Security.SecretStore.Unprotect(cipher));
    }

    [Fact]
    public void AiAssistantEnforcesLocalhostForOllamaAndParsesResponses()
    {
        Assert.True(PCOptimizer.Core.AI.AiAssistant.IsLocalOllamaUrl("http://localhost:11434", out _));
        Assert.True(PCOptimizer.Core.AI.AiAssistant.IsLocalOllamaUrl("http://127.0.0.1:11434", out _));
        Assert.False(PCOptimizer.Core.AI.AiAssistant.IsLocalOllamaUrl("https://evil.example.com", out _));
        Assert.False(PCOptimizer.Core.AI.AiAssistant.IsConfigured(new PCOptimizer.Core.Settings.AppSettings()));

        var ollama = PCOptimizer.Core.AI.AiAssistant.ParseOllama("{\"response\":\"Safe to disable.\"}");
        Assert.Equal("Safe to disable.", ollama?.Response);

        var gemini = PCOptimizer.Core.AI.AiAssistant.ParseGemini("{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"Looks normal.\"}]}}]}");
        Assert.Equal("Looks normal.", gemini?.Candidates?[0].Content?.Parts?[0].Text);
    }

    [Fact]
    public void AiAgentParsesFencedJsonAndNormalizesRisks()
    {
        const string wrapped = """
            ```json
            {
              "thought": "Check system first",
              "toolCalls": [{ "tool": "get_system_status" }],
              "proposedActions": [
                { "tool": "flush_dns", "title": "Flush DNS", "reason": "Refresh resolver" },
                { "tool": "end_process", "arg": "1234", "arg2": "stuck", "title": "End stuck app" },
                { "tool": "activate_profile", "arg": "game", "title": "Game mode" }
              ],
              "reply": "Ready to optimize."
            }
            ```
            """;

        var turn = PCOptimizer.Core.AI.AiAgent.ParseTurn(wrapped);
        Assert.NotNull(turn);
        Assert.Equal("Ready to optimize.", turn.Reply);
        Assert.Single(turn.ToolCalls!);
        Assert.Equal(3, turn.ProposedActions!.Count);

        Assert.Equal("Admin (UAC)", PCOptimizer.Core.AI.AiAgent.NormalizeAction(turn.ProposedActions[0]).Risk);
        Assert.Equal("Caution", PCOptimizer.Core.AI.AiAgent.NormalizeAction(turn.ProposedActions[1]).Risk);
        Assert.Equal("Reversible", PCOptimizer.Core.AI.AiAgent.NormalizeAction(turn.ProposedActions[2]).Risk);

        Assert.Contains("get_system_status", PCOptimizer.Core.AI.AiAgent.ReadOnlyTools);
        Assert.DoesNotContain("run_powershell", PCOptimizer.Core.AI.AiAgent.ActionTools);
    }

    [Fact]
    public void ProcessHistoryPersistsAndReloadsRecentPoints()
    {
        string dir = Directory.CreateTempSubdirectory("pcopt-hist-").FullName;
        string file = Path.Combine(dir, "activity.json");
        try
        {
            var h = new ProcessHistory(10);
            var now = DateTime.Now;
            h.Add(now.AddHours(-30), 99, 99, [new ProcessInfo(1, "expired", 10, 50)]);
            h.Add(now.AddMinutes(-5), 42, 55, [new ProcessInfo(2, "recent", 1024, 30)]);
            h.SaveTo(file);

            var reloaded = new ProcessHistory(10);
            reloaded.LoadFrom(file);
            var snap = reloaded.Snapshot();
            var pt = Assert.Single(snap);
            Assert.Equal(42, pt.TotalCpu);
            Assert.Equal("recent", pt.Top[0].Name);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void ParsesDefenderSignatureFileTimeAge()
    {
        var now = new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        byte[] bytes = BitConverter.GetBytes(now.AddDays(-3).ToFileTimeUtc());
        Assert.Equal(3, PCOptimizer.Core.Health.HealthChecker.ParseFileTimeAgeDays(bytes, now));
        Assert.Null(PCOptimizer.Core.Health.HealthChecker.ParseFileTimeAgeDays([1, 2, 3], now));
    }

    [Fact]
    public async Task OfflineSmartAgentRoutesGoalsAndProposesSafeActions()
    {
        var settings = new PCOptimizer.Core.Settings.AppSettings { AiProvider = "BuiltIn", AiLanguage = "English" };
        Assert.True(PCOptimizer.Core.AI.AiAssistant.IsConfigured(settings));

        var result = await PCOptimizer.Core.AI.AiAgent.RunAsync(
            settings,
            [],
            "Prepare my PC for gaming right now",
            (call, _) => Task.FromResult(call.Tool switch
            {
                "get_system_status" => "CPU: 22%\nRAM: 54% (8 GB / 16 GB)",
                "get_top_processes" => "- PID=777 Name=Updater CPU=14.5% RAM=200 MB GPU=0.0% (Background)",
                _ => "ok",
            }));

        Assert.True(result.Ok);
        Assert.Equal(2, result.Traces.Count);
        Assert.Contains(result.ProposedActions, a => a.Tool == "activate_profile" && a.Arg == "game");
        Assert.Contains(result.ProposedActions, a => a.Tool == "throttle_process" && a.Arg == "777");
        Assert.NotEmpty(result.FollowUps);
    }

    [Fact]
    public void AiAgentAutonomyBoundaryBlocksAdminAndCautionAutoRun()
    {
        var safeClean = PCOptimizer.Core.AI.AiAgent.NormalizeAction(new("clean_user_target", "user-temp"));
        var reversibleProfile = PCOptimizer.Core.AI.AiAgent.NormalizeAction(new("activate_profile", "game"));
        var adminDns = PCOptimizer.Core.AI.AiAgent.NormalizeAction(new("flush_dns"));
        var cautionKill = PCOptimizer.Core.AI.AiAgent.NormalizeAction(new("end_process", "123", "app"));
        var cautionUpgrade = PCOptimizer.Core.AI.AiAgent.NormalizeAction(new("upgrade_app", "7zip.7zip"));

        Assert.True(PCOptimizer.Core.AI.AiAgent.IsSafeForAutoExecution(safeClean));
        Assert.True(PCOptimizer.Core.AI.AiAgent.IsSafeForAutoExecution(reversibleProfile));
        Assert.False(PCOptimizer.Core.AI.AiAgent.IsSafeForAutoExecution(adminDns));
        Assert.False(PCOptimizer.Core.AI.AiAgent.IsSafeForAutoExecution(cautionKill));
        Assert.False(PCOptimizer.Core.AI.AiAgent.IsSafeForAutoExecution(cautionUpgrade));

        Assert.Equal(10, PCOptimizer.Core.AI.AiAgent.ReadOnlyTools.Count);
        Assert.Equal(14, PCOptimizer.Core.AI.AiAgent.ActionTools.Count);
    }

    [Fact]
    public void AgentSessionStorePersistsRedactsAndTrims()
    {
        string dir = Directory.CreateTempSubdirectory("pcopt-sessions-").FullName;
        try
        {
            var store = new PCOptimizer.Core.AI.AgentSessionStore(Path.Combine(dir, "agent-sessions.json"));
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            for (int i = 0; i < 25; i++)
            {
                store.Upsert(new PCOptimizer.Core.AI.SavedAgentSession(
                    $"s{i}", $"Session {i}", DateTimeOffset.Now,
                    [new PCOptimizer.Core.AI.SavedAgentMessage(true, "10:00", $"Checked {profile}\\Downloads")]));
            }
            var loaded = store.LoadAll();
            Assert.Equal(20, loaded.Count);
            Assert.Equal("s24", loaded[0].Id);
            Assert.Contains("%USERPROFILE%", loaded[0].Messages[0].Text);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void ParsesOpenAiCompatibleChatResponseAndValidatesUrl()
    {
        Assert.True(PCOptimizer.Core.AI.AiAgent.IsValidOpenAiBaseUrl("http://localhost:1234/v1", out _));
        Assert.True(PCOptimizer.Core.AI.AiAgent.IsValidOpenAiBaseUrl("https://api.openai.com/v1", out _));
        Assert.False(PCOptimizer.Core.AI.AiAgent.IsValidOpenAiBaseUrl("ftp://bad.host", out _));

        var parsed = PCOptimizer.Core.AI.AiAgent.ParseOpenAi("{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"{\\\"reply\\\":\\\"ok\\\"}\"}}]}");
        Assert.Equal("{\"reply\":\"ok\"}", parsed?.Choices?[0].Message?.Content);
    }

    [Fact]
    public void MarkdownParserHandlesBoldHeadingsListsCodeBlocksTablesAndInlines()
    {
        const string md = """
            **1. Overall Summary**
            Your PC is healthy with `58%` RAM used.

            **2. Top Priority Fixes**
            1. **Restart your computer:** Save work and reboot.
            2. **Enable Secure Boot:** Open *BIOS/UEFI*.
              - Sub-item with ~~old~~ and [Docs](https://learn.microsoft.com)

            > Keep Defender enabled.

            | Metric | Value |
            | --- | --- |
            | CPU | 3% |

            ```powershell
            ipconfig /flushdns
            ```
            """;

        var blocks = PCOptimizer.Core.AI.MarkdownParser.Parse(md);
        Assert.Contains(blocks, b => b.Kind == PCOptimizer.Core.AI.MdBlockKind.Heading && b.RawText == "1. Overall Summary");
        Assert.Contains(blocks, b => b.Kind == PCOptimizer.Core.AI.MdBlockKind.Heading && b.RawText == "2. Top Priority Fixes");
        Assert.Contains(blocks, b => b.Kind == PCOptimizer.Core.AI.MdBlockKind.NumberedItem && b.Marker == "1"
            && b.Inlines!.Any(i => i.Kind == PCOptimizer.Core.AI.MdInlineKind.Bold && i.Text == "Restart your computer:"));
        Assert.Contains(blocks, b => b.Kind == PCOptimizer.Core.AI.MdBlockKind.BulletItem && b.Level == 1
            && b.Inlines!.Any(i => i.Kind == PCOptimizer.Core.AI.MdInlineKind.Link && i.Url == "https://learn.microsoft.com"));
        Assert.Contains(blocks, b => b.Kind == PCOptimizer.Core.AI.MdBlockKind.Blockquote);
        Assert.Contains(blocks, b => b.Kind == PCOptimizer.Core.AI.MdBlockKind.Table && b.TableRows!.Count == 2);
        Assert.Contains(blocks, b => b.Kind == PCOptimizer.Core.AI.MdBlockKind.CodeBlock && b.Marker == "powershell");
    }
}
