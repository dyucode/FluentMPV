using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using WinUIMpvPlayer.Core;

namespace WinUIMpvPlayer.UI;

/// <summary>
/// Playback info panel (YouTube "Stats for nerds" density, modern glass style):
/// right-aligned muted labels, tabular values, live bitrate / read-activity / buffer graphs, draggable.
/// </summary>
public sealed partial class MainWindow
{
    private const int StatsGraphSamples = 60;
    private readonly Queue<double> _bitrateHistory = new();
    private readonly Queue<double> _readHistory = new();
    private readonly Queue<double> _bufferHistory = new();
    private bool _isDraggingStats;
    private Windows.Foundation.Point _statsDragStart;
    private Thickness _statsDragOrigin;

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

        var s = _engine.GetStatsSnapshot(cpuPct, ramMB);
        var inv = CultureInfo.InvariantCulture;

        // File / container
        var fileName = string.IsNullOrWhiteSpace(s.FileName) ? "—" : s.FileName;
        StatFile.Text = string.IsNullOrWhiteSpace(s.FileFormat) ? fileName : $"{fileName} / {s.FileFormat}";

        // Viewport / frames
        double scale = RootGrid.XamlRoot?.RasterizationScale ?? 1.0;
        int vw = (int)Math.Round(VideoView.ActualWidth);
        int vh = (int)Math.Round(VideoView.ActualHeight);
        string frames = s.EstimatedFrameNumber > 0
            ? $"丢帧 {s.DroppedFrames} / 共 {s.EstimatedFrameNumber}"
            : $"丢帧 {s.DroppedFrames}";
        StatViewport.Text = string.Create(inv, $"{vw}×{vh}×{scale:0.00} / {frames}");

        // Current / source resolution
        string fps = s.EstimatedFps > 0.1 ? s.EstimatedFps.ToString("0.###", inv) : s.ContainerFps > 0.1 ? s.ContainerFps.ToString("0.###", inv) : "—";
        string cur = s.DisplayWidth > 0 ? $"{s.DisplayWidth}×{s.DisplayHeight}" : "—";
        string src = s.VideoWidth > 0 ? $"{s.VideoWidth}×{s.VideoHeight}@{fps}" : "—";
        StatRes.Text = $"{cur} / {src}";

        // Volume
        StatVolume.Text = _engine.IsMuted ? $"{Math.Round(_engine.Volume)}% (静音)" : $"{Math.Round(_engine.Volume)}%";

        // Codecs
        string v = string.IsNullOrWhiteSpace(s.VideoCodec) ? "—" : s.VideoCodec;
        string a = string.IsNullOrWhiteSpace(s.AudioCodec) ? "无音频" : s.AudioCodec;
        if (s.AudioChannels > 0) a += $" {s.AudioChannels}ch";
        if (s.AudioSampleRateHz > 0) a += string.Create(inv, $" · {s.AudioSampleRateHz / 1000.0:0.#} kHz");
        StatCodec.Text = $"{v} / {a}";

        // Color
        string color = string.Join(" · ", new[] { s.PixelFormat, s.ColorPrimaries, s.ColorGamma }.Where(x => !string.IsNullOrWhiteSpace(x)));
        StatColor.Text = string.IsNullOrWhiteSpace(color) ? "—" : color;

        // Decoder / output
        string dec = s.IsHardwareDecoding ? $"{s.HwdecCurrent}（GPU）" : "软件解码（CPU）";
        string vo = string.IsNullOrWhiteSpace(s.CurrentVo) ? "libmpv" : s.CurrentVo;
        StatDecoder.Text = string.Create(inv, $"{dec} / {vo} · CPU {s.ProcessCpuPercent:0.0}% · {s.ProcessMemoryMB:0} MB");

        // Live graphs
        double kbps = s.VideoBitrateBps / 1000.0;
        double readKB = s.CacheSpeedBytesPerSec / 1024.0;
        PushSample(_bitrateHistory, Math.Max(0, kbps));
        PushSample(_readHistory, Math.Max(0, readKB));
        PushSample(_bufferHistory, Math.Max(0, s.CacheAheadSeconds));
        StatBitrate.Text = kbps > 0 ? string.Create(inv, $"{kbps:0} Kbps") : "—";
        StatRead.Text = string.Create(inv, $"{readKB:0} KB/s");
        StatBuffer.Text = string.Create(inv, $"{s.CacheAheadSeconds:0.00} s");
        DrawBarGraph(BitrateGraph, _bitrateHistory, 0.9);
        DrawBarGraph(ReadGraph, _readHistory, 1.0);
        DrawAreaGraph(BufferGraph, _bufferHistory);

