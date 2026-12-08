using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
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
    public NetworkServerType Type { get; set; } = NetworkServerType.SmbShare;
    public string Endpoint { get; set; } = string.Empty; // \\NAS or \\NAS\Movies, https://nas:5244/dav, or http://jellyfin:8096
    public string Username { get; set; } = string.Empty;
    public string Secret { get; set; } = string.Empty; // Password or Emby/Jellyfin API key
    public string UserId { get; set; } = string.Empty; // Cached Emby/Jellyfin UserId
    public string AccessToken { get; set; } = string.Empty; // Cached Emby/Jellyfin session token from username/password login

    public string BadgeText => Type switch
    {
        NetworkServerType.EmbyJellyfin => "EMBY / JELLYFIN",
        NetworkServerType.SmbShare => "SMB / LAN",
        _ => "WEBDAV"
    };

    public string IconGlyph => Type switch
    {
        NetworkServerType.EmbyJellyfin => "\uE8B2",
        NetworkServerType.SmbShare => "\uE8CE",
        _ => "\uE774"
    };

    public string SubtitleText => string.IsNullOrWhiteSpace(Endpoint) ? BadgeText : Endpoint;
}

public sealed class RemoteMediaItem
{
    public string Name { get; init; } = string.Empty;
    public string PathOrId { get; init; } = string.Empty;
    public string PlayableUrl { get; init; } = string.Empty;
    public string PosterUrl { get; init; } = string.Empty;
    public bool IsFolder { get; init; }
    public long SizeBytes { get; init; }
    public DateTimeOffset ModifiedUtc { get; init; } = DateTimeOffset.MinValue;

    public string IconGlyph => IsFolder ? "\uE8B7" : "\uE714";
    public bool HasPoster => !string.IsNullOrWhiteSpace(PosterUrl);

    public string FormatBadge
    {
        get
        {
            if (IsFolder) return "文件夹";
            var tags = new List<string>(2);
            var upper = Name.ToUpperInvariant();
            if (upper.Contains("2160P") || upper.Contains("4K") || upper.Contains("UHD")) tags.Add("4K");
            else if (upper.Contains("1080P")) tags.Add("1080P");
            if (upper.Contains("DOLBY") || upper.Contains("DV.") || upper.Contains("DOVI")) tags.Add("DV");
            else if (upper.Contains("HDR")) tags.Add("HDR");

            var ext = Path.GetExtension(Name).TrimStart('.').ToUpperInvariant();
            if (!string.IsNullOrWhiteSpace(ext) && tags.Count < 2)
            {
                tags.Add(ext);
            }
            return tags.Count > 0 ? string.Join(" · ", tags) : "直连";
        }
    }

    public string MetaText
    {
        get
        {
            if (IsFolder) return "文件夹";
            if (SizeBytes <= 0) return FormatBadge;
            string sizeStr;
            if (SizeBytes >= 1024L * 1024 * 1024) sizeStr = $"{SizeBytes / (1024.0 * 1024 * 1024):0.00} GB";
            else if (SizeBytes >= 1024L * 1024) sizeStr = $"{SizeBytes / (1024.0 * 1024):0.0} MB";
            else sizeStr = $"{SizeBytes / 1024.0:0} KB";
            return $"{FormatBadge}  ·  {sizeStr}";
        }
    }
}

