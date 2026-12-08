using System.Collections.ObjectModel;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Media;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI.ViewManagement;
using WinRT.Interop;
using WinUIMpvPlayer.Core;

namespace WinUIMpvPlayer.UI;

public sealed partial class MainWindow : Window
{
    private static readonly HashSet<string> SubtitleExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".srt", ".ass", ".ssa", ".vtt", ".sub", ".idx", ".sup", ".lrc"
    };

    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".m4v", ".ts", ".m2ts", ".mpg", ".mpeg", ".3gp",
        ".mp3", ".flac", ".wav", ".aac", ".ogg", ".m4a", ".opus"
    };

    private static readonly double[] QuickSpeedSteps = { 0.5, 1.0, 1.25, 1.5, 2.0 };
    private static readonly double[] FineSpeedSteps = { 0.5, 0.75, 1.0, 1.25, 1.5, 2.0 };
    private static readonly string[] SubtitleModeCycle = { "dual", "zh", "en", "off" };

    // Idle auto-hide intervals (§4.4: 2.8s inside window, 0.7s on pointer leave)
    private static readonly TimeSpan WindowIdleTimeout = TimeSpan.FromSeconds(2.8);
    private static readonly TimeSpan WindowLeaveTimeout = TimeSpan.FromSeconds(0.7);

    private readonly MpvPlayerEngine _engine = new();
    private readonly AppSettingsStore _settingsStore = new();
    private readonly NetworkServerStore _serverStore = new();
    private readonly NetworkLibraryService _networkLibrary = new();
    private readonly WatchHistoryStore _history = new();
    private readonly SeekbarThumbnailService _thumbnailService = new();
    private readonly PlaybackSeekController _seekController = new();
    private readonly OscVisibilityController _oscController = new();
    private readonly AccessibilitySettings _accessibilitySettings = new();
    private readonly ObservableCollection<PlaylistEntry> _playlist = new();
    private readonly Stack<(string? Key, string Label)> _remoteNavStack = new();
    private readonly List<Border> _timelineSegmentFills = new();
    private readonly List<(double Start, double End)> _timelineSegmentRanges = new();

    private NetworkServerProfile? _activeRemoteServer;
    private string? _latestReleaseDownloadUrl;

    private readonly DispatcherQueueTimer _autoHideTimer;
    private readonly DispatcherQueueTimer _cursorWakeTimer;
    private readonly DispatcherQueueTimer _statsTimer;
    private readonly DispatcherQueueTimer _debugTimer;
    private readonly DispatcherQueueTimer _osdTimer;
    private readonly DispatcherQueueTimer _subLiftTimer;
    private readonly DispatcherQueueTimer _letterboxTimer;
    private readonly DispatcherQueueTimer _singleTapTimer;

    private AppWindow? _appWindow;
    private nint _hwnd;
    private SystemMediaTransportControls? _smtc;
    private WriteableBitmap? _seekPreviewBitmap;
    private int _activePreviewBucket = -1;
    private bool _isHoveringSeekBar;
    private bool _isScrubbingTimeline;
    private double _scrubTargetSeconds;

    private bool _isUpdatingSettingsUi;
    private readonly bool _isConstructed;
    private bool _isStatsForNerdsVisible;
    private bool _isForcedHidden;
    private bool _isDrawerOpen;
    private Border? _activePopover;
    private bool _isWidescreen239;
    private string _activeSubtitleMode = "dual";
    private string _activeColorPreset = "original";


    // Smart Subtitle Lift animation state (§2.2 & §4.5: 380ms cubic-bezier)
    private double _subMarginCurrent = 22;
    private double _subMarginFrom = 22;
    private double _subMarginTo = 22;
    private long _subLiftStartTickMs;
    private int _lastSentSubMargin = -1;

    // 2.39:1 Letterbox animation state (§3.2 L3: 0% <-> 12.5%, 350ms cubic-bezier)
    private double _letterboxRatioCurrent;
    private double _letterboxRatioFrom;
    private double _letterboxRatioTo;
    private long _letterboxStartTickMs;

    private int _brandLogoTapCount;
    private long _lastBrandLogoTapTickMs;
    private TimeSpan _lastCpuTime;
    private DateTimeOffset _lastCpuSampleUtc = DateTimeOffset.MinValue;
    private IReadOnlyList<TrackItem> _cachedAudioTracks = Array.Empty<TrackItem>();
    private IReadOnlyList<TrackItem> _cachedSubTracks = Array.Empty<TrackItem>();
    private IReadOnlyList<ChapterItem> _chapters = Array.Empty<ChapterItem>();
    private int _activeChapterIndex = -1;
    private int _currentPlaylistIndex = -1;
    private string? _currentMediaPath;
    private double? _pendingResumeSeconds;
    private DateTimeOffset _lastHistorySaveUtc = DateTimeOffset.MinValue;
    private int _rotationDegrees;
    private int _lastDisplayedPosSec = -1;
    private int _lastDisplayedDurSec = -1;
    private int _folderScanGeneration;
    private bool _isUpdatingVolumeSlider;
    private bool _isUpdatingTrackCombos;
    private bool _isUpdatingVideoControls;
    private bool _isFullscreen;
    private bool _isPipMode;
    private bool _isAlwaysOnTop;
    private long _lastPresenterToggleTickMs;
    private double _subDelayTotal;
    private readonly string[] _initialFiles;
    private readonly string? _stressTestDir;

    public MainWindow(string[]? initialFiles = null, string? stressTestDir = null)
    {
        _initialFiles = initialFiles ?? Array.Empty<string>();
        _stressTestDir = stressTestDir;
        InitializeComponent();

        // Enable GPU Composition translation on animated chrome elements (§2.2)
        ElementCompositionPreview.SetIsTranslationEnabled(TopChrome, true);
        ElementCompositionPreview.SetIsTranslationEnabled(BottomChromeContainer, true);
        ElementCompositionPreview.SetIsTranslationEnabled(SideDrawer, true);
        ElementCompositionPreview.SetIsTranslationEnabled(CinemaSeekThumb, true);
        ElementCompositionPreview.GetElementVisual(CinemaSeekThumb).CenterPoint = new Vector3(7f, 7f, 0f);
        ElementCompositionPreview.SetIsTranslationEnabled(SubPopover, true);
        ElementCompositionPreview.SetIsTranslationEnabled(SettingsPopover, true);
        ElementCompositionPreview.SetIsTranslationEnabled(OsdFeedbackPill, true);

        SetElementScaleImmediate(CinemaSeekThumb, 0f);

        ConfigureWindowChrome();

        _autoHideTimer = DispatcherQueue.CreateTimer();
        _autoHideTimer.Interval = WindowIdleTimeout;
        _autoHideTimer.IsRepeating = false;
        _autoHideTimer.Tick += (_, _) => HideChromeIfIdle();

        // Lightweight 120ms Win32 cursor wake fallback (only active while OSC is hidden during playback)
        _cursorWakeTimer = DispatcherQueue.CreateTimer();
        _cursorWakeTimer.Interval = TimeSpan.FromMilliseconds(120);
        _cursorWakeTimer.IsRepeating = true;
        _cursorWakeTimer.Tick += (_, _) => PollCursorForOscWake();

        // Telemetry HUD timer (0% overhead when closed)
        _statsTimer = DispatcherQueue.CreateTimer();
        _statsTimer.Interval = TimeSpan.FromMilliseconds(500);
        _statsTimer.IsRepeating = true;
        _statsTimer.Tick += (_, _) => RefreshStatsForNerds();

        // Hidden Debug Console timer
        _debugTimer = DispatcherQueue.CreateTimer();
        _debugTimer.Interval = TimeSpan.FromMilliseconds(400);
        _debugTimer.IsRepeating = true;
        _debugTimer.Tick += (_, _) => RefreshDebugOverlay();

        // §4.7 Center transient HUD: 720ms auto-dissolve
        _osdTimer = DispatcherQueue.CreateTimer();
        _osdTimer.Interval = TimeSpan.FromMilliseconds(720);
        _osdTimer.IsRepeating = false;
        _osdTimer.Tick += (_, _) => HideOsdAnimated();

        // §4.5 Smooth 380ms Smart Subtitle Lift timer
        _subLiftTimer = DispatcherQueue.CreateTimer();
        _subLiftTimer.Interval = TimeSpan.FromMilliseconds(16);
        _subLiftTimer.IsRepeating = true;
        _subLiftTimer.Tick += (_, _) => StepSubtitleLiftAnimation();

        // §3.2 L3 Smooth 350ms 2.39:1 Letterbox height animation timer
        _letterboxTimer = DispatcherQueue.CreateTimer();
        _letterboxTimer.Interval = TimeSpan.FromMilliseconds(16);
        _letterboxTimer.IsRepeating = true;
        _letterboxTimer.Tick += (_, _) => StepLetterboxAnimation();

        // Disambiguates single-click Play/Pause from double-click Fullscreen (§3.2 L5)
        _singleTapTimer = DispatcherQueue.CreateTimer();
        _singleTapTimer.Interval = TimeSpan.FromMilliseconds(190);
        _singleTapTimer.IsRepeating = false;
        _singleTapTimer.Tick += (_, _) =>
        {
            if (_engine.HasMedia)
            {
                _engine.TogglePause();
                ShowOsd(_engine.IsPaused ? "\uE768" : "\uE769", _engine.IsPaused ? "播放" : "已暂停");
            }
        };

        PlaylistListView.ItemsSource = _playlist;

        // Catch even handled pointer moves anywhere in the window so OSC reliably wakes up
        RootGrid.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(RootGrid_PointerMoved), true);

        _welcomeThumbTimer = DispatcherQueue.CreateTimer();
        _welcomeThumbTimer.Interval = TimeSpan.FromSeconds(6);
        _welcomeThumbTimer.IsRepeating = false;
        _welcomeThumbTimer.Tick += (_, _) => RequestNextWelcomeThumbnail();

        InitializeEngine();
        Activated += MainWindow_Activated;
        Closed += MainWindow_Closed;
        RootGrid.Loaded += MainWindow_Loaded;
        _isConstructed = true;
    }

    private void ConfigureWindowChrome()
    {
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        // §2.1 Apply Windows 11 Mica backdrop for non-playback surfaces
        try
        {
            SystemBackdrop = new MicaBackdrop { Kind = Microsoft.UI.Composition.SystemBackdrops.MicaKind.BaseAlt };
        }
        catch
        {
            // Fallback to dark surface if Mica is unavailable
        }

        _hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);

        if (_appWindow != null)
        {
            double dpiScale = SystemIntegration.GetDpiScale(_hwnd);
            _appWindow.Resize(new SizeInt32(
                (int)Math.Round(1360 * dpiScale),
                (int)Math.Round(820 * dpiScale)));

            var iconPath = Path.Combine(AppContext.BaseDirectory, "FluentMPV.ico");
            if (File.Exists(iconPath))
            {
                _appWindow.SetIcon(iconPath);
            }

            _appWindow.Changed += AppWindow_Changed;

            if (AppWindowTitleBar.IsCustomizationSupported())
            {
                var tb = _appWindow.TitleBar;
                tb.ExtendsContentIntoTitleBar = true;
                tb.ButtonBackgroundColor = Colors.Transparent;
                tb.ButtonInactiveBackgroundColor = Colors.Transparent;
                tb.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(36, 255, 255, 255);
                tb.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(64, 255, 255, 255);
                tb.ButtonForegroundColor = Windows.UI.Color.FromArgb(236, 255, 255, 255);
                tb.ButtonInactiveForegroundColor = Windows.UI.Color.FromArgb(130, 255, 255, 255);
            }
        }
    }

    private void AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!args.DidPresenterChange) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            var kind = sender.Presenter.Kind;
            if (_isPipMode && kind != AppWindowPresenterKind.CompactOverlay)
            {
                _isPipMode = false;
                PipIcon.Glyph = "\uE8A7";
                PipOverlay.Visibility = Visibility.Collapsed;
                double scale = RootGrid.XamlRoot?.RasterizationScale ?? SystemIntegration.GetDpiScale(_hwnd);
                sender.Resize(new SizeInt32((int)Math.Round(1360 * scale), (int)Math.Round(820 * scale)));
                UpdateWindowDragRectangles();
                ShowChrome();
            }
            if (_isFullscreen && kind != AppWindowPresenterKind.FullScreen)
            {
                _isFullscreen = false;
                FullscreenIcon.Glyph = "\uE740";
                TopUtilityPills.Margin = new Thickness(0, 5, 144, 0);
                UpdateWindowDragRectangles();
            }
        });
    }

    /// <summary>
    /// §4.2 & §6.4 Dynamically updates Win11 custom drag rectangles across DPI changes and window resizes,
    /// excluding right-side utility pills and native Snap Layouts caption buttons.
    /// </summary>
    private void UpdateWindowDragRectangles()
    {
        if (_appWindow == null || !AppWindowTitleBar.IsCustomizationSupported())
        {
            return;
        }

        if (_isFullscreen || _isPipMode || RootGrid.ActualWidth <= 200)
        {
            return;
        }

        try
        {
            double scale = RootGrid.XamlRoot?.RasterizationScale ?? SystemIntegration.GetDpiScale(_hwnd);
            double pillsWidth = TopUtilityPills.ActualWidth > 0 ? TopUtilityPills.ActualWidth + 24 : 210;
            double excludedRightDip = 148 + pillsWidth;
            int dragWidthPx = Math.Max(80, (int)Math.Round((RootGrid.ActualWidth - excludedRightDip) * scale));
            int dragHeightPx = (int)Math.Round(48 * scale);

            _appWindow.TitleBar.SetDragRectangles(new[]
            {
                new RectInt32(0, 0, dragWidthPx, dragHeightPx)
            });
        }
        catch
        {
            // Ignore transient resize/presenter transition failures
        }
    }

    /// <summary>
    /// §6.4 Accessibility fallback: switches glass borders/surfaces to solid high-contrast colors when Windows High Contrast is enabled.
    /// </summary>
    private void ApplyHighContrastAccessibilityFallback()
    {
        bool hc = false;
        try
        {
            hc = _accessibilitySettings.HighContrast;
        }
        catch
        {
            // Fallback to default Acrylic glass when WinRT UIViewSettings is unavailable
        }
        var glassBg = Application.Current.Resources["OscAcrylicBrush"] as Brush;
        var drawerBg = Application.Current.Resources["DrawerAcrylicBrush"] as Brush;
        var glassBorder = Application.Current.Resources["GlassBorderBrush"] as Brush;

        var hcBg = new SolidColorBrush(Colors.Black);
        var hcBorder = new SolidColorBrush(Colors.White);

        foreach (var surface in new[] { FloatingOsc, SubPopover, SettingsPopover, OsdFeedbackPill, SeekPreviewCard })
        {
            surface.Background = hc ? hcBg : glassBg;
            surface.BorderBrush = hc ? hcBorder : glassBorder;
            surface.BorderThickness = new Thickness(hc ? 2 : 1);
        }

        StatsForNerdsOverlay.Background = hc ? hcBg : Application.Current.Resources["StatsGlassBrush"] as Brush;
        StatsForNerdsOverlay.BorderBrush = hc ? hcBorder : glassBorder;
        StatsForNerdsOverlay.BorderThickness = new Thickness(hc ? 2 : 1);

        SideDrawer.Background = hc ? hcBg : drawerBg;
        SideDrawer.BorderBrush = hc ? hcBorder : glassBorder;
        SideDrawer.BorderThickness = new Thickness(hc ? 2 : 1);
    }

    private void InitializeEngine()
    {
        try
        {
            _engine.Initialize();
            _engine.PauseChanged += OnEnginePauseChanged;
            _engine.TimeChanged += OnEngineTimeChanged;
            _engine.VolumeChanged += OnEngineVolumeChanged;
            _engine.SpeedChanged += OnEngineSpeedChanged;
            _engine.TitleChanged += OnEngineTitleChanged;
            _engine.VideoSizeChanged += OnEngineVideoSizeChanged;
            _engine.TracksChanged += OnEngineTracksChanged;
            _engine.ChaptersChanged += OnEngineChaptersChanged;
            _engine.BufferingChanged += OnEngineBufferingChanged;
            _engine.FileLoaded += OnEngineFileLoaded;
            _engine.MediaEnded += OnEngineMediaEnded;
            _thumbnailService.ThumbnailReady += OnThumbnailReady;

            VideoView.AttachEngine(_engine);
            SyncUiFromSettings();
            _engine.ApplyPersistedSettings(_settingsStore.Current);
            ApplySubtitleAppearance(_settingsStore.Current.SubtitleAppearance, notify: false);
            RebuildTimelineSegments();
        }
        catch (Exception ex)
        {
            InitStatusText.Text = $"libmpv 初始化失败: {ex.Message}\n请运行 scripts/fetch-libmpv.ps1 获取 LGPL libmpv-2.dll。";
            InitStatusText.Visibility = Visibility.Visible;
        }
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        ApplyHighContrastAccessibilityFallback();
        UpdateWindowDragRectangles();

        // §6.1 Microsoft Store compliance: hide self-updater & arbitrary external CLI runner in packaged MSIX mode
        if (StoreSandboxAccess.IsPackagedApp)
        {
            CheckUpdatesBtn.Visibility = Visibility.Collapsed;
            SetPluginSection.Visibility = Visibility.Collapsed;
            RunSubtitlePluginBtn.Visibility = Visibility.Collapsed;
        }

        LgplNoticeTextBlock.Text = StoreSandboxAccess.GetLgplOpenSourceNoticeText();

        if (!string.IsNullOrEmpty(VideoView.InitializationError))
        {
            InitStatusText.Text = $"GPU 渲染器错误: {VideoView.InitializationError}";
            InitStatusText.Visibility = Visibility.Visible;
        }

        VideoView.AmbientSamplingEnabled = false;
        RootGrid.ActualThemeChanged += (_, _) =>
        {
            UpdateTitleBarThemeColors();
            ApplyOverlayThemeHarmony();
        };
        ApplyThemeMode(_settingsStore.Current.ThemeMode, save: false);
        ApplyAccentColor(_settingsStore.Current.AccentColor, save: false);
        var ver = typeof(MainWindow).Assembly.GetName().Version;
        if (ver != null)
        {
            AboutVersionText.Text = $"版本 {ver.Major}.{ver.Minor}.{ver.Build} · Windows 11 原生版 (x64)";
        }

        if (_initialFiles.Length > 0)
        {
            SetWelcomeVisible(false);
            OpenPaths(_initialFiles);
        }
        else
        {
            SetWelcomeVisible(true);
            RefreshRecentHistory();
        }

        _smtc = SystemIntegration.TryInitializeSmtc(
            _hwnd,
            onPlay: () => DispatcherQueue.TryEnqueue(() => _engine.SetPaused(false)),
            onPause: () => DispatcherQueue.TryEnqueue(() => _engine.SetPaused(true)),
            onNext: () => DispatcherQueue.TryEnqueue(() => NextChapterOrTrack_Click(this, new RoutedEventArgs())),
            onPrevious: () => DispatcherQueue.TryEnqueue(() => PrevChapterOrTrack_Click(this, new RoutedEventArgs())));

        _ = LoadBrandImageAsync();
        RootGrid.Focus(FocusState.Programmatic);

        if (CrashDiagnostics.IsDebugModeEnabled && string.IsNullOrWhiteSpace(_stressTestDir))
        {
            SetHiddenDebugMode(true, announce: false);
        }

        if (!string.IsNullOrWhiteSpace(_stressTestDir))
        {
            _ = RunAutomatedStressTestAsync(_stressTestDir);
        }
    }

    private void RootGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateWindowDragRectangles();
        UpdateTimelineVisualProgress(_isScrubbingTimeline ? _scrubTargetSeconds : _engine.Position, _engine.Duration);
        if (_letterboxRatioCurrent > 0.0001)
        {
            double barHeight = Math.Max(0, e.NewSize.Height * _letterboxRatioCurrent);
            LetterboxTopBar.Height = barHeight;
            LetterboxBottomBar.Height = barHeight;
        }
    }

    private async Task LoadBrandImageAsync()
    {
        try
        {
            var pngPath = Path.Combine(AppContext.BaseDirectory, "FluentMPV.png");
            if (!File.Exists(pngPath)) return;
            using var fs = File.OpenRead(pngPath);
            var bmp = new BitmapImage();
            await bmp.SetSourceAsync(fs.AsRandomAccessStream());
            WelcomeBrandImage.Source = bmp;
            AboutBrandImage.Source = bmp;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to load WelcomeBrandImage", ex);
        }
    }

    public void HandleExternalActivation(string[] remoteArgs)
    {
        SystemIntegration.SetCursorHidden(false);
        SystemIntegration.BringWindowToFront(_hwnd);
        var files = remoteArgs
            .Where(a => !string.IsNullOrWhiteSpace(a) && !a.StartsWith("--", StringComparison.Ordinal))
            .ToArray();
        if (files.Length > 0)
        {
            OpenPaths(files);
        }
    }

    private void MainWindow_Activated(object sender, WindowActivatedEventArgs args)
    {
        bool active = args.WindowActivationState != WindowActivationState.Deactivated;
        _oscController.SetWindowActive(active);
        if (!active)
        {
            _cursorWakeTimer.Stop();
            SystemIntegration.SetCursorHidden(false);
        }
        else
        {
            ApplyHighContrastAccessibilityFallback();
            if (_engine.HasMedia && !_oscController.IsChromeVisible && !_isForcedHidden)
            {
                ShowChrome();
            }
        }
    }

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        StopWelcomeThumbnails();
        _subLiftTimer.Stop();
        _letterboxTimer.Stop();
        _singleTapTimer.Stop();
        _cursorWakeTimer.Stop();
        _statsTimer.Stop();
        _debugTimer.Stop();
        SystemIntegration.SetCursorHidden(false);
        SystemIntegration.SetKeepDisplayAwake(false);
        SaveCurrentHistory(force: true);
        _autoHideTimer.Stop();
        _osdTimer.Stop();
        _thumbnailService.ThumbnailReady -= OnThumbnailReady;
        _thumbnailService.Dispose();
        VideoView.Dispose();
        _engine.Dispose();
    }

    private void SaveCurrentHistory(bool force = false)
    {
        if (!_engine.HasMedia || string.IsNullOrWhiteSpace(_currentMediaPath))
        {
            return;
        }

        if (!force && (DateTimeOffset.UtcNow - _lastHistorySaveUtc).TotalSeconds < 5.0)
        {
            return;
        }

        _lastHistorySaveUtc = DateTimeOffset.UtcNow;
        var title = string.IsNullOrWhiteSpace(_engine.MediaTitle)
            ? Path.GetFileName(_currentMediaPath)
            : _engine.MediaTitle;
        _history.SaveProgress(_currentMediaPath, title, _engine.Position, _engine.Duration);
    }

    // =========================================================================
    // §2.2 Windows.UI.Composition Cubic-Bezier Micro-Animations
    // =========================================================================
    private static void AnimateElementOpacityAndOffset(
        UIElement element,
        float targetOpacity,
        Vector3 fromOffset,
        Vector3 toOffset,
        int durationMs,
        bool setFromOffset = false)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var compositor = visual.Compositor;
        var easing = compositor.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1.0f), new Vector2(0.36f, 1.0f));
        var duration = TimeSpan.FromMilliseconds(durationMs);

        var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
        opacityAnim.Duration = duration;
        opacityAnim.InsertKeyFrame(1.0f, targetOpacity, easing);
        visual.StartAnimation("Opacity", opacityAnim);

        var transAnim = compositor.CreateVector3KeyFrameAnimation();
        transAnim.Duration = duration;
        if (setFromOffset)
        {
            transAnim.InsertKeyFrame(0.0f, fromOffset);
        }
        transAnim.InsertKeyFrame(1.0f, toOffset, easing);
        visual.StartAnimation("Translation", transAnim);
    }

    private static void AnimateElementOpacity(UIElement element, float fromOpacity, float toOpacity, int durationMs)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var compositor = visual.Compositor;
        var easing = compositor.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1.0f), new Vector2(0.36f, 1.0f));
        var anim = compositor.CreateScalarKeyFrameAnimation();
        anim.Duration = TimeSpan.FromMilliseconds(durationMs);
        anim.InsertKeyFrame(0.0f, fromOpacity);
        anim.InsertKeyFrame(1.0f, toOpacity, easing);
        visual.StartAnimation("Opacity", anim);
    }

    private static void AnimateElementElasticScale(UIElement element, float targetScale, int durationMs)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var compositor = visual.Compositor;
        // §2.2 Elastic micro-interaction curve: CubicBezier((0.34, 1.56), (0.64, 1.0))
        var elastic = compositor.CreateCubicBezierEasingFunction(new Vector2(0.34f, 1.56f), new Vector2(0.64f, 1.0f));
        var scaleAnim = compositor.CreateVector3KeyFrameAnimation();
        scaleAnim.Duration = TimeSpan.FromMilliseconds(durationMs);
        scaleAnim.InsertKeyFrame(1.0f, new Vector3(targetScale, targetScale, 1.0f), elastic);
        visual.StartAnimation("Scale", scaleAnim);
    }

    private static void SetElementScaleImmediate(UIElement element, float scale)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        visual.Scale = new Vector3(scale, scale, 1.0f);
    }

    private static void SetElementTranslationXImmediate(UIElement element, float x)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        visual.Properties.InsertVector3("Translation", new Vector3(x, 0f, 0f));
    }

    /// <summary>
    /// Evaluates CubicBezier((0.22, 1.0), (0.36, 1.0)) at normalized time t in [0..1]
    /// for smooth 380ms Smart Subtitle Lift and 350ms Letterbox transitions.
    /// </summary>
    private static double EvaluateStandardEaseOut(double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        // Newton-Raphson solve for x(u) = t with P1=(0.22, 1.0), P2=(0.36, 1.0)
        const double x1 = 0.22, y1 = 1.0, x2 = 0.36, y2 = 1.0;
        double u = t;
        for (int i = 0; i < 6; i++)
        {
            double inv = 1.0 - u;
            double bx = 3.0 * inv * inv * u * x1 + 3.0 * inv * u * u * x2 + u * u * u;
            double dbx = 3.0 * inv * inv * x1 + 6.0 * inv * u * (x2 - x1) + 3.0 * u * u * (1.0 - x2);
            if (Math.Abs(dbx) < 1e-6) break;
            u = Math.Clamp(u - (bx - t) / dbx, 0.0, 1.0);
        }
        double invU = 1.0 - u;
        return 3.0 * invU * invU * u * y1 + 3.0 * invU * u * u * y2 + u * u * u;
    }

    // Ambient glow was removed in 2.0 (user feedback): GPU edge sampling stays permanently off.
    private void UpdateAmbientGlowState()
    {
        VideoView.AmbientSamplingEnabled = false;
    }

    // =========================================================================
    // §4.5 Smart Subtitle Lift (380ms Smooth Avoidance)
    // =========================================================================
    private void AnimateSubtitleLift(bool chromeVisible)
    {
        if (!_engine.IsInitialized)
        {
            return;
        }

        int baseMargin = Math.Clamp(_settingsStore.Current.SubtitleMarginY, 12, 80);
        double target = chromeVisible && _engine.HasMedia && !_isPipMode
            ? Math.Max(96, baseMargin + 74)
            : baseMargin;

        if (Math.Abs(target - _subMarginTo) < 0.5)
        {
            return;
        }

        _subMarginFrom = _subMarginCurrent;
        _subMarginTo = target;
        _subLiftStartTickMs = Environment.TickCount64;
        if (!_subLiftTimer.IsRunning)
        {
            _subLiftTimer.Start();
        }
    }

    private void StepSubtitleLiftAnimation()
    {
        double elapsedMs = Environment.TickCount64 - _subLiftStartTickMs;
        double t = Math.Clamp(elapsedMs / 380.0, 0.0, 1.0);
        double eased = EvaluateStandardEaseOut(t);
        _subMarginCurrent = _subMarginFrom + (_subMarginTo - _subMarginFrom) * eased;

        int rounded = (int)Math.Round(_subMarginCurrent);
        if (rounded != _lastSentSubMargin)
        {
            _lastSentSubMargin = rounded;
            _engine.SetSubtitleMarginY(rounded);
        }

        if (t >= 1.0)
        {
            _subLiftTimer.Stop();
        }
    }

    // =========================================================================
    // §3.2 L3 2.39:1 Widescreen Cinema Letterbox Bars (0% <-> 12.5%, 350ms)
    // =========================================================================
    private void SetWidescreen239Mode(bool enable239, bool notify = true)
    {
        _isWidescreen239 = enable239;
        _letterboxRatioFrom = _letterboxRatioCurrent;
        _letterboxRatioTo = enable239 ? 0.125 : 0.0;
        _letterboxStartTickMs = Environment.TickCount64;
        if (!_letterboxTimer.IsRunning)
        {
            _letterboxTimer.Start();
        }

        UpdateOptionPillHighlight(PopAspect169, !enable239);
        UpdateOptionPillHighlight(PopAspect239, enable239);

        if (notify)
        {
            ShowOsd("\uE799", enable239 ? "画幅：2.39:1 宽银幕" : "画幅：16:9 原比例");
        }
    }

    private void StepLetterboxAnimation()
    {
        double elapsedMs = Environment.TickCount64 - _letterboxStartTickMs;
        double t = Math.Clamp(elapsedMs / 350.0, 0.0, 1.0);
        double eased = EvaluateStandardEaseOut(t);
        _letterboxRatioCurrent = _letterboxRatioFrom + (_letterboxRatioTo - _letterboxRatioFrom) * eased;

        double h = Math.Max(0, RootGrid.ActualHeight * _letterboxRatioCurrent);
        LetterboxTopBar.Height = h;
        LetterboxBottomBar.Height = h;

        if (t >= 1.0)
        {
            _letterboxTimer.Stop();
        }
    }

    // =========================================================================
    // Engine Event Handlers
    // =========================================================================
    private void OnEnginePauseChanged(bool isPaused)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            string glyph = isPaused ? "\uE768" : "\uE769";
            PlayPauseIcon.Glyph = glyph;
            PipPlayPauseIcon.Glyph = glyph;

            SystemIntegration.SetKeepDisplayAwake(_engine.HasMedia && !isPaused);
            SystemIntegration.UpdateSmtcMetadata(_smtc, TitleText.Text, isPaused, _engine.HasMedia);

            if (isPaused)
            {
                SaveCurrentHistory(force: true);
                if (!_isForcedHidden)
                {
                    ShowChrome(keepVisible: true);
                }
            }
            else
            {
                ResetAutoHideTimer();
            }
        });
    }

    private void OnEngineTimeChanged(double position, double duration)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            var now = DateTimeOffset.UtcNow;
            if (duration > 0 && !_isScrubbingTimeline && _seekController.ShouldAcceptEnginePosition(position, now))
            {
                UpdateTimelineVisualProgress(position, duration);
                UpdateTimeReadout(position, duration);
                UpdateActiveChapterBadge(position);
            }
            else if (!_isScrubbingTimeline && _seekController.PendingTargetSeconds is double pending && duration > 0)
            {
                UpdateTimelineVisualProgress(pending, duration);
                UpdateTimeReadout(pending, duration);
            }

            if (duration > 0 && _isPipMode && PipSeekHost.ActualWidth > 0)
            {
                PipSeekFill.Width = Math.Clamp(position / duration, 0.0, 1.0) * PipSeekHost.ActualWidth;
            }

            SaveCurrentHistory(force: false);
        });
    }

    private void UpdateTimeReadout(double position, double duration)
    {
        int posSec = (int)Math.Max(0, position);
        if (posSec != _lastDisplayedPosSec)
        {
            _lastDisplayedPosSec = posSec;
            CurrentTimeText.Text = FormatTime(position);
        }

        if (duration > 0)
        {
            if (_settingsStore.Current.ShowRemainingTime)
            {
                double rem = Math.Max(0, duration - position);
                DurationText.Text = $"-{FormatTime(rem)}";
            }
            else
            {
                int durSec = (int)duration;
                if (durSec != _lastDisplayedDurSec || DurationText.Text.StartsWith("-", StringComparison.Ordinal))
                {
                    _lastDisplayedDurSec = durSec;
                    DurationText.Text = FormatTime(duration);
                }
            }
        }
    }

    private void OnEngineVolumeChanged(double volume, bool muted)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            _isUpdatingVolumeSlider = true;
            VolumeSlider.Value = Math.Clamp(volume, 0, 150);
            _isUpdatingVolumeSlider = false;

            VolumeIcon.Glyph = muted || volume <= 0.1
                ? "\uE74F"
                : volume < 50 ? "\uE993" : "\uE767";
        });
    }

    private void OnEngineSpeedChanged(double speed)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            string label = $"{speed:0.##}×";
            SpeedLabel.Text = label;
            PopoverSpeedReadout.Text = label;
            SyncSpeedPills(speed);
        });
    }

    private void OnEngineTitleChanged(string title)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            var display = string.IsNullOrWhiteSpace(title) ? "FluentMPV" : title;
            TitleText.Text = display;
            ToolTipService.SetToolTip(TitleText, display);
            Title = $"{display} — FluentMPV";
            SystemIntegration.UpdateSmtcMetadata(_smtc, display, _engine.IsPaused, _engine.HasMedia);
        });
    }

    private void OnEngineVideoSizeChanged(int width, int height)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            RefreshDynamicStreamBadge();
            if (width > 0 && height > 0)
            {
                EngineInfoText.Text = $"libmpv · {width}×{height} · Hardware Decode (auto-copy)";
            }
        });
    }

    private void RefreshDynamicStreamBadge()
    {
        string spec = _engine.QueryDynamicSpecBadge();
        if (!string.IsNullOrWhiteSpace(spec))
        {
            ResolutionText.Text = spec;
            ResolutionBadge.Visibility = Visibility.Visible;
        }
        else if (_engine.VideoWidth > 0 && _engine.VideoHeight > 0)
        {
            ResolutionText.Text = $"{_engine.VideoWidth}×{_engine.VideoHeight}";
            ResolutionBadge.Visibility = Visibility.Visible;
        }
        else
        {
            ResolutionBadge.Visibility = Visibility.Collapsed;
        }
    }

    private void OnEngineTracksChanged(IReadOnlyList<TrackItem> audioTracks, IReadOnlyList<TrackItem> subTracks)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            _cachedAudioTracks = audioTracks;
            _cachedSubTracks = subTracks;
            _isUpdatingTrackCombos = true;

            AudioTrackCombo.ItemsSource = audioTracks;
            AudioTrackCombo.SelectedItem = audioTracks.FirstOrDefault(t => t.IsSelected) ?? audioTracks.FirstOrDefault();

            SubtitleTrackCombo.ItemsSource = subTracks;
            SubtitleTrackCombo.SelectedItem = subTracks.FirstOrDefault(t => t.IsSelected) ?? subTracks.FirstOrDefault();

            SecondarySubtitleCombo.ItemsSource = subTracks;
            SecondarySubtitleCombo.SelectedItem = subTracks.FirstOrDefault(t => t.Id == _engine.SecondarySubtitleTrackId) ?? subTracks.FirstOrDefault();

            _isUpdatingTrackCombos = false;

            RebuildPopoverAudioTrackList();
            UpdateSubtitleActiveIndicator();
            RefreshDynamicStreamBadge();
        });
    }

    private void OnEngineChaptersChanged(IReadOnlyList<ChapterItem> chapters)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            _chapters = chapters;
            _activeChapterIndex = -1;
            RebuildTimelineSegments();
            RebuildDrawerChaptersList();
            UpdateActiveChapterBadge(_engine.Position);
        });
    }

    private void OnEngineBufferingChanged(bool isBuffering)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            BufferingBadge.Visibility = isBuffering ? Visibility.Visible : Visibility.Collapsed;
        });
    }

    private void OnEngineFileLoaded()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            _subDelayTotal = 0;
            SetWelcomeVisible(false);
            UpdateAudioModeOverlay();
            _engine.RefreshChapters();
            RefreshDynamicStreamBadge();
            RebuildTimelineSegments();
            UpdateAmbientGlowState();

            SystemIntegration.SetKeepDisplayAwake(!_engine.IsPaused);
            SystemIntegration.UpdateSmtcMetadata(_smtc, TitleText.Text, _engine.IsPaused, true);

            if (_settingsStore.Current.AutoResumePlayback && _pendingResumeSeconds is double resumeSec && resumeSec >= 5.0)
            {
                _pendingResumeSeconds = null;
                _engine.SeekAbsolute(resumeSec);
                ShowOsd("\uE81C", $"已恢复至 {FormatTime(resumeSec)}");
            }

            if (!_isForcedHidden)
            {
                ShowChrome(keepVisible: _engine.IsAudioOnly);
            }
        });
    }

    private void OnEngineMediaEnded(bool naturalEof)
    {
        if (!naturalEof) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_currentPlaylistIndex >= 0 && _currentPlaylistIndex + 1 < _playlist.Count)
            {
                PlayPlaylistIndex(_currentPlaylistIndex + 1);
            }
            else
            {
                SystemIntegration.SetKeepDisplayAwake(false);
                if (!_isForcedHidden)
                {
                    ShowChrome(keepVisible: true);
                }
            }
        });
    }

    // =========================================================================
    // §4.3 Segmented Chapter Scrubber & 176px Hover Thumbnail Preview
    // =========================================================================
    private void RebuildTimelineSegments()
    {
        TimelineSegmentsGrid.Children.Clear();
        TimelineSegmentsGrid.ColumnDefinitions.Clear();
        _timelineSegmentFills.Clear();
        _timelineSegmentRanges.Clear();

        double duration = _engine.Duration > 0 ? _engine.Duration : 100.0;

        if (_chapters.Count > 1 && _engine.Duration > 0)
        {
            for (int i = 0; i < _chapters.Count; i++)
            {
                double start = Math.Clamp(_chapters[i].StartSeconds, 0, duration);
                double end = i + 1 < _chapters.Count
                    ? Math.Clamp(_chapters[i + 1].StartSeconds, start + 0.1, duration)
                    : duration;
                double span = Math.Max(0.2, end - start);

                TimelineSegmentsGrid.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = new GridLength(span, GridUnitType.Star)
                });
                _timelineSegmentRanges.Add((start, end));

                var segTrack = CreateTimelineSegmentBorder(out var segFill);
                Grid.SetColumn(segTrack, i);
                TimelineSegmentsGrid.Children.Add(segTrack);
                _timelineSegmentFills.Add(segFill);
            }
        }
        else
        {
            TimelineSegmentsGrid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(1, GridUnitType.Star)
            });
            _timelineSegmentRanges.Add((0, duration));

            var segTrack = CreateTimelineSegmentBorder(out var segFill);
            TimelineSegmentsGrid.Children.Add(segTrack);
            _timelineSegmentFills.Add(segFill);
        }

        UpdateTimelineVisualProgress(_engine.Position, _engine.Duration);
    }

    private static Border CreateTimelineSegmentBorder(out Border fillBorder)
    {
        fillBorder = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Stretch,
            Width = 0,
            CornerRadius = new CornerRadius(3.5),
            Background = new SolidColorBrush(Colors.White)
        };

        return new Border
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            CornerRadius = new CornerRadius(3.5),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(62, 255, 255, 255)),
            Child = fillBorder
        };
    }

    private void UpdateTimelineVisualProgress(double position, double duration)
    {
        if (duration <= 0 || CinemaSeekHost.ActualWidth <= 4)
        {
            SetElementTranslationXImmediate(CinemaSeekThumb, -7f);
            foreach (var fill in _timelineSegmentFills)
            {
                fill.Width = 0;
            }
            return;
        }

        if (_timelineSegmentRanges.Count == 1)
        {
            _timelineSegmentRanges[0] = (0, duration);
        }
        else if (_chapters.Count > 1 && _timelineSegmentRanges.Count != _chapters.Count)
        {
            RebuildTimelineSegments();
            return;
        }

        double clampedPos = Math.Clamp(position, 0, duration);
        double ratio = clampedPos / duration;

        for (int i = 0; i < _timelineSegmentFills.Count && i < _timelineSegmentRanges.Count; i++)
        {
            var parentBorder = _timelineSegmentFills[i].Parent as Border;
            double segWidth = parentBorder?.ActualWidth ?? 0;
            if (segWidth <= 0) continue;

            var (start, end) = _timelineSegmentRanges[i];
            double segRatio = clampedPos <= start
                ? 0.0
                : clampedPos >= end
                    ? 1.0
                    : (clampedPos - start) / Math.Max(0.01, end - start);

            _timelineSegmentFills[i].Width = segWidth * segRatio;
        }

        float thumbX = (float)Math.Clamp(ratio * CinemaSeekHost.ActualWidth - 7.0, -7.0, CinemaSeekHost.ActualWidth - 7.0);
        SetElementTranslationXImmediate(CinemaSeekThumb, thumbX);
    }

    private void UpdateActiveChapterBadge(double position)
    {
        var chapter = LumenMediaSpecs.FindChapterAt(_chapters, position);
        if (chapter == null)
        {
            if (ChapterPill.Visibility != Visibility.Collapsed)
            {
                ChapterPill.Visibility = Visibility.Collapsed;
            }
            _activeChapterIndex = -1;
            return;
        }

        if (chapter.Index != _activeChapterIndex)
        {
            _activeChapterIndex = chapter.Index;
            ChapterPillText.Text = chapter.Title;
            ChapterPill.Visibility = Visibility.Visible;
            HighlightActiveDrawerChapter(chapter.Index);
        }
    }

    private void CinemaSeekHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateTimelineVisualProgress(_isScrubbingTimeline ? _scrubTargetSeconds : _engine.Position, _engine.Duration);
    }

    private void CinemaSeekHost_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _isHoveringSeekBar = true;
        TimelineSegmentsGrid.Height = 7;
        AnimateElementElasticScale(CinemaSeekThumb, 1.0f, 180);
        UpdateSeekHoverPreview(e);
    }

    private void CinemaSeekHost_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_isScrubbingTimeline && _engine.HasMedia && _engine.Duration > 0 && CinemaSeekHost.ActualWidth > 4)
        {
            var pt = e.GetCurrentPoint(CinemaSeekHost).Position;
            double ratio = Math.Clamp(pt.X / CinemaSeekHost.ActualWidth, 0.0, 1.0);
            _scrubTargetSeconds = ratio * _engine.Duration;
            UpdateTimelineVisualProgress(_scrubTargetSeconds, _engine.Duration);
            UpdateTimeReadout(_scrubTargetSeconds, _engine.Duration);
            _engine.SeekAbsolute(_scrubTargetSeconds, exact: false);
        }

        if (_isHoveringSeekBar || _isScrubbingTimeline)
        {
            UpdateSeekHoverPreview(e);
        }
    }

    private void CinemaSeekHost_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _isHoveringSeekBar = false;
        if (!_isScrubbingTimeline)
        {
            TimelineSegmentsGrid.Height = 4;
            AnimateElementElasticScale(CinemaSeekThumb, 0.0f, 180);
            SeekPreviewCard.Visibility = Visibility.Collapsed;
        }
    }

    private void CinemaSeekHost_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!_engine.HasMedia || _engine.Duration <= 0 || CinemaSeekHost.ActualWidth <= 4)
        {
            return;
        }

        _isScrubbingTimeline = true;
        _seekController.BeginDrag();
        CinemaSeekHost.CapturePointer(e.Pointer);
        TimelineSegmentsGrid.Height = 7;
        AnimateElementElasticScale(CinemaSeekThumb, 1.0f, 180);

        var pt = e.GetCurrentPoint(CinemaSeekHost).Position;
        double ratio = Math.Clamp(pt.X / CinemaSeekHost.ActualWidth, 0.0, 1.0);
        _scrubTargetSeconds = ratio * _engine.Duration;
        UpdateTimelineVisualProgress(_scrubTargetSeconds, _engine.Duration);
        UpdateTimeReadout(_scrubTargetSeconds, _engine.Duration);
        _engine.SeekAbsolute(_scrubTargetSeconds, exact: true);
        UpdateSeekHoverPreview(e);
        ShowChrome(keepVisible: true);
        e.Handled = true;
    }

    private void CinemaSeekHost_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_isScrubbingTimeline)
        {
            CinemaSeekHost.ReleasePointerCapture(e.Pointer);
            FinishTimelineScrub();
            e.Handled = true;
        }
    }

    private void CinemaSeekHost_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_isScrubbingTimeline)
        {
            FinishTimelineScrub();
        }
    }

    private void FinishTimelineScrub()
    {
        _isScrubbingTimeline = false;
        var target = _seekController.EndDrag(_scrubTargetSeconds, _engine.Duration, DateTimeOffset.UtcNow);
        if (target.HasValue)
        {
            UpdateTimelineVisualProgress(target.Value, _engine.Duration);
            UpdateTimeReadout(target.Value, _engine.Duration);
            _engine.SeekAbsolute(target.Value, exact: true);
        }

        if (!_isHoveringSeekBar)
        {
            TimelineSegmentsGrid.Height = 4;
            AnimateElementElasticScale(CinemaSeekThumb, 0.0f, 180);
            SeekPreviewCard.Visibility = Visibility.Collapsed;
        }

        ResetAutoHideTimer();
    }

    private void Timeline_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (!_engine.HasMedia) return;
        int delta = e.GetCurrentPoint(CinemaSeekHost).Properties.MouseWheelDelta;
        double step = delta > 0 ? 2.0 : -2.0;
        PerformRelativeSeek(step);
        ShowOsd(step > 0 ? "\uED3D" : "\uED3C", step > 0 ? "+2 秒" : "-2 秒");
        e.Handled = true;
    }

    private void UpdateSeekHoverPreview(PointerRoutedEventArgs e)
    {
        if (!_engine.HasMedia || _engine.Duration <= 0 || CinemaSeekHost.ActualWidth <= 10)
        {
            SeekPreviewCard.Visibility = Visibility.Collapsed;
            return;
        }

        var localPt = e.GetCurrentPoint(CinemaSeekHost).Position;
        var ratio = Math.Clamp(localPt.X / CinemaSeekHost.ActualWidth, 0.0, 1.0);
        var hoverSec = ratio * _engine.Duration;
        string timeText = FormatTime(hoverSec);
        SeekPreviewTimeText.Text = timeText;
        SeekPreviewOverlayTimeText.Text = timeText;

        var hoverChapter = LumenMediaSpecs.FindChapterAt(_chapters, hoverSec);
        if (hoverChapter != null)
        {
            SeekPreviewChapterText.Text = hoverChapter.Title;
            SeekPreviewChapterText.Visibility = Visibility.Visible;
        }
        else
        {
            SeekPreviewChapterText.Visibility = Visibility.Collapsed;
        }

        var rootPt = e.GetCurrentPoint(RootGrid).Position;
        bool showThumb = _settingsStore.Current.SeekbarThumbnailsEnabled &&
                         !_engine.IsAudioOnly &&
                         SeekbarThumbnailService.CanGenerateForPath(_currentMediaPath);

        SeekPreviewImageHost.Visibility = showThumb ? Visibility.Visible : Visibility.Collapsed;
        SeekPreviewTimeText.Visibility = showThumb ? Visibility.Collapsed : Visibility.Visible;

        const double cardWidth = 176.0;
        double clampedX = Math.Clamp(rootPt.X - cardWidth / 2.0, 18.0, Math.Max(18.0, RootGrid.ActualWidth - cardWidth - 18.0));
        SeekPreviewTranslate.X = clampedX;
        SeekPreviewCard.Visibility = Visibility.Visible;

        if (showThumb)
        {
            int bucket = SeekbarThumbnailService.QuantizeSeconds(hoverSec);
            if (bucket != _activePreviewBucket)
            {
                _activePreviewBucket = bucket;
                var cached = _thumbnailService.RequestThumbnail(_currentMediaPath, hoverSec);
                if (cached != null)
                {
                    RenderThumbnailToImage(cached);
                }
            }
        }
    }

    private void OnThumbnailReady(ThumbnailFrame frame)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if ((!_isHoveringSeekBar && !_isScrubbingTimeline) ||
                !string.Equals(frame.MediaPath, _currentMediaPath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            if (Math.Abs(frame.BucketSeconds - _activePreviewBucket) <= 4)
            {
                RenderThumbnailToImage(frame);
            }
        });
    }

    private void RenderThumbnailToImage(ThumbnailFrame frame)
    {
        try
        {
            if (_seekPreviewBitmap == null ||
                _seekPreviewBitmap.PixelWidth != frame.Width ||
                _seekPreviewBitmap.PixelHeight != frame.Height)
            {
                _seekPreviewBitmap = new WriteableBitmap(frame.Width, frame.Height);
                SeekPreviewImage.Source = _seekPreviewBitmap;
            }

            using var stream = _seekPreviewBitmap.PixelBuffer.AsStream();
            stream.Position = 0;
            stream.Write(frame.BgraPixels, 0, frame.BgraPixels.Length);
            _seekPreviewBitmap.Invalidate();
        }
        catch (Exception ex)
        {
            AppLogger.Error("RenderThumbnailToImage failed", ex);
        }
    }

    // =========================================================================
    // File, Sandbox Storage & Playlist Loading (§6.2 FutureAccessList / MRU)
    // =========================================================================
    private void OpenPaths(IEnumerable<string> paths, bool appendOnly = false)
    {
        var mediaList = new List<string>();
        var subList = new List<string>();

        foreach (var path in paths)
        {
            var ext = Path.GetExtension(path);
            if (SubtitleExtensions.Contains(ext))
            {
                subList.Add(path);
            }
            else
            {
                mediaList.Add(path);
            }
        }

        if (subList.Count > 0 && _engine.HasMedia)
        {
            foreach (var sub in subList)
            {
                _engine.AddExternalSubtitle(sub);
            }
            ShowOsd("\uED1E", $"已加载字幕: {Path.GetFileName(subList[0])}");
        }

        if (mediaList.Count == 0)
        {
            return;
        }

        if (!appendOnly)
        {
            SaveCurrentHistory(force: true);
            _playlist.Clear();
            _currentPlaylistIndex = -1;
        }

        int playTargetIndex;
        if (!appendOnly && mediaList.Count == 1 && File.Exists(mediaList[0]) && _settingsStore.Current.AutoFolderPlaylist)
        {
            var singleFile = mediaList[0];
            _playlist.Add(new PlaylistEntry
            {
                PathOrUrl = singleFile,
                DisplayName = Path.GetFileName(singleFile)
            });
            playTargetIndex = 0;

            int scanGen = Interlocked.Increment(ref _folderScanGeneration);
            _ = Task.Run(() => FolderPlaylistScanner.ScanSiblingMedia(singleFile))
                .ContinueWith(t =>
                {
                    if (!t.IsCompletedSuccessfully) return;
                    var (siblings, selectedIdx) = t.Result;
                    if (siblings.Count <= 1) return;

                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (scanGen != _folderScanGeneration ||
                            !string.Equals(_currentMediaPath, singleFile, StringComparison.OrdinalIgnoreCase))
                        {
                            return;
                        }

                        _playlist.Clear();
                        foreach (var item in siblings)
                        {
                            _playlist.Add(new PlaylistEntry
                            {
                                PathOrUrl = item,
                                DisplayName = Path.GetFileName(item)
                            });
                        }
                        _currentPlaylistIndex = selectedIdx;
                        PlaylistListView.SelectedIndex = selectedIdx;
                        UpdatePlaylistSummary();
                    });
                }, TaskScheduler.Default);
        }
        else
        {
            playTargetIndex = _playlist.Count;
            foreach (var item in mediaList)
            {
                var name = Uri.TryCreate(item, UriKind.Absolute, out var uri) && (uri.Scheme is "http" or "https")
                    ? item
                    : Path.GetFileName(item);

                _playlist.Add(new PlaylistEntry
                {
                    PathOrUrl = item,
                    DisplayName = string.IsNullOrWhiteSpace(name) ? item : name
                });
            }
        }

        UpdatePlaylistSummary();

        if (!appendOnly || !_engine.HasMedia)
        {
            PlayPlaylistIndex(playTargetIndex);
        }
        else
        {
            ShowOsd("\uE90B", $"已加入队列 ({mediaList.Count} 项)");
        }
    }

    private void UpdatePlaylistSummary()
    {
        PlaylistSummaryText.Text = _playlist.Count > 1 && _currentPlaylistIndex >= 0
            ? $"播放队列 · {_currentPlaylistIndex + 1} / {_playlist.Count}"
            : $"播放队列 · {_playlist.Count} 项";

        if (_currentPlaylistIndex >= 0 && _currentPlaylistIndex + 1 < _playlist.Count)
        {
            UpNextTitleText.Text = _playlist[_currentPlaylistIndex + 1].DisplayName;
            UpNextCard.Visibility = Visibility.Visible;
        }
        else
        {
            UpNextCard.Visibility = Visibility.Collapsed;
        }
    }

    private void PlayPlaylistIndex(int index)
    {
        if (index < 0 || index >= _playlist.Count)
        {
            return;
        }

        SaveCurrentHistory(force: true);

        _currentPlaylistIndex = index;
        PlaylistListView.SelectedIndex = index;
        var entry = _playlist[index];
        _currentMediaPath = entry.PathOrUrl;
        _pendingResumeSeconds = _settingsStore.Current.AutoResumePlayback
            ? _history.GetResumePosition(entry.PathOrUrl)
            : null;
        _seekController.Reset();
        _thumbnailService.ClearMedia();
        _activePreviewBucket = -1;
        SeekPreviewCard.Visibility = Visibility.Collapsed;
        _lastDisplayedPosSec = -1;
        _lastDisplayedDurSec = -1;
        _chapters = Array.Empty<ChapterItem>();
        _activeChapterIndex = -1;
        ChapterPill.Visibility = Visibility.Collapsed;

        TitleText.Text = entry.DisplayName;
        ToolTipService.SetToolTip(TitleText, entry.DisplayName);
        SetWelcomeVisible(false);
        UpdatePlaylistSummary();
        CrashDiagnostics.RecordBreadcrumb("UI", "INFO", $"PlayPlaylistIndex({index}): {entry.DisplayName}");
        _engine.LoadFile(entry.PathOrUrl);
        if (!_isForcedHidden)
        {
            ShowChrome();
        }
    }

    // --- L11: Drag & Drop Overlay (§3.2 L11 & §6.2) ---
    private void RootGrid_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "在 FluentMPV 中播放";
            e.DragUIOverride.IsCaptionVisible = true;
            DragDropOverlay.Visibility = Visibility.Visible;
        }
    }

    private void RootGrid_DragLeave(object sender, DragEventArgs e)
    {
        DragDropOverlay.Visibility = Visibility.Collapsed;
    }

    private async void RootGrid_Drop(object sender, DragEventArgs e)
    {
        DragDropOverlay.Visibility = Visibility.Collapsed;
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }

        var items = await e.DataView.GetStorageItemsAsync();
        var paths = new List<string>();
        foreach (var file in items.OfType<StorageFile>())
        {
            StoreSandboxAccess.RememberStorageItem(file);
            if (!string.IsNullOrWhiteSpace(file.Path))
            {
                paths.Add(file.Path);
            }
        }

        if (paths.Count > 0)
        {
            OpenPaths(paths);
        }
    }

    // =========================================================================
    // §4.4 Chrome Auto-Hide State Machine & §4.7 Center Transient HUD
    // =========================================================================
    private bool IsAutoHideLocked() =>
        !_engine.HasMedia ||
        _engine.IsPaused ||
        _engine.IsAudioOnly ||
        _isScrubbingTimeline ||
        _activePopover != null ||
        _isDrawerOpen ||
        _settingsStore.Current.PinControls ||
        SettingsOverlay.Visibility == Visibility.Visible ||
        AboutOverlay.Visibility == Visibility.Visible ||
        LicensesOverlay.Visibility == Visibility.Visible ||
        NetworkLibraryOverlay.Visibility == Visibility.Visible;

    private void SyncOverlayLockWithController()
    {
        bool anyOpen = _activePopover != null ||
                       _isDrawerOpen ||
                       _settingsStore.Current.PinControls ||
                       SettingsOverlay.Visibility == Visibility.Visible ||
                       AboutOverlay.Visibility == Visibility.Visible ||
                       LicensesOverlay.Visibility == Visibility.Visible ||
                       NetworkLibraryOverlay.Visibility == Visibility.Visible;
        _oscController.SetDrawerOpen(anyOpen, _engine.HasMedia, _engine.IsPaused);
    }

    private void ShowChrome(bool keepVisible = false)
    {
        if (_isForcedHidden)
        {
            return;
        }

        SyncOverlayLockWithController();
        bool locked = keepVisible || IsAutoHideLocked();
        bool shouldAutoHide = _oscController.Show(_engine.HasMedia, _engine.IsPaused, locked);
        _cursorWakeTimer.Stop();
        SystemIntegration.SetCursorHidden(false);

        if (_isPipMode)
        {
            TopChrome.Visibility = Visibility.Collapsed;
            BottomChromeContainer.Visibility = Visibility.Collapsed;
            BottomChromeContainer.IsHitTestVisible = false;
            PipOverlay.Visibility = Visibility.Visible;
            PipOverlay.Opacity = 1;
        }
        else
        {
            PipOverlay.Visibility = Visibility.Collapsed;
            TopChrome.Visibility = Visibility.Visible;
            TopChrome.IsHitTestVisible = true;
            AnimateElementOpacityAndOffset(TopChrome, 1.0f, new Vector3(0, -10f, 0), Vector3.Zero, 350);

            if (_engine.HasMedia)
            {
                BottomChromeContainer.Visibility = Visibility.Visible;
                BottomChromeContainer.IsHitTestVisible = true;
                AnimateElementOpacityAndOffset(BottomChromeContainer, 1.0f, new Vector3(0, 14f, 0), Vector3.Zero, 350);
            }
            else
            {
                BottomChromeContainer.IsHitTestVisible = false;
                AnimateElementOpacityAndOffset(BottomChromeContainer, 0.0f, Vector3.Zero, new Vector3(0, 14f, 0), 220);
            }
        }

        AnimateSubtitleLift(chromeVisible: _engine.HasMedia && !_isPipMode);

        _autoHideTimer.Stop();
        if (shouldAutoHide && !locked)
        {
            _autoHideTimer.Interval = WindowIdleTimeout;
            _autoHideTimer.Start();
        }
    }

    private void ResetAutoHideTimer(TimeSpan? customTimeout = null)
    {
        if (_isForcedHidden)
        {
            _autoHideTimer.Stop();
            return;
        }

        SyncOverlayLockWithController();
        if (IsAutoHideLocked() || !_oscController.CanAutoHide(_engine.HasMedia, _engine.IsPaused))
        {
            _autoHideTimer.Stop();
            return;
        }

        _autoHideTimer.Stop();
        _autoHideTimer.Interval = customTimeout ?? WindowIdleTimeout;
        _autoHideTimer.Start();
    }

    private void HideChromeIfIdle()
    {
        if (_isForcedHidden)
        {
            return;
        }

        SyncOverlayLockWithController();
        if (IsAutoHideLocked() || !_oscController.TryHideOnIdle(_engine.HasMedia, _engine.IsPaused))
        {
            return;
        }

        HideChromeVisuals(hideCursor: !_isPipMode);
    }

    private void HideChromeVisuals(bool hideCursor)
    {
        if (_isPipMode)
        {
            PipOverlay.Opacity = 0;
            SystemIntegration.SetCursorHidden(false);
            return;
        }

        TopChrome.IsHitTestVisible = false;
        BottomChromeContainer.IsHitTestVisible = false;
        SeekPreviewCard.Visibility = Visibility.Collapsed;

        AnimateElementOpacityAndOffset(TopChrome, 0.0f, Vector3.Zero, new Vector3(0, -10f, 0), 350);
        AnimateElementOpacityAndOffset(BottomChromeContainer, 0.0f, Vector3.Zero, new Vector3(0, 14f, 0), 350);
        AnimateSubtitleLift(chromeVisible: false);

        if (hideCursor && SystemIntegration.TryGetCursorPosition(_hwnd, out int cx, out int cy, out bool inside))
        {
            SystemIntegration.SetCursorHidden(inside);
            _oscController.OnCursorPositionSample(cx, cy, inside, _engine.HasMedia, _engine.IsPaused);
        }
        else
        {
            SystemIntegration.SetCursorHidden(false);
        }

        if (!_isForcedHidden)
        {
            _cursorWakeTimer.Start();
        }
    }

    private void ToggleForcedHiddenMode()
    {
        _isForcedHidden = !_isForcedHidden;
        if (_isForcedHidden)
        {
            CloseActivePopover();
            if (_isDrawerOpen)
            {
                CloseSideDrawer();
            }
            _autoHideTimer.Stop();
            _cursorWakeTimer.Stop();
            HideChromeVisuals(hideCursor: true);
            ShowOsd("\uED1A", "纯净观影态 · 按 H 恢复");
        }
        else
        {
            ShowChrome();
            ShowOsd("\uE7B3", "控制栏已恢复");
        }
    }

    private void PollCursorForOscWake()
    {
        if (_isForcedHidden || _oscController.IsChromeVisible || !_engine.HasMedia)
        {
            _cursorWakeTimer.Stop();
            return;
        }

        if (SystemIntegration.TryGetCursorPosition(_hwnd, out int cx, out int cy, out bool inside))
        {
            if (_oscController.OnCursorPositionSample(cx, cy, inside, _engine.HasMedia, _engine.IsPaused))
            {
                ShowChrome();
            }
        }
    }

    private void ShowOsd(string glyph, string text)
    {
        OsdIcon.Glyph = glyph;
        OsdText.Text = text;

        var visual = ElementCompositionPreview.GetElementVisual(OsdFeedbackPill);
        var compositor = visual.Compositor;
        var easing = compositor.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1.0f), new Vector2(0.36f, 1.0f));

        var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
        opacityAnim.Duration = TimeSpan.FromMilliseconds(140);
        opacityAnim.InsertKeyFrame(1.0f, 1.0f, easing);
        visual.StartAnimation("Opacity", opacityAnim);

        var transAnim = compositor.CreateVector3KeyFrameAnimation();
        transAnim.Duration = TimeSpan.FromMilliseconds(160);
        transAnim.InsertKeyFrame(0.0f, new Vector3(0, 6f, 0));
        transAnim.InsertKeyFrame(1.0f, Vector3.Zero, easing);
        visual.StartAnimation("Translation", transAnim);

        _osdTimer.Stop();
        _osdTimer.Start();
    }

    private void HideOsdAnimated()
    {
        var visual = ElementCompositionPreview.GetElementVisual(OsdFeedbackPill);
        var compositor = visual.Compositor;
        var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
        opacityAnim.Duration = TimeSpan.FromMilliseconds(220);
        opacityAnim.InsertKeyFrame(1.0f, 0.0f);
        visual.StartAnimation("Opacity", opacityAnim);
    }

    // =========================================================================
    // Pointer & 11-Shortcut Matrix (§5)
    // =========================================================================
    private void RootGrid_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_isForcedHidden)
        {
            SystemIntegration.SetCursorHidden(false);
            return;
        }

        if (SystemIntegration.TryGetCursorPosition(_hwnd, out int cx, out int cy, out bool inside))
        {
            if (!_oscController.IsChromeVisible)
            {
                ShowChrome();
                return;
            }
            if (_oscController.OnCursorPositionSample(cx, cy, inside, _engine.HasMedia, _engine.IsPaused))
            {
                ShowChrome();
            }
        }
        else
        {
            ShowChrome();
        }
    }

    private void RootGrid_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        SystemIntegration.SetCursorHidden(false);
        if (!_isForcedHidden)
        {
            // §4.4: 0.7s quick fade-out when pointer leaves the window without lock conditions
            ResetAutoHideTimer(WindowLeaveTimeout);
        }
    }

    private void Osc_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (_isForcedHidden) return;
        _oscController.SetPointerOverControls(true, _engine.HasMedia, _engine.IsPaused);
        ShowChrome(keepVisible: true);
    }

    private void Osc_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_oscController.SetPointerOverControls(false, _engine.HasMedia, _engine.IsPaused))
        {
            ResetAutoHideTimer();
        }
    }

    private void RootGrid_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if ((_isDrawerOpen || _activePopover != null || SettingsOverlay.Visibility == Visibility.Visible ||
             LicensesOverlay.Visibility == Visibility.Visible || NetworkLibraryOverlay.Visibility == Visibility.Visible) &&
            _oscController.IsPointerOverControls)
        {
            return;
        }

        var delta = e.GetCurrentPoint(RootGrid).Properties.MouseWheelDelta;
        var step = delta > 0 ? 5 : -5;
        var nextVol = Math.Clamp(_engine.Volume + step, 0, 150);
        _engine.SetVolume(nextVol);
        ShowOsd(nextVol <= 0 ? "\uE74F" : "\uE767", $"音量 {Math.Round(nextVol)}%");
        e.Handled = true;
    }

    /// <summary>
    /// §3.2 L5 & §7: Clicking the video area ONLY closes an open Popover or Drawer if any is expanded;
    /// otherwise toggles Play/Pause without interfering with double-click Fullscreen.
    /// </summary>
    private void VideoSurface_Tapped(object sender, TappedRoutedEventArgs e)
    {
        RootGrid.Focus(FocusState.Programmatic);

        if (_activePopover != null || _isDrawerOpen)
        {
            CloseActivePopover();
            if (_isDrawerOpen)
            {
                CloseSideDrawer();
            }
            ResetAutoHideTimer();
            return;
        }

        if (!_isForcedHidden)
        {
            ShowChrome();
        }

        if (_engine.HasMedia)
        {
            _singleTapTimer.Stop();
            _singleTapTimer.Start();
        }
    }

    private void VideoSurface_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        _singleTapTimer.Stop();
        if (_engine.HasMedia)
        {
            ToggleFullscreen();
        }
    }

    private void RootGrid_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if ((e.OriginalSource is TextBox || e.OriginalSource is PasswordBox) && e.Key != VirtualKey.Escape)
        {
            return;
        }

        var ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        var shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

        if (ctrl && e.Key == VirtualKey.O)
        {
            OpenFileButton_Click(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == VirtualKey.U)
        {
            OpenUrlButton_Click(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == VirtualKey.S)
        {
            if (_engine.HasMedia)
            {
                TakeScreenshotAndNotify();
            }
            e.Handled = true;
            return;
        }

        if (ctrl && shift && e.Key == VirtualKey.D)
        {
            SetHiddenDebugMode(!CrashDiagnostics.IsDebugModeEnabled);
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == (VirtualKey)188)
        {
            ToggleSettingsOverlay();
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == VirtualKey.L)
        {
            ToggleNetworkLibraryOverlay();
            e.Handled = true;
            return;
        }

        switch (e.Key)
        {
            // 1. Space: Play / Pause + Center HUD + wake controls
            case VirtualKey.Space:
                if (_engine.HasMedia)
                {
                    _engine.TogglePause();
                    ShowOsd(_engine.IsPaused ? "\uE768" : "\uE769", _engine.IsPaused ? "播放" : "已暂停");
                    if (!_isForcedHidden) ShowChrome();
                    e.Handled = true;
                }
                break;

            // 2. Left / Right: -5s / +5s (with Shift: -1s / +1s fine seek)
            case VirtualKey.Left:
                if (_engine.HasMedia)
                {
                    double sec = shift ? -1 : -5;
                    PerformRelativeSeek(sec);
                    ShowOsd("\uED3C", $"{sec:0} 秒");
                    if (!_isForcedHidden) ShowChrome();
                    e.Handled = true;
                }
                break;

            case VirtualKey.Right:
                if (_engine.HasMedia)
                {
                    double sec = shift ? 1 : 5;
                    PerformRelativeSeek(sec);
                    ShowOsd("\uED3D", $"+{sec:0} 秒");
                    if (!_isForcedHidden) ShowChrome();
                    e.Handled = true;
                }
                break;

            // 3. Up / Down: Volume ±10%
            case VirtualKey.Up:
                {
                    var v = Math.Clamp(_engine.Volume + 10, 0, 150);
                    _engine.SetVolume(v);
                    ShowOsd("\uE767", $"音量 {Math.Round(v)}%");
                    e.Handled = true;
                }
                break;

            case VirtualKey.Down:
                {
                    var v = Math.Clamp(_engine.Volume - 10, 0, 150);
                    _engine.SetVolume(v);
                    ShowOsd(v <= 0 ? "\uE74F" : "\uE767", $"音量 {Math.Round(v)}%");
                    e.Handled = true;
                }
                break;

            // 4. M: Mute toggle
            case VirtualKey.M:
                _engine.ToggleMute();
                ShowOsd(!_engine.IsMuted ? "\uE74F" : "\uE767", !_engine.IsMuted ? "已静音" : "取消静音");
                e.Handled = true;
                break;

            // 5. [ / ]: Speed down / up
            case (VirtualKey)219: // '['
                StepPlaybackSpeed(-1);
                e.Handled = true;
                break;

            case (VirtualKey)221: // ']'
                StepPlaybackSpeed(1);
                e.Handled = true;
                break;

            // 6. S: Cycle 4 subtitle modes (Dual -> zh -> en -> off)
            case VirtualKey.S:
                CycleSubtitleMode();
                e.Handled = true;
                break;

            // 7. C: Toggle Aspect Ratio (16:9 <-> 2.39:1 Widescreen)
            case VirtualKey.C:
                SetWidescreen239Mode(!_isWidescreen239, notify: true);
                e.Handled = true;
                break;

            // 8. I: Toggle Real-Time Media Telemetry HUD
            case VirtualKey.I:
                ToggleStatsForNerds();
                e.Handled = true;
                break;

            // 9. H: Force hide / restore all control UI
            case VirtualKey.H:
                ToggleForcedHiddenMode();
                e.Handled = true;
                break;

            // 10. F / Enter: Toggle Fullscreen
            case VirtualKey.F:
            case VirtualKey.Enter:
                ToggleFullscreen();
                e.Handled = true;
                break;

            case VirtualKey.P:
                TogglePipMode();
                e.Handled = true;
                break;

            // 11. Esc: Tiered progressive exit
            case VirtualKey.Escape:
                if (LicensesOverlay.Visibility == Visibility.Visible)
                {
                    CloseLicensesOverlay();
                }
                else if (AboutOverlay.Visibility == Visibility.Visible)
                {
                    CloseAboutOverlay();
                }
                else if (NetworkLibraryOverlay.Visibility == Visibility.Visible)
                {
                    CloseNetworkLibraryOverlay();
                }
                else if (SettingsOverlay.Visibility == Visibility.Visible)
                {
                    CloseSettingsOverlay();
                }
                else if (_activePopover != null)
                {
                    CloseActivePopover();
                    ResetAutoHideTimer();
                }
                else if (_isDrawerOpen)
                {
                    CloseSideDrawer();
                }
                else if (_isStatsForNerdsVisible)
                {
                    ToggleStatsForNerds(forceVisible: false);
                }
                else if (_isForcedHidden)
                {
                    ToggleForcedHiddenMode();
                }
                else if (_isFullscreen)
                {
                    ToggleFullscreen();
                }
                else if (_isPipMode)
                {
                    TogglePipMode();
                }
                e.Handled = true;
                break;

            case VirtualKey.Back:
                _engine.SetSpeed(1.0);
                ShowOsd("\uEC4A", "倍速 1.0×");
                e.Handled = true;
                break;

            case (VirtualKey)188: // ',' frame back
                if (_engine.HasMedia)
                {
                    _engine.FrameBackStep();
                    ShowOsd("\uE892", "上一帧");
                    e.Handled = true;
                }
                break;

            case (VirtualKey)190: // '.' frame forward
                if (_engine.HasMedia)
                {
                    _engine.FrameStep();
                    ShowOsd("\uE893", "下一帧");
                    e.Handled = true;
                }
                break;
        }
    }

    // =========================================================================
    // Transport, Speed, Chapter & Window Presenter Controls
    // =========================================================================
    private async void OpenFileButton_Click(object sender, RoutedEventArgs e)
    {
        var files = await PickMediaFilesAsync();
        if (files.Count > 0)
        {
            foreach (var f in files)
            {
                StoreSandboxAccess.RememberStorageItem(f);
            }
            OpenPaths(files.Select(f => f.Path));
        }
    }

    private async void AddToPlaylistButton_Click(object sender, RoutedEventArgs e)
    {
        var files = await PickMediaFilesAsync();
        if (files.Count > 0)
        {
            foreach (var f in files)
            {
                StoreSandboxAccess.RememberStorageItem(f);
            }
            OpenPaths(files.Select(f => f.Path), appendOnly: true);
        }
    }

    private async Task<IReadOnlyList<StorageFile>> PickMediaFilesAsync()
    {
        var picker = new FileOpenPicker
        {
            ViewMode = PickerViewMode.List,
            SuggestedStartLocation = PickerLocationId.VideosLibrary
        };
        foreach (var ext in MediaExtensions)
        {
            picker.FileTypeFilter.Add(ext);
        }
        picker.FileTypeFilter.Add("*");

        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        return await picker.PickMultipleFilesAsync();
    }

    private async void OpenUrlButton_Click(object sender, RoutedEventArgs e)
    {
        var input = new TextBox
        {
            PlaceholderText = "https://... (Direct stream, HLS, or WebDAV URL)",
            MinWidth = 380
        };

        var dialog = new ContentDialog
        {
            Title = "打开网络流媒体",
            Content = input,
            PrimaryButtonText = "立即播放",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = RootGrid.XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(input.Text))
        {
            OpenPaths(new[] { input.Text.Trim() });
        }
    }

    private void PlayPauseButton_PointerEntered(object sender, PointerRoutedEventArgs e) =>
        PlayPauseButton.Scale = new Vector3(1.05f, 1.05f, 1.0f);

    private void PlayPauseButton_PointerExited(object sender, PointerRoutedEventArgs e) =>
        PlayPauseButton.Scale = new Vector3(1.0f, 1.0f, 1.0f);

    private void PlayPauseButton_PointerPressed(object sender, PointerRoutedEventArgs e) =>
        PlayPauseButton.Scale = new Vector3(0.95f, 0.95f, 1.0f);

    private void PlayPauseButton_PointerReleased(object sender, PointerRoutedEventArgs e) =>
        PlayPauseButton.Scale = new Vector3(1.05f, 1.05f, 1.0f);

    private void PlayPauseButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_engine.HasMedia)
        {
            OpenFileButton_Click(sender, e);
            return;
        }
        _engine.TogglePause();
        ShowOsd(_engine.IsPaused ? "\uE768" : "\uE769", _engine.IsPaused ? "播放" : "已暂停");
    }

    private void SeekBackButton_Click(object sender, RoutedEventArgs e)
    {
        PerformRelativeSeek(-5);
        ShowOsd("\uED3C", "-5 秒");
    }

    private void SeekForwardButton_Click(object sender, RoutedEventArgs e)
    {
        PerformRelativeSeek(5);
        ShowOsd("\uED3D", "+5 秒");
    }

    private void MuteButton_Click(object sender, RoutedEventArgs e)
    {
        _engine.ToggleMute();
        ShowOsd(!_engine.IsMuted ? "\uE74F" : "\uE767", !_engine.IsMuted ? "已静音" : "取消静音");
    }

    private void ToggleRemainingTime_Click(object sender, RoutedEventArgs e)
    {
        _settingsStore.Current.ShowRemainingTime = !_settingsStore.Current.ShowRemainingTime;
        _settingsStore.Save();
        UpdateTimeReadout(_engine.Position, _engine.Duration);
    }

    private void PerformRelativeSeek(double deltaSeconds)
    {
        if (!_engine.HasMedia) return;
        var target = _seekController.RegisterRelativeSeek(_engine.Position, deltaSeconds, _engine.Duration, DateTimeOffset.UtcNow);
        if (_engine.Duration > 0)
        {
            UpdateTimelineVisualProgress(target, _engine.Duration);
            UpdateTimeReadout(target, _engine.Duration);
        }
        _engine.SeekAbsolute(target, exact: Math.Abs(deltaSeconds) <= 2.0);
    }

    private void PrevChapterOrTrack_Click(object sender, RoutedEventArgs e)
    {
        if (_chapters.Count > 1 && _engine.HasMedia)
        {
            var cur = LumenMediaSpecs.FindChapterAt(_chapters, _engine.Position);
            if (cur != null)
            {
                int targetIdx = (_engine.Position - cur.StartSeconds > 3.0)
                    ? cur.Index
                    : Math.Max(0, cur.Index - 1);
                var targetChapter = _chapters[targetIdx];
                _engine.SeekAbsolute(targetChapter.StartSeconds, exact: true);
                ShowOsd("\uE892", targetChapter.Title);
                return;
            }
        }

        if (_currentPlaylistIndex > 0)
        {
            PlayPlaylistIndex(_currentPlaylistIndex - 1);
        }
    }

    private void NextChapterOrTrack_Click(object sender, RoutedEventArgs e)
    {
        if (_chapters.Count > 1 && _engine.HasMedia)
        {
            var cur = LumenMediaSpecs.FindChapterAt(_chapters, _engine.Position);
            int nextIdx = cur == null ? 0 : cur.Index + 1;
            if (nextIdx < _chapters.Count)
            {
                var targetChapter = _chapters[nextIdx];
                _engine.SeekAbsolute(targetChapter.StartSeconds, exact: true);
                ShowOsd("\uE893", targetChapter.Title);
                return;
            }
        }

        if (_currentPlaylistIndex >= 0 && _currentPlaylistIndex + 1 < _playlist.Count)
        {
            PlayPlaylistIndex(_currentPlaylistIndex + 1);
        }
    }

    private void UpNextCard_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (_currentPlaylistIndex >= 0 && _currentPlaylistIndex + 1 < _playlist.Count)
        {
            PlayPlaylistIndex(_currentPlaylistIndex + 1);
        }
    }

    private void VolumeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_isConstructed || _isUpdatingVolumeSlider) return;
        _engine.SetVolume(e.NewValue);
        _settingsStore.Current.DefaultVolume = e.NewValue;
        _settingsStore.Save();
    }

    private void QuickCycleSpeed_Click(object sender, RoutedEventArgs e)
    {
        int idx = 0;
        double minDiff = double.MaxValue;
        for (int i = 0; i < QuickSpeedSteps.Length; i++)
        {
            double d = Math.Abs(QuickSpeedSteps[i] - _engine.Speed);
            if (d < minDiff)
            {
                minDiff = d;
                idx = i;
            }
        }
        double next = QuickSpeedSteps[(idx + 1) % QuickSpeedSteps.Length];
        _engine.SetSpeed(next);
        ShowOsd("\uEC4A", $"倍速 {next:0.##}×");
    }

    private void StepPlaybackSpeed(int direction)
    {
        int idx = 2; // default 1.0x
        double minDiff = double.MaxValue;
        for (int i = 0; i < FineSpeedSteps.Length; i++)
        {
            double d = Math.Abs(FineSpeedSteps[i] - _engine.Speed);
            if (d < minDiff)
            {
                minDiff = d;
                idx = i;
            }
        }
        int nextIdx = Math.Clamp(idx + direction, 0, FineSpeedSteps.Length - 1);
        double sp = FineSpeedSteps[nextIdx];
        _engine.SetSpeed(sp);
        ShowOsd("\uEC4A", $"倍速 {sp:0.##}×");
    }

    private void SpeedMenu_Click(object sender, RoutedEventArgs e)
    {
        string? tag = (sender as FrameworkElement)?.Tag?.ToString();
        if (!string.IsNullOrEmpty(tag) &&
            double.TryParse(tag, NumberStyles.Float, CultureInfo.InvariantCulture, out var speed))
        {
            _engine.SetSpeed(speed);
            ShowOsd("\uEC4A", $"倍速 {speed:0.##}×");
        }
    }

    private void SyncSpeedPills(double speed)
    {
        UpdateOptionPillHighlight(PopSpeed05, Math.Abs(speed - 0.5) < 0.05);
        UpdateOptionPillHighlight(PopSpeed10, Math.Abs(speed - 1.0) < 0.05);
        UpdateOptionPillHighlight(PopSpeed125, Math.Abs(speed - 1.25) < 0.05);
        UpdateOptionPillHighlight(PopSpeed15, Math.Abs(speed - 1.5) < 0.05);
        UpdateOptionPillHighlight(PopSpeed20, Math.Abs(speed - 2.0) < 0.05);
    }

    // --- CompactOverlay PiP, Always-On-Top & Fullscreen (§4.2 & §4.3) ---
    private void PipButton_Click(object sender, RoutedEventArgs e) => TogglePipMode();

    private void PipOverlay_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (_isPipMode)
        {
            TogglePipMode();
            e.Handled = true;
        }
    }

    private void TogglePipMode()
    {
        if (_appWindow == null) return;
        long now = Environment.TickCount64;
        if (now - _lastPresenterToggleTickMs < 160) return;
        _lastPresenterToggleTickMs = now;

        try
        {
            CloseActivePopover();
            if (_isDrawerOpen) CloseSideDrawer();

            var currentlyPip = _appWindow.Presenter.Kind == AppWindowPresenterKind.CompactOverlay;
            if (_isFullscreen || _appWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen)
            {
                _isFullscreen = false;
                FullscreenIcon.Glyph = "\uE740";
            }

            double scale = RootGrid.XamlRoot?.RasterizationScale ?? SystemIntegration.GetDpiScale(_hwnd);
            _isPipMode = !currentlyPip;
            if (_isPipMode)
            {
                _appWindow.SetPresenter(AppWindowPresenterKind.CompactOverlay);
                _appWindow.Resize(new SizeInt32(
                    (int)Math.Round(480 * scale),
                    (int)Math.Round(270 * scale)));
                PipIcon.Glyph = "\uE740";
                SystemIntegration.SetCursorHidden(false);
                UpdateAmbientGlowState();
                ShowChrome(keepVisible: false);
                ShowOsd("\uE8A7", "已开启画中画");
            }
            else
            {
                _appWindow.SetPresenter(AppWindowPresenterKind.Default);
                _appWindow.Resize(new SizeInt32(
                    (int)Math.Round(1360 * scale),
                    (int)Math.Round(820 * scale)));
                PipIcon.Glyph = "\uE8A7";
                PipOverlay.Visibility = Visibility.Collapsed;
                UpdateWindowDragRectangles();
                UpdateAmbientGlowState();
                ShowChrome();
                ShowOsd("\uE8A7", "已退出画中画");
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("TogglePipMode failed", ex);
        }
    }

    private void PipSeekHost_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!_engine.HasMedia || _engine.Duration <= 0 || PipSeekHost.ActualWidth <= 4)
        {
            return;
        }
        var pt = e.GetCurrentPoint(PipSeekHost).Position;
        double ratio = Math.Clamp(pt.X / PipSeekHost.ActualWidth, 0.0, 1.0);
        double target = ratio * _engine.Duration;
        PipSeekFill.Width = ratio * PipSeekHost.ActualWidth;
        _engine.SeekAbsolute(target, exact: true);
        e.Handled = true;
    }

    private void PinButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_appWindow?.Presenter is OverlappedPresenter overlapped)
            {
                _isAlwaysOnTop = !_isAlwaysOnTop;
                overlapped.IsAlwaysOnTop = _isAlwaysOnTop;
                UpdateAlwaysOnTopPillVisual();
                ShowOsd("\uE718", _isAlwaysOnTop ? "窗口已置顶" : "已取消窗口置顶");
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("PinButton_Click failed", ex);
        }
    }

    private void UpdateAlwaysOnTopPillVisual()
    {
        if (_isAlwaysOnTop)
        {
            AlwaysOnTopPillBtn.Background = new SolidColorBrush(Colors.White);
            AlwaysOnTopPillBtn.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 5, 6, 9));
            AlwaysOnTopPillIcon.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 5, 6, 9));
            AlwaysOnTopPillText.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 5, 6, 9));
        }
        else
        {
            AlwaysOnTopPillBtn.Background = Application.Current.Resources["OsdPillBrush"] as Brush;
            var fg = new SolidColorBrush(Windows.UI.Color.FromArgb(228, 255, 255, 255));
            AlwaysOnTopPillBtn.Foreground = fg;
            AlwaysOnTopPillIcon.Foreground = fg;
            AlwaysOnTopPillText.Foreground = fg;
        }
    }

    private void FullscreenButton_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();

    private void ToggleFullscreen()
    {
        if (_appWindow == null) return;
        long now = Environment.TickCount64;
        if (now - _lastPresenterToggleTickMs < 160) return;
        _lastPresenterToggleTickMs = now;

        try
        {
            var currentlyFullscreen = _appWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
            if (_isPipMode || _appWindow.Presenter.Kind == AppWindowPresenterKind.CompactOverlay)
            {
                _isPipMode = false;
                PipIcon.Glyph = "\uE8A7";
                PipOverlay.Visibility = Visibility.Collapsed;
            }

            _isFullscreen = !currentlyFullscreen;
            CrashDiagnostics.RecordBreadcrumb("UI", "INFO", $"ToggleFullscreen -> {(_isFullscreen ? "FullScreen" : "Default")}");
            _appWindow.SetPresenter(_isFullscreen ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Default);
            FullscreenIcon.Glyph = _isFullscreen ? "\uE73F" : "\uE740";
            TopUtilityPills.Margin = _isFullscreen ? new Thickness(0, 12, 18, 0) : new Thickness(0, 9, 146, 0);
            if (!_isFullscreen)
            {
                UpdateWindowDragRectangles();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("ToggleFullscreen failed", ex);
        }
    }

    // =========================================================================
    // §4.5 & §4.6 Mutually Exclusive Popovers & Right 288px Slide-Over Drawer
    // =========================================================================
    private void SubPopoverBtn_Click(object sender, RoutedEventArgs e) => TogglePopover(SubPopover);
    private void SettingsPopoverBtn_Click(object sender, RoutedEventArgs e) => TogglePopover(SettingsPopover);

    private void TogglePopover(Border popover)
    {
        if (_activePopover == popover)
        {
            CloseActivePopover();
            ResetAutoHideTimer();
            return;
        }

        CloseActivePopover();
        if (_isDrawerOpen)
        {
            CloseSideDrawer();
        }

        _activePopover = popover;
        popover.Visibility = Visibility.Visible;
        AnimateElementOpacityAndOffset(popover, 1.0f, new Vector3(0, 10f, 0), Vector3.Zero, 220, setFromOffset: true);
        ShowChrome(keepVisible: true);
    }

    private void CloseActivePopover()
    {
        if (_activePopover == null)
        {
            return;
        }
        _activePopover.Visibility = Visibility.Collapsed;
        _activePopover = null;
        SyncOverlayLockWithController();
    }

    private static void UpdateOptionPillHighlight(Button btn, bool active)
    {
        if (active)
        {
            btn.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(52, 255, 255, 255));
            btn.BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(120, 255, 255, 255));
            btn.Foreground = new SolidColorBrush(Colors.White);
        }
        else
        {
            btn.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(20, 255, 255, 255));
            btn.BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(28, 255, 255, 255));
            btn.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(220, 255, 255, 255));
        }
    }

    // --- 4-Mode Subtitles & Popover Audio Tracks (§4.5 & §4.6.1) ---
    private void SubModePill_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string mode)
        {
            ApplySubtitleLanguageMode(mode, notify: true);
        }
    }

    private void CycleSubtitleMode()
    {
        int cur = Array.IndexOf(SubtitleModeCycle, _activeSubtitleMode);
        string next = SubtitleModeCycle[(cur + 1) % SubtitleModeCycle.Length];
        ApplySubtitleLanguageMode(next, notify: true);
    }

    private void ApplySubtitleLanguageMode(string mode, bool notify)
    {
        _activeSubtitleMode = mode;
        var modeEnum = mode switch
        {
            "zh" => SubtitleLanguageMode.Chinese,
            "en" => SubtitleLanguageMode.English,
            "off" => SubtitleLanguageMode.Off,
            _ => SubtitleLanguageMode.Dual
        };
        var (primaryId, secondaryId, hudLabel) = LumenMediaSpecs.ResolveSubtitleModeTracks(_cachedSubTracks, modeEnum);
        _engine.SetSubtitleTrack(primaryId);
        _engine.SetSecondarySubtitleTrack(secondaryId);

        UpdateOptionPillHighlight(SubModeDualBtn, mode == "dual");
        UpdateOptionPillHighlight(SubModeZhBtn, mode == "zh");
        UpdateOptionPillHighlight(SubModeEnBtn, mode == "en");
        UpdateOptionPillHighlight(SubModeOffBtn, mode == "off");
        UpdateSubtitleActiveIndicator(primaryId);

        if (notify)
        {
            string fallbackLabel = mode switch
            {
                "dual" => "字幕：中英双语",
                "zh" => "字幕：简体中文",
                "en" => "字幕：English",
                _ => "字幕：已关闭"
            };
            ShowOsd("\uED1E", _cachedSubTracks.Any(t => t.Id > 0) ? hudLabel : fallbackLabel);
        }
    }

    private void UpdateSubtitleActiveIndicator(int? knownPrimarySid = null)
    {
        int activeSid = knownPrimarySid ?? (_cachedSubTracks.FirstOrDefault(t => t.IsSelected)?.Id ?? 0);
        bool active = activeSid > 0 && _activeSubtitleMode != "off";
        SubActiveDot.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SubStyleQuick_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string style)
        {
            ApplySubtitleAppearance(style, notify: true);
        }
    }

    private void ApplySubtitleAppearance(string style, bool notify)
    {
        bool pill = string.Equals(style, "pill", StringComparison.OrdinalIgnoreCase);
        _settingsStore.Current.SubtitleAppearance = pill ? "pill" : "clean";
        _settingsStore.Save();
        _engine.SetSubtitlePillBackdrop(pill);

        UpdateOptionPillHighlight(SubStyleCleanBtn, !pill);
        UpdateOptionPillHighlight(SubStylePillBtn, pill);

        if (notify)
        {
            ShowOsd("\uED1E", pill ? "字幕外观：毛玻璃衬底" : "字幕外观：电影无框描边");
        }
    }

    private void RebuildPopoverAudioTrackList()
    {
        PopoverAudioTrackList.Children.Clear();
        if (_cachedAudioTracks.Count == 0)
        {
            PopoverAudioTrackList.Children.Add(new TextBlock
            {
                Text = "当前媒体无可选音轨",
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(140, 255, 255, 255))
            });
            return;
        }

        foreach (var track in _cachedAudioTracks.Take(5))
        {
            var grid = new Grid { ColumnSpacing = 8 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titleTb = new TextBlock
            {
                Text = track.DisplayName,
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Colors.White),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(titleTb, 0);
            grid.Children.Add(titleTb);

            if (track.IsSelected)
            {
                var check = new TextBlock
                {
                    Text = "✓",
                    FontSize = 12,
                    FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                    Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 52, 211, 153))
                };
                Grid.SetColumn(check, 1);
                grid.Children.Add(check);
            }

            var btn = new Button
            {
                Style = Application.Current.Resources["LumenOptionPillStyle"] as Style,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = grid,
                Tag = track
            };
            UpdateOptionPillHighlight(btn, track.IsSelected);
            btn.Click += (s, _) =>
            {
                if (s is Button b && b.Tag is TrackItem t)
                {
                    _engine.SetAudioTrack(t.Id);
                    ShowOsd("\uE767", $"音轨：{t.DisplayName}");
                }
            };
            PopoverAudioTrackList.Children.Add(btn);
        }
    }

    // --- Visual Presets, Aspect & Ambient Glow Popover (§4.1 & §4.6.2) ---
    private void PinControlsButton_Click(object sender, RoutedEventArgs e)
    {
        bool pinned = !_settingsStore.Current.PinControls;
        _settingsStore.Current.PinControls = pinned;
        _settingsStore.Save();
        SyncPinControlsPill();
        if (pinned)
        {
            ShowChrome(keepVisible: true);
            ShowOsd("\uE718", "控制栏已设为常驻");
        }
        else
        {
            ResetAutoHideTimer();
            ShowOsd("\uE7B3", "控制栏智能隐藏已开启");
        }
    }

    private void SyncPinControlsPill()
    {
        bool pinned = _settingsStore.Current.PinControls;
        PinControlsPillBtn.Content = pinned ? "控制栏常驻" : "智能隐藏";
        UpdateOptionPillHighlight(PinControlsPillBtn, pinned);
    }

    private void PopoverLumenFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string preset)
        {
            ApplyLumenColorPreset(preset, notify: true);
        }
    }

    private void CtxLumenFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem mi && mi.Tag is string preset)
        {
            ApplyLumenColorPreset(preset, notify: true);
        }
    }

    private void ApplyLumenColorPreset(string preset, bool notify)
    {
        _activeColorPreset = preset;
        _engine.ApplyVisualPreset(preset);
        _settingsStore.Current.VisualPreset = preset;
        _settingsStore.Save();

        UpdateOptionPillHighlight(PopFilterOriginal, preset == "original" || preset == "balanced");
        UpdateOptionPillHighlight(PopFilterCinema, preset == "cinema" || preset == "cinema-hdr");
        UpdateOptionPillHighlight(PopFilterVivid, preset == "vivid");
        UpdateOptionPillHighlight(PopFilterNoir, preset == "noir");

        _isUpdatingVideoControls = true;
        try
        {
            PresetCombo.SelectedIndex = preset switch
            {
                "original" => 1,
                "cinema" or "cinema-hdr" => 2,
                "vivid" => 3,
                "noir" => 4,
                _ => 0
            };
        }
        finally
        {
            _isUpdatingVideoControls = false;
        }

        if (notify)
        {
            string label = preset switch
            {
                "cinema" or "cinema-hdr" => "色彩预设：胶片暖调",
                "vivid" => "色彩预设：鲜明增强",
                "noir" => "色彩预设：黑白 Noir",
                _ => "色彩预设：原色 HDR"
            };
            ShowOsd("\uE790", label);
        }
    }

    private void PopoverLumenAspect_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag)
        {
            SetWidescreen239Mode(tag == "2.39:1", notify: true);
        }
    }

    private void CtxLumenAspect_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem mi && mi.Tag is string tag)
        {
            SetWidescreen239Mode(tag == "2.39:1", notify: true);
        }
    }

    // --- Right 288px Slide-Over Drawer (§2.2 320ms slide + §4.6.3 Chapters & Queue) ---
    private void ChaptersDrawerButton_Click(object sender, RoutedEventArgs e) => ToggleDrawer(0);
    private void TracksDrawerButton_Click(object sender, RoutedEventArgs e) => ToggleDrawer(1);
    private void VideoDrawerButton_Click(object sender, RoutedEventArgs e) => ToggleDrawer(2);

    private void TabPlaylistBtn_Click(object sender, RoutedEventArgs e) => SwitchDrawerTab(0);
    private void TabTracksBtn_Click(object sender, RoutedEventArgs e) => SwitchDrawerTab(1);
    private void TabVideoBtn_Click(object sender, RoutedEventArgs e) => SwitchDrawerTab(2);
    private void CloseDrawerButton_Click(object sender, RoutedEventArgs e) => CloseSideDrawer();

    private void ToggleDrawer(int tabIndex)
    {
        CloseActivePopover();

        bool alreadyShowingTarget = _isDrawerOpen &&
                                    ((tabIndex == 0 && PlaylistPanel.Visibility == Visibility.Visible) ||
                                     (tabIndex == 1 && TracksPanel.Visibility == Visibility.Visible) ||
                                     (tabIndex == 2 && VideoPanel.Visibility == Visibility.Visible));

        if (alreadyShowingTarget)
        {
            CloseSideDrawer();
            return;
        }

        _isDrawerOpen = true;
        SideDrawer.Visibility = Visibility.Visible;
        AnimateElementOpacityAndOffset(SideDrawer, 1.0f, new Vector3(310f, 0, 0), Vector3.Zero, 320, setFromOffset: true);
        SwitchDrawerTab(tabIndex);
        ShowChrome(keepVisible: true);
    }

    private void CloseSideDrawer()
    {
        if (!_isDrawerOpen)
        {
            SideDrawer.Visibility = Visibility.Collapsed;
            return;
        }

        _isDrawerOpen = false;
        SideDrawer.Visibility = Visibility.Collapsed;
        SyncOverlayLockWithController();
        ResetAutoHideTimer();
    }

    private void SwitchDrawerTab(int tabIndex)
    {
        PlaylistPanel.Visibility = tabIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        TracksPanel.Visibility = tabIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        VideoPanel.Visibility = tabIndex == 2 ? Visibility.Visible : Visibility.Collapsed;

        var active = new SolidColorBrush(Windows.UI.Color.FromArgb(46, 255, 255, 255));
        var idle = new SolidColorBrush(Colors.Transparent);
        TabPlaylistBtn.Background = tabIndex == 0 ? active : idle;
        TabTracksBtn.Background = tabIndex == 1 ? active : idle;
        TabVideoBtn.Background = tabIndex == 2 ? active : idle;
    }

    private void RebuildDrawerChaptersList()
    {
        DrawerChaptersList.Children.Clear();
        if (_chapters.Count == 0)
        {
            DrawerChaptersSection.Visibility = Visibility.Collapsed;
            return;
        }

        DrawerChaptersSection.Visibility = Visibility.Visible;

        Windows.UI.Color[][] gradients =
        {
            new[] { Windows.UI.Color.FromArgb(255, 37, 99, 235), Windows.UI.Color.FromArgb(255, 14, 165, 233) },
            new[] { Windows.UI.Color.FromArgb(255, 217, 119, 6), Windows.UI.Color.FromArgb(255, 239, 68, 68) },
            new[] { Windows.UI.Color.FromArgb(255, 13, 148, 136), Windows.UI.Color.FromArgb(255, 59, 130, 246) },
            new[] { Windows.UI.Color.FromArgb(255, 147, 51, 234), Windows.UI.Color.FromArgb(255, 236, 72, 153) }
        };

        foreach (var ch in _chapters)
        {
            var pair = gradients[ch.Index % gradients.Length];
            var thumb = new Border
            {
                Width = 52,
                Height = 32,
                CornerRadius = new CornerRadius(6),
                Background = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(1, 1),
                    GradientStops =
                    {
                        new GradientStop { Color = pair[0], Offset = 0.0 },
                        new GradientStop { Color = pair[1], Offset = 1.0 }
                    }
                },
                Child = new TextBlock
                {
                    Text = $"{ch.Index + 1:00}",
                    FontSize = 10,
                    FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                    Foreground = new SolidColorBrush(Colors.White),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
            info.Children.Add(new TextBlock
            {
                Text = ch.Title,
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                Foreground = new SolidColorBrush(Colors.White),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            info.Children.Add(new TextBlock
            {
                Text = FormatTime(ch.StartSeconds),
                FontSize = 10.5,
                FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(155, 255, 255, 255))
            });

            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(thumb, 0);
            Grid.SetColumn(info, 1);
            row.Children.Add(thumb);
            row.Children.Add(info);

            var btn = new Button
            {
                Style = Application.Current.Resources["LumenOptionPillStyle"] as Style,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(8, 6, 8, 6),
                Content = row,
                Tag = ch
            };
            btn.Click += (s, _) =>
            {
                if (s is Button b && b.Tag is ChapterItem item)
                {
                    _engine.SeekAbsolute(item.StartSeconds, exact: true);
                    ShowOsd("\uE8FD", item.Title);
                }
            };
            DrawerChaptersList.Children.Add(btn);
        }

        HighlightActiveDrawerChapter(_activeChapterIndex);
    }

    private void HighlightActiveDrawerChapter(int activeIdx)
    {
        for (int i = 0; i < DrawerChaptersList.Children.Count; i++)
        {
            if (DrawerChaptersList.Children[i] is Button btn)
            {
                UpdateOptionPillHighlight(btn, i == activeIdx);
            }
        }
    }

    // =========================================================================
    // Context Menu, Telemetry HUD (Shortcut I) & Video Adjustments
    // =========================================================================
    private void VideoContextMenu_Opening(object sender, object e)
    {
        _oscController.SetContextMenuOpen(true, _engine.HasMedia, _engine.IsPaused);
        if (!_isForcedHidden)
        {
            ShowChrome(keepVisible: true);
        }

        CtxPlayPauseItem.Text = _engine.IsPaused ? "播放 (Space)" : "暂停 (Space)";
        CtxPlayPauseItem.IsEnabled = _engine.HasMedia;
        CtxStatsForNerdsItem.IsChecked = _isStatsForNerdsVisible;
        CtxDecodeAutoItem.IsChecked = _engine.DecodeMode == HardwareDecodeMode.Auto;
        CtxDecodeHwItem.IsChecked = _engine.DecodeMode == HardwareDecodeMode.ForceHardware;
        CtxDecodeSwItem.IsChecked = _engine.DecodeMode == HardwareDecodeMode.ForceSoftware;
        CtxShaderNoneItem.IsChecked = _engine.ActiveShaderProfile == ShaderManager.ProfileNone;
        CtxShaderAnimeItem.IsChecked = _engine.ActiveShaderProfile == ShaderManager.ProfileAnimeLineArt;
        CtxShaderCasItem.IsChecked = _engine.ActiveShaderProfile == ShaderManager.ProfileCinemaCas;
        CtxShaderClarityItem.IsChecked = _engine.ActiveShaderProfile == ShaderManager.ProfileClarityBoost;

        CtxAudioSubMenu.Items.Clear();
        if (_cachedAudioTracks.Count == 0)
        {
            CtxAudioSubMenu.Items.Add(new MenuFlyoutItem { Text = "无音轨", IsEnabled = false });
        }
        else
        {
            foreach (var t in _cachedAudioTracks)
            {
                var item = new ToggleMenuFlyoutItem
                {
                    Text = t.DisplayName,
                    IsChecked = t.IsSelected,
                    Tag = t
                };
                item.Click += (s, _) =>
                {
                    if (s is ToggleMenuFlyoutItem mi && mi.Tag is TrackItem track)
                    {
                        _engine.SetAudioTrack(track.Id);
                        ShowOsd("\uE767", $"音轨：{track.DisplayName}");
                    }
                };
                CtxAudioSubMenu.Items.Add(item);
            }
        }

        CtxSubtitlesSubMenu.Items.Clear();
        if (_cachedSubTracks.Count == 0)
        {
            CtxSubtitlesSubMenu.Items.Add(new MenuFlyoutItem { Text = "无字幕", IsEnabled = false });
        }
        else
        {
            foreach (var t in _cachedSubTracks)
            {
                var item = new ToggleMenuFlyoutItem
                {
                    Text = t.DisplayName,
                    IsChecked = t.IsSelected,
                    Tag = t
                };
                item.Click += (s, _) =>
                {
                    if (s is ToggleMenuFlyoutItem mi && mi.Tag is TrackItem track)
                    {
                        _engine.SetSubtitleTrack(track.Id);
                        UpdateSubtitleActiveIndicator();
                        ShowOsd("\uED1E", track.Id == 0 ? "字幕已关闭" : $"字幕：{track.DisplayName}");
                    }
                };
                CtxSubtitlesSubMenu.Items.Add(item);
            }
        }
    }

    private void VideoContextMenu_Closed(object sender, object e)
    {
        if (_oscController.SetContextMenuOpen(false, _engine.HasMedia, _engine.IsPaused))
        {
            ResetAutoHideTimer();
        }
    }

    private void CtxDecodeMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleMenuFlyoutItem item && item.Tag is string tag)
        {
            ApplyDecodeMode(PlaybackStatsSnapshot.ParseDecodeModeTag(tag));
        }
    }

    private void DecodeModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isConstructed || _isUpdatingVideoControls || !_engine.IsInitialized) return;
        if (DecodeModeCombo.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            ApplyDecodeMode(PlaybackStatsSnapshot.ParseDecodeModeTag(tag));
        }
    }

    private void ApplyDecodeMode(HardwareDecodeMode mode)
    {
        _engine.SetHardwareDecodeMode(mode);
        _settingsStore.Current.DecodeMode = mode switch
        {
            HardwareDecodeMode.ForceHardware => "hw",
            HardwareDecodeMode.ForceSoftware => "sw",
            _ => "auto"
        };
        _settingsStore.Save();

        _isUpdatingVideoControls = true;
        DecodeModeCombo.SelectedIndex = mode switch
        {
            HardwareDecodeMode.ForceHardware => 1,
            HardwareDecodeMode.ForceSoftware => 2,
            _ => 0
        };
        _isUpdatingVideoControls = false;

        var label = mode switch
        {
            HardwareDecodeMode.ForceHardware => "解码器：强制 GPU 硬解",
            HardwareDecodeMode.ForceSoftware => "解码器：强制 CPU 软解",
            _ => "解码器：自动 (GPU 优先)"
        };
        ShowOsd("\uE950", label);
        if (_isStatsForNerdsVisible)
        {
            RefreshStatsForNerds();
        }
    }

    private void StatsForNerdsMenu_Click(object sender, RoutedEventArgs e) => ToggleStatsForNerds();
    private void CloseStatsForNerds_Click(object sender, RoutedEventArgs e) => ToggleStatsForNerds(forceVisible: false);

    private void ToggleStatsForNerds(bool? forceVisible = null)
    {
        _isStatsForNerdsVisible = forceVisible ?? !_isStatsForNerdsVisible;
        StatsForNerdsOverlay.Visibility = _isStatsForNerdsVisible ? Visibility.Visible : Visibility.Collapsed;

        if (_isStatsForNerdsVisible)
        {
            _lastCpuSampleUtc = DateTimeOffset.MinValue;
            RefreshStatsForNerds();
            _statsTimer.Start();
            ShowOsd("\uE9D9", "播放信息：已开启");
        }
        else
        {
            _statsTimer.Stop();
            ShowOsd("\uE9D9", "播放信息：已关闭");
        }
    }

    private void PresetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isConstructed || _isUpdatingVideoControls || !_engine.IsInitialized) return;
        ApplyVisualPresetByIndex(PresetCombo.SelectedIndex);
    }

    private void ApplyVisualPresetByIndex(int idx)
    {
        if (!_engine.IsInitialized || idx < 0 || idx >= PresetCombo.Items.Count) return;
        if (PresetCombo.Items[idx] is not ComboBoxItem item || item.Tag is not string tag) return;

        try
        {
            CrashDiagnostics.RecordBreadcrumb("UI", "INFO", $"ApplyVisualPreset({tag})");
            ApplyLumenColorPreset(tag, notify: false);

            _isUpdatingVideoControls = true;
            try
            {
                if (PresetCombo.SelectedIndex != idx)
                {
                    PresetCombo.SelectedIndex = idx;
                }
                BrightnessSlider.Value = tag == "cinema" ? 1 : 0;
                ContrastSlider.Value = tag == "noir" ? 16 : tag == "vivid" ? 7 : tag == "cinema" ? 5 : 0;
                SaturationSlider.Value = tag == "noir" ? -50 : tag == "vivid" ? 16 : tag == "cinema" ? 6 : 0;
                GammaSlider.Value = tag == "vivid" ? 3 : tag == "cinema" ? 2 : 0;
            }
            finally
            {
                _isUpdatingVideoControls = false;
            }

            ShowOsd("\uE790", $"画质预设：{item.Content}");
        }
        catch (Exception ex)
        {
            AppLogger.Error($"ApplyVisualPresetByIndex({idx}) failed", ex);
        }
    }

    private void AspectCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isConstructed || _isUpdatingVideoControls || !_engine.IsInitialized) return;
        ApplyAspectByIndex(AspectCombo.SelectedIndex);
    }

    private void ApplyAspectByIndex(int idx)
    {
        if (!_engine.IsInitialized || idx < 0 || idx >= AspectCombo.Items.Count) return;
        if (AspectCombo.Items[idx] is not ComboBoxItem item || item.Tag is not string tag) return;

        try
        {
            _engine.SetAspectRatio(tag);
            _isUpdatingVideoControls = true;
            try
            {
                if (AspectCombo.SelectedIndex != idx)
                {
                    AspectCombo.SelectedIndex = idx;
                }
            }
            finally
            {
                _isUpdatingVideoControls = false;
            }
            ShowOsd("\uE799", $"画幅：{item.Content}");
        }
        catch (Exception ex)
        {
            AppLogger.Error($"ApplyAspectByIndex({idx}) failed", ex);
        }
    }

    private void RotateButton_Click(object sender, RoutedEventArgs e)
    {
        _rotationDegrees = (_rotationDegrees + 90) % 360;
        _engine.SetVideoRotate(_rotationDegrees);
        RotateText.Text = $"{_rotationDegrees}°";
        ShowOsd("\uE7AD", $"旋转 {_rotationDegrees}°");
    }

    private void EqSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_isConstructed || _isUpdatingVideoControls || !_engine.IsInitialized) return;
        if (sender is Slider s && s.Tag is string prop)
        {
            _engine.SetVideoEq(prop, e.NewValue);
        }
    }

    private void ResetVideoButton_Click(object sender, RoutedEventArgs e)
    {
        _isUpdatingVideoControls = true;
        PresetCombo.SelectedIndex = 0;
        AspectCombo.SelectedIndex = 0;
        BrightnessSlider.Value = 0;
        ContrastSlider.Value = 0;
        SaturationSlider.Value = 0;
        GammaSlider.Value = 0;
        _rotationDegrees = 0;
        RotateText.Text = "0°";
        _isUpdatingVideoControls = false;

        SetWidescreen239Mode(false, notify: false);
        _engine.ResetVideoAdjustments();
        ApplyLumenColorPreset("original", notify: false);
        ShowOsd("\uE777", "画面与色彩参数已重置");
    }

    private void AudioTrackCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingTrackCombos) return;
        if (AudioTrackCombo.SelectedItem is TrackItem track)
        {
            _engine.SetAudioTrack(track.Id);
            ShowOsd("\uE767", $"音轨：{track.DisplayName}");
        }
    }

    private void SubtitleTrackCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingTrackCombos) return;
        if (SubtitleTrackCombo.SelectedItem is TrackItem track)
        {
            _engine.SetSubtitleTrack(track.Id);
            UpdateSubtitleActiveIndicator();
            ShowOsd("\uED1E", track.Id == 0 ? "字幕已关闭" : $"字幕：{track.DisplayName}");
        }
    }

    private async void LoadSubtitleButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.VideosLibrary };
        foreach (var ext in SubtitleExtensions)
        {
            picker.FileTypeFilter.Add(ext);
        }
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));

        var file = await picker.PickSingleFileAsync();
        if (file != null)
        {
            StoreSandboxAccess.RememberStorageItem(file);
            _engine.AddExternalSubtitle(file.Path);
            ShowOsd("\uED1E", $"已加载字幕：{file.Name}");
        }
    }

    private void SubDelayMinus_Click(object sender, RoutedEventArgs e)
    {
        _subDelayTotal = Math.Round(_subDelayTotal - 0.1, 1);
        _engine.SetSubtitleDelay(-0.1);
        ShowOsd("\uED1E", $"字幕延迟 {_subDelayTotal:+0.0;-0.0;0.0}s");
    }

    private void SubDelayPlus_Click(object sender, RoutedEventArgs e)
    {
        _subDelayTotal = Math.Round(_subDelayTotal + 0.1, 1);
        _engine.SetSubtitleDelay(0.1);
        ShowOsd("\uED1E", $"字幕延迟 {_subDelayTotal:+0.0;-0.0;0.0}s");
    }

    private async void OpenDefaultAppsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var launched = await Launcher.LaunchUriAsync(new Uri("ms-settings:defaultapps?registeredAppUser=FluentMPV"));
            if (!launched)
            {
                await Launcher.LaunchUriAsync(new Uri("ms-settings:defaultapps"));
            }
        }
        catch
        {
            await Launcher.LaunchUriAsync(new Uri("ms-settings:defaultapps"));
        }
    }

    private void ScreenshotButton_Click(object sender, RoutedEventArgs e) => TakeScreenshotAndNotify();

    private void TakeScreenshotAndNotify()
    {
        var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        var folder = Path.Combine(pictures, "FluentMPV");
        var file = Path.Combine(folder, $"shot_{DateTime.Now:yyyyMMdd_HHmmss}.png");
        _engine.TakeScreenshot(file);
        ShowOsd("\uE722", "截图已保存至 Pictures\\FluentMPV");
    }

    private void PlaylistListView_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PlaylistEntry entry)
        {
            var idx = _playlist.IndexOf(entry);
            if (idx >= 0)
            {
                PlayPlaylistIndex(idx);
            }
        }
    }

    private void ClearPlaylistButton_Click(object sender, RoutedEventArgs e)
    {
        _playlist.Clear();
        _currentPlaylistIndex = -1;
        UpdatePlaylistSummary();
    }

    private void UpdateAudioModeOverlay()
    {
        var info = _engine.QueryAudioMetadata(_currentMediaPath);
        if (info.IsAudioOnly)
        {
            AudioTitleText.Text = info.Title;
            AudioArtistText.Text = string.IsNullOrWhiteSpace(info.Album)
                ? info.Artist
                : $"{info.Artist} · {info.Album}";
            AudioFormatText.Text = string.IsNullOrWhiteSpace(info.FormatInfo) ? "Audio" : info.FormatInfo;
            AudioModeOverlay.Visibility = Visibility.Visible;
        }
        else
        {
            AudioModeOverlay.Visibility = Visibility.Collapsed;
        }
    }

    private void SecondarySubtitleCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingTrackCombos) return;
        if (SecondarySubtitleCombo.SelectedItem is TrackItem track)
        {
            _engine.SetSecondarySubtitleTrack(track.Id);
            ShowOsd("\uED1E", track.Id == 0 ? "双语次字幕：关" : $"次字幕：{track.DisplayName}");
        }
    }

    private void SubStyleSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_isConstructed || _isUpdatingSettingsUi || !_engine.IsInitialized || SubSizeSlider == null || SubMarginSlider == null) return;
        _settingsStore.Current.SubtitleFontSize = SubSizeSlider.Value;
        _settingsStore.Current.SubtitleMarginY = (int)Math.Round(SubMarginSlider.Value);
        ApplyAndSaveSubtitleStyle();
    }

    private void SubColorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isConstructed || _isUpdatingSettingsUi || !_engine.IsInitialized) return;
        if (SubColorCombo.SelectedItem is ComboBoxItem item && item.Tag is string colorHex)
        {
            _settingsStore.Current.SubtitleColor = colorHex;
            ApplyAndSaveSubtitleStyle();
            ShowOsd("\uED1E", $"{item.Content}");
        }
    }

    private void ApplyAndSaveSubtitleStyle()
    {
        var s = _settingsStore.Current;
        _engine.ApplySubtitleStyle(s.SubtitleFontFamily, s.SubtitleFontSize, s.SubtitleColor, s.SubtitleMarginY, s.SecondarySubtitleScale);
        _engine.SetSubtitlePillBackdrop(string.Equals(s.SubtitleAppearance, "pill", StringComparison.OrdinalIgnoreCase));
        _settingsStore.Save();
    }

    private void CtxShader_Click(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleMenuFlyoutItem item && item.Tag is string profile)
        {
            ApplyGlslShader(profile);
        }
    }

    private void ShaderCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isConstructed || _isUpdatingVideoControls || !_engine.IsInitialized) return;
        if (ShaderCombo.SelectedItem is ComboBoxItem item && item.Tag is string profile)
        {
            ApplyGlslShader(profile);
        }
    }

    private void ApplyGlslShader(string profile)
    {
        _engine.ApplyGlslShaderProfile(profile);
        _settingsStore.Current.ShaderProfile = profile;
        _settingsStore.Save();

        _isUpdatingVideoControls = true;
        try
        {
            ShaderCombo.SelectedIndex = profile switch
            {
                ShaderManager.ProfileAnimeLineArt => 1,
                ShaderManager.ProfileCinemaCas => 2,
                ShaderManager.ProfileClarityBoost => 3,
                _ => 0
            };
        }
        finally
        {
            _isUpdatingVideoControls = false;
        }

        ShowOsd("\uE945", $"着色器：{ShaderManager.GetDisplayName(profile)}");
    }

    // =========================================================================
    // Settings, LGPL Attribution Modal (§6.3) & Persistence
    // =========================================================================
    private void SyncUiFromSettings()
    {
        var s = _settingsStore.Current;
        _isUpdatingSettingsUi = true;
        _isUpdatingVideoControls = true;
        try
        {
            SetAutoResumeToggle.IsOn = s.AutoResumePlayback;
            SetAutoFolderToggle.IsOn = s.AutoFolderPlaylist;
            SetSingleInstanceToggle.IsOn = s.SingleInstanceMode;
            SetThumbnailsToggle.IsOn = s.SeekbarThumbnailsEnabled;
            SetSubPluginCommandBox.Text = s.SubtitlePluginCommandTemplate ?? string.Empty;

            SubSizeSlider.Value = s.SubtitleFontSize;
            SubMarginSlider.Value = s.SubtitleMarginY;
            _subMarginCurrent = s.SubtitleMarginY;
            _subMarginTo = s.SubtitleMarginY;

            SubColorCombo.SelectedIndex = s.SubtitleColor switch
            {
                "#FFFFE066" => 1,
                "#FF7DD3FC" => 2,
                _ => 0
            };

            for (int i = 0; i < SetSubFontCombo.Items.Count; i++)
            {
                if (SetSubFontCombo.Items[i] is ComboBoxItem ci &&
                    string.Equals(ci.Tag?.ToString(), s.SubtitleFontFamily, StringComparison.OrdinalIgnoreCase))
                {
                    SetSubFontCombo.SelectedIndex = i;
                    break;
                }
            }

            DecodeModeCombo.SelectedIndex = s.DecodeMode switch { "hw" => 1, "sw" => 2, _ => 0 };
            PresetCombo.SelectedIndex = s.VisualPreset switch
            {
                "original" => 1,
                "cinema" or "cinema-hdr" => 2,
                "vivid" => 3,
                "noir" => 4,
                _ => 0
            };
            ShaderCombo.SelectedIndex = s.ShaderProfile switch
            {
                ShaderManager.ProfileAnimeLineArt => 1,
                ShaderManager.ProfileCinemaCas => 2,
                ShaderManager.ProfileClarityBoost => 3,
                _ => 0
            };

            bool pillSub = string.Equals(s.SubtitleAppearance, "pill", StringComparison.OrdinalIgnoreCase);
            UpdateOptionPillHighlight(SubStyleCleanBtn, !pillSub);
            UpdateOptionPillHighlight(SubStylePillBtn, pillSub);

            UpdateOptionPillHighlight(SubModeDualBtn, _activeSubtitleMode == "dual");
            UpdateOptionPillHighlight(SubModeZhBtn, _activeSubtitleMode == "zh");
            UpdateOptionPillHighlight(SubModeEnBtn, _activeSubtitleMode == "en");
            UpdateOptionPillHighlight(SubModeOffBtn, _activeSubtitleMode == "off");

            UpdateOptionPillHighlight(PopFilterOriginal, s.VisualPreset is "original" or "balanced");
            UpdateOptionPillHighlight(PopFilterCinema, s.VisualPreset is "cinema" or "cinema-hdr");
            UpdateOptionPillHighlight(PopFilterVivid, s.VisualPreset == "vivid");
            UpdateOptionPillHighlight(PopFilterNoir, s.VisualPreset == "noir");

            UpdateOptionPillHighlight(PopAspect169, !_isWidescreen239);
            UpdateOptionPillHighlight(PopAspect239, _isWidescreen239);

            SetThemeModeCombo.SelectedIndex = s.ThemeMode switch
            {
                "dark" => 1,
                "light" => 2,
                _ => 0
            };
            SetCustomAccentBox.Text = s.AccentColor;

            SyncSpeedPills(1.0);
            SyncPinControlsPill();
        }
        finally
        {
            _isUpdatingSettingsUi = false;
            _isUpdatingVideoControls = false;
        }
    }

    private void SettingsThemeMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_isConstructed || _isUpdatingSettingsUi) return;
        if (SetThemeModeCombo.SelectedItem is ComboBoxItem item && item.Tag is string mode)
        {
            ApplyThemeMode(mode, save: true);
        }
    }

    private void ApplyThemeMode(string mode, bool save)
    {
        RootGrid.RequestedTheme = mode switch
        {
            "dark" => ElementTheme.Dark,
            "light" => ElementTheme.Light,
            _ => ElementTheme.Default
        };

        if (save)
        {
            _settingsStore.Current.ThemeMode = mode;
            _settingsStore.Save();
            if (_isWelcomeTargetVisible && WelcomeOverlay.Visibility == Visibility.Visible)
            {
                AnimateElementOpacity(WelcomeOverlay, 0.84f, 1.0f, 220);
            }
        }

        UpdateTitleBarThemeColors();
        ApplyOverlayThemeHarmony();
    }

    private void ApplyOverlayThemeHarmony()
    {
        // Cinema Dimming: over a playing video, top chrome and modal overlays always use
        // Dark frosted Acrylic so they blend seamlessly into the cinema frame even in Day mode.
        // On the Welcome screen, the entire UI (titlebar, hero, glass shelf, modals) follows ThemeMode.
        bool isCinemaMode = !_isWelcomeTargetVisible && _engine.HasMedia;
        var target = isCinemaMode ? ElementTheme.Dark : RootGrid.RequestedTheme;

        TopChrome.RequestedTheme = target;
        SettingsOverlay.RequestedTheme = target;
        AboutOverlay.RequestedTheme = target;
        LicensesOverlay.RequestedTheme = target;
        NetworkLibraryOverlay.RequestedTheme = target;
    }

    private void UpdateTitleBarThemeColors()
    {
        bool isLightWelcome = _isWelcomeTargetVisible && RootGrid.ActualTheme == ElementTheme.Light;

        TopChromeVignette.Visibility = isLightWelcome ? Visibility.Collapsed : Visibility.Visible;

        if (isLightWelcome)
        {
            HeroLeftVignette.Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(1, 0),
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(216, 244, 246, 250), Offset = 0.0 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(148, 244, 246, 250), Offset = 0.42 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(44, 244, 246, 250), Offset = 0.80 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(20, 244, 246, 250), Offset = 1.0 }
                }
            };
            HeroBottomFade.Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(196, 244, 246, 250), Offset = 0.0 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(82, 244, 246, 250), Offset = 0.42 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(44, 244, 246, 250), Offset = 1.0 }
                }
            };
        }
        else
        {
            HeroLeftVignette.Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(1, 0),
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(120, 8, 10, 15), Offset = 0.0 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(54, 8, 10, 15), Offset = 0.38 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(0, 8, 10, 15), Offset = 0.72 }
                }
            };
            HeroBottomFade.Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(40, 8, 10, 15), Offset = 0.0 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(10, 8, 10, 15), Offset = 0.45 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(36, 8, 10, 15), Offset = 1.0 }
                }
            };
        }

        if (_appWindow != null && AppWindowTitleBar.IsCustomizationSupported())
        {
            var tb = _appWindow.TitleBar;
            if (isLightWelcome)
            {
                tb.ButtonForegroundColor = Windows.UI.Color.FromArgb(224, 20, 22, 26);
                tb.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(24, 0, 0, 0);
            }
            else
            {
                tb.ButtonForegroundColor = Windows.UI.Color.FromArgb(236, 255, 255, 255);
                tb.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(36, 255, 255, 255);
            }
        }
    }

    private void AccentPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string hex)
        {
            SetCustomAccentBox.Text = hex;
            ApplyAccentColor(hex, save: true);
            ShowOsd("\uE790", $"强调色已更新为 {hex}");
        }
    }

    private void ApplyCustomAccent_Click(object sender, RoutedEventArgs e)
    {
        var raw = (SetCustomAccentBox.Text ?? string.Empty).Trim();
        if (!raw.StartsWith('#')) raw = "#" + raw;
        if (TryParseHexColor(raw, out _))
        {
            ApplyAccentColor(raw, save: true);
            ShowOsd("\uE790", $"强调色已更新为 {raw.ToUpperInvariant()}");
        }
        else
        {
            ShowOsd("\uE783", "请输入有效色值，例如 #FFB547");
        }
    }

    private void ApplyAccentColor(string hex, bool save)
    {
        if (!TryParseHexColor(hex, out var color)) return;

        // Luminance check for crisp readable foreground text on accent buttons
        double lum = (0.299 * color.R + 0.587 * color.G + 0.114 * color.B) / 255.0;
        var fgColor = lum > 0.58
            ? Windows.UI.Color.FromArgb(255, 20, 16, 10)
            : Windows.UI.Color.FromArgb(255, 255, 255, 255);

        if (Application.Current.Resources["FmAccentBrush"] is SolidColorBrush accentBrush)
        {
            accentBrush.Color = color;
        }
        if (Application.Current.Resources["FmAccentForegroundBrush"] is SolidColorBrush fgBrush)
        {
            fgBrush.Color = fgColor;
        }

        if (save)
        {
            _settingsStore.Current.AccentColor = $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";
            _settingsStore.Save();
        }
    }

    private static bool TryParseHexColor(string? hex, out Windows.UI.Color color)
    {
        color = Windows.UI.Color.FromArgb(255, 255, 181, 71);
        if (string.IsNullOrWhiteSpace(hex)) return false;
        var s = hex.Trim().TrimStart('#');
        if (s.Length == 6 &&
            byte.TryParse(s[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r) &&
            byte.TryParse(s[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g) &&
            byte.TryParse(s[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
        {
            color = Windows.UI.Color.FromArgb(255, r, g, b);
            return true;
        }
        if (s.Length == 8 &&
            byte.TryParse(s[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte a) &&
            byte.TryParse(s[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r2) &&
            byte.TryParse(s[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g2) &&
            byte.TryParse(s[6..8], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b2))
        {
            color = Windows.UI.Color.FromArgb(a, r2, g2, b2);
            return true;
        }
        return false;
    }

    private void OpenAboutButton_Click(object sender, RoutedEventArgs e)
    {
        CloseActivePopover();
        ApplyOverlayThemeHarmony();
        SettingsOverlay.Visibility = Visibility.Collapsed;
        AboutOverlay.Visibility = Visibility.Visible;
        ShowChrome(keepVisible: true);
    }

    private void CloseAboutButton_Click(object sender, RoutedEventArgs e) => CloseAboutOverlay();

    private void CloseAboutOverlay()
    {
        AboutOverlay.Visibility = Visibility.Collapsed;
        SyncOverlayLockWithController();
        ResetAutoHideTimer();
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        CloseActivePopover();
        ToggleSettingsOverlay();
    }

    private void CloseSettingsButton_Click(object sender, RoutedEventArgs e) => CloseSettingsOverlay();

    private void ToggleSettingsOverlay()
    {
        if (SettingsOverlay.Visibility == Visibility.Visible)
        {
            CloseSettingsOverlay();
        }
        else
        {
            ApplyOverlayThemeHarmony();
            SyncUiFromSettings();
            SettingsOverlay.Visibility = Visibility.Visible;
            ShowChrome(keepVisible: true);
        }
    }

    private void CloseSettingsOverlay()
    {
        SettingsOverlay.Visibility = Visibility.Collapsed;
        SyncOverlayLockWithController();
        ResetAutoHideTimer();
    }

    private void OpenLicensesButton_Click(object sender, RoutedEventArgs e)
    {
        CloseActivePopover();
        ApplyOverlayThemeHarmony();
        LgplNoticeTextBlock.Text = StoreSandboxAccess.GetLgplOpenSourceNoticeText();
        LicensesOverlay.Visibility = Visibility.Visible;
        ShowChrome(keepVisible: true);
    }

    private void CloseLicensesButton_Click(object sender, RoutedEventArgs e) => CloseLicensesOverlay();

    private void CloseLicensesOverlay()
    {
        LicensesOverlay.Visibility = Visibility.Collapsed;
        SyncOverlayLockWithController();
        ResetAutoHideTimer();
    }

    private void SettingsToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!_isConstructed || _isUpdatingSettingsUi || SetAutoResumeToggle == null || SetAutoFolderToggle == null ||
            SetSingleInstanceToggle == null || SetThumbnailsToggle == null)
        {
            return;
        }
        _settingsStore.Current.AutoResumePlayback = SetAutoResumeToggle.IsOn;
        _settingsStore.Current.AutoFolderPlaylist = SetAutoFolderToggle.IsOn;
        _settingsStore.Current.SingleInstanceMode = SetSingleInstanceToggle.IsOn;
        _settingsStore.Current.SeekbarThumbnailsEnabled = SetThumbnailsToggle.IsOn;
        _settingsStore.Save();
    }

    private void SettingsSubFont_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingSettingsUi) return;
        if (SetSubFontCombo.SelectedItem is ComboBoxItem item && item.Tag is string font)
        {
            _settingsStore.Current.SubtitleFontFamily = font;
            ApplyAndSaveSubtitleStyle();
        }
    }

    private void ResetSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        _settingsStore.ResetToDefaults();
        SyncUiFromSettings();
        ApplyThemeMode(_settingsStore.Current.ThemeMode, save: false);
        ApplyAccentColor(_settingsStore.Current.AccentColor, save: false);
        _engine.ApplyPersistedSettings(_settingsStore.Current);
        UpdateAmbientGlowState();
        ShowOsd("\uE777", "已恢复默认设置");
    }

    private void SettingsSubPlugin_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isUpdatingSettingsUi || SetSubPluginCommandBox == null) return;
        _settingsStore.Current.SubtitlePluginCommandTemplate = SetSubPluginCommandBox.Text.Trim();
        _settingsStore.Save();
    }

    private async void CheckUpdatesButton_Click(object sender, RoutedEventArgs e)
    {
        if (StoreSandboxAccess.IsPackagedApp) return;

        CheckUpdatesBtn.IsEnabled = false;
        OpenReleasePageBtn.Visibility = Visibility.Collapsed;
        UpdateStatusText.Visibility = Visibility.Visible;
        UpdateStatusText.Text = "正在检查 GitHub Releases...";
        try
        {
            var result = await UpdateCheckerService.CheckLatestAsync();
            UpdateStatusText.Text = result.Message;
            if (result.Success && result.UpdateAvailable)
            {
                _latestReleaseDownloadUrl = result.ReleaseUrl;
                OpenReleasePageBtn.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            CheckUpdatesBtn.IsEnabled = true;
        }
    }

    private async void OpenReleasePageButton_Click(object sender, RoutedEventArgs e)
    {
        var url = string.IsNullOrWhiteSpace(_latestReleaseDownloadUrl)
            ? "https://github.com/dyucode/FluentMPV/releases"
            : _latestReleaseDownloadUrl;
        await Launcher.LaunchUriAsync(new Uri(url));
    }

    private async void RunSubtitlePluginButton_Click(object sender, RoutedEventArgs e)
    {
        if (StoreSandboxAccess.IsPackagedApp) return;

        if (!_engine.HasMedia || string.IsNullOrWhiteSpace(_currentMediaPath))
        {
            ShowOsd("\uED1E", "请先打开本地视频");
            return;
        }

        var template = _settingsStore.Current.SubtitlePluginCommandTemplate;
        if (string.IsNullOrWhiteSpace(template))
        {
            ToggleSettingsOverlay();
            ShowOsd("\uE713", "请在设置中配置字幕生成 CLI");
            return;
        }

        RunSubtitlePluginBtn.IsEnabled = false;
        ShowOsd("\uE945", "正在生成外挂字幕...");
        try
        {
            var res = await SubtitlePluginService.RunGeneratorAsync(template, _currentMediaPath);
            if (res.Success && !string.IsNullOrEmpty(res.SubtitleFilePath))
            {
                _engine.AddExternalSubtitle(res.SubtitleFilePath);
                ShowOsd("\uED1E", res.Message);
            }
            else
            {
                ShowOsd("\uE783", res.Message);
            }
        }
        finally
        {
            RunSubtitlePluginBtn.IsEnabled = true;
        }
    }

    // =========================================================================
    // Direct NAS / Emby / Jellyfin / WebDAV Browser
    // =========================================================================
    private void OpenNetworkLibraryButton_Click(object sender, RoutedEventArgs e) => ToggleNetworkLibraryOverlay();
    private void CloseNetworkLibraryButton_Click(object sender, RoutedEventArgs e) => CloseNetworkLibraryOverlay();

    private void ToggleNetworkLibraryOverlay()
    {
        if (NetworkLibraryOverlay.Visibility == Visibility.Visible)
        {
            CloseNetworkLibraryOverlay();
            return;
        }

        CloseActivePopover();
        ApplyOverlayThemeHarmony();
        RefreshServerListUi();
        NetworkLibraryOverlay.Visibility = Visibility.Visible;
        ShowChrome(keepVisible: true);
    }

    private void CloseNetworkLibraryOverlay()
    {
        NetworkLibraryOverlay.Visibility = Visibility.Collapsed;
        SyncOverlayLockWithController();
        ResetAutoHideTimer();
    }

    private void RefreshServerListUi()
    {
        ServerListView.ItemsSource = _serverStore.GetAll();
    }

    private async void AddServerButton_Click(object sender, RoutedEventArgs e)
    {
        var endpoint = NewServerEndpointBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            RemoteStatusText.Text = "请输入 WebDAV URL、Emby/Jellyfin 地址或 SMB 共享路径（如 \\\\NAS\\Movies）。";
            return;
        }

        var tag = (NewServerTypeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "webdav";
        var type = tag switch
        {
            "emby" => NetworkServerType.EmbyJellyfin,
            "smb" => NetworkServerType.SmbShare,
            _ => NetworkServerType.WebDav
        };

        var profile = new NetworkServerProfile
        {
            Name = string.IsNullOrWhiteSpace(NewServerNameBox.Text) ? endpoint : NewServerNameBox.Text.Trim(),
            Type = type,
            Endpoint = endpoint,
            Username = NewServerUserBox.Text?.Trim() ?? string.Empty,
            Secret = NewServerSecretBox.Password ?? string.Empty
        };

        _serverStore.AddOrUpdate(profile);
        RefreshServerListUi();
        NewServerNameBox.Text = string.Empty;
        NewServerEndpointBox.Text = string.Empty;
        NewServerUserBox.Text = string.Empty;
        NewServerSecretBox.Password = string.Empty;

        await ConnectAndBrowseServerAsync(profile, null, profile.Name, resetStack: true);
    }

    private void DeleteServerButton_Click(object sender, RoutedEventArgs e)
    {
        if (ServerListView.SelectedItem is NetworkServerProfile selected)
        {
            _serverStore.Remove(selected.Id);
            RefreshServerListUi();
            if (_activeRemoteServer?.Id == selected.Id)
            {
                _activeRemoteServer = null;
                RemoteItemsListView.ItemsSource = null;
                RemotePathText.Text = "服务器已移除。";
            }
        }
    }

    private async void ServerListView_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is NetworkServerProfile profile)
        {
            await ConnectAndBrowseServerAsync(profile, null, profile.Name, resetStack: true);
        }
    }

    private async void RemoteItemsListView_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not RemoteMediaItem item || _activeRemoteServer == null) return;

        if (item.IsFolder)
        {
            await ConnectAndBrowseServerAsync(_activeRemoteServer, item.PathOrId, item.Name, resetStack: false);
        }
        else if (!string.IsNullOrWhiteSpace(item.PlayableUrl))
        {
            CloseNetworkLibraryOverlay();
            OpenPaths(new[] { item.PlayableUrl });
            ShowOsd("\uE8CE", $"正在直连播放：{item.Name}");
        }
    }

    private async void RemoteBackButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeRemoteServer == null || _remoteNavStack.Count <= 1) return;
        _remoteNavStack.Pop();
        var prev = _remoteNavStack.Pop();
        await ConnectAndBrowseServerAsync(_activeRemoteServer, prev.Key, prev.Label, resetStack: false);
    }

    private async Task ConnectAndBrowseServerAsync(NetworkServerProfile server, string? pathOrParentId, string label, bool resetStack)
    {
        _activeRemoteServer = server;
        if (resetStack)
        {
            _remoteNavStack.Clear();
        }
        _remoteNavStack.Push((pathOrParentId, label));
        RemoteBackBtn.IsEnabled = _remoteNavStack.Count > 1;
        RemotePathText.Text = $"{server.Name} / {label}";
        RemoteStatusText.Text = string.Empty;
        RemoteLoadingRing.Visibility = Visibility.Visible;
        RemoteLoadingRing.IsActive = true;

        try
        {
            var items = await _networkLibrary.BrowseAsync(server, pathOrParentId);
            RemoteItemsListView.ItemsSource = items;
            if (items.Count == 0)
            {
                RemoteStatusText.Text = "当前目录为空或无受支持的媒体文件。";
            }
        }
        catch (Exception ex)
        {
            RemoteItemsListView.ItemsSource = null;
            RemoteStatusText.Text = $"连接失败: {ex.Message}";
            AppLogger.Error($"NetworkLibrary browse failed ({server.Type})", ex);
        }
        finally
        {
            RemoteLoadingRing.IsActive = false;
            RemoteLoadingRing.Visibility = Visibility.Collapsed;
        }
    }

    // =========================================================================
    // Hidden Debug Mode & Automated End-to-End Stress Harness
    // =========================================================================
    private void WelcomeBrandImage_Tapped(object sender, TappedRoutedEventArgs e)
    {
        long now = Environment.TickCount64;
        if (now - _lastBrandLogoTapTickMs > 2500)
        {
            _brandLogoTapCount = 0;
        }
        _lastBrandLogoTapTickMs = now;
        _brandLogoTapCount++;

        if (_brandLogoTapCount >= 5)
        {
            _brandLogoTapCount = 0;
            SetHiddenDebugMode(!CrashDiagnostics.IsDebugModeEnabled);
        }
    }

    private void SetHiddenDebugMode(bool enabled, bool announce = true)
    {
        CrashDiagnostics.IsDebugModeEnabled = enabled;
        DebugDiagnosticsOverlay.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        _engine.SetLogVerbosity(enabled ? "info" : "warn");

        if (enabled)
        {
            CrashDiagnostics.RecordBreadcrumb("DIAG", "INFO", "Hidden Debug Mode ENABLED.");
            RefreshDebugOverlay();
            _debugTimer.Start();
            if (announce) ShowOsd("\uEBE8", "Debug 诊断面板已开启 (Ctrl+Shift+D)");
        }
        else
        {
            _debugTimer.Stop();
            CrashDiagnostics.RecordBreadcrumb("DIAG", "INFO", "Hidden Debug Mode DISABLED.");
            if (announce) ShowOsd("\uEBE8", "Debug 诊断面板已关闭");
        }
    }

    private void RefreshDebugOverlay()
    {
        if (!CrashDiagnostics.IsDebugModeEnabled)
        {
            _debugTimer.Stop();
            return;
        }

        var entries = CrashDiagnostics.GetRecentEntries(40);
        int crashCount = CrashDiagnostics.CountStoredCrashReports();
        DebugSummaryText.Text = $"Black-Box Active · Errors: {AppLogger.ErrorCount} · Crash Reports: {crashCount} · Entries: {entries.Count}";
        DebugLogText.Text = entries.Count == 0
            ? "(No diagnostic breadcrumbs recorded yet)"
            : string.Join(Environment.NewLine, entries.Select(x => x.FormatLine()));
    }

    private void CloseDebugOverlay_Click(object sender, RoutedEventArgs e) => SetHiddenDebugMode(false);

    private void ClearDebugBuffer_Click(object sender, RoutedEventArgs e)
    {
        CrashDiagnostics.ClearEntries();
        RefreshDebugOverlay();
    }

    private void ExportDebugBundle_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var stats = _engine.GetStatsSnapshot(0, System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 / (1024.0 * 1024.0));
            var liveState = $"File={stats.FileName}\nDecoder={stats.DecoderDisplayText} (Mode={stats.ConfiguredDecodeMode})\nResolution={stats.ResolutionAndFpsText}\nCodec={stats.VideoCodecLine}\nDropped={stats.DroppedAndSyncLine}\nFramesRendered={VideoView.TotalFramesRendered}";
            var zipPath = CrashDiagnostics.ExportDiagnosticBundle(liveState);
            RefreshDebugOverlay();
            ShowOsd("\uE74E", $"已导出: {Path.GetFileName(zipPath)}");
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{zipPath}\"");
        }
        catch (Exception ex)
        {
            AppLogger.Error("ExportDebugBundle_Click failed", ex);
            ShowOsd("\uE783", "导出诊断包失败");
        }
    }

    private void OpenDiagnosticsFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(CrashDiagnostics.DiagnosticsDirectory);
            System.Diagnostics.Process.Start("explorer.exe", CrashDiagnostics.DiagnosticsDirectory);
        }
        catch (Exception ex)
        {
            AppLogger.Error("OpenDiagnosticsFolder_Click failed", ex);
        }
    }

    /// <summary>
    /// Built-in end-to-end GUI + GPU + LUMEN feature stress harness triggered via `--stress-test <folder>`.
    /// Exercises 4-quadrant ambient sampling, segmented chapters, 4 LUMEN color presets, 2.39:1 letterbox animation,
    /// 4-mode subtitle switching, Smart Subtitle Lift, Popovers, 288px Drawer, CompactOverlay PiP, and Fullscreen.
    /// </summary>
    private async Task RunAutomatedStressTestAsync(string mediaDir)
    {
        var reportPath = Path.Combine(Path.GetTempPath(), "fluentmpv-stress-report.txt");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int initialErrors = AppLogger.ErrorCount;
        double startRamMB = System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 / (1024.0 * 1024.0);
        int fullscreenToggles = 0;
        int presetSwitches = 0;
        int decodeSwitches = 0;
        int seekOps = 0;
        int videoSwitches = 0;

        try
        {
            var clips = Directory.Exists(mediaDir)
                ? Directory.EnumerateFiles(mediaDir)
                    .Where(f => MediaExtensions.Contains(Path.GetExtension(f)))
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                    .ToList()
                : new List<string>();

            if (clips.Count == 0)
            {
                clips.Add("av://lavfi:testsrc2=size=1920x1080:rate=60:duration=20");
            }

            await Task.Delay(500);
            ToggleStatsForNerds(forceVisible: true);

            for (int c = 0; c < clips.Count; c++)
            {
                OpenPaths(new[] { clips[c] });
                videoSwitches++;
                await Task.Delay(700);

                // Exercise the playback info panel live refresh (graphs + codec telemetry)
                RefreshStatsForNerds();
                await Task.Delay(120);

                // Exercise Fullscreen <-> Windowed transitions
                for (int f = 0; f < 4; f++)
                {
                    ToggleFullscreen();
                    fullscreenToggles++;
                    await Task.Delay(200);
                }
                if (_isFullscreen)
                {
                    ToggleFullscreen();
                    fullscreenToggles++;
                    await Task.Delay(180);
                }

                // Exercise all 4 LUMEN HDR/Color presets
                foreach (var preset in new[] { "original", "cinema", "vivid", "noir", "original" })
                {
                    ApplyLumenColorPreset(preset, notify: true);
                    presetSwitches++;
                    await Task.Delay(120);
                }

                // Exercise 2.39:1 Widescreen Cinema Letterbox animation
                SetWidescreen239Mode(true, notify: true);
                await Task.Delay(240);
                SetWidescreen239Mode(false, notify: true);
                await Task.Delay(180);

                // Exercise 4-mode Subtitle switching & appearance
                foreach (var subMode in SubtitleModeCycle)
                {
                    ApplySubtitleLanguageMode(subMode, notify: true);
                    await Task.Delay(80);
                }
                ApplySubtitleAppearance("pill", notify: false);
                ApplySubtitleAppearance("clean", notify: false);

                // Exercise GPU <-> CPU Decoder toggle
                ApplyDecodeMode(HardwareDecodeMode.ForceSoftware);
                decodeSwitches++;
                await Task.Delay(220);
                ApplyDecodeMode(HardwareDecodeMode.ForceHardware);
                decodeSwitches++;
                await Task.Delay(220);
                ApplyDecodeMode(HardwareDecodeMode.Auto);
                decodeSwitches++;
                await Task.Delay(160);

                // Rapid seeks & Smart Subtitle Lift hide/show
                for (int s = 0; s < 5; s++)
                {
                    PerformRelativeSeek(s % 2 == 0 ? 2.5 : -1.5);
                    seekOps++;
                    await Task.Delay(85);
                }
            }

            // Exercise Popovers, Drawer, ForcedHidden (H), CompactOverlay PiP & LGPL modal
            TogglePopover(SubPopover);
            await Task.Delay(140);
            TogglePopover(SettingsPopover);
            await Task.Delay(140);
            CloseActivePopover();

            ToggleDrawer(0);
            await Task.Delay(160);
            SwitchDrawerTab(1);
            await Task.Delay(100);
            SwitchDrawerTab(2);
            await Task.Delay(100);
            CloseSideDrawer();

            ToggleForcedHiddenMode();
            await Task.Delay(180);
            ToggleForcedHiddenMode();
            await Task.Delay(180);

            TogglePipMode();
            await Task.Delay(280);
            TogglePipMode();
            await Task.Delay(260);

            OpenLicensesButton_Click(this, new RoutedEventArgs());
            await Task.Delay(120);
            CloseLicensesOverlay();

            _engine.TogglePause();
            await Task.Delay(180);
            _engine.TogglePause();
            await Task.Delay(240);
            ToggleStatsForNerds(forceVisible: false);

            sw.Stop();
            double endRamMB = System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 / (1024.0 * 1024.0);
            int newErrors = AppLogger.ErrorCount - initialErrors;
            long frames = VideoView.TotalFramesRendered;
            bool passed = newErrors == 0 && frames >= 20 && string.IsNullOrEmpty(VideoView.InitializationError);

            var summary = string.Join(Environment.NewLine, new[]
            {
                $"STATUS={(passed ? "PASS" : "FAIL")}",
                $"ElapsedSec={sw.Elapsed.TotalSeconds:F2}",
                $"VideoSwitches={videoSwitches}",
                $"FullscreenToggles={fullscreenToggles}",
                $"VisualPresetSwitches={presetSwitches}",
                $"DecodeModeSwitches={decodeSwitches}",
                $"SeekOperations={seekOps}",
                $"ChaptersDetected={_chapters.Count}",
                $"TotalFramesRendered={frames}",
                $"StartRamMB={startRamMB:F1}",
                $"EndRamMB={endRamMB:F1}",
                $"ErrorCount={newErrors}",
                $"InitError={VideoView.InitializationError ?? "None"}",
                $"RecentErrors={string.Join(" | ", AppLogger.RecentErrors)}"
            });
            File.WriteAllText(reportPath, summary);
            AppLogger.Info($"Automated stress test finished: {(passed ? "PASS" : "FAIL")} (frames={frames}, errors={newErrors}, elapsed={sw.Elapsed.TotalSeconds:F1}s)");

            Close();
            Environment.Exit(passed ? 0 : 1);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Automated stress test threw fatal exception", ex);
            File.WriteAllText(reportPath, $"STATUS=FAIL\nFATAL={ex}");
            Environment.Exit(2);
        }
    }

    private static string FormatTime(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0)
        {
            return "00:00";
        }

        var ts = TimeSpan.FromSeconds(seconds);
        return ts.TotalHours >= 1
            ? ts.ToString(@"h\:mm\:ss")
            : ts.ToString(@"mm\:ss");
    }
}
