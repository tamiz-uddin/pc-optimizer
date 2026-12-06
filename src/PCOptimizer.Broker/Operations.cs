using System.ServiceProcess;
using Microsoft.Win32;
using PCOptimizer.Core;
using PCOptimizer.Core.Broker;
using PCOptimizer.Core.Cleaning;
using PCOptimizer.Core.Diagnostics;
using PCOptimizer.Core.Health;
using PCOptimizer.Core.Journal;
using PCOptimizer.Core.Startup;

namespace PCOptimizer.Broker;

/// <summary>Handlers for broker operations. Every path and command here is fixed.</summary>
internal static class Operations
{
    private static string WindowsDir => Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    public static BrokerResponse FlushDns()
    {
        var r = Tools.Run(Tools.System32("ipconfig.exe"), ["/flushdns"], TimeSpan.FromSeconds(15));
        return r.Ok ? new(true, "DNS cache flushed.") : new(false, "Could not flush the DNS cache.");
    }

    public static BrokerResponse CleanWindowsTemp() =>
        Cleaned("Windows temporary files", FolderCleaner.EmptyFolder(Path.Combine(WindowsDir, "Temp")));

    private const string RestorePointScript = """
        $w = $null
        try {
            Checkpoint-Computer -Description 'PC Optimizer' -RestorePointType MODIFY_SETTINGS -WarningVariable w -WarningAction SilentlyContinue -ErrorAction Stop
            if ($w) { 'SKIPPED' } else { 'CREATED' }
        } catch { 'FAILED' }
        """;

    public static BrokerResponse CreateRestorePoint()
    {
        var r = Tools.PowerShell(RestorePointScript, TimeSpan.FromMinutes(5));
        string output = r.Output.Trim();
        return output switch
        {
            _ when output.EndsWith("CREATED") => new(true, "Restore point created."),
            _ when output.EndsWith("SKIPPED") => new(true, "Windows skipped the restore point because one was made in the last 24 hours."),
            _ => new(false, "Could not create a restore point. System Protection may be off for the system drive."),
        };
    }

    public static BrokerResponse SetStartupItem(string? id, bool enable, ChangeJournal journal)
    {
        if (id is null) return new(false, "No item given.");
        // Resolve the ID against a fresh scan made by the broker itself.
        var item = StartupManager.ScanMachine().FirstOrDefault(i => i.Id == id);
        if (item is null) return new(false, "That startup item changed or no longer exists. Refresh the list.");
        var (ok, message) = StartupManager.SetEnabled(item, enable, journal);
        return new(ok, message);
    }

    public static BrokerResponse ReadBootPerformance()
    {
        var (boots, slow) = StartupManager.ReadBootPerformance();
        return new(true, $"{boots.Count} boots read.") { Boots = boots, Degradations = slow };
    }

    public static BrokerResponse MeasureSystemTargets()
    {
        var sizes = CleanupCatalog.Build()
            .Where(t => t.RequiresElevation)
            .Select(t => new SizeEntry(t.Id, t.DisplayName,
                t.Paths.Sum(FolderCleaner.MeasureBytes) + (t.Id == "error-reports" ? MemoryDumpSize() : 0),
                t.Paths.Count == 0 || t.Paths.Any(Directory.Exists)))
            .ToList();
        return new(true, "Measured.") { Sizes = sizes };
    }