public sealed record NetworkConnectionTestResult(bool Success, string Message, int ItemCount = 0);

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
                    var loaded = JsonSerializer.Deserialize<List<NetworkServerProfile>>(File.ReadAllText(_filePath)) ?? new();
                    bool needsMigration = false;
                    foreach (var s in loaded)
                    {
                        if (!string.IsNullOrEmpty(s.Secret) && !CredentialProtector.IsProtected(s.Secret))
                        {
                            needsMigration = true;
                        }
                        if (!string.IsNullOrEmpty(s.AccessToken) && !CredentialProtector.IsProtected(s.AccessToken))
                        {
                            needsMigration = true;
                        }
                        s.Secret = CredentialProtector.Unprotect(s.Secret);
                        s.AccessToken = CredentialProtector.Unprotect(s.AccessToken);
                    }
                    _servers = loaded;
                    if (needsMigration)
                    {
                        SaveUnlocked();
                    }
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
            var protectedCopy = _servers.Select(s => new NetworkServerProfile
            {
                Id = s.Id,
                Name = s.Name,
                Type = s.Type,
                Endpoint = s.Endpoint,
                Username = s.Username,
                Secret = CredentialProtector.Protect(s.Secret),
                UserId = s.UserId,
                AccessToken = CredentialProtector.Protect(s.AccessToken)
            }).ToList();
            File.WriteAllText(_filePath, JsonSerializer.Serialize(protectedCopy, JsonOpts));
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to save servers.json", ex);
        }
    }
}

/// <summary>
/// Encrypts and decrypts persisted credentials using Windows DPAPI (CryptProtectData, CurrentUser scope)
/// with zero external NuGet dependencies and seamless backward compatibility for legacy plaintext entries.
/// </summary>
public static class CredentialProtector
{
    private const string Prefix = "dpapi:";
    private const uint CryptProtectUiForbidden = 0x1;

    public static bool IsProtected(string? value) =>
        !string.IsNullOrEmpty(value) && value.StartsWith(Prefix, StringComparison.Ordinal);

    public static string Protect(string? plaintext)
    {
        if (string.IsNullOrEmpty(plaintext)) return string.Empty;
        if (IsProtected(plaintext)) return plaintext;

        byte[] raw = Encoding.UTF8.GetBytes(plaintext);
        GCHandle pinned = GCHandle.Alloc(raw, GCHandleType.Pinned);
        DATA_BLOB inBlob = new() { cbData = raw.Length, pbData = pinned.AddrOfPinnedObject() };
        DATA_BLOB outBlob = default;
        try
        {
            if (!CryptProtectData(ref inBlob, "FluentMPV", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out outBlob))
            {
                return plaintext;
            }
            byte[] encrypted = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, encrypted, 0, outBlob.cbData);
            return Prefix + Convert.ToBase64String(encrypted);
        }
        catch
        {
            return plaintext;
        }
        finally
        {
            pinned.Free();
            if (outBlob.pbData != IntPtr.Zero)
            {
                _ = LocalFree(outBlob.pbData);
            }
        }
    }

    public static string Unprotect(string? stored)
    {
        if (string.IsNullOrEmpty(stored)) return string.Empty;
        if (!IsProtected(stored)) return stored;

        byte[] encrypted;
        try
        {
            encrypted = Convert.FromBase64String(stored[Prefix.Length..]);
        }
        catch
        {
            return string.Empty;
        }

        GCHandle pinned = GCHandle.Alloc(encrypted, GCHandleType.Pinned);
        DATA_BLOB inBlob = new() { cbData = encrypted.Length, pbData = pinned.AddrOfPinnedObject() };
        DATA_BLOB outBlob = default;
        try
        {
            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out outBlob))
            {
                return string.Empty;
            }
            byte[] raw = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, raw, 0, outBlob.cbData);
            return Encoding.UTF8.GetString(raw);
        }
        catch
        {
            return string.Empty;
        }
        finally
        {
            pinned.Free();
            if (outBlob.pbData != IntPtr.Zero)
            {
                _ = LocalFree(outBlob.pbData);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DATA_BLOB pDataIn,
        string? szDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DATA_BLOB pDataIn,
        IntPtr ppszDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);
}

