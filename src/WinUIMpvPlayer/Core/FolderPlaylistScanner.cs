using System.Runtime.InteropServices;

namespace WinUIMpvPlayer.Core;

/// <summary>
/// Scans sibling video files in the same folder using Windows Explorer natural sort
/// (e.g., EP2.mkv comes before EP10.mkv) for effortless binge-watching playlists.
/// </summary>
public static class FolderPlaylistScanner
{
    private const int MaxFolderItems = 400;

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".m4v",
        ".ts", ".m2ts", ".mts", ".mpg", ".mpeg", ".vob", ".3gp", ".ogv", ".rmvb"
    };

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string x, string y);

    private sealed class NaturalComparer : IComparer<string>
    {
        public static readonly NaturalComparer Instance = new();
        public int Compare(string? x, string? y) => StrCmpLogicalW(x ?? string.Empty, y ?? string.Empty);
    }

    public static (List<string> Files, int SelectedIndex) ScanSiblingMedia(string filePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return (new List<string> { filePath }, 0);
            }

            var ext = Path.GetExtension(filePath);
            if (!VideoExtensions.Contains(ext))
            {
                return (new List<string> { filePath }, 0);
            }

            var dir = Path.GetDirectoryName(filePath);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                return (new List<string> { filePath }, 0);
            }

            var siblings = Directory.EnumerateFiles(dir)
                .Where(f => VideoExtensions.Contains(Path.GetExtension(f)))
                .Take(MaxFolderItems)
                .ToList();

            siblings.Sort((a, b) => NaturalComparer.Instance.Compare(Path.GetFileName(a), Path.GetFileName(b)));

            var index = siblings.FindIndex(f => string.Equals(f, filePath, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                siblings.Insert(0, filePath);
                index = 0;
            }

            return (siblings, index);
        }
        catch
        {
            return (new List<string> { filePath }, 0);
        }
    }
}
