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

public sealed class Phase2FeaturesTests
{
    [Fact]
    public void AppSettingsStore_PersistsNormalizesAndResetsCleanly()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"fluentmpv_settings_{Guid.NewGuid():N}.json");
        try
        {
            var store = new AppSettingsStore(tempFile);
            store.Current.DefaultVolume = 180; // should clamp to 150
            store.Current.DecodeMode = "sw";
            store.Current.ShaderProfile = ShaderManager.ProfileAnimeLineArt;
            store.Current.SubtitleFontSize = 56;
            store.Current.SingleInstanceMode = false;
            store.Save();

            var reloaded = new AppSettingsStore(tempFile);
            Assert.Equal(150, reloaded.Current.DefaultVolume);
            Assert.Equal("sw", reloaded.Current.DecodeMode);
            Assert.Equal(ShaderManager.ProfileAnimeLineArt, reloaded.Current.ShaderProfile);
            Assert.Equal(56, reloaded.Current.SubtitleFontSize);
            Assert.False(reloaded.Current.SingleInstanceMode);
            Assert.False(AppSettingsStore.ReadSingleInstancePreference(tempFile));

            reloaded.ResetToDefaults();
            Assert.Equal(100, reloaded.Current.DefaultVolume);
            Assert.Equal("auto", reloaded.Current.DecodeMode);
            Assert.Equal(ShaderManager.ProfileNone, reloaded.Current.ShaderProfile);
            Assert.True(reloaded.Current.SingleInstanceMode);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void ShaderManager_GeneratesValidGlslHookFiles()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"fluentmpv_shaders_{Guid.NewGuid():N}");
        try
        {
            Assert.Null(ShaderManager.EnsureShaderFile(ShaderManager.ProfileNone, tempDir));

            foreach (var profile in new[] { ShaderManager.ProfileAnimeLineArt, ShaderManager.ProfileCinemaCas, ShaderManager.ProfileClarityBoost })
            {
                var path = ShaderManager.EnsureShaderFile(profile, tempDir);
                Assert.NotNull(path);
                Assert.True(File.Exists(path));
                var content = File.ReadAllText(path!);
                Assert.Contains("//!HOOK MAIN", content);
                Assert.Contains("vec4 hook()", content);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SeekbarThumbnailService_QuantizesAndFiltersUrlsCorrectly()
    {
        Assert.Equal(0, SeekbarThumbnailService.QuantizeSeconds(-5));
        Assert.Equal(0, SeekbarThumbnailService.QuantizeSeconds(double.NaN));
        Assert.Equal(14, SeekbarThumbnailService.QuantizeSeconds(14.8));
        Assert.Equal(14, SeekbarThumbnailService.QuantizeSeconds(15.6));
        Assert.Equal(16, SeekbarThumbnailService.QuantizeSeconds(16.1));

        Assert.False(SeekbarThumbnailService.CanGenerateForPath("https://example.com/stream.m3u8"));
        Assert.False(SeekbarThumbnailService.CanGenerateForPath("av://lavfi:testsrc2"));
        Assert.False(SeekbarThumbnailService.CanGenerateForPath(@"Z:\nonexistent\video.mp4"));
    }

    [Fact]
    public void SeekbarThumbnailService_DecodesRealLocalVideoThumbnail()
    {
        var dllPath = Path.Combine(AppContext.BaseDirectory, "libmpv-2.dll");
        var sampleClip = @"D:\Projects\winui-mpv-player\tests\media\clip01_h264_1080p60.mp4";
        if (!File.Exists(dllPath) || !File.Exists(sampleClip))
        {
            return;
        }

        using var svc = new SeekbarThumbnailService();
        using var ready = new ManualResetEventSlim(false);
        ThumbnailFrame? decoded = null;
        svc.ThumbnailReady += frame =>
        {
            decoded = frame;
            ready.Set();
        };

        Assert.Null(svc.RequestThumbnail(sampleClip, 3.2));
        Assert.True(ready.Wait(TimeSpan.FromSeconds(5)), "Background libmpv thumbnail worker should decode frame within 5s.");
        Assert.NotNull(decoded);
        Assert.Equal(SeekbarThumbnailService.ThumbWidth, decoded!.Width);
        Assert.Equal(SeekbarThumbnailService.ThumbHeight, decoded.Height);
        Assert.Equal(SeekbarThumbnailService.ThumbWidth * SeekbarThumbnailService.ThumbHeight * 4, decoded.BgraPixels.Length);
        Assert.Contains(decoded.BgraPixels, b => b != 0 && b != 0xFF); // Non-blank real decoded pixels

        // Second call for same 2s bucket must hit RAM LRU cache immediately
        var cached = svc.RequestThumbnail(sampleClip, 3.5);
        Assert.NotNull(cached);
        Assert.Equal(decoded.BucketSeconds, cached!.BucketSeconds);
    }

    [Fact]
    public void LiveGlslShadersAndDualSubtitles_WorkOnRealLibmpvWithoutCrash()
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

        engine.ApplySubtitleStyle("Microsoft YaHei UI", 48, "#FFFFE066", 42, 0.85);
        engine.SetSecondarySubtitleTrack(1);
        Assert.Equal(1, engine.SecondarySubtitleTrackId);
        engine.SetSecondarySubtitleTrack(0);

        foreach (var profile in new[] { ShaderManager.ProfileAnimeLineArt, ShaderManager.ProfileCinemaCas, ShaderManager.ProfileClarityBoost, ShaderManager.ProfileNone })
        {
            engine.ApplyGlslShaderProfile(profile);
            Assert.Equal(profile, engine.ActiveShaderProfile);
            Thread.Sleep(30);
        }

        Assert.True(engine.IsInitialized);
    }
}

