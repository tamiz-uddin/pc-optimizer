using System.Diagnostics.Eventing.Reader;
using System.Text.Json;
using Microsoft.Win32;
using PCOptimizer.Core.Diagnostics;
using PCOptimizer.Core.Monitoring;
using PCOptimizer.Core.Performance;
using PCOptimizer.Core.Settings;

namespace PCOptimizer.Core.Health;

/// <summary>
/// Builds plain-English findings. There is deliberately no overall score: each finding says
/// what was measured and what to do about it.
/// </summary>
public static class HealthChecker
{
    public static List<HealthFinding> CheckBasics()
    {
        var findings = new List<HealthFinding>();
        CheckDrives(findings);
        CheckPendingRestart(findings);
        CheckMemory(findings);
        CheckUptime(findings);
        CheckPowerPlan(findings);
        CheckCrashes(findings);
        return findings;
    }

    // ---------- Drives ----------

    private static void CheckDrives(List<HealthFinding> f)
    {
        foreach (var d in SystemMonitor.ReadDrives())
        {
            double freePct = d.TotalBytes == 0 ? 100 : d.FreeBytes * 100.0 / d.TotalBytes;
            var sev = freePct < 5 ? Severity.Critical : freePct < 10 ? Severity.Warning : Severity.Good;
            f.Add(new HealthFinding("Storage", sev, $"Drive {d.Name} is {100 - freePct:0}% full",
                $"{ByteSize.Format(d.FreeBytes)} free of {ByteSize.Format(d.TotalBytes)}." +
                (sev == Severity.Good ? "" : " Windows slows down and updates can fail when a drive is nearly full."),
                sev == Severity.Good ? null : "Open Cleaner", sev == Severity.Good ? null : "cleaner"));
        }
    }

    // ---------- Pending restart ----------

    public static bool RestartPending()
    {
        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var cbs = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
        using var wu = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
        using var sm = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager");
        bool pendingRename = sm?.GetValue("PendingFileRenameOperations") is string[] ops && ops.Any(s => !string.IsNullOrWhiteSpace(s));
        return cbs is not null || wu is not null || pendingRename;
    }

    private static void CheckPendingRestart(List<HealthFinding> f)
    {
        if (RestartPending())
            f.Add(new HealthFinding("Updates", Severity.Warning, "A restart is waiting",
                "Windows has installed updates that finish when you restart.", "Open Windows Update", "ms-settings:windowsupdate"));
        else
            f.Add(new HealthFinding("Updates", Severity.Good, "No restart pending", "No updates are waiting for a restart."));
    }

    // ---------- Memory ----------

    private static void CheckMemory(List<HealthFinding> f)
    {
        var mem = SystemMonitor.Memory();
        var (limit, available) = SystemMonitor.ReadCommit();
        double commitPct = limit == 0 ? 0 : (limit - available) * 100.0 / limit;
        var sev = commitPct > 90 ? Severity.Critical : commitPct > 80 || mem.UsedPercent > 90 ? Severity.Warning : Severity.Good;
        f.Add(new HealthFinding("Memory", sev, $"Memory {mem.UsedPercent:0}% in use",
            $"{ByteSize.Format((long)mem.UsedBytes)} of {ByteSize.Format((long)mem.TotalBytes)} RAM used. " +
            $"Programs have reserved {commitPct:0}% of RAM plus page file." +
            (sev == Severity.Good ? "" : " When this stays high Windows swaps to disk and everything slows down. Close heavy apps or add RAM."),
            sev == Severity.Good ? null : "Open Processes", sev == Severity.Good ? null : "processes"));
    }

    // ---------- Uptime ----------

    private static void CheckUptime(List<HealthFinding> f)
    {
        var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
        if (up.TotalDays >= 14)
            f.Add(new HealthFinding("System", Severity.Info, $"Running for {up.TotalDays:0} days without a restart",
                "Note: Fast Startup means a shutdown is not a full restart. Restarting clears leaked memory and finishes updates."));
    }

    // ---------- Power ----------

    private static void CheckPowerPlan(List<HealthFinding> f)
    {
        var active = PowerPlanManager.GetActive();
        if (active == PowerPlans.PowerSaver && PowerStatus.OnMains())
            f.Add(new HealthFinding("Power", Severity.Info, "Power saver plan while plugged in",
                "Power saver limits CPU speed. Switch to Balanced for better performance on mains power.", "Open Performance", "performance"));
    }

