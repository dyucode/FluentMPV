using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using WinUIMpvPlayer.Core;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace WinUIMpvPlayer.UI;

/// <summary>
/// Welcome B · Library Hero Layout (Prototype B):
/// Full-bleed continue-watching hero banner + 3-column recent thumbnails + right-hand media sources.
/// </summary>
public sealed partial class MainWindow
{
    private static readonly HashSet<string> AudioOnlyExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".flac", ".wav", ".aac", ".ogg", ".m4a", ".opus"
    };

    private readonly DispatcherQueueTimer _welcomeThumbTimer;
    private readonly Queue<(string Path, double Seconds, Border Target)> _welcomeThumbQueue = new();
    private SeekbarThumbnailService? _welcomeThumbs;
    private string? _welcomeThumbPendingPath;
    private Border? _welcomeThumbPendingTarget;
    private WatchHistoryEntry? _heroEntry;
    private int _welcomeTransitionId;
    private bool _isWelcomeTargetVisible = true;

    private void SetWelcomeVisible(bool visible)
    {
        _isWelcomeTargetVisible = visible;
        int transitionId = ++_welcomeTransitionId;

        WelcomeTitleActions.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        TopUtilityPills.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;

        if (visible)
        {
            bool wasCollapsed = WelcomeOverlay.Visibility != Visibility.Visible;
            WelcomeOverlay.Visibility = Visibility.Visible;
            WelcomeOverlay.IsHitTestVisible = true;
            UpdateTitleBarThemeColors();
            ApplyOverlayThemeHarmony();
            if (wasCollapsed && _isConstructed)
            {
                AnimateElementOpacity(WelcomeOverlay, 0f, 1f, 260);
            }
            else
            {
                var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(WelcomeOverlay);
                visual.Opacity = 1f;
            }
        }
        else
        {
            WelcomeOverlay.IsHitTestVisible = false;
            UpdateTitleBarThemeColors();
            ApplyOverlayThemeHarmony();
            if (WelcomeOverlay.Visibility == Visibility.Visible && _isConstructed)
            {
                // 260ms smooth Cinema Dimming transition into pure black video stage
                AnimateElementOpacity(WelcomeOverlay, 1f, 0f, 260);
                _ = CollapseWelcomeAfterTransitionAsync(transitionId);
            }
            else
            {
                WelcomeOverlay.Visibility = Visibility.Collapsed;
                StopWelcomeThumbnails();
            }
        }
    }

    private async Task CollapseWelcomeAfterTransitionAsync(int transitionId)
    {
        await Task.Delay(265);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_welcomeTransitionId != transitionId || _isWelcomeTargetVisible) return;
            WelcomeOverlay.Visibility = Visibility.Collapsed;
            StopWelcomeThumbnails();
        });
    }

    private void RefreshRecentHistory()
    {
        StopWelcomeThumbnails();
        WelcomeRecentGrid.Children.Clear();

        var recent = _history.GetRecent(4);
        _heroEntry = recent.Count > 0 ? recent[0] : null;
        UpdateHeroBanner(_heroEntry);

        var gridItems = recent.Count > 1 ? recent.Skip(1).Take(3).ToList() : new List<WatchHistoryEntry>();
        ClearHistoryBtn.Visibility = recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        WelcomeRecentEmptyText.Visibility = recent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        for (int i = 0; i < gridItems.Count; i++)
        {
            var entry = gridItems[i];
            var card = BuildRecentCard(entry, out var thumb);
            Grid.SetColumn(card, i);
            WelcomeRecentGrid.Children.Add(card);

            if (!AudioOnlyExtensions.Contains(Path.GetExtension(entry.Path)) &&
                SeekbarThumbnailService.CanGenerateForPath(entry.Path))
            {
                _welcomeThumbQueue.Enqueue((entry.Path, PickThumbnailSecond(entry), thumb));
            }
        }

        RebuildWelcomeSourcesList();
        RequestNextWelcomeThumbnail();
    }

    private void UpdateHeroBanner(WatchHistoryEntry? entry)
    {
        // Reset default hero gradient
        HeroBackdrop.Background = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 1),
            GradientStops =
            {
                new GradientStop { Color = Windows.UI.Color.FromArgb(255, 24, 34, 54), Offset = 0 },
                new GradientStop { Color = Windows.UI.Color.FromArgb(255, 14, 17, 24), Offset = 0.6 },
                new GradientStop { Color = Windows.UI.Color.FromArgb(255, 10, 11, 13), Offset = 1 }
            }
        };

        if (entry == null)
        {
            HeroEyebrowText.Text = "WINDOWS 11 原生影院播放器";
            HeroTitleText.Text = "FluentMPV";
            HeroMetaText.Text = "拖入视频文件或点击下方按钮开始播放，支持 4K HDR、MKV、MP4、WebM 与外挂字幕";
            HeroProgressTrack.Visibility = Visibility.Collapsed;
            HeroPrimaryIcon.Glyph = "\uE8E5";
            HeroPrimaryLabel.Text = "打开文件";
            HeroRestartBtn.Visibility = Visibility.Collapsed;
            HeroOpenFileBtn.Visibility = Visibility.Collapsed;
            return;
        }

        string title = string.IsNullOrWhiteSpace(entry.DisplayName)
            ? Path.GetFileNameWithoutExtension(entry.Path)
            : Path.GetFileNameWithoutExtension(entry.DisplayName);
        if (!string.IsNullOrWhiteSpace(title) && !title.Contains(' ') && title.Count(c => c == '.') >= 2)
        {
            title = title.Replace('.', ' ');
        }
        string ext = Path.GetExtension(entry.Path).TrimStart('.').ToUpperInvariant();
        double pct = entry.DurationSeconds > 1 ? Math.Clamp(entry.PositionSeconds / entry.DurationSeconds, 0, 1) : 0;

        HeroEyebrowText.Text = "继续观看";
        HeroTitleText.Text = string.IsNullOrWhiteSpace(title) ? entry.DisplayName : title;

        string timePart = entry.DurationSeconds > 1 && entry.PositionSeconds >= 3
            ? $"剩余 {FormatTime(Math.Max(0, entry.DurationSeconds - entry.PositionSeconds))}"
            : entry.DurationSeconds > 1
                ? $"总时长 {FormatTime(entry.DurationSeconds)}"
                : "最近播放";
        HeroMetaText.Text = string.IsNullOrWhiteSpace(ext) ? timePart : $"{timePart}  ·  {ext}";

        HeroProgressTrack.Visibility = pct > 0.005 ? Visibility.Visible : Visibility.Collapsed;
        HeroProgressFill.Width = 280.0 * pct;
        HeroPrimaryIcon.Glyph = "\uE768";
        HeroPrimaryLabel.Text = "继续播放";
        HeroRestartBtn.Visibility = Visibility.Visible;
        HeroOpenFileBtn.Visibility = Visibility.Visible;

        if (!AudioOnlyExtensions.Contains(Path.GetExtension(entry.Path)) &&
            SeekbarThumbnailService.CanGenerateForPath(entry.Path))
        {
            _welcomeThumbQueue.Enqueue((entry.Path, PickThumbnailSecond(entry), HeroBackdrop));
        }
    }

    private void PlaybackHomeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isWelcomeTargetVisible) return;

        SaveCurrentHistory(force: true);
        _currentMediaPath = null;
        _pendingResumeSeconds = null;
        _singleTapTimer.Stop();
        _engine.StopPlayback();
        _seekController.Reset();
        _thumbnailService.ClearMedia();
        _isScrubbingTimeline = false;
        _isHoveringSeekBar = false;
        CloseActivePopover();
        if (_isDrawerOpen) CloseSideDrawer();
        if (_isStatsForNerdsVisible) ToggleStatsForNerds(forceVisible: false);
        AudioModeOverlay.Visibility = Visibility.Collapsed;
        ChapterPill.Visibility = Visibility.Collapsed;
        ResolutionBadge.Visibility = Visibility.Collapsed;
        TitleText.Text = "FluentMPV";
        ToolTipService.SetToolTip(TitleText, "FluentMPV");
        SystemIntegration.SetKeepDisplayAwake(false);
        SystemIntegration.UpdateSmtcMetadata(_smtc, TitleText.Text, false, false);

        SetWelcomeVisible(true);
        RefreshRecentHistory();
        ShowChrome();
        RootGrid.Focus(FocusState.Programmatic);
    }

    private void HeroPrimaryBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_heroEntry != null)
        {
            OpenPaths(new[] { _heroEntry.Path });
        }
        else
        {
            OpenFileButton_Click(sender, e);
        }
    }

    private void HeroRestartBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_heroEntry != null)
        {
            var path = _heroEntry.Path;
            OpenPaths(new[] { path });
            _pendingResumeSeconds = null;
            _engine.SeekAbsolute(0, exact: true);
        }
    }

    private void RebuildWelcomeSourcesList()
    {
        WelcomeSourcesList.Children.Clear();

        WelcomeSourcesList.Children.Add(CreateSourceRow("\uE8E5", "本地视频", "浏览电脑中的视频文件", false, () => OpenFileButton_Click(this, new RoutedEventArgs())));
        WelcomeSourcesList.Children.Add(CreateSourceRow("\uE71B", "网络流链接", "HTTP / HLS / 直链播放", false, () => OpenUrlButton_Click(this, new RoutedEventArgs())));

        foreach (var server in _serverStore.GetAll().Take(3))
        {
            var srv = server;
            string sub = srv.Type switch
            {
                NetworkServerType.EmbyJellyfin => "Emby / Jellyfin · 直连不转码",
                NetworkServerType.SmbShare => "SMB · 局域网共享",
                _ => "WebDAV · 局域网"
            };
            WelcomeSourcesList.Children.Add(CreateSourceRow("\uE8CE", srv.Name, sub, true, () =>
            {
                ToggleNetworkLibraryOverlay();
                _ = ConnectAndBrowseServerAsync(srv, null, srv.Name, resetStack: true);
            }));
        }

        WelcomeSourcesList.Children.Add(CreateSourceRow("\uE710", "添加网络来源…", "WebDAV / Emby / Jellyfin / SMB", false, () => OpenNetworkLibraryButton_Click(this, new RoutedEventArgs())));
    }

    private static Button CreateSourceRow(string glyph, string title, string subtitle, bool showOnlineDot, Action onClick)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = 16,
            Opacity = 0.72,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(icon, 0);
        grid.Children.Add(icon);

        var textStack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(new TextBlock
        {
            Text = title,
            Style = (Style)Application.Current.Resources["FmBodyText"],
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        textStack.Children.Add(new TextBlock
        {
            Text = subtitle,
            Style = (Style)Application.Current.Resources["FmCaptionText"],
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        Grid.SetColumn(textStack, 1);
        grid.Children.Add(textStack);

        if (showOnlineDot)
        {
            var dot = new Border
            {
                Width = 7,
                Height = 7,
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 74, 222, 128)),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(dot, 2);
            grid.Children.Add(dot);
        }

        var btn = new Button
        {
            Content = grid,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 10, 8)
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private static double PickThumbnailSecond(WatchHistoryEntry entry)
    {
        double dur = entry.DurationSeconds;
        double pos = entry.PositionSeconds;
        if (dur <= 1) return 1.5;
        if (pos < 2 || pos > dur * 0.94) return Math.Max(0.5, dur * 0.25);
        return Math.Clamp(pos, 0.5, Math.Max(0.5, dur - 1.0));
    }

    private Button BuildRecentCard(WatchHistoryEntry entry, out Border thumb)
    {
        bool isAudio = AudioOnlyExtensions.Contains(Path.GetExtension(entry.Path));
        var faint = (Brush)Application.Current.Resources["FmFaintTextBrush"];

        var glyph = new FontIcon
        {
            Glyph = isAudio ? "\uE8D6" : "\uE714",
            FontSize = 20,
            Foreground = faint,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        var ext = Path.GetExtension(entry.Path).TrimStart('.').ToUpperInvariant();
        var tag = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(6),
            Padding = new Thickness(6, 0, 6, 1),
            CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(140, 0, 0, 0)),
            Child = new TextBlock { Text = ext, FontSize = 12, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(220, 255, 255, 255)) }
        };

        double pct = entry.DurationSeconds > 1 ? Math.Clamp(entry.PositionSeconds / entry.DurationSeconds, 0, 1) : 0;
        var fill = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = (Brush)Application.Current.Resources["FmAccentBrush"],
            Width = 0
        };
        var track = new Grid
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Height = 3,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(46, 255, 255, 255)),
            Visibility = pct > 0.005 ? Visibility.Visible : Visibility.Collapsed
        };
        track.Children.Add(fill);
        track.SizeChanged += (_, e) => fill.Width = e.NewSize.Width * pct;

        var frameGrid = new Grid();
        frameGrid.Children.Add(glyph);
        frameGrid.Children.Add(tag);
        frameGrid.Children.Add(track);

        thumb = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(2),
            BorderBrush = new SolidColorBrush(Colors.Transparent),
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = Windows.UI.Color.FromArgb(255, 28, 31, 37), Offset = 0 },
                    new GradientStop { Color = Windows.UI.Color.FromArgb(255, 17, 19, 23), Offset = 1 }
                }
            },
            Child = frameGrid,
            Tag = glyph
        };
        var thumbRef = thumb;
        thumb.SizeChanged += (_, e) =>
        {
            double h = Math.Round(e.NewSize.Width * 9.0 / 16.0);
            if (Math.Abs(thumbRef.Height - h) > 0.5 || double.IsNaN(thumbRef.Height)) thumbRef.Height = h;
        };

        string meta = entry.DurationSeconds > 1 && entry.PositionSeconds >= 3
            ? $"剩余 {FormatTime(Math.Max(0, entry.DurationSeconds - entry.PositionSeconds))}"
            : entry.DurationSeconds > 1
                ? $"时长 {FormatTime(entry.DurationSeconds)}"
                : "最近播放";

        var name = string.IsNullOrWhiteSpace(entry.DisplayName) ? Path.GetFileName(entry.Path) : entry.DisplayName;
        var content = new StackPanel { Spacing = 2 };
        content.Children.Add(thumb);
        content.Children.Add(new TextBlock
        {
            Text = name,
            Style = (Style)Application.Current.Resources["FmBodyText"],
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 6, 0, 0)
        });
        var metaText = new TextBlock
        {
            Text = meta,
            Style = (Style)Application.Current.Resources["FmCaptionText"]
        };
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(metaText, Microsoft.UI.Xaml.FontNumeralAlignment.Tabular);
        content.Children.Add(metaText);

        var btn = new Button
        {
            Content = content,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Top
        };
        var clear = new SolidColorBrush(Colors.Transparent);
        btn.Resources["ButtonBackgroundPointerOver"] = clear;
        btn.Resources["ButtonBackgroundPressed"] = clear;
        btn.Resources["ButtonBorderBrushPointerOver"] = clear;
        btn.Resources["ButtonBorderBrushPressed"] = clear;
        AutomationProperties.SetName(btn, $"继续观看 {name}");
        ToolTipService.SetToolTip(btn, entry.Path);

        var hover = (Brush)Application.Current.Resources["FmAccentBrush"];
        btn.PointerEntered += (_, _) => thumbRef.BorderBrush = hover;
        btn.PointerExited += (_, _) => thumbRef.BorderBrush = clear;
        var path = entry.Path;
        btn.Click += (_, _) => OpenPaths(new[] { path });
        return btn;
    }

    private void RequestNextWelcomeThumbnail()
    {
        _welcomeThumbTimer.Stop();
        while (_welcomeThumbQueue.Count > 0)
        {
            var job = _welcomeThumbQueue.Dequeue();
            if (_welcomeThumbs == null)
            {
                _welcomeThumbs = new SeekbarThumbnailService();
                _welcomeThumbs.ThumbnailReady += OnWelcomeThumbnailReady;
            }

            _welcomeThumbPendingPath = job.Path;
            _welcomeThumbPendingTarget = job.Target;
            var cached = _welcomeThumbs.RequestThumbnail(job.Path, job.Seconds, ReferenceEquals(job.Target, HeroBackdrop));
            if (cached != null)
            {
                ApplyWelcomeThumbnail(job.Target, cached);
                continue;
            }

            _welcomeThumbTimer.Start();
            return;
        }

        _welcomeThumbPendingPath = null;
        _welcomeThumbPendingTarget = null;
        ReleaseWelcomeThumbnailDecoder();
    }

    private void OnWelcomeThumbnailReady(ThumbnailFrame frame)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_welcomeThumbPendingTarget == null ||
                (frame.Width == SeekbarThumbnailService.HeroWidth) != ReferenceEquals(_welcomeThumbPendingTarget, HeroBackdrop) ||
                !string.Equals(frame.MediaPath, _welcomeThumbPendingPath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            ApplyWelcomeThumbnail(_welcomeThumbPendingTarget, frame);
            RequestNextWelcomeThumbnail();
        });
    }

    private static void ApplyWelcomeThumbnail(Border target, ThumbnailFrame frame)
    {
        try
        {
            var wb = new WriteableBitmap(frame.Width, frame.Height);
            using (var stream = wb.PixelBuffer.AsStream())
            {
                stream.Write(frame.BgraPixels, 0, frame.BgraPixels.Length);
            }
            wb.Invalidate();
            target.Background = new ImageBrush { ImageSource = wb, Stretch = Stretch.UniformToFill };
            if (target.Tag is FrameworkElement glyph)
            {
                glyph.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Welcome thumbnail render failed", ex);
        }
    }

    private void StopWelcomeThumbnails()
    {
        _welcomeThumbTimer.Stop();
        _welcomeThumbQueue.Clear();
        _welcomeThumbPendingPath = null;
        _welcomeThumbPendingTarget = null;
        ReleaseWelcomeThumbnailDecoder();
    }

    private void ReleaseWelcomeThumbnailDecoder()
    {
        var svc = _welcomeThumbs;
        if (svc == null) return;
        _welcomeThumbs = null;
        svc.ThumbnailReady -= OnWelcomeThumbnailReady;
        _ = Task.Run(svc.Dispose);
    }

    private void ClearHistoryButton_Click(object sender, RoutedEventArgs e)
    {
        _history.ClearAll();
        RefreshRecentHistory();
        ShowOsd("\uE74D", "观看记录已清除");
    }
}
