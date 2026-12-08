using System.Runtime.InteropServices;
using Windows.Media;
using Windows.System.Display;

namespace WinUIMpvPlayer.Core;

/// <summary>
/// Native Windows 11 OS integrations:
/// - Display & system sleep inhibition during active playback
/// - Strict balanced cursor visibility control for immersive fullscreen/playback
/// - Windows SystemMediaTransportControls (SMTC) hardware media keys & flyout
/// </summary>
internal static class SystemIntegration
{
    [Flags]
    private enum ExecutionState : uint
    {
        EsSystemRequired = 0x00000001,
        EsDisplayRequired = 0x00000002,
        EsContinuous = 0x80000000
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint esFlags);

    [DllImport("user32.dll")]
    private static extern int ShowCursor(bool bShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [StructLayout(LayoutKind.Sequential)]
    private struct PointStruct
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectStruct
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out PointStruct lpPoint);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hWnd, out RectStruct lpRect);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hWnd);

    private const int SwRestore = 9;
    private static bool _isCursorHidden;
    private static bool _isPreventingSleep;
    private static DisplayRequest? _displayRequest;

    public static double GetDpiScale(nint hwnd)
    {
        if (hwnd == nint.Zero) return 1.0;
        try
        {
            uint dpi = GetDpiForWindow(hwnd);
            if (dpi >= 96 && dpi <= 480) return dpi / 96.0;
        }
        catch { }
        return 1.0;
    }

    public static bool TryGetCursorPosition(nint hwnd, out int x, out int y, out bool isInsideWindow)
    {
        x = 0;
        y = 0;
        isInsideWindow = false;
        if (hwnd == nint.Zero || !GetCursorPos(out var pt))
        {
            return false;
        }

        x = pt.X;
        y = pt.Y;
        if (GetWindowRect(hwnd, out var rect))
        {
            isInsideWindow = pt.X >= rect.Left && pt.X <= rect.Right &&
                             pt.Y >= rect.Top && pt.Y <= rect.Bottom;
        }
        return true;
    }

    /// <summary>
    /// Must be called on the UI thread. Prevents monitor power-off & lock screen while playing.
    /// </summary>
    public static void SetKeepDisplayAwake(bool keepAwake)
    {
        if (keepAwake == _isPreventingSleep)
        {
            return;
        }

        _isPreventingSleep = keepAwake;
        if (keepAwake)
        {
            if (SetThreadExecutionState((uint)(ExecutionState.EsContinuous | ExecutionState.EsDisplayRequired | ExecutionState.EsSystemRequired)) == 0)
            {
                AppLogger.Info("SetThreadExecutionState(keepAwake=true) returned 0.");
            }
            try
            {
                _displayRequest ??= new DisplayRequest();
                _displayRequest.RequestActive();
            }
            catch { }
        }
        else
        {
            if (SetThreadExecutionState((uint)ExecutionState.EsContinuous) == 0)
            {
                AppLogger.Info("SetThreadExecutionState(keepAwake=false) returned 0.");
            }
            try
            {
                _displayRequest?.RequestRelease();
            }
            catch { }
        }
    }

    /// <summary>
    /// Must be called on the UI thread. Reliably hides or restores the mouse cursor without counter drift.
    /// </summary>
    public static void SetCursorHidden(bool hidden)
    {
        if (hidden == _isCursorHidden)
        {
            return;
        }

        _isCursorHidden = hidden;
        if (hidden)
        {
            int guard = 0;
            while (ShowCursor(false) >= 0 && ++guard < 16) { }
        }
        else
        {
            int guard = 0;
            while (ShowCursor(true) < 0 && ++guard < 16) { }
        }
    }

    public static void BringWindowToFront(nint hwnd)
    {
        if (hwnd == nint.Zero) return;
        if (IsIconic(hwnd))
        {
            ShowWindow(hwnd, SwRestore);
        }
        SetForegroundWindow(hwnd);
    }

    public static SystemMediaTransportControls? TryInitializeSmtc(
        nint hwnd,
        Action onPlay,
        Action onPause,
        Action onNext,
        Action onPrevious)
    {
        try
        {
            var smtc = SystemMediaTransportControlsInterop.GetForWindow(hwnd);
            smtc.IsEnabled = true;
            smtc.IsPlayEnabled = true;
            smtc.IsPauseEnabled = true;
            smtc.IsNextEnabled = true;
            smtc.IsPreviousEnabled = true;

            smtc.ButtonPressed += (_, args) =>
            {
                switch (args.Button)
                {
                    case SystemMediaTransportControlsButton.Play:
                        onPlay();
                        break;
                    case SystemMediaTransportControlsButton.Pause:
                        onPause();
                        break;
                    case SystemMediaTransportControlsButton.Next:
                        onNext();
                        break;
                    case SystemMediaTransportControlsButton.Previous:
                        onPrevious();
                        break;
                }
            };

            return smtc;
        }
        catch (Exception ex)
        {
            AppLogger.Error("SMTC initialization failed", ex);
            return null;
        }
    }

    public static void UpdateSmtcMetadata(SystemMediaTransportControls? smtc, string title, bool isPaused, bool hasMedia)
    {
        if (smtc == null) return;
        try
        {
            if (!hasMedia)
            {
                smtc.PlaybackStatus = MediaPlaybackStatus.Closed;
                return;
            }

            smtc.PlaybackStatus = isPaused ? MediaPlaybackStatus.Paused : MediaPlaybackStatus.Playing;
            var updater = smtc.DisplayUpdater;
            updater.Type = MediaPlaybackType.Video;
            updater.VideoProperties.Title = string.IsNullOrWhiteSpace(title) ? "FluentMPV" : title;
            updater.Update();
        }
        catch
        {
            // Ignore transient SMTC COM errors
        }
    }
}
