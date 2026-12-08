using System.Text.Json;

namespace WinUIMpvPlayer.Core;

public sealed class WatchHistoryEntry
{
    public string Path { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public double PositionSeconds { get; set; }
    public double DurationSeconds { get; set; }
    public DateTimeOffset LastPlayedUtc { get; set; }

    public double ProgressPercent =>
        DurationSeconds > 1 ? Math.Clamp(PositionSeconds / DurationSeconds * 100.0, 0, 100) : 0;

    public string SubtitleText
    {
        get
        {
            var pos = FormatShort(PositionSeconds);
            var dur = FormatShort(DurationSeconds);
            return DurationSeconds > 1 ? $"{pos} / {dur}" : "Recently played";
        }
    }

    private static string FormatShort(double sec)
    {
        if (double.IsNaN(sec) || sec < 0) return "00:00";
        var ts = TimeSpan.FromSeconds(sec);
        return ts.TotalHours >= 1
            ? ts.ToString(@"h\:mm\:ss", System.Globalization.CultureInfo.InvariantCulture)
            : ts.ToString(@"mm\:ss", System.Globalization.CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// Lightweight JSON watch-history and auto-resume persistence (~few KB on disk).
/// </summary>
public sealed class WatchHistoryStore
{
    private const int MaxEntries = 50;
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private readonly string _filePath;
    private readonly object _sync = new();
    private List<WatchHistoryEntry> _entries = new();

    public WatchHistoryStore()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FluentMPV");
        _filePath = Path.Combine(dir, "history.json");
        Load();
    }

    public IReadOnlyList<WatchHistoryEntry> GetRecent(int maxCount = 4)
    {
        lock (_sync)
        {
            return _entries
                .Where(e => IsPlayableEntry(e.Path))
                .OrderByDescending(e => e.LastPlayedUtc)
                .Take(maxCount)
                .ToList();
        }
    }

    public double? GetResumePosition(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        lock (_sync)
        {
            var match = _entries.FirstOrDefault(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));
            if (match == null || match.PositionSeconds < 5.0)
            {
                return null;
            }
            if (match.DurationSeconds > 10.0 && match.PositionSeconds / match.DurationSeconds >= 0.95)
            {
                return null;
            }
            return match.PositionSeconds;
        }
    }

    public void SaveProgress(string path, string displayName, double positionSeconds, double durationSeconds)
    {
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith("av://", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        lock (_sync)
        {
            var normalizedPos = positionSeconds;
            if (durationSeconds > 10.0 && positionSeconds / durationSeconds >= 0.95)
            {
                // Mark as finished so next play starts cleanly from 0
                normalizedPos = 0;
            }

            var existing = _entries.FirstOrDefault(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                existing.DisplayName = string.IsNullOrWhiteSpace(displayName) ? existing.DisplayName : displayName;
                existing.PositionSeconds = normalizedPos;
                if (durationSeconds > 0) existing.DurationSeconds = durationSeconds;
                existing.LastPlayedUtc = DateTimeOffset.UtcNow;
            }
            else
            {
                _entries.Add(new WatchHistoryEntry
                {
                    Path = path,
                    DisplayName = string.IsNullOrWhiteSpace(displayName) ? Path.GetFileName(path) : displayName,
                    PositionSeconds = normalizedPos,
                    DurationSeconds = durationSeconds,
                    LastPlayedUtc = DateTimeOffset.UtcNow
                });
            }

            if (_entries.Count > MaxEntries)
            {
                _entries = _entries
                    .OrderByDescending(e => e.LastPlayedUtc)
                    .Take(MaxEntries)
                    .ToList();
            }

            PersistUnlocked();
        }
    }

    public void ClearAll()
    {
        lock (_sync)
        {
            _entries.Clear();
            PersistUnlocked();
        }
    }

    private static bool IsPlayableEntry(string path)
    {
        if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return File.Exists(path);
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_filePath)) return;
            var json = File.ReadAllText(_filePath);
            var loaded = JsonSerializer.Deserialize<List<WatchHistoryEntry>>(json);
            if (loaded != null)
            {
                _entries = loaded;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to load watch history", ex);
        }
    }

    private void PersistUnlocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            var json = JsonSerializer.Serialize(_entries, JsonOpts);
            File.WriteAllText(_filePath, json);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to save watch history", ex);
        }
    }
}
