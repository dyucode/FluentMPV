namespace WinUIMpvPlayer.Core;

public sealed class TrackItem
{
    public int Id { get; init; }
    public string Type { get; init; } = string.Empty; // "audio", "sub", "video"
    public string? Title { get; init; }
    public string? Lang { get; init; }
    public string? Codec { get; init; }
    public bool IsSelected { get; init; }
    public bool IsExternal { get; init; }

    public string DisplayName
    {
        get
        {
            if (Id == 0)
            {
                return Title ?? "Disabled";
            }

            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Title))
            {
                parts.Add(Title);
            }
            if (!string.IsNullOrWhiteSpace(Lang))
            {
                parts.Add($"[{Lang.ToUpperInvariant()}]");
            }
            if (!string.IsNullOrWhiteSpace(Codec))
            {
                parts.Add(Codec.ToUpperInvariant());
            }
            if (IsExternal)
            {
                parts.Add("External");
            }

            return parts.Count > 0 ? $"#{Id}  {string.Join(" · ", parts)}" : $"Track #{Id}";
        }
    }
}

public sealed class PlaylistEntry
{
    public string PathOrUrl { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public bool IsPlaying { get; set; }
}
