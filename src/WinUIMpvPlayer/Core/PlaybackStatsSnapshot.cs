using System.Globalization;

namespace WinUIMpvPlayer.Core;

public enum HardwareDecodeMode
{
    Auto,
    ForceHardware,
    ForceSoftware
}

/// <summary>
/// Live telemetry snapshot for YouTube-style "Stats for Nerds" HUD.
/// </summary>
public sealed class PlaybackStatsSnapshot
{
    public string FileName { get; init; } = string.Empty;
    public string FileFormat { get; init; } = string.Empty;
    public string VideoCodec { get; init; } = string.Empty;
    public string AudioCodec { get; init; } = string.Empty;
    public int VideoWidth { get; init; }
    public int VideoHeight { get; init; }
    public double ContainerFps { get; init; }
    public double EstimatedFps { get; init; }
    public string HwdecCurrent { get; init; } = string.Empty;
    public HardwareDecodeMode ConfiguredDecodeMode { get; init; } = HardwareDecodeMode.Auto;
    public string PixelFormat { get; init; } = string.Empty;
    public string ColorPrimaries { get; init; } = string.Empty;
    public double VideoBitrateBps { get; init; }
    public double AudioSampleRateHz { get; init; }
    public int AudioChannels { get; init; }
    public long DroppedFrames { get; init; }
    public double AvSyncSeconds { get; init; }
    public double CacheAheadSeconds { get; init; }
    public double ProcessCpuPercent { get; init; }
    public double ProcessMemoryMB { get; init; }
    public string ColorGamma { get; init; } = string.Empty;
    public int DisplayWidth { get; init; }
    public int DisplayHeight { get; init; }
    public long EstimatedFrameNumber { get; init; }
    public double DisplayFps { get; init; }
    public double CacheSpeedBytesPerSec { get; init; }
    public string CurrentVo { get; init; } = string.Empty;
    public string ContainerFormat => FileFormat;

    public bool IsHardwareDecoding =>
        !string.IsNullOrWhiteSpace(HwdecCurrent) &&
        !string.Equals(HwdecCurrent, "no", StringComparison.OrdinalIgnoreCase);

    public string DecoderDisplayText =>
        IsHardwareDecoding
            ? $"HW · {HwdecCurrent} (GPU)"
            : "SW · CPU (FFmpeg)";

    public string ResolutionAndFpsText
    {
        get
        {
            if (VideoWidth <= 0 || VideoHeight <= 0) return "—";
            var fpsPart = ContainerFps > 0.1
                ? (EstimatedFps > 0.1
                    ? $" @ {EstimatedFps:0.##} / {ContainerFps:0.##} fps"
                    : $" @ {ContainerFps:0.##} fps")
                : "";
            return $"{VideoWidth}×{VideoHeight}{fpsPart}";
        }
    }

    public string VideoCodecLine =>
        string.IsNullOrWhiteSpace(VideoCodec)
            ? "—"
            : VideoBitrateBps > 1000
                ? $"{VideoCodec.ToUpperInvariant()} · {FormatBitrate(VideoBitrateBps)}"
                : VideoCodec.ToUpperInvariant();

    public string AudioCodecLine
    {
        get
        {
            if (string.IsNullOrWhiteSpace(AudioCodec)) return "None";
            var sr = AudioSampleRateHz > 0 ? $" · {AudioSampleRateHz / 1000.0:0.#} kHz" : "";
            var ch = AudioChannels > 0 ? $" ({AudioChannels}ch)" : "";
            return $"{AudioCodec.ToUpperInvariant()}{sr}{ch}";
        }
    }

    public string ColorFormatLine
    {
        get
        {
            if (string.IsNullOrWhiteSpace(PixelFormat) && string.IsNullOrWhiteSpace(ColorPrimaries))
                return "—";
            if (string.IsNullOrWhiteSpace(ColorPrimaries))
                return PixelFormat;
            if (string.IsNullOrWhiteSpace(PixelFormat))
                return ColorPrimaries;
            return $"{PixelFormat} / {ColorPrimaries}";
        }
    }

    public string DroppedAndSyncLine =>
        $"{DroppedFrames} dropped · A-V {AvSyncSeconds:+0.000;-0.000;0.000}s";

    public string CacheLine =>
        CacheAheadSeconds > 0.05
            ? $"{CacheAheadSeconds:0.0}s buffered in RAM"
            : "Direct local stream";

    public string SystemPerfLine =>
        string.Create(CultureInfo.InvariantCulture, $"CPU {ProcessCpuPercent:0.0}% · RAM {ProcessMemoryMB:0.0} MB");

    public static string MapDecodeModeToMpvOption(HardwareDecodeMode mode) => mode switch
    {
        HardwareDecodeMode.ForceHardware => "d3d11va-copy,nvdec-copy,auto-copy",
        HardwareDecodeMode.ForceSoftware => "no",
        _ => "auto-copy"
    };

    public static HardwareDecodeMode ParseDecodeModeTag(string? tag) => tag?.ToLowerInvariant() switch
    {
        "hw" or "hardware" => HardwareDecodeMode.ForceHardware,
        "sw" or "software" => HardwareDecodeMode.ForceSoftware,
        _ => HardwareDecodeMode.Auto
    };

    public static string FormatBitrate(double bps)
    {
        if (bps >= 1_000_000)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bps / 1_000_000.0:0.00} Mbps");
        }
        return string.Create(CultureInfo.InvariantCulture, $"{bps / 1_000.0:0} kbps");
    }
}
