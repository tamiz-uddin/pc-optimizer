using System.Text;
using PCOptimizer.Core;
using PCOptimizer.Core.Broker;
using PCOptimizer.Core.Cleaning;
using PCOptimizer.Core.Monitoring;

namespace PCOptimizer.Tests;

public class CpuUsageCalculatorTests
{
    [Fact]
    public void FirstSampleIsZero() => Assert.Equal(0, new CpuUsageCalculator().Next(new CpuTimes(100, 200, 100)));

    [Fact]
    public void ComputesBusyShareOfTotal()
    {
        // Kernel 600 (which includes the 250 idle) + user 400 = 1000 ticks; 750 busy → 75 %.
        var before = new CpuTimes(Idle: 0, Kernel: 0, User: 0);
        var after = new CpuTimes(Idle: 250, Kernel: 600, User: 400);
        Assert.Equal(75.0, CpuUsageCalculator.Compute(before, after));
    }

    [Fact]
    public void CounterGoingBackwardsReturnsZero() =>
        Assert.Equal(0, CpuUsageCalculator.Compute(new CpuTimes(500, 500, 500), new CpuTimes(100, 600, 600)));
}

public class ByteSizeTests
{
    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1023, "1023 B")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(5L * 1024 * 1024 * 1024, "5.0 GB")]
    public void Formats(long bytes, string expected) => Assert.Equal(expected, ByteSize.Format(bytes));
}

public class BrokerProtocolTests
{
    [Fact]
    public void RoundTripsRequest()
    {
        var bytes = BrokerProtocol.Encode(new BrokerRequest(BrokerOperation.FlushDns));
        Assert.Equal((byte)'\n', bytes[^1]);
        Assert.Equal(BrokerOperation.FlushDns, BrokerProtocol.DecodeRequest(bytes.AsSpan(0, bytes.Length - 1))!.Operation);
    }

    [Theory]
    [InlineData("{\"Operation\":\"DeleteEverything\"}")]
    [InlineData("{\"Operation\":99}")]
    [InlineData("not json")]
    [InlineData("")]
    public void RejectsUnknownOrMalformed(string json) =>
        Assert.Null(BrokerProtocol.DecodeRequest(Encoding.UTF8.GetBytes(json)));

    [Fact]
    public async Task ReadMessageRejectsOversizedInput()
    {
        using var stream = new MemoryStream(new byte[BrokerProtocol.MaxMessageBytes + 10]);
        Assert.Null(await BrokerProtocol.ReadMessageAsync(stream, CancellationToken.None));
    }
}

public sealed class FolderCleanerTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("pcopt-test-").FullName;

    [Fact]
    public void MeasuresAndEmptiesButKeepsRoot()
    {
        File.WriteAllBytes(Path.Combine(_root, "a.bin"), new byte[100]);
        var sub = Directory.CreateDirectory(Path.Combine(_root, "sub")).FullName;
        File.WriteAllBytes(Path.Combine(sub, "b.bin"), new byte[50]);

        Assert.Equal(150, FolderCleaner.MeasureBytes(_root));

        var result = FolderCleaner.EmptyFolder(_root);

        Assert.Equal(150, result.BytesFreed);
        Assert.Equal(2, result.FilesDeleted);
        Assert.True(Directory.Exists(_root));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_root));
    }

    [Fact]
    public void MissingFolderIsNoOp() =>
        Assert.Equal(CleanResult.Empty, FolderCleaner.EmptyFolder(Path.Combine(_root, "missing")));

    [Fact]
    public void DeletesJunctionButNotItsTarget()
    {
        var outside = Directory.CreateTempSubdirectory("pcopt-outside-").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(outside, "keep.bin"), new byte[10]);
            var link = Path.Combine(_root, "link");
            Directory.CreateSymbolicLink(link, outside); // needs Developer Mode or admin
            FolderCleaner.EmptyFolder(_root);
            Assert.True(File.Exists(Path.Combine(outside, "keep.bin")));
            Assert.False(Directory.Exists(link));
        }
        catch (IOException) { /* symlinks not permitted on this machine; skip */ }
        catch (UnauthorizedAccessException) { }
        finally { Directory.Delete(outside, recursive: true); }
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}

public sealed class CleanupCatalogTests : IDisposable
{
    private readonly string _local = Directory.CreateTempSubdirectory("pcopt-local-").FullName;

    [Fact]
    public void FindsEveryChromiumProfileWithPreferences()
    {
        var userData = Path.Combine(_local, "Google", "Chrome", "User Data");
        foreach (var profile in new[] { "Default", "Profile 2" })
        {
            Directory.CreateDirectory(Path.Combine(userData, profile));
            File.WriteAllText(Path.Combine(userData, profile, "Preferences"), "{}");
        }
        Directory.CreateDirectory(Path.Combine(userData, "Crashpad")); // not a profile

        var paths = CleanupCatalog.BrowserCachePaths(_local);

        Assert.Equal(6, paths.Count);
        Assert.Contains(Path.Combine(userData, "Profile 2", "Code Cache"), paths);
        Assert.DoesNotContain(paths, p => p.Contains("Crashpad"));
    }

    [Fact]
    public void EveryElevatedTargetHasABrokerOperationAndNoUserTargetDoes()
    {
        var targets = CleanupCatalog.Build(_local, @"C:\Windows", @"C:\Users\x\AppData\Local\Temp\");
        Assert.All(targets.Where(t => t.RequiresElevation), t => Assert.NotNull(t.Operation));
        Assert.All(targets.Where(t => !t.RequiresElevation), t => Assert.Null(t.Operation));
        Assert.Contains(targets, t => t.Id == CleanupCatalog.WindowsTempId && t.RequiresElevation);
    }

    [Fact]
    public void DeveloperCachesAreNeverSelectedByDefault()
    {
        var targets = CleanupCatalog.Build(_local, @"C:\Windows", @"C:\Temp\");
        Assert.All(targets.Where(t => t.Category == "Developer"), t => Assert.False(t.SelectedByDefault));
    }

    public void Dispose() => Directory.Delete(_local, recursive: true);
}