    // ---------- Crashes ----------

    private static void CheckCrashes(List<HealthFinding> f)
    {
        int appCrashes = CountEvents("Application", "*[System[(EventID=1000 or EventID=1002) and TimeCreated[timediff(@SystemTime) <= 604800000]]]");
        int unexpected = CountEvents("System", "*[System[(EventID=41 or EventID=1001 or EventID=6008) and TimeCreated[timediff(@SystemTime) <= 604800000]]]");

        if (unexpected > 0)
            f.Add(new HealthFinding("Stability", Severity.Warning, $"{unexpected} unexpected shutdown or crash event(s) this week",
                "Windows recorded power loss, a blue screen or an unexpected restart. Check Reliability Monitor for details.",
                "Open Reliability Monitor", "perfmon /rel"));
        if (appCrashes > 0)
            f.Add(new HealthFinding("Stability", appCrashes > 10 ? Severity.Warning : Severity.Info, $"{appCrashes} app crash(es) or hang(s) this week",
                "Apps stopped working or stopped responding. Reliability Monitor lists which ones.", "Open Reliability Monitor", "perfmon /rel"));
        if (unexpected == 0 && appCrashes == 0)
            f.Add(new HealthFinding("Stability", Severity.Good, "No crashes this week", "No app crashes, hangs or unexpected shutdowns in the last 7 days."));
    }

