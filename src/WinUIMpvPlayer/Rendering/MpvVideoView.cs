using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinRT;
using WinUIMpvPlayer.Core;

namespace WinUIMpvPlayer.Rendering;

/// <summary>
/// A native WinUI 3 control hosting hardware-accelerated libmpv video inside a SwapChainPanel.
/// Uses an auto-sleeping VSync render loop and deferred coalesced SwapChain resizing so rapid
/// Fullscreen / PiP / window resize transitions never race with D3D11 ResizeBuffers or WGL interop.
/// </summary>
public sealed class MpvVideoView : Grid, IDisposable
{
    private const int IdleTicksBeforeSleep = 20;

    private readonly SwapChainPanel _swapChainPanel;
    private readonly MpvGlRenderHost _renderHost = new();
    private MpvPlayerEngine? _engine;

    private int _needsRender;
    private int _wakeQueued;
    private int _idleTicks;
    private bool _forceRedraw;
    private bool _isAttached;
    private bool _isDisposed;
    private bool _loggedFirstFrame;
    private TimeSpan _lastRenderingTime = TimeSpan.FromSeconds(-1);

    // Deferred resize state (coalesced & applied cleanly on the render tick, never mid-XAML-layout)
    private bool _hasPendingResize;
    private double _pendingLogicalWidth;
    private double _pendingLogicalHeight;
    private double _pendingScaleX = 1.0;
    private double _pendingScaleY = 1.0;

    public bool IsRenderInitialized { get; private set; }
    public string? InitializationError { get; private set; }
    public long TotalFramesRendered { get; private set; }
    public bool AmbientSamplingEnabled { get; set; } = true;

    private readonly byte[] _ambientRgbaBuffer = new byte[AmbientGlowEngine.BufferByteLength];
    private long _lastAmbientSampleTickMs;

    public event Action<byte[]>? AmbientFrameSampled;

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

            EnsureRenderLoopAttached();
        }
        catch (Exception ex)
        {
            InitializationError = ex.Message;
            AppLogger.Error("MpvVideoView initialization error", ex);
            Debug.WriteLine($"MpvVideoView initialization error: {ex}");
        }
    }

    private void EnsureRenderLoopAttached()
    {
        if (_isDisposed || !IsRenderInitialized || _isAttached)
        {
            return;
        }

        _idleTicks = 0;
        CompositionTarget.Rendering += OnCompositionRendering;
        _isAttached = true;
    }

    private void DetachRenderLoop()
    {
        if (!_isAttached)
        {
            return;
        }

        CompositionTarget.Rendering -= OnCompositionRendering;
        _isAttached = false;
    }

    private void OnMpvRenderRequested()
    {
        Interlocked.Exchange(ref _needsRender, 1);

        // If the VSync loop went to sleep while paused/idle, wake it back up once on the UI thread
        if (!_isAttached && !_isDisposed && Interlocked.CompareExchange(ref _wakeQueued, 1, 0) == 0)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                Interlocked.Exchange(ref _wakeQueued, 0);
                EnsureRenderLoopAttached();
            });
        }
    }

    private void QueueDeferredResize(double width, double height, double scaleX, double scaleY)
    {
        if (width < 4 || height < 4 || scaleX <= 0 || scaleY <= 0)
        {
            return;
        }

        _pendingLogicalWidth = width;
        _pendingLogicalHeight = height;
        _pendingScaleX = scaleX;
        _pendingScaleY = scaleY;
        _hasPendingResize = true;
        _forceRedraw = true;
        EnsureRenderLoopAttached();
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!IsRenderInitialized)
        {
            TryInitializeRendering();
            return;
        }

        if (e.NewSize.Width >= 4 && e.NewSize.Height >= 4)
        {
            QueueDeferredResize(
                e.NewSize.Width,
                e.NewSize.Height,
                _swapChainPanel.CompositionScaleX,
                _swapChainPanel.CompositionScaleY);
        }
    }

    private void OnCompositionScaleChanged(SwapChainPanel sender, object args)
    {
        if (IsRenderInitialized && ActualWidth >= 4 && ActualHeight >= 4)
        {
            QueueDeferredResize(ActualWidth, ActualHeight, sender.CompositionScaleX, sender.CompositionScaleY);
        }
    }

    private void OnCompositionRendering(object? sender, object e)
    {
        if (!IsRenderInitialized || _isDisposed || _engine is not { HasRenderContext: true })
        {
            DetachRenderLoop();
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

        // Apply any coalesced SwapChain resize safely here (outside WinUI layout passes)
        if (_hasPendingResize)
        {
            _hasPendingResize = false;
            try
            {
                if (!_renderHost.Resize(_pendingLogicalWidth, _pendingLogicalHeight, _pendingScaleX, _pendingScaleY))
                {
                    // Retry on next frame if DWM presenter transition was still in flight
                    _hasPendingResize = true;
                    return;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("Deferred SwapChain resize error", ex);
                return;
            }
        }

        var mpvRequested = Interlocked.Exchange(ref _needsRender, 0) != 0;
        var shouldUpdate = mpvRequested && _engine.ShouldRenderFrame();

        if (!shouldUpdate && !_forceRedraw)
        {
            // Auto-sleep the VSync callback when paused or idle so CPU stays at 0%
            if (++_idleTicks >= IdleTicksBeforeSleep && (!_engine.HasMedia || _engine.IsPaused))
            {
                DetachRenderLoop();
            }
            return;
        }

        _idleTicks = 0;
        _forceRedraw = false;

        try
        {
            if (_renderHost.BeginFrame())
            {
                try
                {
                    _engine.RenderFrame(_renderHost.FboHandle, _renderHost.PixelWidth, _renderHost.PixelHeight);
                    TotalFramesRendered++;

                    // §4.1 Throttled ~9Hz (110ms) GPU 16x9 ambient color readback (576 bytes, zero 4K readback)
                    if (AmbientSamplingEnabled && AmbientFrameSampled != null)
                    {
                        long nowTick = Environment.TickCount64;
                        if (nowTick - _lastAmbientSampleTickMs >= 110)
                        {
                            _lastAmbientSampleTickMs = nowTick;
                            if (_renderHost.TrySampleAmbient16x9Rgba(_ambientRgbaBuffer))
                            {
                                AmbientFrameSampled.Invoke(_ambientRgbaBuffer);
                            }
                        }
                    }
                    if (!_loggedFirstFrame && _engine.HasMedia)
                    {
                        _loggedFirstFrame = true;
                        AppLogger.Info($"First video frame rendered ({_renderHost.PixelWidth}x{_renderHost.PixelHeight}).");
                    }
                }
                finally
                {
                    _renderHost.EndFrame();
                    _engine.ReportSwap();
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("Transient render frame error", ex);
        }
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }
        _isDisposed = true;

        DetachRenderLoop();

        if (_engine != null)
        {
            _engine.RenderFrameRequested -= OnMpvRenderRequested;
            _engine.FreeRenderContext();
        }

        _renderHost.Dispose();
    }
}
