using WinUIMpvPlayer.Core;
using Xunit;

namespace WinUIMpvPlayer.Tests;

public sealed class PlaybackSeekControllerTests
{
    [Fact]
    public void RapidRelativeForwardSeeks_AccumulateCleanlyWithoutSnapBack()
    {
        var ctrl = new PlaybackSeekController();
        var t0 = DateTimeOffset.UtcNow;

        // Simulate user pressing Right (+5s) 4 times rapidly while engine still reports 100s
        double r1 = ctrl.RegisterRelativeSeek(100, 5, 600, t0);
        double r2 = ctrl.RegisterRelativeSeek(100, 5, 600, t0.AddMilliseconds(60));
        double r3 = ctrl.RegisterRelativeSeek(100, 5, 600, t0.AddMilliseconds(120));
        double r4 = ctrl.RegisterRelativeSeek(100, 5, 600, t0.AddMilliseconds(180));

        Assert.Equal(105, r1, 2);
        Assert.Equal(110, r2, 2);
        Assert.Equal(115, r3, 2);
        Assert.Equal(120, r4, 2);
    }

    [Fact]
    public void FastForwardPastDuration_ClampsSafelyBeforeEof()
    {
        var ctrl = new PlaybackSeekController();
        var t0 = DateTimeOffset.UtcNow;

        double target = ctrl.RegisterRelativeSeek(590, 30, 600, t0);

        Assert.True(target < 600, "Fast-forward must clamp before EOF so playlist does not accidentally skip.");
        Assert.Equal(599.65, target, 2);
    }

    [Fact]
    public void StaleEngineTimePosAfterSeek_IsSuppressedUntilConvergedOrTimeout()
    {
        var ctrl = new PlaybackSeekController(TimeSpan.FromMilliseconds(450), convergenceToleranceSeconds: 1.5);
        var t0 = DateTimeOffset.UtcNow;

        ctrl.RegisterAbsoluteSeek(250, 600, t0);

        // 50ms later, libmpv still emits stale pre-seek frame position 100.2s -> must be rejected
        Assert.False(ctrl.ShouldAcceptEnginePosition(100.2, t0.AddMilliseconds(50)));

        // 120ms later, libmpv arrives near 250.4s -> accepted immediately & lock cleared
        Assert.True(ctrl.ShouldAcceptEnginePosition(250.4, t0.AddMilliseconds(120)));
        Assert.Null(ctrl.PendingTargetSeconds);
    }

    [Fact]
    public void Dragging_BlocksEngineUpdatesAndEchoTrackClicks()
    {
        var ctrl = new PlaybackSeekController();
        var t0 = DateTimeOffset.UtcNow;

        ctrl.BeginDrag();
        Assert.False(ctrl.ShouldAcceptEnginePosition(42, t0));
        Assert.False(ctrl.ShouldTriggerTrackClickSeek(120, 42, t0));

        var seekTarget = ctrl.EndDrag(180, 600, t0.AddMilliseconds(100));
        Assert.Equal(180, seekTarget);

        // Echo ValueChanged near 180 should NOT trigger a second redundant seek
        Assert.False(ctrl.ShouldTriggerTrackClickSeek(180.2, 42, t0.AddMilliseconds(120)));
    }

    [Fact]
    public void InvalidTimestamps_AreSafelyIgnoredOrClamped()
    {
        var ctrl = new PlaybackSeekController();
        var t0 = DateTimeOffset.UtcNow;

        Assert.Equal(0, ctrl.RegisterAbsoluteSeek(double.NaN, 300, t0));
        Assert.Equal(0, ctrl.RegisterAbsoluteSeek(-50, 300, t0));
        Assert.False(ctrl.ShouldAcceptEnginePosition(double.NaN, t0));
        Assert.False(ctrl.ShouldAcceptEnginePosition(-1, t0));
    }
}