        // A/V sync + display
        string disp = s.DisplayFps > 1 ? string.Create(inv, $" · 显示 {s.DisplayFps:0.##} Hz") : string.Empty;
        StatSync.Text = string.Create(inv, $"{s.AvSyncSeconds:+0.000;-0.000;0.000} s{disp}");

        StatDate.Text = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", inv);

        if (_engine.VideoWidth > 0 && _engine.VideoHeight > 0)
        {
            EngineInfoText.Text = $"libmpv · {_engine.VideoWidth}×{_engine.VideoHeight} · {s.DecoderDisplayText}";
        }
    }

    private static void PushSample(Queue<double> q, double value)
    {
        q.Enqueue(double.IsFinite(value) ? value : 0);
        while (q.Count > StatsGraphSamples) q.Dequeue();
    }

    private static SolidColorBrush AccentBrush(double alpha)
    {
        var c = ((SolidColorBrush)Application.Current.Resources["FmAccentBrush"]).Color;
        return new SolidColorBrush(Windows.UI.Color.FromArgb((byte)Math.Round(255 * alpha), c.R, c.G, c.B));
    }

    private static void DrawBarGraph(Canvas canvas, Queue<double> samples, double alpha)
    {
        double w = canvas.Width, h = canvas.Height;
        double max = Math.Max(1e-6, samples.DefaultIfEmpty(0).Max());
        double barW = w / StatsGraphSamples;

        var brush = AccentBrush(alpha);
        while (canvas.Children.Count < StatsGraphSamples)
        {
            canvas.Children.Add(new Rectangle { Fill = brush });
        }

        int offset = StatsGraphSamples - samples.Count;
        int i = 0;
        foreach (UIElement child in canvas.Children)
        {
            var rect = (Rectangle)child;
            rect.Fill = brush;
            int sampleIndex = i - offset;
            double val = sampleIndex >= 0 ? samples.ElementAt(sampleIndex) : 0;
            double bh = val <= 0 ? 0 : Math.Max(1, h * (val / max));
            rect.Width = Math.Max(1, barW - 1);
            rect.Height = bh;
            Canvas.SetLeft(rect, i * barW);
            Canvas.SetTop(rect, h - bh);
            i++;
        }
    }

    private static void DrawAreaGraph(Canvas canvas, Queue<double> samples)
    {
        double w = canvas.Width, h = canvas.Height;
        double max = Math.Max(1, samples.DefaultIfEmpty(0).Max() * 1.1);
        Polygon poly;
        if (canvas.Children.Count == 0)
        {
            poly = new Polygon { Fill = AccentBrush(0.55) };
            canvas.Children.Add(poly);
        }
        else
        {
            poly = (Polygon)canvas.Children[0];
            poly.Fill = AccentBrush(0.55);
        }

        var pts = new PointCollection { new Windows.Foundation.Point(0, h) };
        int offset = StatsGraphSamples - samples.Count;
        double step = w / (StatsGraphSamples - 1);
        int i = 0;
        foreach (var val in samples)
        {
            double x = (i + offset) * step;
            pts.Add(new Windows.Foundation.Point(x, h - h * Math.Clamp(val / max, 0, 1)));
            i++;
        }
        pts.Add(new Windows.Foundation.Point(w, h));
        poly.Points = pts;
    }

    // --- Drag to reposition ---
    private void StatsOverlay_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (IsInsideButton(e.OriginalSource as DependencyObject)) return;
        _isDraggingStats = true;
        _statsDragStart = e.GetCurrentPoint(RootGrid).Position;
        _statsDragOrigin = StatsForNerdsOverlay.Margin;
        StatsForNerdsOverlay.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void StatsOverlay_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDraggingStats) return;
        var p = e.GetCurrentPoint(RootGrid).Position;
        double maxLeft = Math.Max(0, RootGrid.ActualWidth - StatsForNerdsOverlay.ActualWidth);
        double maxTop = Math.Max(40, RootGrid.ActualHeight - StatsForNerdsOverlay.ActualHeight);
        double left = Math.Clamp(_statsDragOrigin.Left + p.X - _statsDragStart.X, 0, maxLeft);
        double top = Math.Clamp(_statsDragOrigin.Top + p.Y - _statsDragStart.Y, 40, maxTop);
        StatsForNerdsOverlay.Margin = new Thickness(left, top, 0, 0);
        e.Handled = true;
    }

    private void StatsOverlay_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDraggingStats) return;
        _isDraggingStats = false;
        StatsForNerdsOverlay.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void StatsOverlay_PointerCaptureLost(object sender, PointerRoutedEventArgs e) => _isDraggingStats = false;

    private static bool IsInsideButton(DependencyObject? node)
    {
        while (node != null)
        {
            if (node is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase) return true;
            if (node is Border b && b.Name == "StatsForNerdsOverlay") return false;
            node = VisualTreeHelper.GetParent(node);
        }
        return false;
    }
}
