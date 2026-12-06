namespace WinUIMpvPlayer.Core;

/// <summary>
/// Deterministic state machine controlling Floating OSC, TopChrome, and mouse cursor visibility.
/// Guarantees the OSC can always be woken back up after hiding and never leaves the cursor stuck hidden.
/// </summary>
public sealed class OscVisibilityController
{
    public bool IsChromeVisible { get; private set; } = true;
    public bool IsCursorHidden { get; private set; }
    public bool IsPointerOverControls { get; private set; }
    public bool IsDrawerOpen { get; private set; }
    public bool IsContextMenuOpen { get; private set; }
    public bool IsWindowActive { get; private set; } = true;

    private int _lastCursorX = int.MinValue;
    private int _lastCursorY = int.MinValue;

    public bool CanAutoHide(bool hasMedia, bool isPaused) =>
        hasMedia &&
        !isPaused &&
        !IsPointerOverControls &&
        !IsDrawerOpen &&
        !IsContextMenuOpen &&
        IsWindowActive;

    /// <summary>
    /// Forces chrome visible and cursor shown. Returns true if the auto-hide timer should be running.
    /// </summary>
    public bool Show(bool hasMedia, bool isPaused, bool keepVisible = false)
    {
        IsChromeVisible = true;
        IsCursorHidden = false;
        return !keepVisible && CanAutoHide(hasMedia, isPaused);
    }

    /// <summary>
    /// Attempts to hide chrome & cursor when the idle timer elapses.
    /// Returns true if chrome transitioned to hidden.
    /// </summary>
    public bool TryHideOnIdle(bool hasMedia, bool isPaused)
    {
        if (!CanAutoHide(hasMedia, isPaused))
        {
            return false;
        }

        IsChromeVisible = false;
        IsCursorHidden = true;
        // Clear pointer-over-controls because hidden OSC is non-hit-testable and will not fire PointerExited
        IsPointerOverControls = false;
        return true;
    }

    /// <summary>
    /// Evaluates screen-space cursor coordinates (e.g. from Win32 GetCursorPos poll or PointerMoved).
    /// Returns true if meaningful movement (>= 3px) occurred and woke the chrome.
    /// </summary>
    public bool OnCursorPositionSample(int x, int y, bool insideWindow, bool hasMedia, bool isPaused)
    {
        if (_lastCursorX == int.MinValue)
        {
            _lastCursorX = x;
            _lastCursorY = y;
            return false;
        }

        int dx = Math.Abs(x - _lastCursorX);
        int dy = Math.Abs(y - _lastCursorY);
        if (dx < 3 && dy < 3)
        {
            return false;
        }

        _lastCursorX = x;
        _lastCursorY = y;

        if (!insideWindow)
        {
            return false;
        }

        Show(hasMedia, isPaused, keepVisible: false);
        return true;
    }

    public bool SetPointerOverControls(bool isOver, bool hasMedia, bool isPaused)
    {
        IsPointerOverControls = isOver;
        if (isOver)
        {
            return Show(hasMedia, isPaused, keepVisible: true);
        }
        return CanAutoHide(hasMedia, isPaused);
    }

    public bool SetDrawerOpen(bool isOpen, bool hasMedia, bool isPaused)
    {
        IsDrawerOpen = isOpen;
        if (isOpen)
        {
            return Show(hasMedia, isPaused, keepVisible: true);
        }
        return CanAutoHide(hasMedia, isPaused);
    }

    public bool SetContextMenuOpen(bool isOpen, bool hasMedia, bool isPaused)
    {
        IsContextMenuOpen = isOpen;
        if (isOpen)
        {
            return Show(hasMedia, isPaused, keepVisible: true);
        }
        return CanAutoHide(hasMedia, isPaused);
    }

    public void SetWindowActive(bool isActive)
    {
        IsWindowActive = isActive;
        if (!isActive)
        {
            // Never hide cursor or trap pointer-over state when window loses focus
            IsCursorHidden = false;
            IsPointerOverControls = false;
        }
    }
}
