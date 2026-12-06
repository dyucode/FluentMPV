using System.Diagnostics;

namespace WinUIMpvPlayer.Core;

public sealed record SubtitlePluginResult(bool Success, string? SubtitleFilePath, string Message);

/// <summary>
/// Optional modular external subtitle generator hook (e.g. local whisper.cpp / faster-whisper CLI).
/// Keeps FluentMPV core 100% lightweight while letting power users plug in local AI subtitle tools
/// using `{input}` (media file path) and `{output}` (target .srt path) placeholders.
/// </summary>
public static class SubtitlePluginService
{
    public static (string FileName, string Arguments) ExpandCommandTemplate(
        string commandTemplate,
        string inputMediaPath,
        string outputSubtitlePath)
    {
        if (string.IsNullOrWhiteSpace(commandTemplate))
        {
            throw new InvalidOperationException("No subtitle plugin command configured in Settings.");
        }

        var expanded = commandTemplate
            .Replace("{input}", inputMediaPath, StringComparison.OrdinalIgnoreCase)
            .Replace("{output}", outputSubtitlePath, StringComparison.OrdinalIgnoreCase)
            .Trim();

        // Parse executable (quoted or space-delimited) + arguments cleanly without shell injection
        if (expanded.StartsWith('"'))
        {
            int endQuote = expanded.IndexOf('"', 1);
            if (endQuote > 1)
            {
                return (expanded[1..endQuote], expanded[(endQuote + 1)..].Trim());
            }
        }

        int firstSpace = expanded.IndexOf(' ');
        if (firstSpace < 0)
        {
            return (expanded, string.Empty);
        }

        return (expanded[..firstSpace], expanded[(firstSpace + 1)..].Trim());
    }

    public static async Task<SubtitlePluginResult> RunGeneratorAsync(
        string commandTemplate,
        string inputMediaPath,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(commandTemplate))
        {
            return new SubtitlePluginResult(false, null, "Configure an external subtitle CLI in Settings first (e.g. whisper-cli).");
        }

        if (string.IsNullOrWhiteSpace(inputMediaPath) || !File.Exists(inputMediaPath))
        {
            return new SubtitlePluginResult(false, null, "Subtitle plugin requires a local video/audio file.");
        }

        var outputDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FluentMPV",
            "generated-subs");
        Directory.CreateDirectory(outputDir);
        var baseName = Path.GetFileNameWithoutExtension(inputMediaPath);
        var outputSrt = Path.Combine(outputDir, $"{baseName}.plugin.srt");

        try
        {
            var (exe, args) = ExpandCommandTemplate(commandTemplate, inputMediaPath, outputSrt);
            CrashDiagnostics.RecordBreadcrumb("PLUGIN", "INFO", $"Running subtitle plugin: {Path.GetFileName(exe)}");

            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                }
            };

            if (!proc.Start())
            {
                return new SubtitlePluginResult(false, null, $"Failed to start plugin executable: {exe}");
            }

            await proc.WaitForExitAsync(ct);

            if (proc.ExitCode != 0)
            {
                var err = (await proc.StandardError.ReadToEndAsync(ct)).Trim();
                return new SubtitlePluginResult(false, null, $"Plugin exited with code {proc.ExitCode}: {err}");
            }

            if (File.Exists(outputSrt))
            {
                return new SubtitlePluginResult(true, outputSrt, $"Subtitle generated: {Path.GetFileName(outputSrt)}");
            }

            // Fallback: some whisper CLIs write alongside input file (<video>.srt)
            var siblingSrt = Path.ChangeExtension(inputMediaPath, ".srt");
            if (File.Exists(siblingSrt))
            {
                return new SubtitlePluginResult(true, siblingSrt, $"Subtitle generated: {Path.GetFileName(siblingSrt)}");
            }

            return new SubtitlePluginResult(false, null, "Plugin finished, but no .srt output file was found.");
        }
        catch (Exception ex)
        {
            AppLogger.Error("SubtitlePluginService failed", ex);
            return new SubtitlePluginResult(false, null, $"Plugin error: {ex.Message}");
        }
    }
}