    private static int CountEvents(string log, string xpath)
    {
        try
        {
            using var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName, xpath));
            int count = 0;
            for (var r = reader.ReadEvent(); r is not null && count < 1000; r = reader.ReadEvent()) { r.Dispose(); count++; }
            return count;
        }
        catch (Exception e) when (e is EventLogException or UnauthorizedAccessException) { return 0; }
    }

    // ---------- Security (user level) ----------

    private const string SecurityScript = """
        $d = $null; try { $d = Get-MpComputerStatus -ErrorAction Stop } catch {}
        $fw = $null; try { $fw = @(Get-NetFirewallProfile -ErrorAction Stop | Where-Object { -not $_.Enabled }).Count -eq 0 } catch {}
        ConvertTo-Json -Compress -InputObject ([pscustomobject]@{
            DefenderRealtime = $(if ($d) { [bool]$d.RealTimeProtectionEnabled } else { $null })
            DefenderSignatureAgeDays = $(if ($d) { [int]$d.AntivirusSignatureAge } else { $null })
            FirewallAllOn = $fw
        })
        """;

    public static UserSecurity ReadUserSecurity()
    {
        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);

        // Fast native registry + service checks (<1 ms, avoids spawning powershell.exe).
        bool? firewall = ReadFirewallAllOn(hklm);
        bool? defender = ReadDefenderRealtime(hklm);
        int? sigAge = ReadDefenderSignatureAgeDays(hklm);

        // Fallback to PowerShell only if native checks couldn't read Defender/Firewall at all.
        if (defender is null && firewall is null)
        {
            var r = Tools.PowerShell(SecurityScript, TimeSpan.FromSeconds(30));
            if (r.Ok)
            {
                try
                {
                    var s = JsonSerializer.Deserialize(r.Output.Trim(), CoreJsonContext.Default.UserSecurity);
                    defender ??= s?.DefenderRealtime;
                    sigAge ??= s?.DefenderSignatureAgeDays;
                    firewall ??= s?.FirewallAllOn;
                }
                catch (JsonException) { }
            }
        }

        bool? secureBoot = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State")?.GetValue("UEFISecureBootEnabled") is int sb ? sb == 1 : null;
        bool smb1 = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\mrxsmb10") is not null;
        bool? uac = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System")?.GetValue("EnableLUA") is int lua ? lua == 1 : null;
        bool auDisabled = hklm.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU")?.GetValue("NoAutoUpdate") is int nau && nau == 1;

        return new UserSecurity(defender, sigAge, firewall, secureBoot, smb1, uac, auDisabled);
    }

    private static bool? ReadFirewallAllOn(RegistryKey hklm)
    {
        string[] profiles = ["DomainProfile", "StandardProfile", "PublicProfile"];
        int read = 0;
        foreach (string profile in profiles)
        {
            using var key = hklm.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\{profile}");
            if (key?.GetValue("EnableFirewall") is int enabled)
            {
                read++;
                if (enabled == 0) return false;
            }
        }
        return read == profiles.Length ? true : null;
    }

    private static bool? ReadDefenderRealtime(RegistryKey hklm)
    {
        try
        {
            using var svc = new System.ServiceProcess.ServiceController("WinDefend");
            if (svc.Status != System.ServiceProcess.ServiceControllerStatus.Running) return false;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }

        bool disabledDirect = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows Defender\Real-Time Protection")?.GetValue("DisableRealtimeMonitoring") is int d1 && d1 == 1;
        bool disabledPolicy = hklm.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows Defender\Real-Time Protection")?.GetValue("DisableRealtimeMonitoring") is int d2 && d2 == 1;
        bool disabledAv = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows Defender")?.GetValue("DisableAntiSpyware") is int d3 && d3 == 1;
        return !(disabledDirect || disabledPolicy || disabledAv);
    }

    internal static int? ParseFileTimeAgeDays(byte[]? raw, DateTime utcNow)
    {
        if (raw is null || raw.Length != 8) return null;
        long ft = BitConverter.ToInt64(raw, 0);
        if (ft <= 0) return null;
        try
        {
            var updated = DateTime.FromFileTimeUtc(ft);
            return (int)Math.Max(0, (utcNow - updated).TotalDays);
        }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    private static int? ReadDefenderSignatureAgeDays(RegistryKey hklm)
    {
        using var key = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows Defender\Signature Updates");
        return ParseFileTimeAgeDays(key?.GetValue("SignaturesLastUpdated") as byte[], DateTime.UtcNow);
    }

    public static List<HealthFinding> SecurityFindings(UserSecurity s, MachineSecurity? m)
    {
        var f = new List<HealthFinding>();
        void Add(bool? good, string okTitle, string badTitle, string detail, string settings, Severity badSeverity = Severity.Warning)
        {
            if (good is null) f.Add(new HealthFinding("Security", Severity.Info, okTitle + " (not checked)", "This couldn't be read on this PC."));
            else if (good.Value) f.Add(new HealthFinding("Security", Severity.Good, okTitle, ""));
            else f.Add(new HealthFinding("Security", badSeverity, badTitle, detail, "Open settings", settings));
        }

        Add(s.DefenderRealtime, "Microsoft Defender real-time protection is on", "Microsoft Defender real-time protection is off",
            "If you use another antivirus this is expected. Otherwise turn it on.", "windowsdefender:", Severity.Critical);
        if (s.DefenderSignatureAgeDays is > 7)
            f.Add(new HealthFinding("Security", Severity.Warning, $"Defender definitions are {s.DefenderSignatureAgeDays} days old", "Run Windows Update to refresh them.", "Open Windows Update", "ms-settings:windowsupdate"));
        Add(s.FirewallAllOn, "Windows Firewall is on for all networks", "Windows Firewall is off for at least one network",
            "Turn the firewall on unless another firewall replaces it.", "windowsdefender://network");
        Add(m?.SecureBoot ?? s.SecureBoot, "Secure Boot is on", "Secure Boot is off", "Turn Secure Boot on in the PC's firmware (UEFI) settings. Windows can't change it.", "ms-settings:windowsdefender");
        Add(s.Smb1ClientInstalled is null ? null : !s.Smb1ClientInstalled, "SMBv1 is not installed", "The outdated SMBv1 file-sharing protocol is installed",
            "SMBv1 is insecure. Remove it under Windows Features unless an old device needs it.", "ms-settings:optionalfeatures");
        Add(s.UacEnabled, "User Account Control is on", "User Account Control is off", "UAC stops apps making system changes without asking.", "ms-settings:");
        if (s.AutoUpdatesDisabledByPolicy == true)
            f.Add(new HealthFinding("Security", Severity.Warning, "Automatic updates are turned off by policy", "A group policy blocks automatic Windows updates.", "Open Windows Update", "ms-settings:windowsupdate"));
        if (m is not null)
        {
            Add(m.BitLockerOnSystemDrive, "The system drive is encrypted (BitLocker)", "The system drive is not encrypted",
                "Without encryption anyone with the laptop can read your files. Device encryption or BitLocker fixes this.", "ms-settings:deviceencryption", Severity.Info);
            Add(m.TpmPresent == true ? m.TpmReady : m.TpmPresent, "TPM is present and ready", "TPM is missing or not ready",
                "Windows 11 needs TPM 2.0, and BitLocker and Windows Hello use it.", "tpm.msc", Severity.Info);
        }
        return f;
    }

    public static List<HealthFinding> MachineFindings(MachineHealth h)
    {
        var f = new List<HealthFinding>();
        foreach (var d in h.Disks)
        {
            var problems = new List<string>();
            if (!d.HealthStatus.Equals("Healthy", StringComparison.OrdinalIgnoreCase)) problems.Add($"Windows reports its health as {d.HealthStatus}.");
            if (d.WearPercent is >= 80) problems.Add($"It has used {d.WearPercent}% of its rated write endurance.");
            if (d.TemperatureC is >= 65) problems.Add($"It is running hot ({d.TemperatureC} °C).");
            if (d.ReadErrors is > 0) problems.Add($"{d.ReadErrors} read errors recorded.");
            string detail = $"{d.MediaType}, {ByteSize.Format(d.SizeBytes)}" +
                (d.WearPercent is int w ? $", wear {w}%" : "") + (d.TemperatureC is int t ? $", {t} °C" : "") + ".";
            f.Add(problems.Count == 0
                ? new HealthFinding("Disks", Severity.Good, $"{d.Name} is healthy", detail)
                : new HealthFinding("Disks", d.HealthStatus.Equals("Healthy", StringComparison.OrdinalIgnoreCase) ? Severity.Warning : Severity.Critical,
                    $"{d.Name} needs attention", detail + " " + string.Join(" ", problems) + " Back up important files."));
        }
        if (h.Battery is { DesignCapacity: > 0 } b)
        {
            double pct = b.FullChargeCapacity * 100.0 / b.DesignCapacity;
            f.Add(new HealthFinding("Battery", pct < 60 ? Severity.Warning : Severity.Good, $"Battery holds {pct:0}% of its original charge",
                pct < 60 ? "The battery has worn significantly; expect much shorter battery life." : "Normal wear for its age."));
        }
        return f;
    }

    /// <summary>Script run by the broker (admin only). Constant: no data is ever inserted into it.</summary>
    public const string MachineScript = """
        $disks = @(Get-PhysicalDisk -ErrorAction SilentlyContinue | ForEach-Object {
            $r = $null; try { $r = $_ | Get-StorageReliabilityCounter -ErrorAction Stop } catch {}
            [pscustomobject]@{
                Name = [string]$_.FriendlyName; MediaType = [string]$_.MediaType; HealthStatus = [string]$_.HealthStatus; SizeBytes = [long]$_.Size
                WearPercent = $(if ($r -and $r.Wear -ne $null) { [int]$r.Wear } else { $null })
                TemperatureC = $(if ($r -and $r.Temperature) { [int]$r.Temperature } else { $null })
                ReadErrors = $(if ($r -and $r.ReadErrorsTotal -ne $null) { [long]$r.ReadErrorsTotal } else { $null })
            } })
        $bl = $null; try { $v = Get-BitLockerVolume -MountPoint $env:SystemDrive -ErrorAction Stop; $bl = ([string]$v.ProtectionStatus -eq 'On') } catch {}
        $tpm = $null; try { $tpm = Get-Tpm -ErrorAction Stop } catch {}
        $sb = $null; try { $sb = [bool](Confirm-SecureBootUEFI -ErrorAction Stop) } catch {}
        $bat = $null
        try {
            $s = Get-CimInstance -Namespace root\wmi -ClassName BatteryStaticData -ErrorAction Stop | Select-Object -First 1
            $c = Get-CimInstance -Namespace root\wmi -ClassName BatteryFullChargedCapacity -ErrorAction Stop | Select-Object -First 1
            if ($s -and $c) { $bat = [pscustomobject]@{ DesignCapacity = [long]$s.DesignedCapacity; FullChargeCapacity = [long]$c.FullChargedCapacity } }
        } catch {}
        ConvertTo-Json -Compress -Depth 4 -InputObject ([pscustomobject]@{
            Disks = $disks
            Security = [pscustomobject]@{ BitLockerOnSystemDrive = $bl; TpmPresent = $(if ($tpm) { [bool]$tpm.TpmPresent } else { $null }); TpmReady = $(if ($tpm) { [bool]$tpm.TpmReady } else { $null }); SecureBoot = $sb }
            Battery = $bat
        })
        """;

    public static MachineHealth? ParseMachine(string json)
    {
        try { return JsonSerializer.Deserialize(json.Trim(), CoreJsonContext.Default.MachineHealth); }
        catch (JsonException) { return null; }
    }
}
