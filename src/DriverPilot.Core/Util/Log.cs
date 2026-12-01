namespace DriverPilot.Core.Util;

public enum LogLevel { Debug, Info, Warning, Error }

public sealed record LogEntry(DateTime Time, LogLevel Level, string Message);

/// <summary>Minimal thread-safe file logger with an event for UI consumers.</summary>
public static class Log
{
    private static readonly object Gate = new();
    private static string? _file;

    public static LogLevel MinimumLevel { get; set; } = LogLevel.Info;
    public static bool EchoToConsole { get; set; }
    public static event Action<LogEntry>? Written;

    public static string FilePath => _file ??= Path.Combine(AppPaths.Logs, $"driverpilot-{DateTime.Now:yyyyMMdd}.log");

    public static void Debug(string msg) => Write(LogLevel.Debug, msg);
    public static void Info(string msg) => Write(LogLevel.Info, msg);
    public static void Warn(string msg) => Write(LogLevel.Warning, msg);
    public static void Error(string msg, Exception? ex = null) =>
        Write(LogLevel.Error, ex is null ? msg : $"{msg}: {ex.GetType().Name}: {ex.Message}");

    public static void Write(LogLevel level, string message)
    {
        var entry = new LogEntry(DateTime.Now, level, message);
        // Debug lines always go to the file so support can diagnose issues; UI/console get filtered output.
        try
        {
            lock (Gate)
            {
                File.AppendAllText(FilePath, $"{entry.Time:yyyy-MM-dd HH:mm:ss.fff} [{level,-7}] {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Logging must never break the app.
        }
        if (level < MinimumLevel) return;
        if (EchoToConsole) Console.Error.WriteLine($"[{level}] {message}");
        Written?.Invoke(entry);
    }
}
