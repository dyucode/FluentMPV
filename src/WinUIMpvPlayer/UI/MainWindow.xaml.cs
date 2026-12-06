using System.Collections.ObjectModel;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Media;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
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

    private readonly MpvPlayerEngine _engine = new();
    private readonly WatchHistoryStore _history = new();
    private readonly PlaybackSeekController _seekController = new();
    private readonly OscVisibilityController _oscController = new();
    private readonly ObservableCollection<PlaylistEntry> _playlist = new();
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _autoHideTimer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _cursorWakeTimer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _statsTimer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _debugTimer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _osdTimer;

    private AppWindow? _appWindow;
    private nint _hwnd;
    private SystemMediaTransportControls? _smtc;
    private bool _isStatsForNerdsVisible;
    private int _brandLogoTapCount;
    private long _lastBrandLogoTapTickMs;
    private TimeSpan _lastCpuTime;
    private DateTimeOffset _lastCpuSampleUtc = DateTimeOffset.MinValue;
    private IReadOnlyList<TrackItem> _cachedAudioTracks = Array.Empty<TrackItem>();
    private IReadOnlyList<TrackItem> _cachedSubTracks = Array.Empty<TrackItem>();
    private int _currentPlaylistIndex = -1;
    private string? _currentMediaPath;
    private double? _pendingResumeSeconds;
    private DateTimeOffset _lastHistorySaveUtc = DateTimeOffset.MinValue;
    private int _rotationDegrees;
    private int _lastDisplayedPosSec = -1;
    private int _lastDisplayedDurSec = -1;
    private int _folderScanGeneration;
    private bool _isUpdatingSeekSlider;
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

        ConfigureWindowChrome();

        _autoHideTimer = DispatcherQueue.CreateTimer();
        _autoHideTimer.Interval = TimeSpan.FromSeconds(2.4);
        _autoHideTimer.IsRepeating = false;
        _autoHideTimer.Tick += (_, _) => HideChromeIfIdle();

        // Lightweight 120ms Win32 cursor wake fallback (only active while OSC is hidden during playback)
        // Guarantees the floating OSC ALWAYS comes back on mouse movement even if SwapChainPanel swallows PointerMoved.
        _cursorWakeTimer = DispatcherQueue.CreateTimer();
        _cursorWakeTimer.Interval = TimeSpan.FromMilliseconds(120);
        _cursorWakeTimer.IsRepeating = true;
        _cursorWakeTimer.Tick += (_, _) => PollCursorForOscWake();

        // Stats for Nerds live telemetry timer (only runs while overlay is visible -> 0% overhead when closed)
        _statsTimer = DispatcherQueue.CreateTimer();
        _statsTimer.Interval = TimeSpan.FromMilliseconds(500);
        _statsTimer.IsRepeating = true;
        _statsTimer.Tick += (_, _) => RefreshStatsForNerds();

        // Hidden Debug Console refresh timer (only runs while Hidden Debug Mode HUD is visible)
        _debugTimer = DispatcherQueue.CreateTimer();
        _debugTimer.Interval = TimeSpan.FromMilliseconds(400);
        _debugTimer.IsRepeating = true;
        _debugTimer.Tick += (_, _) => RefreshDebugOverlay();

        _osdTimer = DispatcherQueue.CreateTimer();
        _osdTimer.Interval = TimeSpan.FromSeconds(1.25);
        _osdTimer.IsRepeating = false;
        _osdTimer.Tick += (_, _) => OsdFeedbackPill.Opacity = 0;

        PlaylistListView.ItemsSource = _playlist;

        // Track SeekSlider pointer press/release for smooth scrubbing
        SeekSlider.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => _seekController.BeginDrag()), true);
        SeekSlider.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => FinishSeekDrag()), true);
        // Catch even handled pointer moves anywhere in the window so OSC reliably wakes up
        RootGrid.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(RootGrid_PointerMoved), true);

        InitializeEngine();
        Activated += MainWindow_Activated;
        Closed += MainWindow_Closed;
        RootGrid.Loaded += MainWindow_Loaded;
    }

    private void ConfigureWindowChrome()
    {
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        // Apply Windows 11 Mica backdrop on empty state
        try
        {
            SystemBackdrop = new MicaBackdrop { Kind = Microsoft.UI.Composition.SystemBackdrops.MicaKind.BaseAlt };
        }
        catch
        {
            // Fallback to solid dark background if Mica unavailable
        }

        _hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);

        if (_appWindow != null)
        {
            _appWindow.Resize(new SizeInt32(1440, 860));

            var iconPath = Path.Combine(AppContext.BaseDirectory, "FluentMPV.ico");
            if (File.Exists(iconPath))
            {
                _appWindow.SetIcon(iconPath);
            }

            if (AppWindowTitleBar.IsCustomizationSupported())
            {
                var tb = _appWindow.TitleBar;
                tb.ExtendsContentIntoTitleBar = true;
                tb.ButtonBackgroundColor = Colors.Transparent;
                tb.ButtonInactiveBackgroundColor = Colors.Transparent;
                tb.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(40, 255, 255, 255);
                tb.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(70, 255, 255, 255);
                tb.ButtonForegroundColor = Windows.UI.Color.FromArgb(230, 255, 255, 255);
                tb.ButtonInactiveForegroundColor = Windows.UI.Color.FromArgb(140, 255, 255, 255);
            }
        }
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
            _engine.BufferingChanged += OnEngineBufferingChanged;
            _engine.FileLoaded += OnEngineFileLoaded;
            _engine.MediaEnded += OnEngineMediaEnded;

            VideoView.AttachEngine(_engine);
        }
        catch (Exception ex)
        {
            InitStatusText.Text = $"libmpv initialization failed: {ex.Message}\nRun scripts/fetch-libmpv.ps1 to download libmpv-2.dll.";
            InitStatusText.Visibility = Visibility.Visible;
        }
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(VideoView.InitializationError))
        {
            InitStatusText.Text = $"GPU Renderer Error: {VideoView.InitializationError}";
            InitStatusText.Visibility = Visibility.Visible;
        }

        if (_initialFiles.Length > 0)
        {
            OpenPaths(_initialFiles);
        }
        else
        {
            RefreshRecentHistory();
        }

        _smtc = SystemIntegration.TryInitializeSmtc(
            _hwnd,
            onPlay: () => DispatcherQueue.TryEnqueue(() => _engine.SetPaused(false)),
            onPause: () => DispatcherQueue.TryEnqueue(() => _engine.SetPaused(true)),
            onNext: () => DispatcherQueue.TryEnqueue(() => NextItemButton_Click(this, new RoutedEventArgs())),
            onPrevious: () => DispatcherQueue.TryEnqueue(() => PrevItemButton_Click(this, new RoutedEventArgs())));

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

    private async Task LoadBrandImageAsync()
    {
        try
        {
            var pngPath = Path.Combine(AppContext.BaseDirectory, "FluentMPV.png");
            if (!File.Exists(pngPath)) return;
            using var fs = File.OpenRead(pngPath);
            var bmp = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
            await bmp.SetSourceAsync(fs.AsRandomAccessStream());
            WelcomeBrandImage.Source = bmp;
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
        else if (_engine.HasMedia && !_oscController.IsChromeVisible)
        {
            ShowChrome();
        }
    }

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        _cursorWakeTimer.Stop();
        _statsTimer.Stop();
        _debugTimer.Stop();
        SystemIntegration.SetCursorHidden(false);
        SystemIntegration.SetKeepDisplayAwake(false);
        SaveCurrentHistory(force: true);
        _autoHideTimer.Stop();
        _osdTimer.Stop();
        VideoView.Dispose();
        _engine.Dispose();
    }

    private void RefreshRecentHistory()
    {
        var recent = _history.GetRecent(4);
        RecentHistoryList.ItemsSource = recent;
        RecentHistorySection.Visibility = recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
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

    // --- Engine Event Handlers ---
    private void OnEnginePauseChanged(bool isPaused)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            PlayPauseIcon.Glyph = isPaused ? "\uE768" : "\uE769";
            SystemIntegration.SetKeepDisplayAwake(_engine.HasMedia && !isPaused);
            SystemIntegration.UpdateSmtcMetadata(_smtc, TitleText.Text, isPaused, _engine.HasMedia);

            if (isPaused)
            {
                SaveCurrentHistory(force: true);
                ShowChrome(keepVisible: true);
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
            if (duration > 0 && _seekController.ShouldAcceptEnginePosition(position, now))
            {
                _isUpdatingSeekSlider = true;
                if (Math.Abs(SeekSlider.Maximum - duration) > 0.05)
                {
                    SeekSlider.Maximum = duration;
                }
                SeekSlider.Value = Math.Clamp(position, 0, duration);
                _isUpdatingSeekSlider = false;

                int posSec = (int)position;
                if (posSec != _lastDisplayedPosSec)
                {
                    _lastDisplayedPosSec = posSec;
                    CurrentTimeText.Text = FormatTime(position);
                }
            }
            else if (!_seekController.IsDragging && _seekController.PendingTargetSeconds is double pending)
            {
                int pendingSec = (int)pending;
                if (pendingSec != _lastDisplayedPosSec)
                {
                    _lastDisplayedPosSec = pendingSec;
                    CurrentTimeText.Text = FormatTime(pending);
                }
            }

            if (duration > 0)
            {
                int durSec = (int)duration;
                if (durSec != _lastDisplayedDurSec)
                {
                    _lastDisplayedDurSec = durSec;
                    DurationText.Text = FormatTime(duration);
                }
            }
            SaveCurrentHistory(force: false);
        });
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
            SpeedLabel.Text = $"{speed:0.##}x";
        });
    }

    private void OnEngineTitleChanged(string title)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            var display = string.IsNullOrWhiteSpace(title) ? "FluentMPV" : title;
            TitleText.Text = display;
            Title = $"{display} — FluentMPV";
            SystemIntegration.UpdateSmtcMetadata(_smtc, display, _engine.IsPaused, _engine.HasMedia);
        });
    }

    private void OnEngineVideoSizeChanged(int width, int height)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (width > 0 && height > 0)
            {
                var tier = height >= 2100 ? "4K · " : height >= 1060 ? "1080p · " : height >= 700 ? "720p · " : "";
                ResolutionText.Text = $"{tier}{width}×{height}";
                ResolutionBadge.Visibility = Visibility.Visible;
                EngineInfoText.Text = $"libmpv · {width}×{height} · Hardware Decode (auto-copy)";
            }
            else
            {
                ResolutionBadge.Visibility = Visibility.Collapsed;
            }
        });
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

            _isUpdatingTrackCombos = false;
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
            WelcomeOverlay.Visibility = Visibility.Collapsed;
            SystemIntegration.SetKeepDisplayAwake(!_engine.IsPaused);
            SystemIntegration.UpdateSmtcMetadata(_smtc, TitleText.Text, _engine.IsPaused, true);
            if (_pendingResumeSeconds is double resumeSec && resumeSec >= 5.0)
            {
                _pendingResumeSeconds = null;
                _engine.SeekAbsolute(resumeSec);
                ShowOsd("\uE81C", $"Resumed at {FormatTime(resumeSec)}");
            }
            ShowChrome();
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
                ShowChrome(keepVisible: true);
            }
        });
    }

    // --- File & Playlist Loading ---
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
            ShowOsd("\uED1E", $"Loaded subtitle: {Path.GetFileName(subList[0])}");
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
        if (!appendOnly && mediaList.Count == 1 && File.Exists(mediaList[0]))
        {
            // Start playback IMMEDIATELY with zero disk-scan stutter, then populate sibling folder playlist off-thread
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
            ShowOsd("\uE90B", $"Added {mediaList.Count} item(s) to playlist");
        }
    }

    private void UpdatePlaylistSummary()
    {
        PlaylistSummaryText.Text = _playlist.Count > 1 && _currentPlaylistIndex >= 0
            ? $"PLAYLIST · {_currentPlaylistIndex + 1} / {_playlist.Count}"
            : $"PLAYLIST · {_playlist.Count} ITEM(S)";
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
        _pendingResumeSeconds = _history.GetResumePosition(entry.PathOrUrl);
        _seekController.Reset();
        _lastDisplayedPosSec = -1;
        _lastDisplayedDurSec = -1;

        TitleText.Text = entry.DisplayName;
        WelcomeOverlay.Visibility = Visibility.Collapsed;
        UpdatePlaylistSummary();
        CrashDiagnostics.RecordBreadcrumb("UI", "INFO", $"PlayPlaylistIndex({index}): {entry.DisplayName}");
        _engine.LoadFile(entry.PathOrUrl);
        ShowChrome();
    }

    // --- Drag & Drop ---
    private void RootGrid_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "Play with FluentMPV";
            e.DragUIOverride.IsCaptionVisible = true;
        }
    }

    private async void RootGrid_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }

        var items = await e.DataView.GetStorageItemsAsync();
        var paths = items.OfType<StorageFile>().Select(f => f.Path).ToList();
        if (paths.Count > 0)
        {
            OpenPaths(paths);
        }
    }

    // --- Chrome Auto-Hide & OSD ---
    private void ShowChrome(bool keepVisible = false)
    {
        bool shouldAutoHide = _oscController.Show(_engine.HasMedia, _engine.IsPaused, keepVisible);
        _cursorWakeTimer.Stop();
        SystemIntegration.SetCursorHidden(false);

        TopChrome.Opacity = 1;
        if (_engine.HasMedia)
        {
            FloatingOsc.Opacity = 1;
            FloatingOsc.IsHitTestVisible = true;
        }

        if (shouldAutoHide)
        {
            _autoHideTimer.Stop();
            _autoHideTimer.Start();
        }
        else
        {
            _autoHideTimer.Stop();
        }
    }

    private void ResetAutoHideTimer()
    {
        if (!_oscController.CanAutoHide(_engine.HasMedia, _engine.IsPaused))
        {
            _autoHideTimer.Stop();
            return;
        }

        _autoHideTimer.Stop();
        _autoHideTimer.Start();
    }

    private void HideChromeIfIdle()
    {
        if (!_oscController.TryHideOnIdle(_engine.HasMedia, _engine.IsPaused))
        {
            return;
        }

        TopChrome.Opacity = 0;
        FloatingOsc.Opacity = 0;
        FloatingOsc.IsHitTestVisible = false;
        SystemIntegration.SetCursorHidden(true);

        // Seed current cursor coordinates and start lightweight wake poll
        if (SystemIntegration.TryGetCursorPosition(_hwnd, out int cx, out int cy, out bool inside))
        {
            _oscController.OnCursorPositionSample(cx, cy, inside, _engine.HasMedia, _engine.IsPaused);
        }
        _cursorWakeTimer.Start();
    }

    private void PollCursorForOscWake()
    {
        if (_oscController.IsChromeVisible || !_engine.HasMedia)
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
        OsdFeedbackPill.Opacity = 1;
        _osdTimer.Stop();
        _osdTimer.Start();
    }

    // --- Pointer & Keyboard Interaction ---
    private void RootGrid_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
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
        if (_oscController.CanAutoHide(_engine.HasMedia, _engine.IsPaused))
        {
            _autoHideTimer.Stop();
            _autoHideTimer.Start();
        }
    }

    private void Osc_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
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
        if (_oscController.IsDrawerOpen && _oscController.IsPointerOverControls)
        {
            return;
        }

        var delta = e.GetCurrentPoint(RootGrid).Properties.MouseWheelDelta;
        var step = delta > 0 ? 5 : -5;
        var nextVol = Math.Clamp(_engine.Volume + step, 0, 150);
        _engine.SetVolume(nextVol);
        ShowOsd(nextVol <= 0 ? "\uE74F" : "\uE767", $"Volume {Math.Round(nextVol)}%");
        e.Handled = true;
    }

    private void VideoSurface_Tapped(object sender, TappedRoutedEventArgs e)
    {
        RootGrid.Focus(FocusState.Programmatic);
        ShowChrome();
        if (SideDrawer.Visibility == Visibility.Visible)
        {
            SideDrawer.Visibility = Visibility.Collapsed;
            _oscController.SetDrawerOpen(false, _engine.HasMedia, _engine.IsPaused);
            ResetAutoHideTimer();
        }
    }

    private void VideoSurface_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (_engine.HasMedia)
        {
            ToggleFullscreen();
        }
    }

    private void RootGrid_KeyDown(object sender, KeyRoutedEventArgs e)
    {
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

        // Hidden Debug Mode secret shortcut: Ctrl + Shift + D
        if (ctrl && shift && e.Key == VirtualKey.D)
        {
            SetHiddenDebugMode(!CrashDiagnostics.IsDebugModeEnabled);
            e.Handled = true;
            return;
        }

        switch (e.Key)
        {
            case VirtualKey.Space:
                if (_engine.HasMedia)
                {
                    _engine.TogglePause();
                    ShowOsd(_engine.IsPaused ? "\uE768" : "\uE769", _engine.IsPaused ? "Play" : "Pause");
                    e.Handled = true;
                }
                break;

            case VirtualKey.Left:
                if (_engine.HasMedia)
                {
                    var sec = shift ? -30 : -5;
                    PerformRelativeSeek(sec);
                    ShowOsd("\uED3C", $"{sec}s");
                    e.Handled = true;
                }
                break;

            case VirtualKey.Right:
                if (_engine.HasMedia)
                {
                    var sec = shift ? 30 : 5;
                    PerformRelativeSeek(sec);
                    ShowOsd("\uED3D", $"+{sec}s");
                    e.Handled = true;
                }
                break;

            case VirtualKey.Up:
                {
                    var v = Math.Clamp(_engine.Volume + 5, 0, 150);
                    _engine.SetVolume(v);
                    ShowOsd("\uE767", $"Volume {Math.Round(v)}%");
                    e.Handled = true;
                }
                break;

            case VirtualKey.Down:
                {
                    var v = Math.Clamp(_engine.Volume - 5, 0, 150);
                    _engine.SetVolume(v);
                    ShowOsd(v <= 0 ? "\uE74F" : "\uE767", $"Volume {Math.Round(v)}%");
                    e.Handled = true;
                }
                break;

            case VirtualKey.M:
                _engine.ToggleMute();
                ShowOsd(!_engine.IsMuted ? "\uE74F" : "\uE767", !_engine.IsMuted ? "Muted" : "Unmuted");
                e.Handled = true;
                break;

            case VirtualKey.F:
            case VirtualKey.Enter:
                ToggleFullscreen();
                e.Handled = true;
                break;

            case VirtualKey.P:
                TogglePipMode();
                e.Handled = true;
                break;

            case VirtualKey.I:
                ToggleStatsForNerds();
                e.Handled = true;
                break;

            case VirtualKey.Escape:
                if (SideDrawer.Visibility == Visibility.Visible)
                {
                    SideDrawer.Visibility = Visibility.Collapsed;
                    _oscController.SetDrawerOpen(false, _engine.HasMedia, _engine.IsPaused);
                    ResetAutoHideTimer();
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

            case VirtualKey.S:
                if (_engine.HasMedia)
                {
                    TakeScreenshotAndNotify();
                    e.Handled = true;
                }
                break;

            case VirtualKey.Back:
                _engine.SetSpeed(1.0);
                ShowOsd("\uEC4A", "Speed 1.0x");
                e.Handled = true;
                break;

            case (VirtualKey)188: // ',' frame back
                if (_engine.HasMedia)
                {
                    _engine.FrameBackStep();
                    ShowOsd("\uE892", "Previous Frame");
                    e.Handled = true;
                }
                break;

            case (VirtualKey)190: // '.' frame forward
                if (_engine.HasMedia)
                {
                    _engine.FrameStep();
                    ShowOsd("\uE893", "Next Frame");
                    e.Handled = true;
                }
                break;

            case (VirtualKey)219: // '[' slower
                {
                    var sp = Math.Max(0.25, Math.Round(_engine.Speed - 0.25, 2));
                    _engine.SetSpeed(sp);
                    ShowOsd("\uEC4A", $"Speed {sp:0.##}x");
                    e.Handled = true;
                }
                break;

            case (VirtualKey)221: // ']' faster
                {
                    var sp = Math.Min(4.0, Math.Round(_engine.Speed + 0.25, 2));
                    _engine.SetSpeed(sp);
                    ShowOsd("\uEC4A", $"Speed {sp:0.##}x");
                    e.Handled = true;
                }
                break;
        }
    }

    // --- Transport & Button Handlers ---
    private async void OpenFileButton_Click(object sender, RoutedEventArgs e)
    {
        var files = await PickMediaFilesAsync();
        if (files.Count > 0)
        {
            OpenPaths(files.Select(f => f.Path));
        }
    }

    private async void AddToPlaylistButton_Click(object sender, RoutedEventArgs e)
    {
        var files = await PickMediaFilesAsync();
        if (files.Count > 0)
        {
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
            PlaceholderText = "https://... (Direct stream, HLS, or yt-dlp URL)",
            MinWidth = 380
        };

        var dialog = new ContentDialog
        {
            Title = "Open Network Stream",
            Content = input,
            PrimaryButtonText = "Play",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = RootGrid.XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(input.Text))
        {
            OpenPaths(new[] { input.Text.Trim() });
        }
    }

    private void PlayPauseButton_Click(object sender, RoutedEventArgs e) => _engine.TogglePause();
    private void SeekBackButton_Click(object sender, RoutedEventArgs e) { PerformRelativeSeek(-10); ShowOsd("\uED3C", "-10s"); }
    private void SeekForwardButton_Click(object sender, RoutedEventArgs e) { PerformRelativeSeek(30); ShowOsd("\uED3D", "+30s"); }
    private void MuteButton_Click(object sender, RoutedEventArgs e) => _engine.ToggleMute();

    private void PerformRelativeSeek(double deltaSeconds)
    {
        if (!_engine.HasMedia) return;
        var target = _seekController.RegisterRelativeSeek(_engine.Position, deltaSeconds, _engine.Duration, DateTimeOffset.UtcNow);
        if (_engine.Duration > 0)
        {
            _isUpdatingSeekSlider = true;
            SeekSlider.Maximum = _engine.Duration;
            SeekSlider.Value = target;
            _isUpdatingSeekSlider = false;
            CurrentTimeText.Text = FormatTime(target);
        }
        _engine.SeekAbsolute(target, exact: false);
    }

    private void PrevItemButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentPlaylistIndex > 0)
        {
            PlayPlaylistIndex(_currentPlaylistIndex - 1);
        }
    }

    private void NextItemButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentPlaylistIndex >= 0 && _currentPlaylistIndex + 1 < _playlist.Count)
        {
            PlayPlaylistIndex(_currentPlaylistIndex + 1);
        }
    }

    private void SeekSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isUpdatingSeekSlider || !_engine.HasMedia)
        {
            return;
        }

        if (_seekController.IsDragging)
        {
            CurrentTimeText.Text = FormatTime(e.NewValue);
        }
        else if (_seekController.ShouldTriggerTrackClickSeek(e.NewValue, _engine.Position, DateTimeOffset.UtcNow))
        {
            // Direct click on timeline track
            var target = _seekController.RegisterAbsoluteSeek(e.NewValue, _engine.Duration, DateTimeOffset.UtcNow);
            CurrentTimeText.Text = FormatTime(target);
            _engine.SeekAbsolute(target, exact: true);
        }
    }

    private void SeekSlider_PointerCaptureLost(object sender, PointerRoutedEventArgs e) => FinishSeekDrag();

    private void FinishSeekDrag()
    {
        var target = _seekController.EndDrag(SeekSlider.Value, _engine.Duration, DateTimeOffset.UtcNow);
        if (target.HasValue)
        {
            CurrentTimeText.Text = FormatTime(target.Value);
            _engine.SeekAbsolute(target.Value, exact: true);
        }
    }

    private void VolumeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isUpdatingVolumeSlider) return;
        _engine.SetVolume(e.NewValue);
    }

    private void SpeedMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem item && double.TryParse(item.Tag?.ToString(), System.Globalization.CultureInfo.InvariantCulture, out var speed))
        {
            _engine.SetSpeed(speed);
            ShowOsd("\uEC4A", $"Speed {speed:0.##}x");
        }
    }

    private void PipButton_Click(object sender, RoutedEventArgs e) => TogglePipMode();

    private void TogglePipMode()
    {
        if (_appWindow == null) return;
        long now = Environment.TickCount64;
        if (now - _lastPresenterToggleTickMs < 160) return;
        _lastPresenterToggleTickMs = now;

        try
        {
            var currentlyPip = _appWindow.Presenter.Kind == AppWindowPresenterKind.CompactOverlay;
            if (_isFullscreen || _appWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen)
            {
                _isFullscreen = false;
                FullscreenIcon.Glyph = "\uE740";
            }

            _isPipMode = !currentlyPip;
            if (_isPipMode)
            {
                _appWindow.SetPresenter(AppWindowPresenterKind.CompactOverlay);
                _appWindow.Resize(new SizeInt32(520, 294));
                PipIcon.Glyph = "\uE740";
                ShowOsd("\uE8A7", "Picture-in-Picture On");
            }
            else
            {
                _appWindow.SetPresenter(AppWindowPresenterKind.Default);
                _appWindow.Resize(new SizeInt32(1440, 860));
                PipIcon.Glyph = "\uE8A7";
                ShowOsd("\uE8A7", "Picture-in-Picture Off");
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("TogglePipMode failed", ex);
        }
    }

    private void PinButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_appWindow?.Presenter is OverlappedPresenter overlapped)
            {
                _isAlwaysOnTop = !_isAlwaysOnTop;
                overlapped.IsAlwaysOnTop = _isAlwaysOnTop;
                PinIcon.Glyph = _isAlwaysOnTop ? "\uE840" : "\uE718";
                ShowOsd("\uE718", _isAlwaysOnTop ? "Always on Top: On" : "Always on Top: Off");
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("PinButton_Click failed", ex);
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
            }

            _isFullscreen = !currentlyFullscreen;
            CrashDiagnostics.RecordBreadcrumb("UI", "INFO", $"ToggleFullscreen -> {(_isFullscreen ? "FullScreen" : "Default")}");
            _appWindow.SetPresenter(_isFullscreen ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Default);
            FullscreenIcon.Glyph = _isFullscreen ? "\uE73F" : "\uE740";
        }
        catch (Exception ex)
        {
            AppLogger.Error("ToggleFullscreen failed", ex);
        }
    }

    // --- Context Menu ---
    private void VideoContextMenu_Opening(object sender, object e)
    {
        _oscController.SetContextMenuOpen(true, _engine.HasMedia, _engine.IsPaused);
        ShowChrome(keepVisible: true);

        CtxPlayPauseItem.Text = _engine.IsPaused ? "Play (Space)" : "Pause (Space)";
        CtxPlayPauseItem.IsEnabled = _engine.HasMedia;
        CtxStatsForNerdsItem.IsChecked = _isStatsForNerdsVisible;
        CtxDecodeAutoItem.IsChecked = _engine.DecodeMode == HardwareDecodeMode.Auto;
        CtxDecodeHwItem.IsChecked = _engine.DecodeMode == HardwareDecodeMode.ForceHardware;
        CtxDecodeSwItem.IsChecked = _engine.DecodeMode == HardwareDecodeMode.ForceSoftware;

        CtxAudioSubMenu.Items.Clear();
        if (_cachedAudioTracks.Count == 0)
        {
            CtxAudioSubMenu.Items.Add(new MenuFlyoutItem { Text = "No audio tracks", IsEnabled = false });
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
                        ShowOsd("\uE767", $"Audio: {track.DisplayName}");
                    }
                };
                CtxAudioSubMenu.Items.Add(item);
            }
        }

        CtxSubtitlesSubMenu.Items.Clear();
        if (_cachedSubTracks.Count == 0)
        {
            CtxSubtitlesSubMenu.Items.Add(new MenuFlyoutItem { Text = "No subtitles", IsEnabled = false });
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
                        ShowOsd("\uED1E", track.Id == 0 ? "Subtitles Off" : $"Subtitle: {track.DisplayName}");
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

    private void CtxPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem mi && int.TryParse(mi.Tag?.ToString(), out int idx))
        {
            ApplyVisualPresetByIndex(idx);
        }
    }

    private void CtxAspect_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem mi && int.TryParse(mi.Tag?.ToString(), out int idx))
        {
            ApplyAspectByIndex(idx);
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
        if (_isUpdatingVideoControls || !_engine.IsInitialized) return;
        if (DecodeModeCombo.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            ApplyDecodeMode(PlaybackStatsSnapshot.ParseDecodeModeTag(tag));
        }
    }

    private void ApplyDecodeMode(HardwareDecodeMode mode)
    {
        _engine.SetHardwareDecodeMode(mode);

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
            HardwareDecodeMode.ForceHardware => "Decoder: Force GPU Hardware",
            HardwareDecodeMode.ForceSoftware => "Decoder: Force CPU Software",
            _ => "Decoder: Auto (GPU + Fallback)"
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
            ShowOsd("\uE9D9", "Stats for Nerds: On");
        }
        else
        {
            _statsTimer.Stop();
            ShowOsd("\uE9D9", "Stats for Nerds: Off");
        }
    }

    private void RefreshStatsForNerds()
    {
        if (!_isStatsForNerdsVisible)
        {
            _statsTimer.Stop();
            return;
        }

        double cpuPct = 0;
        double ramMB = 0;
        try
        {
            using var proc = System.Diagnostics.Process.GetCurrentProcess();
            ramMB = proc.WorkingSet64 / (1024.0 * 1024.0);
            var nowUtc = DateTimeOffset.UtcNow;
            var curCpu = proc.TotalProcessorTime;
            if (_lastCpuSampleUtc != DateTimeOffset.MinValue)
            {
                var wallMs = (nowUtc - _lastCpuSampleUtc).TotalMilliseconds;
                if (wallMs > 50)
                {
                    var cpuMs = (curCpu - _lastCpuTime).TotalMilliseconds;
                    cpuPct = Math.Clamp(cpuMs / (wallMs * Environment.ProcessorCount) * 100.0, 0, 100);
                }
            }
            _lastCpuSampleUtc = nowUtc;
            _lastCpuTime = curCpu;
        }
        catch
        {
            // Ignore transient process query failures
        }

        var stats = _engine.GetStatsSnapshot(cpuPct, ramMB);
        NerdDecoderText.Text = stats.DecoderDisplayText;
        NerdDecoderText.Foreground = new SolidColorBrush(
            stats.IsHardwareDecoding
                ? Windows.UI.Color.FromArgb(255, 74, 222, 128)   // Emerald green for active GPU HW decode
                : Windows.UI.Color.FromArgb(255, 251, 191, 36)); // Warm amber for CPU SW decode
        NerdResFpsText.Text = stats.ResolutionAndFpsText;
        NerdVideoCodecText.Text = stats.VideoCodecLine;
        NerdAudioCodecText.Text = stats.AudioCodecLine;
        NerdColorText.Text = stats.ColorFormatLine;
        NerdDropSyncText.Text = stats.DroppedAndSyncLine;
        NerdCacheText.Text = stats.CacheLine;
        NerdPerfText.Text = stats.SystemPerfLine;

        if (_engine.VideoWidth > 0 && _engine.VideoHeight > 0)
        {
            EngineInfoText.Text = $"libmpv · {_engine.VideoWidth}×{_engine.VideoHeight} · {stats.DecoderDisplayText}";
        }
    }

    // --- Side Drawer ---
    private void TracksDrawerButton_Click(object sender, RoutedEventArgs e) => ToggleDrawer(0);
    private void PlaylistDrawerButton_Click(object sender, RoutedEventArgs e) => ToggleDrawer(2);
    private void TabTracksBtn_Click(object sender, RoutedEventArgs e) => SwitchDrawerTab(0);
    private void TabVideoBtn_Click(object sender, RoutedEventArgs e) => SwitchDrawerTab(1);
    private void TabPlaylistBtn_Click(object sender, RoutedEventArgs e) => SwitchDrawerTab(2);
    private void CloseDrawerButton_Click(object sender, RoutedEventArgs e)
    {
        SideDrawer.Visibility = Visibility.Collapsed;
        _oscController.SetDrawerOpen(false, _engine.HasMedia, _engine.IsPaused);
        ResetAutoHideTimer();
    }

    private void ToggleDrawer(int tabIndex)
    {
        bool alreadyShowingTarget = SideDrawer.Visibility == Visibility.Visible &&
                                    ((tabIndex == 0 && TracksPanel.Visibility == Visibility.Visible) ||
                                     (tabIndex == 1 && VideoPanel.Visibility == Visibility.Visible) ||
                                     (tabIndex == 2 && PlaylistPanel.Visibility == Visibility.Visible));

        if (alreadyShowingTarget)
        {
            SideDrawer.Visibility = Visibility.Collapsed;
            _oscController.SetDrawerOpen(false, _engine.HasMedia, _engine.IsPaused);
            ResetAutoHideTimer();
            return;
        }

        SideDrawer.Visibility = Visibility.Visible;
        _oscController.SetDrawerOpen(true, _engine.HasMedia, _engine.IsPaused);
        SwitchDrawerTab(tabIndex);
        ShowChrome(keepVisible: true);
    }

    private void SwitchDrawerTab(int tabIndex)
    {
        TracksPanel.Visibility = tabIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        VideoPanel.Visibility = tabIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        PlaylistPanel.Visibility = tabIndex == 2 ? Visibility.Visible : Visibility.Collapsed;

        var active = new SolidColorBrush(Windows.UI.Color.FromArgb(42, 255, 255, 255));
        var idle = new SolidColorBrush(Colors.Transparent);
        TabTracksBtn.Background = tabIndex == 0 ? active : idle;
        TabVideoBtn.Background = tabIndex == 1 ? active : idle;
        TabPlaylistBtn.Background = tabIndex == 2 ? active : idle;
    }

    private void RecentHistoryList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is WatchHistoryEntry entry)
        {
            OpenPaths(new[] { entry.Path });
        }
    }

    private void PresetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingVideoControls || !_engine.IsInitialized) return;
        ApplyVisualPresetByIndex(PresetCombo.SelectedIndex);
    }

    private void ApplyVisualPresetByIndex(int idx)
    {
        if (!_engine.IsInitialized || idx < 0 || idx >= PresetCombo.Items.Count) return;
        if (PresetCombo.Items[idx] is not ComboBoxItem item || item.Tag is not string tag) return;

        try
        {
            CrashDiagnostics.RecordBreadcrumb("UI", "INFO", $"ApplyVisualPreset({tag})");
            _engine.ApplyVisualPreset(tag);

            _isUpdatingVideoControls = true;
            try
            {
                if (PresetCombo.SelectedIndex != idx)
                {
                    PresetCombo.SelectedIndex = idx;
                }
                BrightnessSlider.Value = 0;
                ContrastSlider.Value = tag == "vivid" ? 6 : 0;
                SaturationSlider.Value = tag == "vivid" ? 14 : tag == "anime-crisp" ? 5 : 0;
                GammaSlider.Value = tag == "vivid" ? 3 : 0;
            }
            finally
            {
                _isUpdatingVideoControls = false;
            }

            ShowOsd("\uE790", $"Preset: {item.Content}");
        }
        catch (Exception ex)
        {
            AppLogger.Error($"ApplyVisualPresetByIndex({idx}) failed", ex);
        }
    }

    private void AspectCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingVideoControls || !_engine.IsInitialized) return;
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
            ShowOsd("\uE799", $"Aspect: {item.Content}");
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
        ShowOsd("\uE7AD", $"Rotate {_rotationDegrees}°");
    }

    private void EqSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isUpdatingVideoControls || !_engine.IsInitialized) return;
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

        _engine.ResetVideoAdjustments();
        ShowOsd("\uE777", "Video Adjustments Reset");
    }

    private void AudioTrackCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingTrackCombos) return;
        if (AudioTrackCombo.SelectedItem is TrackItem track)
        {
            _engine.SetAudioTrack(track.Id);
            ShowOsd("\uE767", $"Audio: {track.DisplayName}");
        }
    }

    private void SubtitleTrackCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingTrackCombos) return;
        if (SubtitleTrackCombo.SelectedItem is TrackItem track)
        {
            _engine.SetSubtitleTrack(track.Id);
            ShowOsd("\uED1E", track.Id == 0 ? "Subtitles Off" : $"Subtitle: {track.DisplayName}");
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
            _engine.AddExternalSubtitle(file.Path);
            ShowOsd("\uED1E", $"Loaded: {file.Name}");
        }
    }

    private void SubDelayMinus_Click(object sender, RoutedEventArgs e)
    {
        _subDelayTotal = Math.Round(_subDelayTotal - 0.1, 1);
        _engine.SetSubtitleDelay(-0.1);
        ShowOsd("\uED1E", $"Subtitle Delay {_subDelayTotal:+0.0;-0.0;0.0}s");
    }

    private void SubDelayPlus_Click(object sender, RoutedEventArgs e)
    {
        _subDelayTotal = Math.Round(_subDelayTotal + 0.1, 1);
        _engine.SetSubtitleDelay(0.1);
        ShowOsd("\uED1E", $"Subtitle Delay {_subDelayTotal:+0.0;-0.0;0.0}s");
    }

    private async void OpenDefaultAppsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            // Directly opens Windows 11 Settings -> Default Apps -> FluentMPV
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
        ShowOsd("\uE722", "Screenshot saved to Pictures\\FluentMPV");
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

    // --- Hidden Debug Mode & Crash Diagnostics ---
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
            if (announce) ShowOsd("\uEBE8", "Hidden Debug Mode: ON (Ctrl+Shift+D)");
        }
        else
        {
            _debugTimer.Stop();
            CrashDiagnostics.RecordBreadcrumb("DIAG", "INFO", "Hidden Debug Mode DISABLED.");
            if (announce) ShowOsd("\uEBE8", "Hidden Debug Mode: OFF");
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
            ShowOsd("\uE74E", $"Saved: {Path.GetFileName(zipPath)}");
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{zipPath}\"");
        }
        catch (Exception ex)
        {
            AppLogger.Error("ExportDebugBundle_Click failed", ex);
            ShowOsd("\uE783", "Failed to export diagnostic ZIP");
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
    /// Built-in end-to-end GUI + GPU + libmpv stress harness triggered via `--stress-test <folder>`.
    /// Exercises real fullscreen toggles, all 5 visual presets, multi-codec video switches,
    /// GPU/CPU decoder switches, rapid seeks, PiP, Stats for Nerds, and side drawer tabs.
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

            // Multi-codec playback + 20 fullscreen toggles + 20 visual preset switches + 12 decode switches + 24 seeks
            for (int c = 0; c < clips.Count; c++)
            {
                OpenPaths(new[] { clips[c] });
                videoSwitches++;
                await Task.Delay(750);

                // 5 rapid Fullscreen <-> Windowed toggles per clip (20+ total across 4 clips)
                for (int f = 0; f < 5; f++)
                {
                    ToggleFullscreen();
                    fullscreenToggles++;
                    await Task.Delay(220);
                }
                if (_isFullscreen)
                {
                    ToggleFullscreen();
                    fullscreenToggles++;
                    await Task.Delay(220);
                }

                // Switch across all 5 Visual Presets live on this clip
                for (int p = 0; p < 5; p++)
                {
                    ApplyVisualPresetByIndex(p);
                    presetSwitches++;
                    await Task.Delay(140);
                }
                ApplyVisualPresetByIndex(0);

                // Switch Aspect ratios & Rotation
                ApplyAspectByIndex((c % 4) + 1);
                RotateButton_Click(this, new RoutedEventArgs());
                await Task.Delay(120);
                ResetVideoButton_Click(this, new RoutedEventArgs());

                // Live GPU <-> CPU Decoder toggle
                ApplyDecodeMode(HardwareDecodeMode.ForceSoftware);
                decodeSwitches++;
                await Task.Delay(260);
                ApplyDecodeMode(HardwareDecodeMode.ForceHardware);
                decodeSwitches++;
                await Task.Delay(260);
                ApplyDecodeMode(HardwareDecodeMode.Auto);
                decodeSwitches++;
                await Task.Delay(180);

                // Rapid forward/backward seeks
                for (int s = 0; s < 6; s++)
                {
                    PerformRelativeSeek(s % 2 == 0 ? 2.5 : -1.5);
                    seekOps++;
                    await Task.Delay(90);
                }
            }

            // Exercise PiP + Side Drawer + Pause/Resume + OSC Hide/Show
            TogglePipMode();
            await Task.Delay(300);
            TogglePipMode();
            await Task.Delay(300);

            ToggleDrawer(0);
            await Task.Delay(120);
            SwitchDrawerTab(1);
            await Task.Delay(120);
            SwitchDrawerTab(2);
            await Task.Delay(120);
            CloseDrawerButton_Click(this, new RoutedEventArgs());

            _engine.TogglePause();
            await Task.Delay(200);
            _engine.TogglePause();
            await Task.Delay(300);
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
