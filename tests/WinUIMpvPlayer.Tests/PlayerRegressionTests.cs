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

    [Fact]
    public void LiveDecoderSwitchAndStatsSnapshot_WorksWithoutCrash()
    {
        var dllPath = Path.Combine(AppContext.BaseDirectory, "libmpv-2.dll");
        if (!File.Exists(dllPath))
        {
            return;
        }

        using var engine = new MpvPlayerEngine();
        engine.Initialize();
        engine.LoadFile("av://lavfi:testsrc2=size=640x360:rate=30:duration=10");
        Thread.Sleep(200);

        engine.SetHardwareDecodeMode(HardwareDecodeMode.ForceSoftware);
        Assert.Equal(HardwareDecodeMode.ForceSoftware, engine.DecodeMode);

        engine.SetHardwareDecodeMode(HardwareDecodeMode.ForceHardware);
        Assert.Equal(HardwareDecodeMode.ForceHardware, engine.DecodeMode);

        engine.SetHardwareDecodeMode(HardwareDecodeMode.Auto);
        var snap = engine.GetStatsSnapshot(processCpuPercent: 1.5, processMemoryMB: 210.4);
        Assert.Equal(HardwareDecodeMode.Auto, snap.ConfiguredDecodeMode);
        Assert.Contains("CPU 1.5%", snap.SystemPerfLine);
    }

    [Fact]
    public void VisualPresetsAspectAndRotateStress_DoesNotCrash()
    {
        var dllPath = Path.Combine(AppContext.BaseDirectory, "libmpv-2.dll");
        if (!File.Exists(dllPath))
        {
            return;
        }

        using var engine = new MpvPlayerEngine();
        engine.Initialize();
        engine.LoadFile("av://lavfi:testsrc2=size=1280x720:rate=60:duration=15");
        Thread.Sleep(200);

        var presets = new[] { "balanced", "cinema-hdr", "anime-crisp", "vivid", "low-power" };
        var aspects = new[] { "auto", "16:9", "4:3", "2.35:1", "stretch" };

        for (int round = 0; round < 3; round++)
        {
            foreach (var preset in presets)
            {
                engine.ApplyVisualPreset(preset);
                Thread.Sleep(25);
            }
            foreach (var aspect in aspects)
            {
                engine.SetAspectRatio(aspect);
                Thread.Sleep(15);
            }
            engine.SetVideoRotate(round * 90);
            engine.SetVideoEq("brightness", 10);
            engine.SetVideoEq("contrast", -5);
            engine.ResetVideoAdjustments();
        }

        Assert.True(engine.IsInitialized);
    }
}

public sealed class StatsForNerdsAndDecodeModeTests
{
    [Fact]
    public void DecodeModeMapping_ProducesExpectedMpvOptions()
    {
        Assert.Equal("auto-copy", PlaybackStatsSnapshot.MapDecodeModeToMpvOption(HardwareDecodeMode.Auto));
        Assert.Equal("d3d11va-copy,nvdec-copy,auto-copy", PlaybackStatsSnapshot.MapDecodeModeToMpvOption(HardwareDecodeMode.ForceHardware));
        Assert.Equal("no", PlaybackStatsSnapshot.MapDecodeModeToMpvOption(HardwareDecodeMode.ForceSoftware));

        Assert.Equal(HardwareDecodeMode.Auto, PlaybackStatsSnapshot.ParseDecodeModeTag("auto"));
        Assert.Equal(HardwareDecodeMode.ForceHardware, PlaybackStatsSnapshot.ParseDecodeModeTag("hw"));
        Assert.Equal(HardwareDecodeMode.ForceSoftware, PlaybackStatsSnapshot.ParseDecodeModeTag("sw"));
    }

    [Fact]
    public void StatsSnapshot_FormatsHardwareAndSoftwareTelemetryClearly()
    {
        var hwSnap = new PlaybackStatsSnapshot
        {
            VideoCodec = "hevc",
            VideoWidth = 3840,
            VideoHeight = 2160,
            ContainerFps = 60,
            EstimatedFps = 59.94,
            HwdecCurrent = "d3d11va-copy",
            VideoBitrateBps = 18_500_000,
            AudioCodec = "aac",
            AudioSampleRateHz = 48000,
            AudioChannels = 2,
            PixelFormat = "p010",
            ColorPrimaries = "bt.2020",
            DroppedFrames = 0,
            AvSyncSeconds = 0.001,
            CacheAheadSeconds = 15.4,
            ProcessCpuPercent = 1.2,
            ProcessMemoryMB = 320.5
        };

        Assert.True(hwSnap.IsHardwareDecoding);
        Assert.Equal("HW · d3d11va-copy (GPU)", hwSnap.DecoderDisplayText);
        Assert.Contains("3840×2160", hwSnap.ResolutionAndFpsText);
        Assert.Contains("HEVC · 18.50 Mbps", hwSnap.VideoCodecLine);
        Assert.Contains("AAC · 48 kHz (2ch)", hwSnap.AudioCodecLine);
        Assert.Equal("p010 / bt.2020", hwSnap.ColorFormatLine);

        var swSnap = new PlaybackStatsSnapshot { HwdecCurrent = "no" };
        Assert.False(swSnap.IsHardwareDecoding);
        Assert.Equal("SW · CPU (FFmpeg)", swSnap.DecoderDisplayText);
    }
}

public sealed class CrashDiagnosticsTests
{
    [Fact]
    public void DiagnosticRingBuffer_WrapsAroundAndPreservesOrder()
    {
        var rb = new DiagnosticRingBuffer(capacity: 3);
        rb.Add("UI", "INFO", "one");
        rb.Add("UI", "INFO", "two");
        rb.Add("UI", "WARN", "three");
        rb.Add("GPU", "ERROR", "four");

        Assert.Equal(3, rb.Count);
        var snap = rb.GetSnapshot();
        Assert.Equal("two", snap[0].Message);
        Assert.Equal("three", snap[1].Message);
        Assert.Equal("four", snap[2].Message);

        var lastTwo = rb.GetSnapshot(2);
        Assert.Equal(2, lastTwo.Count);
        Assert.Equal("three", lastTwo[0].Message);
        Assert.Equal("four", lastTwo[1].Message);
    }

    [Fact]
    public void CrashReportAndDiagnosticZipExport_IncludesSystemInfoAndBreadcrumbs()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"fluentmpv_diag_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            CrashDiagnostics.RecordBreadcrumb("TEST", "INFO", "Simulated fullscreen toggle");
            var reportPath = CrashDiagnostics.WriteManagedCrashReport(
                "UnitTest",
                new InvalidOperationException("Simulated fault"),
                tempDir);

            Assert.True(File.Exists(reportPath));
            var reportContent = File.ReadAllText(reportPath);
            Assert.Contains("Simulated fault", reportContent);
            Assert.Contains("Simulated fullscreen toggle", reportContent);
            Assert.Equal(1, CrashDiagnostics.CountStoredCrashReports(tempDir));

            var zipPath = CrashDiagnostics.ExportDiagnosticBundle("Decoder=HW", tempDir);
            Assert.True(File.Exists(zipPath));

            using var archive = System.IO.Compression.ZipFile.OpenRead(zipPath);
            Assert.Contains(archive.Entries, e => e.FullName == "system-info.txt");
            Assert.Contains(archive.Entries, e => e.FullName == "breadcrumbs.log");
            Assert.Contains(archive.Entries, e => e.FullName.StartsWith("crashes/", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
