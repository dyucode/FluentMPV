using System.Collections.Concurrent;
using System.Text;

namespace WinUIMpvPlayer.Core;

internal static class AppLogger
{
    private static readonly object Sync = new();
    private static readonly ConcurrentQueue<string> RecentErrorsQueue = new();
    private static int _errorCount;

    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WinUIMpvPlayer",
        "app.log");

    /// <summary>Total number of errors logged in this process (used by the built-in stress test).</summary>
    public static int ErrorCount => Volatile.Read(ref _errorCount);

    /// <summary>Most recent error messages (bounded to 50).</summary>
    public static IReadOnlyList<string> RecentErrors => RecentErrorsQueue.ToArray();

    public static void Info(string message) => Write("INFO", message);

    public static void Error(string message, Exception? ex = null)
    {
        Interlocked.Increment(ref _errorCount);
        var full = ex == null ? message : $"{message} :: {ex}";
        RecentErrorsQueue.Enqueue(full);
        while (RecentErrorsQueue.Count > 50 && RecentErrorsQueue.TryDequeue(out _)) { }
        CrashDiagnostics.RecordBreadcrumb("APP", "ERROR", full);
        Write("ERROR", full);
    }

    private static void Write(string level, string message)
    {
        try
        {
            lock (Sync)
            {
                var dir = Path.GetDirectoryName(LogPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                File.AppendAllText(
                    LogPath,
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] {message}{Environment.NewLine}",
                    Encoding.UTF8);
            }
        }
        catch
        {
            // Ignore logging IO failures
        }
    }
}
