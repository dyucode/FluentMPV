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
/// Welcome screen · "Stage" layout (approved prototype A):
/// title + primary actions, continue-watching row with real decoded frames, keyboard hints.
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

    private void SetWelcomeVisible(bool visible)
    {
        WelcomeOverlay.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        WelcomeSettingsButton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        TopUtilityPills.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
        if (!visible)
        {
            StopWelcomeThumbnails();
        }
    }

    private void BuildWelcomeHints()
    {
        WelcomeHints.Children.Clear();
        var items = new (string[] Keys, string Label)[]
        {
            (new[] { "Space" }, "播放/暂停"),
            (new[] { "←", "→" }, "快退/快进"),
            (new[] { "S" }, "字幕"),
            (new[] { "I" }, "播放信息"),
            (new[] { "F" }, "全屏")
        };

        foreach (var (keys, label) in items)
        {
            var group = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            foreach (var k in keys)
            {
                group.Children.Add(CreateKeycap(k));
            }
            group.Children.Add(new TextBlock
            {
                Text = label,
                Style = (Style)Application.Current.Resources["FmCaptionText"],
                Foreground = (Brush)Application.Current.Resources["FmFaintTextBrush"],
                VerticalAlignment = VerticalAlignment.Center
            });
            WelcomeHints.Children.Add(group);
        }

        WelcomeHints.Children.Add(new TextBlock
        {
            Text = "·",
            Style = (Style)Application.Current.Resources["FmCaptionText"],
            Foreground = (Brush)Application.Current.Resources["FmFaintTextBrush"],
            VerticalAlignment = VerticalAlignment.Center
        });

        var defaultBtn = new Button { Content = "设为默认播放器", Style = (Style)Application.Current.Resources["FmTextButtonStyle"], Padding = new Thickness(6, 2, 6, 2) };
        defaultBtn.Click += OpenDefaultAppsButton_Click;
        var licenseBtn = new Button { Content = "开源许可", Style = (Style)Application.Current.Resources["FmTextButtonStyle"], Padding = new Thickness(6, 2, 6, 2) };
        licenseBtn.Click += OpenLicensesButton_Click;
        WelcomeHints.Children.Add(defaultBtn);
        WelcomeHints.Children.Add(licenseBtn);
    }

    private static Border CreateKeycap(string key) => new()
    {
        Background = (Brush)Application.Current.Resources["FmSurfaceBrush"],
        BorderBrush = (Brush)Application.Current.Resources["FmLineBrush"],
        BorderThickness = new Thickness(0, 0, 0, 1),
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(6, 1, 6, 1),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock
        {
            Text = key,
            FontFamily = (FontFamily)Application.Current.Resources["MonoFont"],
            FontSize = 12,
            Foreground = (Brush)Application.Current.Resources["FmMutedTextBrush"]
        }
    };

    private void RefreshRecentHistory()
    {
        StopWelcomeThumbnails();
        WelcomeRecentGrid.Children.Clear();

        var recent = _history.GetRecent(4);
        RecentHistorySection.Visibility = recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        for (int i = 0; i < recent.Count; i++)
        {
            var entry = recent[i];
            var card = BuildRecentCard(entry, out var thumb);
            Grid.SetColumn(card, i);
            WelcomeRecentGrid.Children.Add(card);

            if (!AudioOnlyExtensions.Contains(Path.GetExtension(entry.Path)) &&
                SeekbarThumbnailService.CanGenerateForPath(entry.Path))
            {
                _welcomeThumbQueue.Enqueue((entry.Path, PickThumbnailSecond(entry), thumb));
            }
        }

        RequestNextWelcomeThumbnail();
    }

    private static double PickThumbnailSecond(WatchHistoryEntry entry)
    {
        double dur = entry.DurationSeconds;
        double pos = entry.PositionSeconds;
        if (dur <= 1) return 10;
        if (pos < 3 || pos > dur * 0.97) return Math.Max(1, dur * 0.25);
        return pos;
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

        string meta;
        if (entry.DurationSeconds > 1 && entry.PositionSeconds >= 3)
        {
            meta = $"剩余 {FormatTime(Math.Max(0, entry.DurationSeconds - entry.PositionSeconds))}";
        }
        else if (entry.DurationSeconds > 1)
        {
            meta = $"时长 {FormatTime(entry.DurationSeconds)}";
        }
        else
        {
            meta = "最近播放";
        }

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

        var hover = new SolidColorBrush(Windows.UI.Color.FromArgb(180, 255, 255, 255));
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
            var cached = _welcomeThumbs.RequestThumbnail(job.Path, job.Seconds);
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
