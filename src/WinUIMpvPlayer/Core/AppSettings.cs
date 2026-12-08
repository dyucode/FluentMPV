using System.Text.Json;

namespace WinUIMpvPlayer.Core;

public sealed class AppSettings
{
    public double DefaultVolume { get; set; } = 100.0;
    public string DecodeMode { get; set; } = "auto";
    public string VisualPreset { get; set; } = "balanced";
    public string ShaderProfile { get; set; } = "none";
    public bool AutoResumePlayback { get; set; } = true;
    public bool AutoFolderPlaylist { get; set; } = true;
    public bool SingleInstanceMode { get; set; } = true;
    public bool SeekbarThumbnailsEnabled { get; set; } = true;
    public string SubtitleFontFamily { get; set; } = "Microsoft YaHei UI";
    public double SubtitleFontSize { get; set; } = 44.0;
    public string SubtitleColor { get; set; } = "#FFFFFFFF";
    public int SubtitleMarginY { get; set; } = 24;
    public double SecondarySubtitleScale { get; set; } = 0.85;
    public string SubtitlePluginCommandTemplate { get; set; } = string.Empty;
    public string AmbientMode { get; set; } = "soft";
    public int AmbientIntensity { get; set; } = 78;
    public bool ShowRemainingTime { get; set; } = false;
    public bool PinControls { get; set; } = false;
    public string SubtitleAppearance { get; set; } = "clean";
    public string ThemeMode { get; set; } = "dark";
    public string AccentColor { get; set; } = "#FFFFB547";

    public void Normalize()
    {
        DefaultVolume = Math.Clamp(DefaultVolume, 0, 150);
        DecodeMode = DecodeMode is "hw" or "sw" ? DecodeMode : "auto";
        VisualPreset = VisualPreset is "original" or "cinema" or "noir" or "cinema-hdr" or "anime-crisp" or "vivid" or "low-power" ? VisualPreset : "balanced";
        ShaderProfile = ShaderProfile is "anime-lineart" or "cinema-cas" or "clarity-boost" ? ShaderProfile : "none";
        if (string.IsNullOrWhiteSpace(SubtitleFontFamily)) SubtitleFontFamily = "Microsoft YaHei UI";
        SubtitleFontSize = Math.Clamp(SubtitleFontSize, 24, 76);
        if (string.IsNullOrWhiteSpace(SubtitleColor) || !SubtitleColor.StartsWith('#')) SubtitleColor = "#FFFFFFFF";
        SubtitleMarginY = Math.Clamp(SubtitleMarginY, 8, 140);
        SecondarySubtitleScale = Math.Clamp(SecondarySubtitleScale, 0.5, 1.3);
        AmbientMode = AmbientMode is "vivid" or "off" ? AmbientMode : "soft";
        AmbientIntensity = Math.Clamp(AmbientIntensity, 0, 100);
        SubtitleAppearance = SubtitleAppearance == "pill" ? "pill" : "clean";
        ThemeMode = ThemeMode is "system" or "light" or "dark" ? ThemeMode : "dark";
        if (string.IsNullOrWhiteSpace(AccentColor) || !AccentColor.StartsWith('#') || (AccentColor.Length != 7 && AccentColor.Length != 9))
        {
            AccentColor = "#FFFFB547";
        }
    }
}

/// <summary>
/// Lightweight JSON preferences store persisted to %LOCALAPPDATA%\FluentMPV\settings.json.
/// </summary>
public sealed class AppSettingsStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private readonly string _filePath;
    private readonly object _sync = new();

    public AppSettings Current { get; private set; } = new();

    public AppSettingsStore(string? customFilePath = null)
    {
        _filePath = customFilePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FluentMPV",
            "settings.json");
        Load();
    }

    public static bool ReadSingleInstancePreference(string? customFilePath = null)
    {
        try
        {
            var path = customFilePath ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FluentMPV",
                "settings.json");
            if (!File.Exists(path)) return true;
            var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path));
            return loaded?.SingleInstanceMode ?? true;
        }
        catch
        {
            return true;
        }
    }

    public void Load()
    {
        lock (_sync)
        {
            try
            {
                if (File.Exists(_filePath))
                {
                    var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_filePath));
                    if (loaded != null)
                    {
                        loaded.Normalize();
                        Current = loaded;
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("Failed to load settings.json; using defaults", ex);
            }

            Current = new AppSettings();
            Current.Normalize();
        }
    }

    public void Save()
    {
        lock (_sync)
        {
            try
            {
                Current.Normalize();
                var dir = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                File.WriteAllText(_filePath, JsonSerializer.Serialize(Current, JsonOpts));
            }
            catch (Exception ex)
            {
                AppLogger.Error("Failed to save settings.json", ex);
            }
        }
    }

    public void ResetToDefaults()
    {
        lock (_sync)
        {
            Current = new AppSettings();
            Current.Normalize();
        }
        Save();
    }
}
