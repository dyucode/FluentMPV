using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace WinUIMpvPlayer.Core;

/// <summary>
/// Always-on lightweight flight recorder + native/managed crash black-box.
/// Captures Windows MiniDumps (.dmp) + human-readable crash reports (.txt) with recent breadcrumbs
/// when an unhandled native or managed crash occurs, and exports one-click Diagnostic ZIP bundles
/// from Hidden Debug Mode.
/// </summary>
public static unsafe class CrashDiagnostics
{
    private const int MaxRetainedCrashFiles = 10;

    [StructLayout(LayoutKind.Sequential)]
    private struct ExceptionRecord
    {
        public uint ExceptionCode;
        public uint ExceptionFlags;
        public nint ExceptionRecordPtr;
        public nint ExceptionAddress;
        public uint NumberParameters;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExceptionPointers
    {
        public ExceptionRecord* ExceptionRecord;
        public nint ContextRecord;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct MiniDumpExceptionInformation
    {
        public uint ThreadId;
        public nint ExceptionPointers;
        [MarshalAs(UnmanagedType.Bool)]
        public bool ClientPointers;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int UnhandledExceptionFilterDelegate(nint exceptionPointers);

    [DllImport("kernel32.dll")]
    private static extern nint SetUnhandledExceptionFilter(UnhandledExceptionFilterDelegate lpTopLevelExceptionFilter);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("dbghelp.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MiniDumpWriteDump(
        nint hProcess,
        uint processId,
        nint hFile,
        uint dumpType,
        ref MiniDumpExceptionInformation expParam,
        nint userStreamParam,
        nint callbackParam);

    private static readonly DiagnosticRingBuffer FlightRecorder = new(240);
    private static UnhandledExceptionFilterDelegate? _pinnedNativeFilter;
    private static int _nativeHandlerInstalled;
    private static int _dumpWritten;

    public static bool IsDebugModeEnabled { get; set; }

    public static string DiagnosticsDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FluentMPV",
        "diagnostics");

    public static event Action<DiagnosticEntry>? EntryRecorded;

    public static void InstallNativeCrashHandler()
    {
        if (Interlocked.Exchange(ref _nativeHandlerInstalled, 1) != 0)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(DiagnosticsDirectory);
            PruneOldDiagnostics(DiagnosticsDirectory, MaxRetainedCrashFiles);

            _pinnedNativeFilter = OnNativeUnhandledException;
            SetUnhandledExceptionFilter(_pinnedNativeFilter);
            RecordBreadcrumb("DIAG", "INFO", "Native crash black-box & minidump filter installed.");
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to install native crash handler", ex);
        }
    }

    public static void RecordBreadcrumb(string category, string level, string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        var clean = message.TrimEnd('\r', '\n');
        FlightRecorder.Add(category, level, clean);
        EntryRecorded?.Invoke(new DiagnosticEntry(DateTimeOffset.UtcNow, category, level, clean));
    }

    public static IReadOnlyList<DiagnosticEntry> GetRecentEntries(int maxItems = 40) =>
        FlightRecorder.GetSnapshot(maxItems);

    public static void ClearEntries() => FlightRecorder.Clear();

    public static int CountStoredCrashReports(string? directory = null)
    {
        var dir = directory ?? DiagnosticsDirectory;
        if (!Directory.Exists(dir)) return 0;
        return Directory.EnumerateFiles(dir, "crash_*.txt").Count();
    }

