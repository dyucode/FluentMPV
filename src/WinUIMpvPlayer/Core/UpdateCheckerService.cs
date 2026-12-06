using System.Reflection;
using System.Text.Json;

namespace WinUIMpvPlayer.Core;

public sealed record UpdateCheckResult(
    bool Success,
    bool UpdateAvailable,
    string CurrentVersion,
    string LatestVersion,
    string ReleaseUrl,
    string Message);

/// <summary>
/// Strictly on-demand (manual click only) GitHub Releases update checker.
/// Never runs automatically on startup — preserves FluentMPV's 100% Zero-Telemetry guarantee.
/// </summary>
public static class UpdateCheckerService
{
    private const string LatestReleaseApi = "https://api.github.com/repos/dyucode/FluentMPV/releases/latest";
    private const string ReleasesPageUrl = "https://github.com/dyucode/FluentMPV/releases";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("FluentMPV-Updater/1.0");
        return c;
    }

    public static Version GetCurrentVersion()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        return v != null ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : new Version(1, 0, 0);
    }

    public static async Task<UpdateCheckResult> CheckLatestAsync(CancellationToken ct = default)
    {
        var current = GetCurrentVersion();
        try
        {
            using var resp = await Http.GetAsync(LatestReleaseApi, ct);
            resp.EnsureSuccessStatusCode();
            var json = await resp.Content.ReadAsStringAsync(ct);
            return ParseReleaseJson(json, current);
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(
                Success: false,
                UpdateAvailable: false,
                CurrentVersion: current.ToString(3),
                LatestVersion: current.ToString(3),
                ReleaseUrl: ReleasesPageUrl,
                Message: $"Update check failed: {ex.Message}");
        }
    }

    public static UpdateCheckResult ParseReleaseJson(string json, Version currentVersion)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
        var htmlUrl = root.TryGetProperty("html_url", out var u) ? u.GetString() ?? ReleasesPageUrl : ReleasesPageUrl;

        var normalized = tag.Trim().TrimStart('v', 'V');
        var dashIdx = normalized.IndexOf('-');
        if (dashIdx > 0) normalized = normalized[..dashIdx];

        if (!Version.TryParse(normalized, out var latest))
        {
            return new UpdateCheckResult(false, false, currentVersion.ToString(3), tag, htmlUrl, $"Unrecognized release tag: {tag}");
        }

        var normCurrent = new Version(currentVersion.Major, currentVersion.Minor, Math.Max(0, currentVersion.Build));
        var normLatest = new Version(latest.Major, latest.Minor, Math.Max(0, latest.Build));
        bool hasUpdate = normLatest > normCurrent;

        return new UpdateCheckResult(
            Success: true,
            UpdateAvailable: hasUpdate,
            CurrentVersion: normCurrent.ToString(3),
            LatestVersion: normLatest.ToString(3),
            ReleaseUrl: htmlUrl,
            Message: hasUpdate
                ? $"New version v{normLatest.ToString(3)} is available!"
                : $"You are up to date (v{normCurrent.ToString(3)}).");
    }
}
