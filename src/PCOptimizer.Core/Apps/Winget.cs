using PCOptimizer.Core.Diagnostics;

namespace PCOptimizer.Core.Apps;

public sealed record AppUpdate(string Name, string Id, string Version, string Available, string Source);

/// <summary>
/// Uses winget.exe with fixed arguments. Package IDs are validated before being passed and are
/// always separate arguments (no shell).
/// </summary>
public static class Winget
{
    public static string? Find()
    {
        string alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
        return File.Exists(alias) ? alias : null;
    }

    public static List<AppUpdate>? ListUpgrades()
    {
        string? exe = Find();
        if (exe is null) return null;
        var r = Tools.Run(exe, ["upgrade", "--include-unknown", "--disable-interactivity", "--accept-source-agreements"], TimeSpan.FromMinutes(2));
        return r.TimedOut ? null : ParseTable(r.Output);
    }

    /// <summary>Runs the upgrade; the caller must have shown the user that this accepts package agreements.</summary>
    public static ToolResult Upgrade(string id)
    {
        if (!IsValidId(id)) return new ToolResult(-1, "", "Invalid package ID.", false);
        string exe = Find() ?? throw new InvalidOperationException("winget is not installed.");
        return Tools.Run(exe, ["upgrade", "--id", id, "--exact", "--silent", "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity"], TimeSpan.FromMinutes(30));
    }

    public static bool IsValidId(string id) =>
        id.Length is > 0 and <= 128 && !id.Contains('…') && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or '+');

    /// <summary>
    /// Parses winget's text table. Column starts come from the header line (headers are localised,
    /// so positions are used, not names). Rows with truncated IDs are dropped.
    /// </summary>
    public static List<AppUpdate> ParseTable(string output)
    {
        var lines = output.Split('\n').Select(l => StripControl(l.TrimEnd('\r'))).ToList();
        int dash = lines.FindIndex(l => l.Length > 10 && l.Trim().All(c => c == '-'));
        if (dash < 1) return [];
        string header = lines[dash - 1];

        var starts = new List<int> { 0 };
        for (int i = 1; i < header.Length; i++)
            if (header[i] != ' ' && header[i - 1] == ' ') starts.Add(i);
        if (starts.Count < 4) return [];

        var result = new List<AppUpdate>();
        for (int i = dash + 1; i < lines.Count; i++)
        {
            string line = lines[i];
            if (line.Length < starts[^1] || string.IsNullOrWhiteSpace(line)) continue;
            string Col(int c) => (c + 1 < starts.Count ? line[starts[c]..Math.Min(line.Length, starts[c + 1])] : line[starts[c]..]).Trim();
            string name = Col(0), id = Col(1), version = Col(2), available = Col(3);
            string source = starts.Count > 4 ? Col(4) : "";
            if (!IsValidId(id) || string.IsNullOrEmpty(available)) continue;
            result.Add(new AppUpdate(name, id, version, available, source));
        }
        return result;
    }

    private static string StripControl(string line)
    {
        // winget writes a spinner with backspaces/escapes before the table; keep the text after the last one.
        int last = Math.Max(line.LastIndexOf('\b'), line.LastIndexOf('\r'));
        string s = last >= 0 ? line[(last + 1)..] : line;
        return new string(s.Where(c => c >= ' ').ToArray());
    }
}