public sealed class Phase3EcosystemTests
{
    [Fact]
    public void WebDavPropfindParser_ExtractsFoldersAndAuthenticatedMediaUrls()
    {
        const string xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <d:multistatus xmlns:d="DAV:">
              <d:response>
                <d:href>/dav/movies/</d:href>
                <d:propstat><d:prop><d:resourcetype><d:collection/></d:resourcetype></d:prop></d:propstat>
              </d:response>
              <d:response>
                <d:href>/dav/movies/4K/</d:href>
                <d:propstat><d:prop><d:displayname>4K</d:displayname><d:resourcetype><d:collection/></d:resourcetype></d:prop></d:propstat>
              </d:response>
              <d:response>
                <d:href>/dav/movies/Dune_4K_HDR.mkv</d:href>
                <d:propstat><d:prop><d:displayname>Dune_4K_HDR.mkv</d:displayname><d:getcontentlength>4294967296</d:getcontentlength></d:prop></d:propstat>
              </d:response>
              <d:response>
                <d:href>/dav/movies/readme.txt</d:href>
                <d:propstat><d:prop><d:displayname>readme.txt</d:displayname><d:getcontentlength>512</d:getcontentlength></d:prop></d:propstat>
              </d:response>
            </d:multistatus>
            """;

        var items = NetworkLibraryService.ParseWebDavPropfind(xml, "https://nas.local:5244/dav/movies/", "admin", "p@ss");
        Assert.Equal(2, items.Count); // self & readme.txt excluded
        Assert.True(items[0].IsFolder);
        Assert.Equal("4K", items[0].Name);
        Assert.False(items[1].IsFolder);
        Assert.Equal("Dune_4K_HDR.mkv", items[1].Name);
        Assert.Contains("admin:p%40ss@nas.local:5244", items[1].PlayableUrl);
        Assert.Equal("4K · HDR", items[1].FormatBadge);
        Assert.Contains("4.00 GB", items[1].MetaText);
    }

    [Fact]
    public void EmbyJellyfinParser_GeneratesZeroTranscodeDirectStreamUrls()
    {
        const string json = """
            {
              "Items": [
                { "Id": "lib1", "Name": "Movies", "Type": "CollectionFolder", "IsFolder": true },
                { "Id": "vid42", "Name": "Interstellar", "Type": "Movie", "IsFolder": false, "ImageTags": { "Primary": "abc999" }, "MediaSources": [ { "Size": 10737418240 } ] }
              ]
            }
            """;

        var items = NetworkLibraryService.ParseEmbyJellyfinItems(json, "http://192.168.1.10:8096/", "secretkey123");
        Assert.Equal(2, items.Count);
        Assert.True(items[0].IsFolder);
        Assert.False(items[1].IsFolder);
        Assert.Equal("http://192.168.1.10:8096/Videos/vid42/stream?static=true&api_key=secretkey123", items[1].PlayableUrl);
        Assert.Contains("/Items/vid42/Images/Primary?", items[1].PosterUrl);
        Assert.Contains("10.00 GB", items[1].MetaText);
    }

    [Fact]
    public void SmbNormalization_HandlesHostOnlyAndSchemePrefixes()
    {
        Assert.Equal(@"\\danielyu", NetworkLibraryService.NormalizeSmbEndpoint("danielyu"));
        Assert.True(NetworkLibraryService.IsSmbHostRoot(@"\\danielyu"));
        Assert.Equal(@"\\danielyu\movie", NetworkLibraryService.NormalizeSmbEndpoint("smb://danielyu/movie/"));
        Assert.False(NetworkLibraryService.IsSmbHostRoot(@"\\danielyu\movie"));
        Assert.Equal(@"\\192.168.1.10\share", NetworkLibraryService.NormalizeSmbEndpoint("//192.168.1.10/share"));
        Assert.Equal(@"Z:\Movies", NetworkLibraryService.NormalizeSmbEndpoint(@"Z:/Movies/"));
        Assert.False(NetworkLibraryService.IsSmbHostRoot(@"Z:\Movies"));
    }

    [Fact]
    public void CredentialProtector_EncryptsAtRestAndMigratesLegacyPlaintext()
    {
        var encrypted = CredentialProtector.Protect("MySuperSecretNAS#123");
        Assert.StartsWith("dpapi:", encrypted, StringComparison.Ordinal);
        Assert.DoesNotContain("MySuperSecretNAS#123", encrypted, StringComparison.Ordinal);
        Assert.Equal("MySuperSecretNAS#123", CredentialProtector.Unprotect(encrypted));
        Assert.Equal("legacy-plain", CredentialProtector.Unprotect("legacy-plain"));

        var tempFile = Path.Combine(Path.GetTempPath(), $"fluentmpv_dpapi_{Guid.NewGuid():N}.json");
        try
        {
            var store = new NetworkServerStore(tempFile);
            store.AddOrUpdate(new NetworkServerProfile
            {
                Name = "Encrypted NAS",
                Type = NetworkServerType.SmbShare,
                Endpoint = @"\\nas\movies",
                Username = "daniel",
                Secret = "TopSecretPassword!"
            });

            var rawJson = File.ReadAllText(tempFile);
            Assert.DoesNotContain("TopSecretPassword!", rawJson, StringComparison.Ordinal);
            Assert.Contains("dpapi:", rawJson, StringComparison.Ordinal);

            var reloaded = new NetworkServerStore(tempFile).GetAll();
            Assert.Single(reloaded);
            Assert.Equal("TopSecretPassword!", reloaded[0].Secret);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void NetworkServerStore_PersistsAddAndRemoveCleanly()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"fluentmpv_servers_{Guid.NewGuid():N}.json");
        try
        {
            var store = new NetworkServerStore(tempFile);
            var profile = new NetworkServerProfile
            {
                Name = "Home Synology",
                Type = NetworkServerType.WebDav,
                Endpoint = "https://nas.home/dav"
            };
            store.AddOrUpdate(profile);

            var reloaded = new NetworkServerStore(tempFile);
            Assert.Single(reloaded.GetAll());
            Assert.Equal("Home Synology", reloaded.GetAll()[0].Name);

            reloaded.Remove(profile.Id);
            Assert.Empty(new NetworkServerStore(tempFile).GetAll());
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void UpdateChecker_ParsesGitHubReleaseTagAndComparesVersions()
    {
        const string newerJson = """{"tag_name":"v1.1.0","html_url":"https://github.com/dyucode/FluentMPV/releases/tag/v1.1.0"}""";
        var resNew = UpdateCheckerService.ParseReleaseJson(newerJson, new Version(1, 0, 0));
        Assert.True(resNew.Success);
        Assert.True(resNew.UpdateAvailable);
        Assert.Equal("1.1.0", resNew.LatestVersion);

        const string sameJson = """{"tag_name":"v1.0.0","html_url":"https://github.com/dyucode/FluentMPV/releases/tag/v1.0.0"}""";
        var resSame = UpdateCheckerService.ParseReleaseJson(sameJson, new Version(1, 0, 0));
        Assert.True(resSame.Success);
        Assert.False(resSame.UpdateAvailable);
    }

    [Fact]
    public void SubtitlePluginService_ExpandsQuotedAndUnquotedTemplatesSafely()
    {
        var (exe1, args1) = SubtitlePluginService.ExpandCommandTemplate(
            "\"C:\\Tools\\whisper-cli.exe\" -m base.bin -f \"{input}\" -of \"{output}\"",
            "D:\\Movies\\test.mkv",
            "C:\\Subs\\test.srt");
        Assert.Equal(@"C:\Tools\whisper-cli.exe", exe1);
        Assert.Equal("-m base.bin -f \"D:\\Movies\\test.mkv\" -of \"C:\\Subs\\test.srt\"", args1);

        var (exe2, args2) = SubtitlePluginService.ExpandCommandTemplate(
            "faster-whisper \"{input}\" \"{output}\"",
            "D:\\a.mp4",
            "D:\\a.srt");
        Assert.Equal("faster-whisper", exe2);
        Assert.Equal("\"D:\\a.mp4\" \"D:\\a.srt\"", args2);
    }
}

public sealed class LumenArchitectureAndStoreComplianceTests
{
    [Fact]
    public void AmbientGlowEngine_ExtractsFourQuadrantsBoostsSaturationAndClampsDarkFloor()
    {
        var rgba = new byte[AmbientGlowEngine.BufferByteLength];

        // Paint 16x9 quadrants: TL=pure black (tests >=24 dark floor), TR=warm amber, BL=deep cyan, BR=vivid violet
        for (int y = 0; y < AmbientGlowEngine.SampleHeight; y++)
        {
            for (int x = 0; x < AmbientGlowEngine.SampleWidth; x++)
            {
                int idx = (y * AmbientGlowEngine.SampleWidth + x) * 4;
                if (x < 8 && y < 4)
                {
                    rgba[idx] = 0; rgba[idx + 1] = 0; rgba[idx + 2] = 0; rgba[idx + 3] = 255;
                }
                else if (x >= 8 && y < 4)
                {
                    rgba[idx] = 210; rgba[idx + 1] = 110; rgba[idx + 2] = 20; rgba[idx + 3] = 255;
                }
                else if (x < 8 && y >= 5)
                {
                    rgba[idx] = 18; rgba[idx + 1] = 120; rgba[idx + 2] = 185; rgba[idx + 3] = 255;
                }
                else
                {
                    rgba[idx] = 150; rgba[idx + 1] = 55; rgba[idx + 2] = 220; rgba[idx + 3] = 255;
                }
            }
        }

        var soft = AmbientGlowEngine.ExtractFrom16x9Rgba(rgba, AmbientGlowMode.Soft);
        var vivid = AmbientGlowEngine.ExtractFrom16x9Rgba(rgba, AmbientGlowMode.Vivid);

        // §4.1 Dark-scene floor >= 24 prevents gray flicker on pure-black frames
        Assert.True(soft.TopLeft.R >= 24 && soft.TopLeft.G >= 24 && soft.TopLeft.B >= 24);

        // Distinct quadrant hues preserved & Vivid boosts saturation stronger than Soft
        Assert.True(soft.TopRight.R > soft.TopRight.B);
        Assert.True(vivid.TopRight.R >= soft.TopRight.R);
        Assert.True(soft.BottomLeft.B > soft.BottomLeft.R);
        Assert.True(soft.BottomRight.B > soft.BottomRight.G);
    }

    [Fact]
    public void AmbientGlowEngine_SmoothInterpolationConvergesOver650ms()
    {
        var start = new AmbientQuadColors(
            new AmbientRgb(24, 24, 28),
            new AmbientRgb(24, 24, 28),
            new AmbientRgb(24, 24, 28),
            new AmbientRgb(24, 24, 28));
        var target = new AmbientQuadColors(
            new AmbientRgb(240, 120, 40),
            new AmbientRgb(40, 180, 245),
            new AmbientRgb(80, 220, 140),
            new AmbientRgb(210, 70, 240));

        var cur = start;
        // Step 20 ticks of 33ms (~660ms)
        for (int i = 0; i < 20; i++)
        {
            cur = AmbientGlowEngine.InterpolateSmooth(cur, target, 0.033, 0.65);
        }

        // After ~660ms (~3 tau), exponential smoothing reaches ~95%+ of target without overshoot
        Assert.InRange(cur.TopLeft.R, 220, 240);
        Assert.InRange(cur.TopRight.B, 225, 245);
        Assert.InRange(cur.BottomLeft.G, 205, 220);
        Assert.InRange(cur.BottomRight.B, 220, 240);
    }

    [Fact]
    public void LumenMediaSpecs_FormatsDynamicStreamBadgesAndChapters()
    {
        Assert.Equal("4K · HDR · ATMOS · 7.1",
            LumenMediaSpecs.FormatStreamSpecBadge(3840, 2160, "pq", "bt.2020", "truehd", 8));
        Assert.Equal("1080p · DTS",
            LumenMediaSpecs.FormatStreamSpecBadge(1920, 1080, "bt.1886", "bt.709", "dts", 6));

        var chapters = new[]
        {
            new ChapterItem(0, "01 · 序幕", 0.0),
            new ChapterItem(1, "02 · 穿越星门", 42.5),
            new ChapterItem(2, "03 · 事件视界", 128.0)
        };

        Assert.Equal("01 · 序幕", LumenMediaSpecs.FindChapterAt(chapters, 12.0)?.Title);
        Assert.Equal("02 · 穿越星门", LumenMediaSpecs.FindChapterAt(chapters, 42.5)?.Title);
        Assert.Equal("03 · 事件视界", LumenMediaSpecs.FindChapterAt(chapters, 200.0)?.Title);
    }

    [Fact]
    public void LumenMediaSpecs_ResolvesFourModeDualChineseEnglishOffSubtitles()
    {
        var subs = new[]
        {
            new TrackItem { Id = 0, Type = "sub", Title = "Off" },
            new TrackItem { Id = 1, Type = "sub", Lang = "zh-CN", Title = "简体中文" },
            new TrackItem { Id = 2, Type = "sub", Lang = "en", Title = "English" }
        };

        var dual = LumenMediaSpecs.ResolveSubtitleModeTracks(subs, SubtitleLanguageMode.Dual);
        Assert.Equal(1, dual.PrimarySid);
        Assert.Equal(2, dual.SecondarySid);

        var zh = LumenMediaSpecs.ResolveSubtitleModeTracks(subs, SubtitleLanguageMode.Chinese);
        Assert.Equal(1, zh.PrimarySid);
        Assert.Equal(0, zh.SecondarySid);

        var en = LumenMediaSpecs.ResolveSubtitleModeTracks(subs, SubtitleLanguageMode.English);
        Assert.Equal(2, en.PrimarySid);
        Assert.Equal(0, en.SecondarySid);

        var off = LumenMediaSpecs.ResolveSubtitleModeTracks(subs, SubtitleLanguageMode.Off);
        Assert.Equal(0, off.PrimarySid);
        Assert.Equal(0, off.SecondarySid);
    }

    [Fact]
    public void StoreSandboxAccess_ExposesCompleteLgplAndZeroTelemetryDisclosures()
    {
        var notice = StoreSandboxAccess.GetLgplOpenSourceNoticeText();
        Assert.Contains("libmpv", notice);
        Assert.Contains("LGPL", notice);
        Assert.Contains("FFmpeg", notice);
        Assert.Contains("libass", notice);
        Assert.Contains("ZERO", notice);

        // RememberStorageItem must never throw in unpackaged test hosts
        StoreSandboxAccess.RememberStorageItem(null);
    }
}
