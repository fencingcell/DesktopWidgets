namespace DesktopWidgets.Core.Logging;

public static class AppLogger
{
    private const long MaxLogBytes = 2 * 1024 * 1024;
    private static readonly object Gate = new();
    private static string _logPath = ResolveDefaultLogPath();

    public static string LogPath => _logPath;

    public static void ConfigurePath(string path)
    {
        lock (Gate)
        {
            _logPath = path;
        }
    }

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? ex = null)
        => Write("ERROR", ex is null ? message : $"{message} | {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");

    private static void Write(string level, string message)
    {
        var line = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] {message}{Environment.NewLine}";
        try
        {
            lock (Gate)
            {
                WriteLineToPath(_logPath, line);
            }
        }
        catch
        {
            try
            {
                lock (Gate)
                {
                    var fallbackPath = Path.Combine(AppContext.BaseDirectory, "logs", "app.log");
                    WriteLineToPath(fallbackPath, line);
                    _logPath = fallbackPath;
                }
            }
            catch
            {
                // Logging must never destabilize desktop widgets.
            }
        }
    }

    private static void WriteLineToPath(string path, string line)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        if (File.Exists(path) && new FileInfo(path).Length > MaxLogBytes)
        {
            var oldPath = path + ".old";
            File.Move(path, oldPath, overwrite: true);
        }

        File.AppendAllText(path, line);
    }

    private static string ResolveDefaultLogPath()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "DesktopWidgets", "logs", "app.log");
    }
}
