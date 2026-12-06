using System.Text;

namespace WinUIMpvPlayer.Core;

/// <summary>
/// Manages built-in lightweight, zero-compute-shader mpv GLSL enhancement hooks
/// (100% compatible with OpenGL 4.6 Compatibility + WGL_NV_DX_interop2).
/// </summary>
public static class ShaderManager
{
    public const string ProfileNone = "none";
    public const string ProfileAnimeLineArt = "anime-lineart";
    public const string ProfileCinemaCas = "cinema-cas";
    public const string ProfileClarityBoost = "clarity-boost";

    public static string ShadersDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FluentMPV",
        "shaders");

    /// <summary>
    /// Ensures the requested GLSL shader file exists on disk and returns its path (or null for "none").
    /// </summary>
    public static string? EnsureShaderFile(string profile, string? customDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(profile) || string.Equals(profile, ProfileNone, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var (fileName, glslSource) = profile.ToLowerInvariant() switch
        {
            ProfileAnimeLineArt => ("fluent_anime_lineart.glsl", AnimeLineArtGlsl),
            ProfileCinemaCas => ("fluent_cinema_cas.glsl", CinemaCasGlsl),
            ProfileClarityBoost => ("fluent_clarity_boost.glsl", ClarityBoostGlsl),
            _ => (null, null)
        };

        if (fileName == null || glslSource == null)
        {
            return null;
        }

        var dir = customDirectory ?? ShadersDirectory;
        Directory.CreateDirectory(dir);
        var fullPath = Path.Combine(dir, fileName);
        if (!File.Exists(fullPath) || File.ReadAllText(fullPath, Encoding.UTF8) != glslSource)
        {
            File.WriteAllText(fullPath, glslSource, Encoding.UTF8);
        }
        return fullPath;
    }

    public static string GetDisplayName(string profile) => profile.ToLowerInvariant() switch
    {
        ProfileAnimeLineArt => "Anime Crisp LineArt (GLSL)",
        ProfileCinemaCas => "Cinema Adaptive Sharpen · CAS (GLSL)",
        ProfileClarityBoost => "HDR Micro-Contrast Clarity (GLSL)",
        _ => "Off (Native)"
    };

    // Lightweight Contrast-Adaptive Sharpening (AMD FidelityFX CAS-inspired, pure fragment hook)
    private const string CinemaCasGlsl = """
//!HOOK MAIN
//!BIND HOOKED
//!DESC FluentMPV Cinema Contrast-Adaptive Sharpen (CAS)

vec4 hook() {
    vec2 px = HOOKED_pt;
    vec3 c = HOOKED_tex(HOOKED_pos).rgb;
    vec3 n = HOOKED_tex(HOOKED_pos + vec2(0.0, -px.y)).rgb;
    vec3 s = HOOKED_tex(HOOKED_pos + vec2(0.0,  px.y)).rgb;
    vec3 w = HOOKED_tex(HOOKED_pos + vec2(-px.x, 0.0)).rgb;
    vec3 e = HOOKED_tex(HOOKED_pos + vec2( px.x, 0.0)).rgb;

    vec3 mn = min(c, min(min(n, s), min(w, e)));
    vec3 mx = max(c, max(max(n, s), max(w, e)));

    vec3 amp = clamp(min(mn, 1.0 - mx) / max(mx, vec3(1e-4)), 0.0, 1.0);
    amp = sqrt(amp);
    float peak = -1.0 / mix(8.0, 5.2, 0.55);
    vec3 weight = amp * peak;

    vec3 outCol = (c + (n + s + w + e) * weight) / (1.0 + 4.0 * weight);
    return vec4(clamp(outCol, 0.0, 1.0), 1.0);
}
""";

    // Lightweight Anime line-art darkening + anti-ringing edge crispness (Anime4K-inspired pure fragment hook)
    private const string AnimeLineArtGlsl = """
//!HOOK MAIN
//!BIND HOOKED
//!DESC FluentMPV Anime Crisp LineArt Enhancer

float luma(vec3 rgb) {
    return dot(rgb, vec3(0.2126, 0.7152, 0.0722));
}

vec4 hook() {
    vec2 px = HOOKED_pt;
    vec3 c  = HOOKED_tex(HOOKED_pos).rgb;
    vec3 n  = HOOKED_tex(HOOKED_pos + vec2(0.0, -px.y)).rgb;
    vec3 s  = HOOKED_tex(HOOKED_pos + vec2(0.0,  px.y)).rgb;
    vec3 w  = HOOKED_tex(HOOKED_pos + vec2(-px.x, 0.0)).rgb;
    vec3 e  = HOOKED_tex(HOOKED_pos + vec2( px.x, 0.0)).rgb;
    vec3 nw = HOOKED_tex(HOOKED_pos + vec2(-px.x, -px.y)).rgb;
    vec3 ne = HOOKED_tex(HOOKED_pos + vec2( px.x, -px.y)).rgb;
    vec3 sw = HOOKED_tex(HOOKED_pos + vec2(-px.x,  px.y)).rgb;
    vec3 se = HOOKED_tex(HOOKED_pos + vec2( px.x,  px.y)).rgb;

    float lc = luma(c);
    float gx = -luma(nw) - 2.0 * luma(w) - luma(sw) + luma(ne) + 2.0 * luma(e) + luma(se);
    float gy = -luma(nw) - 2.0 * luma(n) - luma(ne) + luma(sw) + 2.0 * luma(s) + luma(se);
    float edge = clamp(sqrt(gx * gx + gy * gy), 0.0, 1.0);

    vec3 avg = (n + s + w + e) * 0.25;
    vec3 mn = min(c, min(min(n, s), min(w, e)));
    vec3 mx = max(c, max(max(n, s), max(w, e)));

    // Crisp unsharp mask clamped to local neighborhood (anti-ringing) + subtle dark-line reinforcement
    vec3 sharp = clamp(c + (c - avg) * (0.48 + 0.25 * edge), mn, mx);
    float darken = smoothstep(0.18, 0.65, edge) * (1.0 - smoothstep(0.35, 0.72, lc)) * 0.12;
    vec3 outCol = clamp(sharp * (1.0 - darken), 0.0, 1.0);
    return vec4(outCol, 1.0);
}
""";

    // Subtle perceptual micro-contrast + local clarity boost for cinema & SDR/HDR content
    private const string ClarityBoostGlsl = """
//!HOOK MAIN
//!BIND HOOKED
//!DESC FluentMPV Perceptual Micro-Contrast Clarity

vec4 hook() {
    vec2 px = HOOKED_pt * 1.5;
    vec3 c  = HOOKED_tex(HOOKED_pos).rgb;
    vec3 blur = (
        HOOKED_tex(HOOKED_pos + vec2(-px.x, -px.y)).rgb +
        HOOKED_tex(HOOKED_pos + vec2( px.x, -px.y)).rgb +
        HOOKED_tex(HOOKED_pos + vec2(-px.x,  px.y)).rgb +
        HOOKED_tex(HOOKED_pos + vec2( px.x,  px.y)).rgb
    ) * 0.25;

    // Gentle local micro-contrast + shadow/highlight-safe S-curve
    vec3 detail = (c - blur) * 0.28;
    vec3 boosted = clamp(c + detail, 0.0, 1.0);
    vec3 sCurve = boosted * boosted * (3.0 - 2.0 * boosted);
    vec3 outCol = mix(boosted, sCurve, 0.14);
    return vec4(clamp(outCol, 0.0, 1.0), 1.0);
}
""";
}
