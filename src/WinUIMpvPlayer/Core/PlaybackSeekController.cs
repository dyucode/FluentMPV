namespace WinUIMpvPlayer.Core;

/// <summary>
/// Deterministic seek coordinator that prevents slider snap-back, feedback seek loops,
/// and accidental EOF skips when rapidly fast-forwarding with keyboard or slider drags.
/// </summary>
public sealed class PlaybackSeekController
{
    private readonly TimeSpan _staleIgnoreWindow;
    private readonly double _convergenceToleranceSeconds;

    private double? _pendingTargetSeconds;
    private DateTimeOffset _pendingSetAtUtc = DateTimeOffset.MinValue;
    private bool _isDragging;

    public PlaybackSeekController(TimeSpan? staleIgnoreWindow = null, double convergenceToleranceSeconds = 1.5)
    {
        _staleIgnoreWindow = staleIgnoreWindow ?? TimeSpan.FromMilliseconds(450);
        _convergenceToleranceSeconds = convergenceToleranceSeconds;
    }

    public bool IsDragging => _isDragging;
    public double? PendingTargetSeconds => _pendingTargetSeconds;

    public void Reset()
    {
        _isDragging = false;
        _pendingTargetSeconds = null;
        _pendingSetAtUtc = DateTimeOffset.MinValue;
    }

    public void BeginDrag()
    {
        _isDragging = true;
    }

    /// <summary>
    /// Completes a slider drag and returns the clamped target timestamp to seek to.
    /// </summary>
    public double? EndDrag(double sliderValue, double duration, DateTimeOffset nowUtc)
    {
        if (!_isDragging)
        {
            return null;
        }

        _isDragging = false;
        return RegisterAbsoluteSeek(sliderValue, duration, nowUtc);
    }

    /// <summary>
    /// Computes a safe absolute seek target and locks out stale engine time-pos callbacks briefly.
    /// </summary>
    public double RegisterAbsoluteSeek(double requestedSeconds, double duration, DateTimeOffset nowUtc)
    {
        var safeMax = duration > 1.0 ? duration - 0.35 : Math.Max(0, duration);
        var clamped = double.IsNaN(requestedSeconds) || double.IsInfinity(requestedSeconds)
            ? 0
            : Math.Clamp(requestedSeconds, 0, safeMax);

        _pendingTargetSeconds = clamped;
        _pendingSetAtUtc = nowUtc;
        return clamped;
    }

    /// <summary>
    /// Computes a safe absolute target for a relative jump (+5s, -5s, +30s, -10s).
    /// Accumulates cleanly during rapid key presses and clamps before EOF so fast-forwarding
    /// never accidentally triggers end-of-file playlist skipping.
    /// </summary>
    public double RegisterRelativeSeek(double currentEnginePos, double deltaSeconds, double duration, DateTimeOffset nowUtc)
    {
        var basePos = (_pendingTargetSeconds.HasValue && (nowUtc - _pendingSetAtUtc) <= _staleIgnoreWindow)
            ? _pendingTargetSeconds.Value
            : Math.Max(0, currentEnginePos);

        return RegisterAbsoluteSeek(basePos + deltaSeconds, duration, nowUtc);
    }

    /// <summary>
    /// Returns true if an incoming slider ValueChanged event (not from drag and not from engine sync)
    /// represents a genuine user click on the timeline track.
    /// </summary>
    public bool ShouldTriggerTrackClickSeek(double newSliderValue, double enginePosition, DateTimeOffset nowUtc)
    {
        if (_isDragging)
        {
            return false;
        }

        if (_pendingTargetSeconds.HasValue && (nowUtc - _pendingSetAtUtc) <= _staleIgnoreWindow)
        {
            // Ignore echo ValueChanged near our own pending seek
            if (Math.Abs(newSliderValue - _pendingTargetSeconds.Value) < 1.0)
            {
                return false;
            }
        }

        return Math.Abs(newSliderValue - enginePosition) > 0.6;
    }

    /// <summary>
    /// Determines whether the UI slider should accept an incoming time-pos update from libmpv.
    /// Suppresses stale pre-seek timestamps while an async seek is in flight.
    /// </summary>
    public bool ShouldAcceptEnginePosition(double reportedPos, DateTimeOffset nowUtc)
    {
        if (_isDragging || double.IsNaN(reportedPos) || double.IsInfinity(reportedPos) || reportedPos < 0)
        {
            return false;
        }

        if (_pendingTargetSeconds.HasValue)
        {
            // If engine converged near the target, clear lock and accept immediately
            if (Math.Abs(reportedPos - _pendingTargetSeconds.Value) <= _convergenceToleranceSeconds)
            {
                _pendingTargetSeconds = null;
                return true;
            }

            // Still inside ignore window -> reject stale pre-seek frame timestamp
            if ((nowUtc - _pendingSetAtUtc) < _staleIgnoreWindow)
            {
                return false;
            }

            // Window expired -> clear lock and resume normal sync
            _pendingTargetSeconds = null;
        }

        return true;
    }
}
