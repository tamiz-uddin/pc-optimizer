namespace PCOptimizer.Core.Diagnostics;

/// <summary>
/// Small rolling file log: at most 5 files of 1 MB. Paths inside the user profile are
/// written as %USERPROFILE%\... so the user name does not end up in logs.
/// </summary>
public static class Log
{
    private const long MaxBytes = 1024 * 1024;
    private const int MaxFiles = 5;
    private static readonly Lock Gate = new();
    private static readonly string Profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static string? _folder;

    public static void Initialise(string folder) => _folder = folder;

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? e = null) =>
        Write("ERROR", e is null ? message : $"{message}: {e.GetType().Name}: {e.Message}");

    public static string Redact(string text) =>
        string.IsNullOrEmpty(Profile) ? text : text.Replace(Profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);

    private static void Write(string level, string message)
    {
        if (_folder is null) return;
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(_folder);
                string file = Path.Combine(_folder, "pcoptimizer.log");
                if (File.Exists(file) && new FileInfo(file).Length > MaxBytes) Roll(file);
                File.AppendAllText(file, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} {level} {Redact(message)}{Environment.NewLine}");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void Roll(string file)
    {
        for (int i = MaxFiles - 1; i >= 1; i--)
        {
            string from = i == 1 ? file : $"{file}.{i - 1}";
            string to = $"{file}.{i}";
            if (File.Exists(from)) File.Move(from, to, overwrite: true);
        }
    }
}
