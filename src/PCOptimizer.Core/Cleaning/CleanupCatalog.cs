using PCOptimizer.Core.Broker;

namespace PCOptimizer.Core.Cleaning;

/// <param name="RequiresElevation">True when the paths are only writable by administrators;
/// these are cleaned by the broker through <paramref name="Operation"/>, everything else in-process as the user.</param>
public sealed record CleanupTarget(
    string Id,
    string DisplayName,
    string Description,
    IReadOnlyList<string> Paths,
    bool RequiresElevation,
    bool SelectedByDefault,
    string Category = "System",
    BrokerOperation? Operation = null,
    string? Warning = null);

/// <summary>Builds the list of cleanable locations for this machine.</summary>
public static class CleanupCatalog
{
    public const string UserTempId = "user-temp";
    public const string WindowsTempId = "windows-temp";
    public const string BrowserCacheId = "browser-cache";
    public const string ShaderCacheId = "shader-cache";
    public const string RecycleBinId = "recycle-bin";

    public static IReadOnlyList<CleanupTarget> Build() => Build(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        Path.GetTempPath(),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\");

    internal static IReadOnlyList<CleanupTarget> Build(string localAppData, string windowsDir, string userTemp,
        string? userProfile = null, string? programData = null, string? systemRoot = null)
    {
        userProfile ??= Path.GetDirectoryName(Path.GetDirectoryName(localAppData)) ?? localAppData;
        programData ??= @"C:\ProgramData";
        systemRoot ??= @"C:\";

        var list = new List<CleanupTarget>
        {
            // ---- System (user) ----
            new(UserTempId, "User temporary files", "Leftovers from installers and apps.",
                [userTemp], false, true),
            new(ShaderCacheId, "GPU shader caches", "Rebuilt automatically by games and drivers.",
                [Path.Combine(localAppData, "D3DSCache"), Path.Combine(localAppData, "NVIDIA", "DXCache"),
                 Path.Combine(localAppData, "AMD", "DxCache"), Path.Combine(localAppData, "Intel", "ShaderCache")],
                false, true),
            new("crash-dumps", "App crash dumps", "Memory dumps written when apps crash.",
                [Path.Combine(localAppData, "CrashDumps")], false, true),
            new(RecycleBinId, "Recycle Bin", "Empties the Recycle Bin on every drive. This can't be undone.",
                [], false, false, Warning: "Files in the Recycle Bin are deleted permanently."),

            // ---- Browsers ----
            new(BrowserCacheId, "Browser caches", "Chrome and Edge caches for every profile. Passwords, cookies and history are kept.",
                BrowserCachePaths(localAppData), false, false, "Browsers"),

            // ---- Developer caches ----
            new("dev-npm", "npm cache", "Packages are downloaded again when next needed.",
                [Path.Combine(localAppData, "npm-cache")], false, false, "Developer"),
            new("dev-yarn", "Yarn cache", "Packages are downloaded again when next needed.",
                [Path.Combine(localAppData, "Yarn", "Cache")], false, false, "Developer"),
            new("dev-pnpm", "pnpm store", "Packages are downloaded again when next needed.",
                [Path.Combine(localAppData, "pnpm", "store")], false, false, "Developer"),
            new("dev-nuget-http", "NuGet download caches", "HTTP and plugin caches only; installed packages are kept.",
                [Path.Combine(localAppData, "NuGet", "v3-cache"), Path.Combine(localAppData, "NuGet", "plugins-cache")], false, false, "Developer"),
            new("dev-nuget-packages", "NuGet global packages", "Every restored package. The next build downloads them again.",
                [Path.Combine(userProfile, ".nuget", "packages")], false, false, "Developer",
                Warning: "Close Visual Studio and running builds first."),
            new("dev-pip", "pip cache", "Python packages are downloaded again when next needed.",
                [Path.Combine(localAppData, "pip", "cache")], false, false, "Developer"),
            new("dev-gradle", "Gradle caches", "Dependencies and build caches. The next build downloads them again.",
                [Path.Combine(userProfile, ".gradle", "caches")], false, false, "Developer"),
            new("dev-maven", "Maven repository", "Downloaded dependencies. The next build downloads them again.",
                [Path.Combine(userProfile, ".m2", "repository")], false, false, "Developer"),
            new("dev-cargo", "Cargo registry cache", "Downloaded crate archives.",
                [Path.Combine(userProfile, ".cargo", "registry", "cache")], false, false, "Developer"),

            // ---- System (admin, through the broker) ----
            new(WindowsTempId, "Windows temporary files", "System-wide temp folder.",
                [Path.Combine(windowsDir, "Temp")], true, true, Operation: BrokerOperation.CleanWindowsTemp),
            new("windows-update", "Windows Update downloads", "Installed update files. Windows downloads again anything it still needs.",
                [Path.Combine(windowsDir, "SoftwareDistribution", "Download")], true, false, Operation: BrokerOperation.CleanWindowsUpdateCache),
            new("delivery-optimisation", "Delivery Optimisation cache", "Update files shared with other PCs.",
                [Path.Combine(windowsDir, "ServiceProfiles", "NetworkService", "AppData", "Local", "Microsoft", "Windows", "DeliveryOptimization", "Cache")],
                true, false, Operation: BrokerOperation.CleanDeliveryOptimisation),
            new("error-reports", "Windows error reports and memory dumps", "Crash reports and system memory dumps.",
                [Path.Combine(programData, "Microsoft", "Windows", "WER", "ReportArchive"), Path.Combine(programData, "Microsoft", "Windows", "WER", "ReportQueue"),
                 Path.Combine(windowsDir, "Minidump")],
                true, false, Operation: BrokerOperation.CleanSystemErrorReports),
            new("windows-old", "Previous Windows installation", "Windows.old from the last major update.",
                [Path.Combine(systemRoot, "Windows.old")], true, false, Operation: BrokerOperation.RemoveWindowsOld,
                Warning: "You will no longer be able to go back to the previous version of Windows."),
            new("component-store", "Windows component store", "Removes superseded system components (DISM). Can take several minutes.",
                [], true, false, Operation: BrokerOperation.ComponentStoreCleanup,
                Warning: "Installed updates can no longer be uninstalled afterwards."),
        };
        return list;
    }

    /// <summary>Cache folders of every Chromium profile (Default, Profile 1, ...) for Chrome and Edge.</summary>
    internal static IReadOnlyList<string> BrowserCachePaths(string localAppData)
    {
        string[] userDataRoots =
        [
            Path.Combine(localAppData, "Google", "Chrome", "User Data"),
            Path.Combine(localAppData, "Microsoft", "Edge", "User Data"),
            Path.Combine(localAppData, "BraveSoftware", "Brave-Browser", "User Data"),
        ];
        string[] cacheDirs = [Path.Combine("Cache", "Cache_Data"), "Code Cache", "GPUCache"];

        var paths = new List<string>();
        foreach (var root in userDataRoots)
        {
            if (!Directory.Exists(root)) continue;
            IEnumerable<string> profiles;
            try { profiles = Directory.EnumerateDirectories(root).ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }

            foreach (var profile in profiles)
            {
                // A Chromium profile folder always contains a Preferences file.
                if (!File.Exists(Path.Combine(profile, "Preferences"))) continue;
                paths.AddRange(cacheDirs.Select(c => Path.Combine(profile, c)));
            }
        }
        return paths;
    }
}