public sealed class OscVisibilityControllerTests
{
    [Fact]
    public void HiddenOsc_AlwaysWakesOnCursorMoveInsideWindow()
    {
        var osc = new OscVisibilityController();

        // Hide while playing
        Assert.True(osc.TryHideOnIdle(hasMedia: true, isPaused: false));
        Assert.False(osc.IsChromeVisible);
        Assert.True(osc.IsCursorHidden);

        // Seed initial cursor coordinates
        Assert.False(osc.OnCursorPositionSample(500, 400, insideWindow: true, hasMedia: true, isPaused: false));

        // 1px jitter does not wake
        Assert.False(osc.OnCursorPositionSample(501, 401, insideWindow: true, hasMedia: true, isPaused: false));
        Assert.False(osc.IsChromeVisible);

        // Real movement (>= 3px) inside window MUST wake chrome and restore cursor
        Assert.True(osc.OnCursorPositionSample(510, 400, insideWindow: true, hasMedia: true, isPaused: false));
        Assert.True(osc.IsChromeVisible);
        Assert.False(osc.IsCursorHidden);
    }

    [Fact]
    public void PausedOrDrawerOrContextMenu_PreventsAutoHide()
    {
        var osc = new OscVisibilityController();

        Assert.False(osc.TryHideOnIdle(hasMedia: true, isPaused: true));

        osc.SetDrawerOpen(true, hasMedia: true, isPaused: false);
        Assert.False(osc.TryHideOnIdle(hasMedia: true, isPaused: false));
        Assert.True(osc.SetDrawerOpen(false, hasMedia: true, isPaused: false));

        osc.SetContextMenuOpen(true, hasMedia: true, isPaused: false);
        Assert.False(osc.TryHideOnIdle(hasMedia: true, isPaused: false));
        Assert.True(osc.SetContextMenuOpen(false, hasMedia: true, isPaused: false));

        Assert.True(osc.TryHideOnIdle(hasMedia: true, isPaused: false));
    }

    [Fact]
    public void WindowDeactivated_NeverTrapsCursorHidden()
    {
        var osc = new OscVisibilityController();
        Assert.True(osc.TryHideOnIdle(hasMedia: true, isPaused: false));
        Assert.True(osc.IsCursorHidden);

        osc.SetWindowActive(false);
        Assert.False(osc.IsCursorHidden);
        Assert.False(osc.CanAutoHide(hasMedia: true, isPaused: false));
    }
}

public sealed class FolderPlaylistScannerTests
{
    [Fact]
    public void ScanSiblingMedia_UsesWindowsNaturalSortOrder()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"fluentmpv_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var files = new[] { "EP10.mkv", "EP2.mkv", "EP1.mkv", "notes.txt" };
            foreach (var f in files)
            {
                File.WriteAllText(Path.Combine(tempDir, f), "");
            }

            var target = Path.Combine(tempDir, "EP2.mkv");
            var (ordered, selectedIndex) = FolderPlaylistScanner.ScanSiblingMedia(target);

            Assert.Equal(3, ordered.Count);
            Assert.Equal("EP1.mkv", Path.GetFileName(ordered[0]));
            Assert.Equal("EP2.mkv", Path.GetFileName(ordered[1]));
            Assert.Equal("EP10.mkv", Path.GetFileName(ordered[2]));
            Assert.Equal(1, selectedIndex);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}

public sealed class MpvEngineStabilityTests
{
    [Fact]
    public void RapidMultiVideoSwitchAndSeek_DoesNotCrash()
    {
        var dllPath = Path.Combine(AppContext.BaseDirectory, "libmpv-2.dll");
        if (!File.Exists(dllPath))
        {
            return; // Skip gracefully if native DLL isn't present in CI environment
        }

        using var engine = new MpvPlayerEngine();
        engine.Initialize();
        Assert.True(engine.IsInitialized);

        // Rapidly switch between 5 synthetic videos and issue seeks on each
        for (int i = 0; i < 5; i++)
        {
            var src = $"av://lavfi:testsrc2=size=640x360:rate=30:duration=20";
            engine.LoadFile(src);
            Thread.Sleep(180);
            engine.SeekAbsolute(5.0 + i, exact: false);
            engine.SeekRelative(3.0);
            engine.SeekRelative(-2.0);
            Thread.Sleep(80);
        }

        Assert.True(engine.IsInitialized);
    }
}
