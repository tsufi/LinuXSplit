namespace LinuxSplit.Configuration;

/// <summary>
/// The application log on disk (config folder/logs/linuxsplit.log), for bug reports: timestamped lines, rotated at
/// 1 MB (3 old files kept). Log lines never contain tokens, display URLs or file contents. Failures to write are ignored:
/// logging must never break the timer.
/// </summary>
public static class LogFile
{
    public const long MaxBytes = 1 << 20;
    public const int Keep = 3;
    private static readonly object Lock = new();
    private static readonly HashSet<string> Started = [];

    public static void Append(string directory, string line)
    {
        lock (Lock)
        {
            try
            {
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, "linuxsplit.log");
                if (File.Exists(path) && new FileInfo(path).Length > MaxBytes) Rotate(path);
                // A header with the version starts every session in each log (one per configuration folder).
                string header = Started.Add(directory) ? $"---- {DateTimeOffset.Now:O} {AppInfo.Describe()}{Environment.NewLine}" : "";
                File.AppendAllText(path, $"{header}{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} {line.Replace('\n', ' ')}{Environment.NewLine}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void Rotate(string path)
    {
        for (int i = Keep; i >= 1; i--)
        {
            string from = i == 1 ? path : $"{path}.{i - 1}";
            if (File.Exists(from)) File.Move(from, $"{path}.{i}", overwrite: true);
        }
    }
}