    public static string WriteManagedCrashReport(string source, Exception? ex, string? directory = null)
    {
        var dir = directory ?? DiagnosticsDirectory;
        Directory.CreateDirectory(dir);
        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        var reportPath = Path.Combine(dir, $"crash_{stamp}.txt");

        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var sb = new StringBuilder(4096);
        sb.AppendLine("=== FluentMPV Crash Report ===");
        sb.AppendLine(inv, $"Timestamp : {DateTimeOffset.Now:O}");
        sb.AppendLine(inv, $"Source    : {source}");
        sb.AppendLine(inv, $"Version   : {GetAppVersion()}");
        sb.AppendLine(inv, $"OS        : {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
        sb.AppendLine(inv, $"Runtime   : {RuntimeInformation.FrameworkDescription}");
        sb.AppendLine(inv, $"CPU Cores : {Environment.ProcessorCount}");
        sb.AppendLine(inv, $"RAM (MB)  : {Process.GetCurrentProcess().WorkingSet64 / (1024.0 * 1024.0):F1}");
        sb.AppendLine(inv, $"DebugMode : {IsDebugModeEnabled}");
        sb.AppendLine();
        sb.AppendLine("--- Exception ---");
        sb.AppendLine(ex?.ToString() ?? "(No managed exception object)");
        sb.AppendLine();
        sb.AppendLine("--- Flight Recorder Breadcrumbs (Most Recent) ---");
        foreach (var entry in FlightRecorder.GetSnapshot(120))
        {
            sb.AppendLine(entry.FormatLine());
        }

        File.WriteAllText(reportPath, sb.ToString(), Encoding.UTF8);
        PruneOldDiagnostics(dir, MaxRetainedCrashFiles);
        return reportPath;
    }

    public static string ExportDiagnosticBundle(string? extraRuntimeState = null, string? outputDirectory = null)
    {
        var dir = outputDirectory ?? DiagnosticsDirectory;
        Directory.CreateDirectory(dir);
        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        var zipPath = Path.Combine(dir, $"FluentMPV-Diagnostics-{stamp}.zip");

        if (File.Exists(zipPath))
        {
            File.Delete(zipPath);
        }

        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);

        // 1. System & Runtime info
        var sysEntry = archive.CreateEntry("system-info.txt");
        using (var sw = new StreamWriter(sysEntry.Open(), Encoding.UTF8))
        {
            sw.WriteLine($"FluentMPV Version : {GetAppVersion()}");
            sw.WriteLine($"Exported At       : {DateTimeOffset.Now:O}");
            sw.WriteLine($"OS                : {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
            sw.WriteLine($".NET Runtime      : {RuntimeInformation.FrameworkDescription}");
            sw.WriteLine($"CPU Cores         : {Environment.ProcessorCount}");
            sw.WriteLine($"Working Set (MB)  : {Process.GetCurrentProcess().WorkingSet64 / (1024.0 * 1024.0):F1}");
            sw.WriteLine($"Debug Mode Active : {IsDebugModeEnabled}");
            sw.WriteLine($"Session Errors    : {AppLogger.ErrorCount}");
            if (!string.IsNullOrWhiteSpace(extraRuntimeState))
            {
                sw.WriteLine();
                sw.WriteLine("--- Live Playback Telemetry ---");
                sw.WriteLine(extraRuntimeState);
            }
        }

        // 2. Flight Recorder Breadcrumbs & libmpv logs
        var bcEntry = archive.CreateEntry("breadcrumbs.log");
        using (var sw = new StreamWriter(bcEntry.Open(), Encoding.UTF8))
        {
            foreach (var item in FlightRecorder.GetSnapshot())
            {
                sw.WriteLine(item.FormatLine());
            }
        }

        // 3. Recent app.log tail
        var appLogPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WinUIMpvPlayer",
            "app.log");
        if (File.Exists(appLogPath))
        {
            try
            {
                var lines = File.ReadLines(appLogPath).TakeLast(500);
                var logEntry = archive.CreateEntry("app-tail.log");
                using var sw = new StreamWriter(logEntry.Open(), Encoding.UTF8);
                foreach (var line in lines)
                {
                    sw.WriteLine(line);
                }
            }
            catch
            {
                // Ignore if log is momentarily locked
            }
        }

        // 4. Include up to 5 most recent crash reports (.txt)
        if (Directory.Exists(dir))
        {
            var crashTxts = Directory.EnumerateFiles(dir, "crash_*.txt")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .Take(5);
            foreach (var txt in crashTxts)
            {
                try
                {
                    archive.CreateEntryFromFile(txt, $"crashes/{Path.GetFileName(txt)}");
                }
                catch { }
            }
        }

        RecordBreadcrumb("DIAG", "INFO", $"Exported diagnostic bundle: {Path.GetFileName(zipPath)}");
        return zipPath;
    }

