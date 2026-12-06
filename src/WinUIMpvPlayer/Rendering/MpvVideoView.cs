using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinRT;
using WinUIMpvPlayer.Core;

namespace WinUIMpvPlayer.Rendering;

/// <summary>
/// A native WinUI 3 control hosting hardware-accelerated libmpv video inside a SwapChainPanel.
/// Allows arbitrary XAML acrylic/glass overlays directly on top of the video surface without airspace issues.
/// </summary>
public sealed class MpvVideoView : Grid, IDisposable
{
    private readonly SwapChainPanel _swapChainPanel;
    private readonly MpvGlRenderHost _renderHost = new();
    private MpvPlayerEngine? _engine;

    private int _needsRender;
    private bool _forceRedraw;
    private bool _isAttached;
    private bool _isDisposed;
    private bool _loggedFirstFrame;
    private TimeSpan _lastRenderingTime = TimeSpan.FromSeconds(-1);

    public bool IsRenderInitialized { get; private set; }
    public string? InitializationError { get; private set; }

    public MpvVideoView()
    {
        // Explicit transparent background guarantees WinUI 3 hit-tests pointer moves across the entire video canvas
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _swapChainPanel = new SwapChainPanel
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        Children.Add(_swapChainPanel);

        Loaded += OnLoaded;
        SizeChanged += OnSizeChanged;
        _swapChainPanel.CompositionScaleChanged += OnCompositionScaleChanged;
    }

    public void AttachEngine(MpvPlayerEngine engine)
    {
        if (_engine != null)
        {
            _engine.RenderFrameRequested -= OnMpvRenderRequested;
        }

        _engine = engine;
        _engine.RenderFrameRequested += OnMpvRenderRequested;
        TryInitializeRendering();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        TryInitializeRendering();
    }

    private void TryInitializeRendering()
    {
        if (IsRenderInitialized || _isDisposed || _engine is not { IsInitialized: true })
        {
            return;
        }

        if (ActualWidth <= 0 || ActualHeight <= 0)
        {
            return;
        }

        try
        {
            _renderHost.InitializeDevice();
            var swapChainPtr = _renderHost.CreateSwapChain(
                ActualWidth,
                ActualHeight,
                _swapChainPanel.CompositionScaleX,
                _swapChainPanel.CompositionScaleY);

            var nativePanel = _swapChainPanel.As<ISwapChainPanelNative>();
            var hr = nativePanel.SetSwapChain(swapChainPtr);
            if (hr < 0)
            {
                throw new InvalidOperationException($"ISwapChainPanelNative.SetSwapChain failed: 0x{hr:X8}");
            }

            _engine.InitializeRenderContext(_renderHost.GetProcAddress);

            IsRenderInitialized = true;
            _forceRedraw = true;
            AppLogger.Info($"SwapChainPanel + WGL_NV_DX_interop2 initialized logical=({ActualWidth:F0}x{ActualHeight:F0}) scale=({_swapChainPanel.CompositionScaleX:F2},{_swapChainPanel.CompositionScaleY:F2}) pixel=({_renderHost.PixelWidth}x{_renderHost.PixelHeight}).");

            if (!_isAttached)
            {
                CompositionTarget.Rendering += OnCompositionRendering;
                _isAttached = true;
            }
        }
        catch (Exception ex)
        {
            InitializationError = ex.Message;
            AppLogger.Error("MpvVideoView initialization error", ex);
            Debug.WriteLine($"MpvVideoView initialization error: {ex}");
        }
    }

    private void OnMpvRenderRequested()
    {
        Interlocked.Exchange(ref _needsRender, 1);
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!IsRenderInitialized)
        {
            TryInitializeRendering();
            return;
        }

        if (e.NewSize.Width > 0 && e.NewSize.Height > 0)
        {
            _renderHost.Resize(
                e.NewSize.Width,
                e.NewSize.Height,
                _swapChainPanel.CompositionScaleX,
                _swapChainPanel.CompositionScaleY);
            _forceRedraw = true;
        }
    }

    private void OnCompositionScaleChanged(SwapChainPanel sender, object args)
    {
        if (IsRenderInitialized && ActualWidth > 0 && ActualHeight > 0)
        {
            _renderHost.Resize(ActualWidth, ActualHeight, sender.CompositionScaleX, sender.CompositionScaleY);
            _forceRedraw = true;
        }
    }

    private void OnCompositionRendering(object? sender, object e)
    {
        if (!IsRenderInitialized || _isDisposed || _engine is not { HasRenderContext: true })
        {
            return;
        }

        if (e is RenderingEventArgs args && args.RenderingTime == _lastRenderingTime)
        {
            return;
        }
        if (e is RenderingEventArgs renderingArgs)
        {
            _lastRenderingTime = renderingArgs.RenderingTime;
        }

        var mpvRequested = Interlocked.Exchange(ref _needsRender, 0) != 0;
        var shouldUpdate = mpvRequested && _engine.ShouldRenderFrame();

        if (!shouldUpdate && !_forceRedraw)
        {
            return;
        }

        _forceRedraw = false;

        if (_renderHost.BeginFrame())
        {
            try
            {
                _engine.RenderFrame(_renderHost.FboHandle, _renderHost.PixelWidth, _renderHost.PixelHeight);
                if (!_loggedFirstFrame && _engine.HasMedia)
                {
                    _loggedFirstFrame = true;
                    AppLogger.Info($"First video frame rendered ({_renderHost.PixelWidth}x{_renderHost.PixelHeight}).");
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("Transient render frame error", ex);
            }
            finally
            {
                _renderHost.EndFrame();
                _engine.ReportSwap();
            }
        }
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }
        _isDisposed = true;

        if (_isAttached)
        {
            CompositionTarget.Rendering -= OnCompositionRendering;
            _isAttached = false;
        }

        if (_engine != null)
        {
            _engine.RenderFrameRequested -= OnMpvRenderRequested;
            _engine.FreeRenderContext();
        }

        _renderHost.Dispose();
    }
}
