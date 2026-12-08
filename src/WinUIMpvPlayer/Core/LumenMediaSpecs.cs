namespace WinUIMpvPlayer.Core;

public sealed record ChapterItem(int Index, string Title, double StartSeconds);

public enum SubtitleLanguageMode
{
    Dual,
    Chinese,
    English,
    Off
}

/// <summary>
/// Implements §4.2 Dynamic Stream Spec Badge formatting, §4.3 Chapter lookup,
/// and §4.5 4-mode Smart Dual/Chinese/English/Off Subtitle Track Resolution.
/// </summary>
public static class LumenMediaSpecs
{
    public static ChapterItem? FindChapterAt(IReadOnlyList<ChapterItem> chapters, double seconds)
    {
        if (chapters.Count == 0) return null;
        ChapterItem? match = chapters[0];
        for (int i = 0; i < chapters.Count; i++)
        {
            if (chapters[i].StartSeconds <= seconds + 0.05)
            {
                match = chapters[i];
            }
            else
            {
                break;
            }
        }
        return match;
    }

    public static string FormatStreamSpecBadge(
        int width,
        int height,
        string? gamma,
        string? primaries,
        string? audioCodec,
        int audioChannels)
    {
        var badges = new List<string>(3);

        if (height >= 2100 || width >= 3800) badges.Add("4K");
        else if (height >= 1400 || width >= 2500) badges.Add("2K");
        else if (height >= 1040 || width >= 1900) badges.Add("1080p");
        else if (height >= 700 || width >= 1260) badges.Add("720p");
        else if (width > 0 && height > 0) badges.Add($"{width}×{height}");

        bool isHdr = IsHdrTransfer(gamma, primaries);
        if (isHdr)
        {
            badges.Add("HDR");
        }

        var ac = (audioCodec ?? string.Empty).ToLowerInvariant();
        if (ac.Contains("truehd") || ac.Contains("eac3") && audioChannels >= 6)
        {
            badges.Add(audioChannels >= 8 ? "ATMOS · 7.1" : "DOLBY");
        }
        else if (ac.Contains("dts"))
        {
            badges.Add("DTS");
        }
        else if (ac.Contains("flac") || ac.Contains("alac") || ac.Contains("pcm"))
        {
            badges.Add("HI-RES");
        }
        else if (audioChannels >= 6)
        {
            badges.Add(audioChannels >= 8 ? "7.1" : "5.1");
        }

        return string.Join(" · ", badges);
    }

    public static bool IsHdrTransfer(string? gamma, string? primaries)
    {
        var g = (gamma ?? string.Empty).ToLowerInvariant();
        var p = (primaries ?? string.Empty).ToLowerInvariant();
        return g.Contains("pq") ||
               g.Contains("st2084") ||
               g.Contains("hlg") ||
               g.Contains("arib-std-b67") ||
               p.Contains("bt.2020");
    }

    /// <summary>
    /// Resolves (PrimarySid, SecondarySid) for LUMEN's 4 subtitle language modes (Dual / Chinese / English / Off).
    /// </summary>
    public static (int PrimarySid, int SecondarySid, string HudLabel) ResolveSubtitleModeTracks(
        IReadOnlyList<TrackItem> subTracks,
        SubtitleLanguageMode mode)
    {
        var realTracks = subTracks.Where(t => t.Id > 0).ToList();
        if (mode == SubtitleLanguageMode.Off || realTracks.Count == 0)
        {
            return (0, 0, "字幕已关闭");
        }

        var zhTrack = realTracks.FirstOrDefault(t => IsChineseTrack(t.DisplayName));
        var enTrack = realTracks.FirstOrDefault(t => IsEnglishTrack(t.DisplayName) && t.Id != zhTrack?.Id);

        var first = zhTrack ?? realTracks[0];
        var second = enTrack ?? realTracks.FirstOrDefault(t => t.Id != first.Id);

        return mode switch
        {
            SubtitleLanguageMode.Dual when second != null => (first.Id, second.Id, "字幕：中英双语"),
            SubtitleLanguageMode.Dual => (first.Id, 0, $"字幕：{first.DisplayName}"),
            SubtitleLanguageMode.Chinese => ((zhTrack ?? first).Id, 0, $"字幕：{(zhTrack ?? first).DisplayName}"),
            SubtitleLanguageMode.English => ((enTrack ?? second ?? first).Id, 0, $"字幕：{(enTrack ?? second ?? first).DisplayName}"),
            _ => (0, 0, "字幕已关闭")
        };
    }

    private static bool IsChineseTrack(string label)
    {
        var s = label.ToLowerInvariant();
        return s.Contains("zh") || s.Contains("chi") || s.Contains("zho") ||
               s.Contains("chs") || s.Contains("cht") || s.Contains('中') ||
               s.Contains('简') || s.Contains('繁') || s.Contains("国语");
    }

    private static bool IsEnglishTrack(string label)
    {
        var s = label.ToLowerInvariant();
        return s.Contains("[en") || s.Contains("eng") || s.Contains("english") || s.Contains('英');
    }
}