    public static BrokerResponse CleanWindowsUpdate()
    {
        using var wu = new ServiceController("wuauserv");
        bool wasRunning = false;
        try
        {
            wasRunning = wu.Status == ServiceControllerStatus.Running;
            if (wasRunning)
            {
                wu.Stop();
                wu.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(60));
            }
            return Cleaned("Windows Update downloads", FolderCleaner.EmptyFolder(Path.Combine(WindowsDir, "SoftwareDistribution", "Download")));
        }
        catch (System.ServiceProcess.TimeoutException) { return new(false, "Windows Update did not stop in time. Try again later."); }
        finally
        {
            if (wasRunning) try { wu.Start(); } catch (InvalidOperationException) { }
        }
    }

    public static BrokerResponse CleanDeliveryOptimisation()
    {
        string cache = Path.Combine(WindowsDir, "ServiceProfiles", "NetworkService", "AppData", "Local", "Microsoft", "Windows", "DeliveryOptimization", "Cache");
        long before = FolderCleaner.MeasureBytes(cache);
        var r = Tools.PowerShell("Delete-DeliveryOptimizationCache -Force -ErrorAction Stop", TimeSpan.FromMinutes(5));
        long freed = Math.Max(0, before - FolderCleaner.MeasureBytes(cache));
        return r.Ok ? new(true, $"Delivery Optimisation cache: {ByteSize.Format(freed)} freed.", freed) : new(false, "Windows did not clear the Delivery Optimisation cache.");
    }

    public static BrokerResponse CleanErrorReports()
    {
        string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var result = FolderCleaner.EmptyFolder(Path.Combine(programData, "Microsoft", "Windows", "WER", "ReportArchive"))
            + FolderCleaner.EmptyFolder(Path.Combine(programData, "Microsoft", "Windows", "WER", "ReportQueue"))
            + FolderCleaner.EmptyFolder(Path.Combine(WindowsDir, "Minidump"));

        var dump = new FileInfo(Path.Combine(WindowsDir, "MEMORY.DMP"));
        if (dump.Exists && !dump.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            try { long len = dump.Length; dump.Delete(); result += new CleanResult(len, 1, 0); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { result += new CleanResult(0, 0, 1); }
        }
        return Cleaned("Error reports and memory dumps", result);
    }

    private static long MemoryDumpSize()
    {
        var dump = new FileInfo(Path.Combine(WindowsDir, "MEMORY.DMP"));
        return dump.Exists && !dump.Attributes.HasFlag(FileAttributes.ReparsePoint) ? dump.Length : 0;
    }

    /// <summary>
    /// Windows.old files are owned by TrustedInstaller, so they are removed through Disk Cleanup's
    /// own "Previous Installations" handler (cleanmgr /sagerun with a private slot), not by hand.
    /// </summary>
    public static BrokerResponse RemoveWindowsOld()
    {
        string root = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        string old = Path.Combine(root, "Windows.old");
        if (!Directory.Exists(old)) return new(true, "There is no previous Windows installation to remove.");
        long before = FolderCleaner.MeasureBytes(old);

        const string handler = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches\Previous Installations";
        const string flag = "StateFlags0420";
        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = hklm.OpenSubKey(handler, writable: true);
        if (key is null) return new(false, "Disk Cleanup's previous-installation handler is not available.");
        key.SetValue(flag, 2, RegistryValueKind.DWord);
        try
        {
            var r = Tools.Run(Tools.System32("cleanmgr.exe"), ["/sagerun:420"], TimeSpan.FromMinutes(60));
            long after = Directory.Exists(old) ? FolderCleaner.MeasureBytes(old) : 0;
            long freed = Math.Max(0, before - after);
            return !r.TimedOut && after < before
                ? new(true, $"Previous Windows installation: {ByteSize.Format(freed)} freed.", freed)
                : new(false, "Disk Cleanup did not remove Windows.old.");
        }
        finally { key.DeleteValue(flag, throwOnMissingValue: false); }
    }

    public static BrokerResponse ComponentStoreCleanup()
    {
        var r = Tools.Run(Tools.System32("dism.exe"), ["/Online", "/Cleanup-Image", "/StartComponentCleanup", "/NoRestart"], TimeSpan.FromMinutes(60));
        return r.Ok ? new(true, "Component store cleaned up.") : new(false, r.TimedOut ? "DISM took too long and was stopped." : $"DISM reported an error ({r.ExitCode}).");
    }

    public static BrokerResponse ReadMachineHealth()
    {
        var r = Tools.PowerShell(HealthChecker.MachineScript, TimeSpan.FromMinutes(2));
        var health = r.Ok ? HealthChecker.ParseMachine(r.Output) : null;
        return health is null ? new(false, "Could not read disk and security details.") : new(true, "ok") { Health = health };
    }

    private static BrokerResponse Cleaned(string what, CleanResult result)
    {
        string skipped = result.Failures > 0 ? $", {result.Failures} in use and skipped" : "";
        return new(true, $"{what}: {ByteSize.Format(result.BytesFreed)} freed ({result.FilesDeleted} files{skipped}).", result.BytesFreed);
    }
}
