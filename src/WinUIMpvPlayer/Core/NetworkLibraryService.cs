using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace WinUIMpvPlayer.Core;

public enum NetworkServerType
{
    WebDav,
    EmbyJellyfin,
    SmbShare
}

public sealed class NetworkServerProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public NetworkServerType Type { get; set; } = NetworkServerType.WebDav;
    public string Endpoint { get; set; } = string.Empty; // https://nas:5244/dav, https://jellyfin:8096, or \\NAS\Movies
    public string Username { get; set; } = string.Empty;
    public string Secret { get; set; } = string.Empty; // WebDAV password or Emby/Jellyfin API key
    public string UserId { get; set; } = string.Empty; // Optional Emby/Jellyfin UserId

    public string BadgeText => Type switch
    {
        NetworkServerType.EmbyJellyfin => "EMBY / JELLYFIN",
        NetworkServerType.SmbShare => "SMB / LAN",
        _ => "WEBDAV"
    };
}

public sealed class RemoteMediaItem
{
    public string Name { get; init; } = string.Empty;
    public string PathOrId { get; init; } = string.Empty;
    public string PlayableUrl { get; init; } = string.Empty;
    public bool IsFolder { get; init; }
    public long SizeBytes { get; init; }

    public string IconGlyph => IsFolder ? "\uE8B7" : "\uE714";

    public string MetaText
    {
        get
        {
            if (IsFolder) return "Folder";
            if (SizeBytes <= 0) return "Direct Stream";
            if (SizeBytes >= 1024L * 1024 * 1024) return $"{SizeBytes / (1024.0 * 1024 * 1024):0.00} GB";
            if (SizeBytes >= 1024L * 1024) return $"{SizeBytes / (1024.0 * 1024):0.0} MB";
            return $"{SizeBytes / 1024.0:0} KB";
        }
    }
}

/// <summary>
/// Persists user's local NAS / WebDAV / Emby / Jellyfin server bookmarks in %LOCALAPPDATA%\FluentMPV\servers.json.
/// </summary>
public sealed class NetworkServerStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private readonly string _filePath;
    private readonly object _sync = new();
    private List<NetworkServerProfile> _servers = new();

    public NetworkServerStore(string? customPath = null)
    {
        _filePath = customPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FluentMPV",
            "servers.json");
        Load();
    }

    public IReadOnlyList<NetworkServerProfile> GetAll()
    {
        lock (_sync) return _servers.ToList();
    }

    public void AddOrUpdate(NetworkServerProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.Name))
        {
            profile.Name = profile.Endpoint;
        }
        lock (_sync)
        {
            var idx = _servers.FindIndex(s => s.Id == profile.Id);
            if (idx >= 0) _servers[idx] = profile;
            else _servers.Add(profile);
            SaveUnlocked();
        }
    }

    public void Remove(string id)
    {
        lock (_sync)
        {
            _servers.RemoveAll(s => s.Id == id);
            SaveUnlocked();
        }
    }

    private void Load()
    {
        lock (_sync)
        {
            try
            {
                if (File.Exists(_filePath))
                {
                    _servers = JsonSerializer.Deserialize<List<NetworkServerProfile>>(File.ReadAllText(_filePath)) ?? new();
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("Failed to load servers.json", ex);
                _servers = new();
            }
        }
    }

    private void SaveUnlocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(_filePath, JsonSerializer.Serialize(_servers, JsonOpts));
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to save servers.json", ex);
        }
    }
}

