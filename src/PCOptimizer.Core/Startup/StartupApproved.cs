namespace PCOptimizer.Core.Startup;

/// <summary>
/// The Explorer "StartupApproved" values Task Manager uses to switch startup entries off
/// without removing them. Value layout: 12 bytes; byte 0 has bit 0 set when disabled
/// (0x02 or 0x06 enabled, 0x03 or 0x07 disabled); bytes 4–11 hold a FILETIME of the change.
/// A missing value means enabled.
/// </summary>
public static class StartupApproved
{
    public const string BasePath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";

    public static string KeyFor(StartupSource source) => source switch
    {
        StartupSource.RunUser or StartupSource.RunMachine => BasePath + @"\Run",
        StartupSource.RunMachine32 => BasePath + @"\Run32",
        StartupSource.StartupFolderUser or StartupSource.StartupFolderCommon => BasePath + @"\StartupFolder",
        _ => throw new ArgumentOutOfRangeException(nameof(source)),
    };

    public static bool IsMachineHive(StartupSource source) =>
        source is StartupSource.RunMachine or StartupSource.RunMachine32 or StartupSource.StartupFolderCommon;

    public static bool IsEnabled(byte[]? value) => value is null || value.Length == 0 || (value[0] & 1) == 0;

    public static byte[] Encode(bool enabled, DateTime utcNow)
    {
        var bytes = new byte[12];
        bytes[0] = enabled ? (byte)0x02 : (byte)0x03;
        if (!enabled) BitConverter.TryWriteBytes(bytes.AsSpan(4), utcNow.ToFileTimeUtc());
        return bytes;
    }

    /// <summary>Defence in depth for undo: only keys under StartupApproved may be written.</summary>
    public static bool IsAllowedKey(string? keyPath) =>
        keyPath is not null
        && keyPath.StartsWith(BasePath + "\\", StringComparison.OrdinalIgnoreCase)
        && !keyPath.Contains("..", StringComparison.Ordinal);
}
