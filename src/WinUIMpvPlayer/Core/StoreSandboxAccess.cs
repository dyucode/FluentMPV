using Windows.ApplicationModel;
using Windows.Storage;
using Windows.Storage.AccessCache;

namespace WinUIMpvPlayer.Core;

/// <summary>
/// Implements §6 Microsoft Store (MSIX) Sandbox Compliance & LGPL v2.1+ Open-Source Attribution:
/// - Detects whether FluentMPV is running inside a packaged MSIX container (`IsPackagedApp`).
/// - Persists user-opened StorageFiles / Folders in `FutureAccessList` and `MostRecentlyUsedList`
///   so resume-playback and recent history work seamlessly inside the Microsoft Store sandbox.
/// - Provides complete LGPL v2.1+ dynamic-linking disclosures for `libmpv`, `FFmpeg`, and `libass`.
/// </summary>
public static class StoreSandboxAccess
{
    private static bool? _isPackaged;

    public static bool IsPackagedApp
    {
        get
        {
            if (_isPackaged.HasValue) return _isPackaged.Value;
            try
            {
                _ = Package.Current.Id.Name;
                _isPackaged = true;
            }
            catch
            {
                _isPackaged = false;
            }
            return _isPackaged.Value;
        }
    }

    public static void RememberStorageItem(IStorageItem? item)
    {
        if (item == null || !IsPackagedApp) return;
        try
        {
            var token = ComputeStableToken(item.Path);
            if (!string.IsNullOrEmpty(token))
            {
                StorageApplicationPermissions.FutureAccessList.AddOrReplace(token, item);
                StorageApplicationPermissions.MostRecentlyUsedList.AddOrReplace(token, item);
            }
        }
        catch
        {
            // Ignore AccessCache quota or unpackaged fallback exceptions
        }
    }

    private static string ComputeStableToken(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        uint hash = 2166136261u;
        foreach (char c in path.ToLowerInvariant())
        {
            hash = (hash ^ c) * 16777619u;
        }
        return $"fmpv_{hash:X8}";
    }

    public static string GetLgplOpenSourceNoticeText() =>
        """
        FluentMPV — Open-Source & Third-Party Software Notices
        ======================================================

        1. Dynamic Media Engine (LGPL v2.1+)
        ------------------------------------
        • libmpv / mpv Media Player (https://mpv.io | https://github.com/mpv-player/mpv)
          Dynamically linked via shared library (libmpv-2.dll) under the GNU Lesser General
          Public License v2.1 or later (LGPL-2.1-or-later). Microsoft Store MSIX packages
          distribute LGPL-configured builds (--disable-gpl). Users may inspect or replace
          the dynamically linked libmpv-2.dll in accordance with LGPL v2.1 Section 6.

        • FFmpeg Libraries — libavcodec, libavformat, libavutil, libavfilter, libswscale,
          libswresample (https://ffmpeg.org | https://git.ffmpeg.org/ffmpeg.git)
          Licensed under the GNU Lesser General Public License v2.1 or later (LGPL-2.1+).

        • libass — Portable ASS/SSA Subtitle Renderer (https://github.com/libass/libass)
          Licensed under the ISC License.

        2. Graphics & Windows UI Runtime Libraries (MIT / Apache-2.0)
        -------------------------------------------------------------
        • Microsoft Windows App SDK & WinUI 3 — MIT License (https://github.com/microsoft/WindowsAppSDK)
        • Silk.NET Direct3D11 / DXGI / OpenGL — MIT License (https://github.com/dotnet/Silk.NET)
        • OpenTK / WGL Interop Bindings — MIT License (https://github.com/opentk/opentk)

        3. Privacy & Zero-Telemetry Guarantee
        -------------------------------------
        FluentMPV collects ZERO personal data, ZERO playback telemetry, and contains ZERO ads.
        All watch history and preferences are stored strictly locally on your device.
        Source code & build instructions: https://github.com/dyucode/FluentMPV
        """;
}