/// <summary>
/// Lightweight direct-streaming browser for WebDAV, Emby/Jellyfin, and SMB/UNC LAN shares.
/// Zero transcoding, zero third-party SDK bloat — feeds direct URLs straight into libmpv.
/// </summary>
public sealed class NetworkLibraryService
{
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(15) };

    private static readonly HashSet<string> PlayableExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".m4v", ".ts", ".m2ts", ".mpg", ".mpeg", ".3gp",
        ".mp3", ".flac", ".wav", ".aac", ".ogg", ".m4a", ".opus", ".iso", ".strm"
    };

    public async Task<IReadOnlyList<RemoteMediaItem>> BrowseAsync(
        NetworkServerProfile server,
        string? relativePathOrParentId = null,
        CancellationToken ct = default)
    {
        return server.Type switch
        {
            NetworkServerType.SmbShare => await Task.Run(() => BrowseSmbDirectory(server, relativePathOrParentId), ct),
            NetworkServerType.EmbyJellyfin => await BrowseEmbyJellyfinAsync(server, relativePathOrParentId, ct),
            _ => await BrowseWebDavAsync(server, relativePathOrParentId, ct)
        };
    }

    public static IReadOnlyList<RemoteMediaItem> BrowseSmbDirectory(NetworkServerProfile server, string? currentDir)
    {
        var dir = string.IsNullOrWhiteSpace(currentDir) ? server.Endpoint : currentDir;
        if (!Directory.Exists(dir))
        {
            throw new DirectoryNotFoundException($"Network folder not accessible: {dir}");
        }

        var items = new List<RemoteMediaItem>();
        foreach (var sub in Directory.EnumerateDirectories(dir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            items.Add(new RemoteMediaItem
            {
                Name = Path.GetFileName(sub),
                PathOrId = sub,
                PlayableUrl = sub,
                IsFolder = true
            });
        }

        foreach (var file in Directory.EnumerateFiles(dir).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            if (!PlayableExts.Contains(Path.GetExtension(file))) continue;
            long size = 0;
            try { size = new FileInfo(file).Length; } catch { }
            items.Add(new RemoteMediaItem
            {
                Name = Path.GetFileName(file),
                PathOrId = file,
                PlayableUrl = file,
                IsFolder = false,
                SizeBytes = size
            });
        }

        return items;
    }

    private async Task<IReadOnlyList<RemoteMediaItem>> BrowseWebDavAsync(
        NetworkServerProfile server,
        string? targetUrl,
        CancellationToken ct)
    {
        var url = string.IsNullOrWhiteSpace(targetUrl) ? server.Endpoint.Trim() : targetUrl.Trim();
        if (!url.EndsWith('/')) url += "/";

        using var req = new HttpRequestMessage(new HttpMethod("PROPFIND"), url);
        req.Headers.Add("Depth", "1");
        if (!string.IsNullOrWhiteSpace(server.Username))
        {
            var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{server.Username}:{server.Secret}"));
            req.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
        }
        req.Content = new StringContent(
            "<?xml version=\"1.0\" encoding=\"utf-8\"?><d:propfind xmlns:d=\"DAV:\"><d:prop><d:displayname/><d:resourcetype/><d:getcontentlength/></d:prop></d:propfind>",
            Encoding.UTF8,
            "application/xml");

        using var resp = await SharedHttp.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        var xml = await resp.Content.ReadAsStringAsync(ct);
        return ParseWebDavPropfind(xml, url, server.Username, server.Secret);
    }

    public static IReadOnlyList<RemoteMediaItem> ParseWebDavPropfind(
        string xmlContent,
        string baseUrl,
        string? username,
        string? password)
    {
        var baseUri = new Uri(baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/");
        var doc = XDocument.Parse(xmlContent);
        XNamespace dav = "DAV:";
        var results = new List<RemoteMediaItem>();

        foreach (var response in doc.Descendants(dav + "response"))
        {
            var href = response.Element(dav + "href")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(href)) continue;

            var itemUri = new Uri(baseUri, href);
            // Skip self-reference entry
            if (string.Equals(itemUri.AbsolutePath.TrimEnd('/'), baseUri.AbsolutePath.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var prop = response.Descendants(dav + "prop").FirstOrDefault();
            bool isCollection = prop?.Element(dav + "resourcetype")?.Element(dav + "collection") != null ||
                                href.EndsWith('/');

            var decodedPath = WebUtility.UrlDecode(itemUri.AbsolutePath.TrimEnd('/'));
            var fallbackName = Path.GetFileName(decodedPath);
            var displayName = prop?.Element(dav + "displayname")?.Value;
            var name = string.IsNullOrWhiteSpace(displayName) ? fallbackName : displayName;

            if (!isCollection && !PlayableExts.Contains(Path.GetExtension(name)))
            {
                continue;
            }

            long size = 0;
            var lenStr = prop?.Element(dav + "getcontentlength")?.Value;
            if (!string.IsNullOrWhiteSpace(lenStr)) long.TryParse(lenStr, out size);

            results.Add(new RemoteMediaItem
            {
                Name = name,
                PathOrId = itemUri.AbsoluteUri,
                PlayableUrl = BuildAuthenticatedUrl(itemUri, username, password),
                IsFolder = isCollection,
                SizeBytes = size
            });
        }

        return results
            .OrderByDescending(i => i.IsFolder)
            .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static string BuildAuthenticatedUrl(Uri uri, string? username, string? password)
    {
        if (string.IsNullOrWhiteSpace(username))
        {
            return uri.AbsoluteUri;
        }
        var ub = new UriBuilder(uri)
        {
            UserName = Uri.EscapeDataString(username),
            Password = Uri.EscapeDataString(password ?? string.Empty)
        };
        return ub.Uri.AbsoluteUri;
    }

    private async Task<IReadOnlyList<RemoteMediaItem>> BrowseEmbyJellyfinAsync(
        NetworkServerProfile server,
        string? parentId,
        CancellationToken ct)
    {
        var baseUrl = server.Endpoint.Trim().TrimEnd('/');
        var apiKey = server.Secret.Trim();
        var userId = server.UserId.Trim();

        // Auto-discover first user if UserId wasn't supplied manually
        if (string.IsNullOrWhiteSpace(userId))
        {
            using var uReq = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/Users");
            uReq.Headers.Add("X-Emby-Token", apiKey);
            using var uResp = await SharedHttp.SendAsync(uReq, ct);
            uResp.EnsureSuccessStatusCode();
            using var uDoc = JsonDocument.Parse(await uResp.Content.ReadAsStringAsync(ct));
            userId = uDoc.RootElement.EnumerateArray()
                .Select(el => el.TryGetProperty("Id", out var id) ? id.GetString() : null)
                .FirstOrDefault(id => !string.IsNullOrWhiteSpace(id)) ?? string.Empty;
            if (string.IsNullOrWhiteSpace(userId))
            {
                throw new InvalidOperationException("Could not resolve Emby/Jellyfin user ID. Check API key.");
            }
            server.UserId = userId;
        }

        var url = string.IsNullOrWhiteSpace(parentId)
            ? $"{baseUrl}/Users/{userId}/Views"
            : $"{baseUrl}/Users/{userId}/Items?ParentId={Uri.EscapeDataString(parentId)}&SortBy=IsFolder,SortName&SortOrder=Ascending&Fields=MediaSources";

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Add("X-Emby-Token", apiKey);
        using var resp = await SharedHttp.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadAsStringAsync(ct);

        return ParseEmbyJellyfinItems(json, baseUrl, apiKey);
    }

    public static IReadOnlyList<RemoteMediaItem> ParseEmbyJellyfinItems(string json, string baseUrl, string apiKey)
    {
        var trimmedBase = baseUrl.TrimEnd('/');
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("Items", out var itemsProp))
        {
            return Array.Empty<RemoteMediaItem>();
        }

        var list = new List<RemoteMediaItem>();
        foreach (var el in itemsProp.EnumerateArray())
        {
            var id = el.TryGetProperty("Id", out var idP) ? idP.GetString() ?? "" : "";
            var name = el.TryGetProperty("Name", out var nP) ? nP.GetString() ?? "Untitled" : "Untitled";
            var type = el.TryGetProperty("Type", out var tP) ? tP.GetString() ?? "" : "";
            bool isFolder = (el.TryGetProperty("IsFolder", out var fP) && fP.GetBoolean()) ||
                            type is "CollectionFolder" or "Folder" or "Series" or "Season" or "UserView";

            long size = 0;
            if (el.TryGetProperty("MediaSources", out var ms) && ms.ValueKind == JsonValueKind.Array)
            {
                var first = ms.EnumerateArray().FirstOrDefault();
                if (first.ValueKind == JsonValueKind.Object && first.TryGetProperty("Size", out var sP) && sP.TryGetInt64(out var s))
                {
                    size = s;
                }
            }

            var streamUrl = isFolder
                ? string.Empty
                : $"{trimmedBase}/Videos/{Uri.EscapeDataString(id)}/stream?static=true&api_key={Uri.EscapeDataString(apiKey)}";

            list.Add(new RemoteMediaItem
            {
                Name = name,
                PathOrId = id,
                PlayableUrl = streamUrl,
                IsFolder = isFolder,
                SizeBytes = size
            });
        }

        return list;
    }
}
