namespace WinUIMpvPlayer.Core;

public enum AmbientGlowMode
{
    Soft,
    Vivid,
    Off
}

public readonly record struct AmbientRgb(byte R, byte G, byte B)
{
    public static AmbientRgb DefaultTopLeft => new(34, 139, 230);
    public static AmbientRgb DefaultTopRight => new(245, 158, 11);
    public static AmbientRgb DefaultBottomLeft => new(14, 116, 144);
    public static AmbientRgb DefaultBottomRight => new(168, 85, 247);
}

public readonly record struct AmbientQuadColors(
    AmbientRgb TopLeft,
    AmbientRgb TopRight,
    AmbientRgb BottomLeft,
    AmbientRgb BottomRight)
{
    public static AmbientQuadColors Default => new(
        AmbientRgb.DefaultTopLeft,
        AmbientRgb.DefaultTopRight,
        AmbientRgb.DefaultBottomLeft,
        AmbientRgb.DefaultBottomRight);
}

/// <summary>
/// Implements §4.1 Dynamic Ambient Glow:
/// - Extracts 4-quadrant (TL, TR, BL, BR) average colors from a GPU-downsampled 16x9 RGBA frame (576 bytes).
/// - Applies Soft (1.28x) or Vivid (1.55x) saturation boost with a dark-scene floor (>= 24 per channel)
///   to eliminate gray flicker on black scenes.
/// - Smoothly interpolates colors over ~650ms so hard scene cuts transition organically.
/// </summary>
public static class AmbientGlowEngine
{
    public const int SampleWidth = 16;
    public const int SampleHeight = 9;
    public const int BufferByteLength = SampleWidth * SampleHeight * 4;

    public static AmbientGlowMode ParseMode(string? mode) => mode?.ToLowerInvariant() switch
    {
        "vivid" => AmbientGlowMode.Vivid,
        "off" => AmbientGlowMode.Off,
        _ => AmbientGlowMode.Soft
    };

    public static string ToModeString(AmbientGlowMode mode) => mode switch
    {
        AmbientGlowMode.Vivid => "vivid",
        AmbientGlowMode.Off => "off",
        _ => "soft"
    };

    public static AmbientQuadColors ExtractFrom16x9Rgba(ReadOnlySpan<byte> rgba576, AmbientGlowMode mode)
    {
        if (rgba576.Length < BufferByteLength || mode == AmbientGlowMode.Off)
        {
            return AmbientQuadColors.Default;
        }

        double satGain = mode == AmbientGlowMode.Vivid ? 1.55 : 1.28;
        var tl = AverageRect(rgba576, 0, 0, 8, 4, satGain);
        var tr = AverageRect(rgba576, 8, 0, 16, 4, satGain);
        var bl = AverageRect(rgba576, 0, 5, 8, 9, satGain);
        var br = AverageRect(rgba576, 8, 5, 16, 9, satGain);
        return new AmbientQuadColors(tl, tr, bl, br);
    }

    public static AmbientRgb BoostAndClamp(double r, double g, double b, double saturationGain)
    {
        double avg = (r + g + b) / 3.0;
        int nr = (int)Math.Round(avg + (r - avg) * saturationGain + 14.0);
        int ng = (int)Math.Round(avg + (g - avg) * saturationGain + 12.0);
        int nb = (int)Math.Round(avg + (b - avg) * saturationGain + 16.0);

        return new AmbientRgb(
            (byte)Math.Clamp(nr, 24, 255),
            (byte)Math.Clamp(ng, 24, 255),
            (byte)Math.Clamp(nb, 28, 255));
    }

    /// <summary>
    /// Exponential smooth lerp tuned so a step change reaches >95% convergence in ~650ms (tau ~= 0.215s).
    /// </summary>
    public static AmbientQuadColors InterpolateSmooth(
        AmbientQuadColors current,
        AmbientQuadColors target,
        double dtSeconds,
        double durationSeconds = 0.65)
    {
        if (dtSeconds <= 0) return current;
        double tau = Math.Max(0.05, durationSeconds / 3.0);
        double alpha = Math.Clamp(1.0 - Math.Exp(-dtSeconds / tau), 0.0, 1.0);

        return new AmbientQuadColors(
            LerpColor(current.TopLeft, target.TopLeft, alpha),
            LerpColor(current.TopRight, target.TopRight, alpha),
            LerpColor(current.BottomLeft, target.BottomLeft, alpha),
            LerpColor(current.BottomRight, target.BottomRight, alpha));
    }

    private static AmbientRgb LerpColor(AmbientRgb a, AmbientRgb b, double t) => new(
        (byte)Math.Clamp(Math.Round(a.R + (b.R - a.R) * t), 0, 255),
        (byte)Math.Clamp(Math.Round(a.G + (b.G - a.G) * t), 0, 255),
        (byte)Math.Clamp(Math.Round(a.B + (b.B - a.B) * t), 0, 255));

    private static AmbientRgb AverageRect(ReadOnlySpan<byte> rgba, int x0, int y0, int x1, int y1, double satGain)
    {
        long rSum = 0, gSum = 0, bSum = 0;
        int count = 0;

        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                int idx = (y * SampleWidth + x) * 4;
                rSum += rgba[idx];
                gSum += rgba[idx + 1];
                bSum += rgba[idx + 2];
                count++;
            }
        }

        if (count == 0) return AmbientRgb.DefaultTopLeft;
        return BoostAndClamp((double)rSum / count, (double)gSum / count, (double)bSum / count, satGain);
    }
}