/// <summary>
/// Direct-streaming browser for SMB/LAN shares (with Win32 NetShareEnum + WNetAddConnection2),
/// WebDAV (Alist / NAS), and Emby / Jellyfin (username+password or API key + real posters).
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

    public static async Task<NetworkConnectionTestResult> TestConnectionAsync(
        NetworkServerProfile server,
        CancellationToken ct = default)
    {
        try
        {
            var items = await BrowseAsync(server, null, ct);
            return new NetworkConnectionTestResult(true, $"连接成功，发现 {items.Count} 个目录或媒体项。", items.Count);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            return new NetworkConnectionTestResult(false, "认证失败 (401)：请检查用户名、密码或 API Key。");
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return new NetworkConnectionTestResult(false, "地址不存在 (404)：请检查服务器 URL 或 WebDAV 路径。");
        }
        catch (UnauthorizedAccessException)
        {
            return new NetworkConnectionTestResult(false, "权限不足：请填写该共享目录的局域网用户名和密码。");
        }
        catch (DirectoryNotFoundException ex)
        {
            return new NetworkConnectionTestResult(false, $"路径不可访问：{ex.Message}");
        }
        catch (TaskCanceledException)
        {
            return new NetworkConnectionTestResult(false, "连接超时：请确认局域网/服务器地址可达且端口正确。");
        }
        catch (Exception ex)
        {
            return new NetworkConnectionTestResult(false, $"连接失败：{ex.Message}");
        }
    }

    public static async Task<IReadOnlyList<RemoteMediaItem>> BrowseAsync(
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

    // =========================================================================
    // SMB / LAN (supports host-only \\NAS via NetShareEnum + optional WNet auth)
    // =========================================================================
    public static string NormalizeSmbEndpoint(string input)
    {
        var s = (input ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(s)) return string.Empty;

        // Convert smb://host/share -> \\host\share
        if (s.StartsWith("smb://", StringComparison.OrdinalIgnoreCase))
        {
            s = @"\\" + s[6..].Replace('/', '\\');
        }
        else if (s.StartsWith("//", StringComparison.Ordinal))
        {
            s = @"\\" + s[2..].Replace('/', '\\');
        }
        else if (s.Length >= 2 && char.IsLetter(s[0]) && s[1] == ':')
        {
            // Local or mapped network drive (e.g. Z:\Movies)
            s = s.Replace('/', '\\');
            return s.Length == 2 ? s + @"\" : s.TrimEnd('\\');
        }
        else if (!s.StartsWith(@"\\", StringComparison.Ordinal))
        {
            // Bare hostname or IP (e.g. "danielyu" or "192.168.1.10/movie")
            s = @"\\" + s.Replace('/', '\\');
        }
        else
        {
            s = s.Replace('/', '\\');
        }

        // Collapse duplicate slashes after leading \\
        while (s.Length > 2 && s.IndexOf(@"\\", 2, StringComparison.Ordinal) >= 0)
        {
            s = s[..2] + s[2..].Replace(@"\\", @"\");
        }

        return s.TrimEnd('\\');
    }

    public static bool IsSmbHostRoot(string normalizedPath)
    {
        if (string.IsNullOrWhiteSpace(normalizedPath) || !normalizedPath.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return false;
        }
        var rest = normalizedPath[2..].TrimEnd('\\');
        return !string.IsNullOrWhiteSpace(rest) && !rest.Contains('\\');
    }

    public static IReadOnlyList<RemoteMediaItem> BrowseSmbDirectory(NetworkServerProfile server, string? currentDir)
    {
        var dir = NormalizeSmbEndpoint(string.IsNullOrWhiteSpace(currentDir) ? server.Endpoint : currentDir);
        if (string.IsNullOrWhiteSpace(dir))
        {
            throw new DirectoryNotFoundException("请输入主机名、IP 或共享路径（如 danielyu 或 \\\\NAS\\Movies）。");
        }

        // Establish SMB session credentials if provided
        if (!string.IsNullOrWhiteSpace(server.Username) && dir.StartsWith(@"\\", StringComparison.Ordinal))
        {
            TryConnectSmbCredentials(dir, server.Username, server.Secret);
        }

        // Host-only root (e.g. \\danielyu or \\192.168.1.10): enumerate shares via Win32 NetShareEnum!
        if (IsSmbHostRoot(dir))
        {
            return EnumerateSmbShares(dir);
        }

        if (!Directory.Exists(dir))
        {
            throw new DirectoryNotFoundException($"无法访问共享目录：{dir}（请确认主机在线、共享名称正确，或填写账号密码）");
        }

        var items = new List<RemoteMediaItem>();
        foreach (var sub in Directory.EnumerateDirectories(dir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            DateTimeOffset mod = DateTimeOffset.MinValue;
            try { mod = new DirectoryInfo(sub).LastWriteTimeUtc; } catch { }
            items.Add(new RemoteMediaItem
            {
                Name = Path.GetFileName(sub),
                PathOrId = sub,
                PlayableUrl = sub,
                IsFolder = true,
                ModifiedUtc = mod
            });
        }

        foreach (var file in Directory.EnumerateFiles(dir).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            if (!PlayableExts.Contains(Path.GetExtension(file))) continue;
            long size = 0;
            DateTimeOffset mod = DateTimeOffset.MinValue;
            try
            {
                var fi = new FileInfo(file);
                size = fi.Length;
                mod = fi.LastWriteTimeUtc;
            }
            catch { }

            items.Add(new RemoteMediaItem
            {
                Name = Path.GetFileName(file),
                PathOrId = file,
                PlayableUrl = file,
                IsFolder = false,
                SizeBytes = size,
                ModifiedUtc = mod
            });
        }

        return items;
    }

    private static List<RemoteMediaItem> EnumerateSmbShares(string hostUnc)
    {
        var shares = new List<RemoteMediaItem>();
        IntPtr bufPtr = IntPtr.Zero;
        try
        {
            int status = NetShareEnum(hostUnc, 1, out bufPtr, -1, out int entriesRead, out _, out _);
            if (status == 5) // ERROR_ACCESS_DENIED
            {
                throw new UnauthorizedAccessException($"访问 {hostUnc} 共享列表需要认证。");
            }
            if (status != 0 && status != 234) // NERR_Success / ERROR_MORE_DATA
            {
                throw new DirectoryNotFoundException($"无法列出 {hostUnc} 的共享目录（错误码 {status}），也可直接输入完整路径如 {hostUnc}\\Movies");
            }

            int structSize = Marshal.SizeOf<SHARE_INFO_1>();
            for (int i = 0; i < entriesRead; i++)
            {
                var info = Marshal.PtrToStructure<SHARE_INFO_1>(IntPtr.Add(bufPtr, i * structSize));
                // STYPE_DISKTREE == 0; skip hidden/admin shares ending with '$'
                if (info.shi1_type == 0 && !string.IsNullOrWhiteSpace(info.shi1_netname) && !info.shi1_netname.EndsWith('$'))
                {
                    var sharePath = $@"{hostUnc}\{info.shi1_netname}";
                    shares.Add(new RemoteMediaItem
                    {
                        Name = info.shi1_netname,
                        PathOrId = sharePath,
                        PlayableUrl = sharePath,
                        IsFolder = true
                    });
                }
            }
        }
        finally
        {
            if (bufPtr != IntPtr.Zero)
            {
                int freeStatus = NetApiBufferFree(bufPtr);
                if (freeStatus != 0)
                {
                    AppLogger.Info($"NetApiBufferFree returned {freeStatus}");
                }
            }
        }

        return shares.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void TryConnectSmbCredentials(string uncPath, string username, string password)
    {
        try
        {
            var nr = new NETRESOURCE
            {
                dwType = 1, // RESOURCETYPE_DISK
                lpRemoteName = uncPath
            };
            // Best-effort connect; ignore ERROR_SESSION_CREDENTIAL_CONFLICT (1219) or already connected (85)
            int rc = WNetAddConnection2W(ref nr, password, username, 0);
            if (rc != 0 && rc != 85 && rc != 1219)
            {
                AppLogger.Info($"WNetAddConnection2W for {uncPath} returned code {rc}");
            }
        }
        catch (Exception ex)
        {
            AppLogger.Info($"WNetAddConnection2W skipped for {uncPath}: {ex.Message}");
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHARE_INFO_1
    {
        public string shi1_netname;
        public uint shi1_type;
        public string shi1_remark;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NETRESOURCE
    {
        public uint dwScope;
        public uint dwType;
        public uint dwDisplayType;
        public uint dwUsage;
        public string? lpLocalName;
        public string? lpRemoteName;
        public string? lpComment;
        public string? lpProvider;
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetShareEnum(
        string servername,
        int level,
        out IntPtr bufptr,
        int prefmaxlen,
        out int entriesread,
        out int totalentries,
        out int resume_handle);

    [DllImport("netapi32.dll")]
    private static extern int NetApiBufferFree(IntPtr buffer);

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetAddConnection2W(
        ref NETRESOURCE lpNetResource,
        string? lpPassword,
        string? lpUserName,
        uint dwFlags);

    // =========================================================================
    // WebDAV (Alist / NAS / Synology / fnOS)
    // =========================================================================
    private static async Task<IReadOnlyList<RemoteMediaItem>> BrowseWebDavAsync(
        NetworkServerProfile server,
        string? targetUrl,
        CancellationToken ct)
    {
        var url = string.IsNullOrWhiteSpace(targetUrl) ? server.Endpoint.Trim() : targetUrl.Trim();
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            url = "http://" + url;
        }
        if (!url.EndsWith('/')) url += "/";

        using var req = new HttpRequestMessage(new HttpMethod("PROPFIND"), url);
        req.Headers.Add("Depth", "1");
        if (!string.IsNullOrWhiteSpace(server.Username))
        {
            var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{server.Username}:{server.Secret}"));
            req.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
        }
        req.Content = new StringContent(
            "<?xml version=\"1.0\" encoding=\"utf-8\"?><d:propfind xmlns:d=\"DAV:\"><d:prop><d:displayname/><d:resourcetype/><d:getcontentlength/><d:getlastmodified/></d:prop></d:propfind>",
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
            if (!string.IsNullOrWhiteSpace(lenStr) && long.TryParse(lenStr, System.Globalization.CultureInfo.InvariantCulture, out var parsedSize))
            {
                size = parsedSize;
            }

            DateTimeOffset mod = DateTimeOffset.MinValue;
            var modStr = prop?.Element(dav + "getlastmodified")?.Value;
            if (!string.IsNullOrWhiteSpace(modStr) && DateTimeOffset.TryParse(modStr, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsedMod))
            {
                mod = parsedMod;
            }

            results.Add(new RemoteMediaItem
            {
                Name = name,
                PathOrId = itemUri.AbsoluteUri,
                PlayableUrl = BuildAuthenticatedUrl(itemUri, username, password),
                IsFolder = isCollection,
                SizeBytes = size,
                ModifiedUtc = mod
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

    // =========================================================================
    // Emby / Jellyfin (Username + Password login OR API Key + real posters)
    // =========================================================================
    private static async Task<IReadOnlyList<RemoteMediaItem>> BrowseEmbyJellyfinAsync(
        NetworkServerProfile server,
        string? parentId,
        CancellationToken ct)
    {
        var baseUrl = server.Endpoint.Trim().TrimEnd('/');
        if (!baseUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !baseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            baseUrl = "http://" + baseUrl;
        }

        var token = !string.IsNullOrWhiteSpace(server.AccessToken)
            ? server.AccessToken.Trim()
            : server.Secret.Trim();
        var userId = server.UserId.Trim();

        // Support direct Username + Password login (like Infuse/VidHub) when Username is provided
        if (!string.IsNullOrWhiteSpace(server.Username) &&
            (string.IsNullOrWhiteSpace(server.AccessToken) || string.IsNullOrWhiteSpace(userId)))
        {
            var auth = await AuthenticateEmbyByNameAsync(baseUrl, server.Username.Trim(), server.Secret ?? string.Empty, ct);
            token = auth.AccessToken;
            userId = auth.UserId;
            server.AccessToken = token;
            server.UserId = userId;
        }

        // Fallback: API Key mode — auto-discover first user if UserId wasn't supplied
        if (string.IsNullOrWhiteSpace(userId))
        {
            using var uReq = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/Users");
            uReq.Headers.Add("X-Emby-Token", token);
            using var uResp = await SharedHttp.SendAsync(uReq, ct);
            uResp.EnsureSuccessStatusCode();
            using var uDoc = JsonDocument.Parse(await uResp.Content.ReadAsStringAsync(ct));
            userId = uDoc.RootElement.EnumerateArray()
                .Select(el => el.TryGetProperty("Id", out var id) ? id.GetString() : null)
                .FirstOrDefault(id => !string.IsNullOrWhiteSpace(id)) ?? string.Empty;
            if (string.IsNullOrWhiteSpace(userId))
            {
                throw new InvalidOperationException("无法获取 Emby/Jellyfin 用户，请检查用户名密码或 API Key。");
            }
            server.UserId = userId;
        }

        var url = string.IsNullOrWhiteSpace(parentId)
            ? $"{baseUrl}/Users/{userId}/Views"
            : $"{baseUrl}/Users/{userId}/Items?ParentId={Uri.EscapeDataString(parentId)}&SortBy=IsFolder,SortName&SortOrder=Ascending&Fields=MediaSources,DateCreated";

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Add("X-Emby-Token", token);
        using var resp = await SharedHttp.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadAsStringAsync(ct);

        return ParseEmbyJellyfinItems(json, baseUrl, token);
    }

    private static async Task<(string AccessToken, string UserId)> AuthenticateEmbyByNameAsync(
        string baseUrl,
        string username,
        string password,
        CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/Users/AuthenticateByName");
        req.Headers.TryAddWithoutValidation(
            "X-Emby-Authorization",
            "MediaBrowser Client=\"FluentMPV\", Device=\"Windows 11\", DeviceId=\"fluentmpv-win11\", Version=\"1.5.0\"");
        var payload = JsonSerializer.Serialize(new { Username = username, Pw = password });
        req.Content = new StringContent(payload, Encoding.UTF8, "application/json");

        using var resp = await SharedHttp.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var token = doc.RootElement.TryGetProperty("AccessToken", out var tP) ? tP.GetString() ?? "" : "";
        var uid = doc.RootElement.TryGetProperty("User", out var uP) && uP.TryGetProperty("Id", out var idP)
            ? idP.GetString() ?? ""
            : "";
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(uid))
        {
            throw new InvalidOperationException("Emby/Jellyfin 登录响应无效。");
        }
        return (token, uid);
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

            DateTimeOffset mod = DateTimeOffset.MinValue;
            if (el.TryGetProperty("DateCreated", out var dcP) &&
                dcP.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(dcP.GetString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsedDc))
            {
                mod = parsedDc;
            }

            string posterUrl = string.Empty;
            if (!string.IsNullOrWhiteSpace(id) &&
                el.TryGetProperty("ImageTags", out var imgTags) &&
                imgTags.ValueKind == JsonValueKind.Object &&
                imgTags.TryGetProperty("Primary", out var primaryTag) &&
                !string.IsNullOrWhiteSpace(primaryTag.GetString()))
            {
                posterUrl = $"{trimmedBase}/Items/{Uri.EscapeDataString(id)}/Images/Primary?fillHeight=360&quality=88&tag={Uri.EscapeDataString(primaryTag.GetString()!)}&api_key={Uri.EscapeDataString(apiKey)}";
            }

            var streamUrl = isFolder
                ? string.Empty
                : $"{trimmedBase}/Videos/{Uri.EscapeDataString(id)}/stream?static=true&api_key={Uri.EscapeDataString(apiKey)}";

            list.Add(new RemoteMediaItem
            {
                Name = name,
                PathOrId = id,
                PlayableUrl = streamUrl,
                PosterUrl = posterUrl,
                IsFolder = isFolder,
                SizeBytes = size,
                ModifiedUtc = mod
            });
        }

        return list;
    }
}