    public static void PruneOldDiagnostics(string directory, int maxKeep)
    {
        if (!Directory.Exists(directory)) return;
        foreach (var pattern in new[] { "crash_*.dmp", "crash_*.txt", "FluentMPV-Diagnostics-*.zip" })
        {
            try
            {
                var files = Directory.EnumerateFiles(directory, pattern)
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .Skip(maxKeep)
                    .ToList();
                foreach (var f in files)
                {
                    File.Delete(f);
                }
            }
            catch { }
        }
    }

    private static int OnNativeUnhandledException(nint exceptionPointers)
    {
        // Only write once even if multiple threads fault concurrently
        if (Interlocked.Exchange(ref _dumpWritten, 1) != 0)
        {
            return 0; // EXCEPTION_CONTINUE_SEARCH
        }

        try
        {
            Directory.CreateDirectory(DiagnosticsDirectory);
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", inv);

            uint code = 0;
            nint addr = nint.Zero;
            if (exceptionPointers != nint.Zero)
            {
                var ptrs = (ExceptionPointers*)exceptionPointers;
                if (ptrs->ExceptionRecord != null)
                {
                    code = ptrs->ExceptionRecord->ExceptionCode;
                    addr = ptrs->ExceptionRecord->ExceptionAddress;
                }
            }

            // 1. Write human-readable crash report with breadcrumbs
            var reportPath = Path.Combine(DiagnosticsDirectory, $"crash_{stamp}.txt");
            var sb = new StringBuilder(4096);
            sb.AppendLine("=== FluentMPV Native Crash Report ===");
            sb.AppendLine(inv, $"Timestamp        : {DateTimeOffset.Now:O}");
            sb.AppendLine(inv, $"Version          : {GetAppVersion()}");
            sb.AppendLine(inv, $"ExceptionCode    : 0x{code:X8}");
            sb.AppendLine(inv, $"ExceptionAddress : 0x{addr:X16}");
            sb.AppendLine(inv, $"OS               : {RuntimeInformation.OSDescription}");
            sb.AppendLine(inv, $"DebugMode        : {IsDebugModeEnabled}");
            sb.AppendLine();
            sb.AppendLine("--- Flight Recorder Breadcrumbs (Most Recent) ---");
            foreach (var entry in FlightRecorder.GetSnapshot(120))
            {
                sb.AppendLine(entry.FormatLine());
            }
            File.WriteAllText(reportPath, sb.ToString(), Encoding.UTF8);

            // 2. Write Windows MiniDump (.dmp) for WinDbg / Visual Studio post-mortem inspection
            var dumpPath = Path.Combine(DiagnosticsDirectory, $"crash_{stamp}.dmp");
            using var proc = Process.GetCurrentProcess();
            using var fs = new FileStream(dumpPath, FileMode.Create, FileAccess.Write, FileShare.None);
            var dumpInfo = new MiniDumpExceptionInformation
            {
                ThreadId = GetCurrentThreadId(),
                ExceptionPointers = exceptionPointers,
                ClientPointers = false
            };
            // MiniDumpNormal (0x0) | MiniDumpWithThreadInfo (0x1000) | MiniDumpWithUnloadedModules (0x20)
            MiniDumpWriteDump(proc.Handle, (uint)proc.Id, fs.SafeFileHandle.DangerousGetHandle(), 0x00001020, ref dumpInfo, nint.Zero, nint.Zero);
        }
        catch
        {
            // Never throw from inside an unhandled exception filter
        }

        return 0; // Let Windows Error Reporting continue normally after capturing black-box
    }

    private static string GetAppVersion() =>
        Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.3.5";
}
