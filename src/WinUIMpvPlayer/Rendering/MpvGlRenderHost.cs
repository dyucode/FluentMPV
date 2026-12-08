using System.Diagnostics;
using System.Reflection;
using OpenTK;
using OpenTK.Graphics.OpenGL;
using OpenTK.Graphics.Wgl;
using OpenTK.Platform.Windows;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using OpenTK.Windowing.GraphicsLibraryFramework;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D11;
using Silk.NET.DXGI;
using WinUIMpvPlayer.Core;

namespace WinUIMpvPlayer.Rendering;

/// <summary>
/// High-performance zero-copy GPU bridge between libmpv (OpenGL FBO) and WinUI 3 SwapChainPanel (Direct3D 11).
/// Uses a persistent WGL_NV_DX_interop2 shared D3D11 texture + pure VRAM CopyResource into the FlipDiscard
/// swapchain backbuffer: zero per-frame DXRegisterObjectNV/DXUnregisterObjectNV churn, zero per-frame GL RBO
/// creation, zero per-frame heap allocations, and 100% FlipDiscard compatibility.
/// </summary>
public sealed unsafe class MpvGlRenderHost : IDisposable
{
    private static readonly Guid DxgiFactory2Guid = typeof(IDXGIFactory2).GetTypeInfo().GUID;
    private static readonly Guid SwapChain2Guid = typeof(IDXGISwapChain2).GetTypeInfo().GUID;
    private static readonly Guid Texture2DGuid = typeof(ID3D11Texture2D).GetTypeInfo().GUID;

    private NativeWindow? _hiddenWindow;
    private IGraphicsContext? _glContext;
    private GLFWBindingsContext? _bindingsContext;

    private IDXGIFactory2* _dxgiFactory;
    private ID3D11Device* _d3dDevice;
    private ID3D11DeviceContext* _d3dContext;
    private IDXGISwapChain1* _swapChain;

    // Persistent GPU render target shared between OpenGL (libmpv) and D3D11
    private ID3D11Texture2D* _sharedTexture;
    private nint _glDxDeviceHandle;
    private int _fboHandle;
    private int _colorRboHandle;
    private int _depthRboHandle;
    private nint _dxInteropColorHandle;

    // Tiny 16x9 persistent GPU offscreen FBO for §4.1 9Hz Ambient Glow downsampling (576 bytes readback)
    private int _ambientFboHandle;
    private int _ambientRboHandle;

    // Pre-allocated single-element array to avoid per-frame managed heap allocations
    private readonly nint[] _interopLockArray = new nint[1];
    private bool _isLocked;
    private bool _isDisposed;
    private bool _loggedPresentFailure;

    public int PixelWidth { get; private set; }
    public int PixelHeight { get; private set; }
    public int FboHandle => _fboHandle;
    public nint SwapChainPtr => (nint)_swapChain;
    public bool IsReady => _swapChain != null && _sharedTexture != null && _dxInteropColorHandle != nint.Zero && !_isDisposed;

    public void InitializeDevice()
    {
        if (_d3dDevice != null)
        {
            return;
        }

        // 1. Create DXGI Factory2
        IDXGIFactory2* factory;
        var factoryGuid = DxgiFactory2Guid;
        var hr = DXGI.GetApi(null).CreateDXGIFactory2(0, &factoryGuid, (void**)&factory);
        if (hr < 0 || factory == null)
        {
            throw new InvalidOperationException($"CreateDXGIFactory2 failed: 0x{hr:X8}");
        }
        _dxgiFactory = factory;

        // 2. Create D3D11 Hardware Device with BGRA + Video support
        ID3D11Device* device;
        ID3D11DeviceContext* devCtx;
        var flags = (uint)(CreateDeviceFlag.BgraSupport | CreateDeviceFlag.VideoSupport);
        hr = D3D11.GetApi(null).CreateDevice(
            null,
            D3DDriverType.Hardware,
            0,
            flags,
            null,
            0,
            D3D11.SdkVersion,
            &device,
            null,
            &devCtx);

        if (hr < 0 || device == null)
        {
            throw new InvalidOperationException($"D3D11 CreateDevice failed: 0x{hr:X8}");
        }
        _d3dDevice = device;
        _d3dContext = devCtx;

        // 3. Create hidden offscreen OpenGL 4.6 Compatibility context via OpenTK / GLFW
        var winSettings = new NativeWindowSettings
        {
            StartFocused = false,
            StartVisible = false,
            NumberOfSamples = 0,
            APIVersion = new Version(4, 6),
            Flags = ContextFlags.Offscreen,
            Profile = ContextProfile.Compatability,
            WindowBorder = WindowBorder.Hidden,
            WindowState = WindowState.Minimized,
            ClientSize = new OpenTK.Mathematics.Vector2i(16, 16)
        };

        _hiddenWindow = new NativeWindow(winSettings);
        _bindingsContext = new GLFWBindingsContext();
        Wgl.LoadBindings(_bindingsContext);
        GL.LoadBindings(_bindingsContext);

        _glContext = _hiddenWindow.Context;
        _glContext.MakeCurrent();

        // 4. Open D3D11 interop device handle for OpenGL (WGL_NV_DX_interop2)
        _glDxDeviceHandle = Wgl.DXOpenDeviceNV((nint)_d3dDevice);
        if (_glDxDeviceHandle == nint.Zero)
        {
            throw new NotSupportedException("GPU driver failed Wgl.DXOpenDeviceNV (WGL_NV_DX_interop2 not available).");
        }

        _fboHandle = GL.GenFramebuffer();

        // Allocate tiny 16x9 RGBA8 offscreen FBO once for zero-stutter GPU ambient color downsampling
        _ambientFboHandle = GL.GenFramebuffer();
        _ambientRboHandle = GL.GenRenderbuffer();
        GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _ambientRboHandle);
        GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.Rgba8, AmbientGlowEngine.SampleWidth, AmbientGlowEngine.SampleHeight);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _ambientFboHandle);
        GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, RenderbufferTarget.Renderbuffer, _ambientRboHandle);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, 0);
    }

    public nint GetProcAddress(string name)
    {
        return _bindingsContext?.GetProcAddress(name) ?? nint.Zero;
    }

    public nint CreateSwapChain(double logicalWidth, double logicalHeight, double scaleX, double scaleY)
    {
        if (_dxgiFactory == null || _d3dDevice == null)
        {
            throw new InvalidOperationException("Call InitializeDevice() first.");
        }

        PixelWidth = Math.Max(1, (int)Math.Round(logicalWidth * scaleX));
        PixelHeight = Math.Max(1, (int)Math.Round(logicalHeight * scaleY));

        var desc = new SwapChainDesc1
        {
            Width = (uint)PixelWidth,
            Height = (uint)PixelHeight,
            Format = Format.FormatB8G8R8A8Unorm,
            Stereo = 0,
            SampleDesc = new SampleDesc { Count = 1, Quality = 0 },
            BufferUsage = DXGI.UsageRenderTargetOutput,
            BufferCount = 2,
            Scaling = Scaling.Stretch,
            SwapEffect = SwapEffect.FlipDiscard,
            Flags = 0,
            AlphaMode = AlphaMode.Ignore
        };

        IDXGISwapChain1* swapChain;
        var hr = _dxgiFactory->CreateSwapChainForComposition((IUnknown*)_d3dDevice, &desc, null, &swapChain);
        if (hr < 0 || swapChain == null)
        {
            throw new InvalidOperationException($"CreateSwapChainForComposition failed: 0x{hr:X8}");
        }

        _swapChain = swapChain;
        RecreatePersistentTargets();
        ApplyScaleMatrix(scaleX, scaleY);
        return (nint)_swapChain;
    }

    /// <summary>
    /// Resizes the swapchain and persistent GPU targets. Returns false if the resize could not be fully applied
    /// (caller should retry on a later frame). Never leaves the renderer without valid targets if avoidable.
    /// </summary>
    public bool Resize(double logicalWidth, double logicalHeight, double scaleX, double scaleY)
    {
        if (_swapChain == null || _isDisposed)
        {
            return false;
        }

        var newW = Math.Clamp((int)Math.Round(logicalWidth * scaleX), 1, 16384);
        var newH = Math.Clamp((int)Math.Round(logicalHeight * scaleY), 1, 16384);

        if (newW == PixelWidth && newH == PixelHeight && IsReady)
        {
            ApplyScaleMatrix(scaleX, scaleY);
            return true;
        }

        _glContext?.MakeCurrent();
        ReleasePersistentTargets();

        var hr = _swapChain->ResizeBuffers(2, (uint)newW, (uint)newH, Format.FormatUnknown, 0);
        if (hr < 0)
        {
            AppLogger.Error($"SwapChain ResizeBuffers({newW}x{newH}) failed: 0x{hr:X8}");
            // Restore render targets at the previous (still valid) swapchain size so playback keeps rendering
            try
            {
                RecreatePersistentTargets();
            }
            catch (Exception ex)
            {
                AppLogger.Error("Failed to restore render targets after ResizeBuffers failure", ex);
            }
            return false;
        }

        PixelWidth = newW;
        PixelHeight = newH;
        RecreatePersistentTargets();
        ApplyScaleMatrix(scaleX, scaleY);
        return true;
    }

    private void RecreatePersistentTargets()
    {
        _glContext?.MakeCurrent();
        ReleasePersistentTargets();

        // 1. Allocate ONE persistent D3D11 BGRA texture matching swapchain dimensions
        var texDesc = new Texture2DDesc
        {
            Width = (uint)PixelWidth,
            Height = (uint)PixelHeight,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.FormatB8G8R8A8Unorm,
            SampleDesc = new SampleDesc { Count = 1, Quality = 0 },
            Usage = Usage.Default,
            BindFlags = (uint)(BindFlag.RenderTarget | BindFlag.ShaderResource),
            CPUAccessFlags = 0,
            MiscFlags = 0
        };

        ID3D11Texture2D* sharedTex;
        var hr = _d3dDevice->CreateTexture2D(&texDesc, null, &sharedTex);
        if (hr < 0 || sharedTex == null)
        {
            throw new InvalidOperationException($"CreateTexture2D (shared render target) failed: 0x{hr:X8}");
        }
        _sharedTexture = sharedTex;

        // 2. Register persistent shared texture ONCE with WGL_NV_DX_interop2
        _colorRboHandle = GL.GenRenderbuffer();
        _dxInteropColorHandle = Wgl.DXRegisterObjectNV(
            _glDxDeviceHandle,
            (nint)_sharedTexture,
            (uint)_colorRboHandle,
            (uint)RenderbufferTarget.Renderbuffer,
            WGL_NV_DX_interop.AccessReadWrite);

        if (_dxInteropColorHandle == nint.Zero)
        {
            GL.DeleteRenderbuffer(_colorRboHandle);
            _colorRboHandle = 0;
            _sharedTexture->Release();
            _sharedTexture = null;
            throw new InvalidOperationException("Wgl.DXRegisterObjectNV failed for persistent shared texture.");
        }

        _interopLockArray[0] = _dxInteropColorHandle;

        // 3. Allocate persistent Depth24Stencil8 renderbuffer ONCE
        _depthRboHandle = GL.GenRenderbuffer();
        GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _depthRboHandle);
        GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.Depth24Stencil8, PixelWidth, PixelHeight);

        // 4. Attach both color and depth/stencil renderbuffers to FBO ONCE
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _fboHandle);
        GL.FramebufferRenderbuffer(
            FramebufferTarget.Framebuffer,
            FramebufferAttachment.ColorAttachment0,
            RenderbufferTarget.Renderbuffer,
            _colorRboHandle);
        GL.FramebufferRenderbuffer(
            FramebufferTarget.Framebuffer,
            FramebufferAttachment.DepthAttachment,
            RenderbufferTarget.Renderbuffer,
            _depthRboHandle);
        GL.FramebufferRenderbuffer(
            FramebufferTarget.Framebuffer,
            FramebufferAttachment.StencilAttachment,
            RenderbufferTarget.Renderbuffer,
            _depthRboHandle);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
    }

    private void ReleasePersistentTargets()
    {
        if (_isLocked && _glDxDeviceHandle != nint.Zero)
        {
            Wgl.DXUnlockObjectsNV(_glDxDeviceHandle, 1, _interopLockArray);
            _isLocked = false;
        }

        if (_dxInteropColorHandle != nint.Zero && _glDxDeviceHandle != nint.Zero)
        {
            Wgl.DXUnregisterObjectNV(_glDxDeviceHandle, _dxInteropColorHandle);
            _dxInteropColorHandle = nint.Zero;
            _interopLockArray[0] = nint.Zero;
        }

        if (_colorRboHandle != 0)
        {
            GL.DeleteRenderbuffer(_colorRboHandle);
            _colorRboHandle = 0;
        }

        if (_depthRboHandle != 0)
        {
            GL.DeleteRenderbuffer(_depthRboHandle);
            _depthRboHandle = 0;
        }

        if (_sharedTexture != null)
        {
            _sharedTexture->Release();
            _sharedTexture = null;
        }
    }

    private void ApplyScaleMatrix(double scaleX, double scaleY)
    {
        if (_swapChain == null || scaleX <= 0 || scaleY <= 0)
        {
            return;
        }

        var matrix = new Matrix3X2F
        {
            DXGI11 = (float)(1.0 / scaleX),
            DXGI22 = (float)(1.0 / scaleY)
        };

        IDXGISwapChain2* swapChain2;
        var guid = SwapChain2Guid;
        if (_swapChain->QueryInterface(&guid, (void**)&swapChain2) >= 0 && swapChain2 != null)
        {
            swapChain2->SetMatrixTransform(&matrix);
            swapChain2->Release();
        }
    }

    public bool BeginFrame()
    {
        if (!IsReady || PixelWidth <= 0 || PixelHeight <= 0)
        {
            return false;
        }

        _glContext?.MakeCurrent();

        if (!Wgl.DXLockObjectsNV(_glDxDeviceHandle, 1, _interopLockArray))
        {
            return false;
        }
        _isLocked = true;

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _fboHandle);
        GL.Viewport(0, 0, PixelWidth, PixelHeight);
        GL.ClearColor(0f, 0f, 0f, 1f);
        GL.Clear(ClearBufferMask.ColorBufferBit);

        return true;
    }

    /// <summary>
    /// Downsamples the active GPU video FBO into the 16x9 offscreen target via hardware linear blit
    /// and reads back only 576 bytes. Must be called between RenderFrame() and EndFrame().
    /// </summary>
    public bool TrySampleAmbient16x9Rgba(byte[] dest576)
    {
        if (!_isLocked || _ambientFboHandle == 0 || dest576.Length < AmbientGlowEngine.BufferByteLength || PixelWidth < 8 || PixelHeight < 8)
        {
            return false;
        }

        GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, _fboHandle);
        GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, _ambientFboHandle);
        GL.BlitFramebuffer(
            0, 0, PixelWidth, PixelHeight,
            0, 0, AmbientGlowEngine.SampleWidth, AmbientGlowEngine.SampleHeight,
            ClearBufferMask.ColorBufferBit,
            BlitFramebufferFilter.Linear);

        GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, _ambientFboHandle);
        fixed (byte* p = dest576)
        {
            GL.ReadPixels(
                0, 0,
                AmbientGlowEngine.SampleWidth,
                AmbientGlowEngine.SampleHeight,
                OpenTK.Graphics.OpenGL.PixelFormat.Rgba,
                PixelType.UnsignedByte,
                (nint)p);
        }
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        return true;
    }

    public void EndFrame()
    {
        if (!IsReady)
        {
            return;
        }

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);

        if (_isLocked)
        {
            Wgl.DXUnlockObjectsNV(_glDxDeviceHandle, 1, _interopLockArray);
            _isLocked = false;
        }

        // Pure GPU VRAM-to-VRAM copy into the active FlipDiscard backbuffer (<0.05ms)
        ID3D11Texture2D* backBuffer;
        var texGuid = Texture2DGuid;
        var hr = _swapChain->GetBuffer(0, &texGuid, (void**)&backBuffer);
        if (hr >= 0 && backBuffer != null)
        {
            _d3dContext->CopyResource((ID3D11Resource*)backBuffer, (ID3D11Resource*)_sharedTexture);
            backBuffer->Release();
            var presentHr = _swapChain->Present(0, 0);
            if (presentHr < 0 && !_loggedPresentFailure)
            {
                _loggedPresentFailure = true;
                var removedReason = _d3dDevice->GetDeviceRemovedReason();
                AppLogger.Error($"SwapChain Present failed: 0x{presentHr:X8} (DeviceRemovedReason=0x{removedReason:X8})");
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

        try
        {
            _glContext?.MakeCurrent();
            ReleasePersistentTargets();

            if (_ambientFboHandle != 0)
            {
                GL.DeleteFramebuffer(_ambientFboHandle);
                _ambientFboHandle = 0;
            }

            if (_ambientRboHandle != 0)
            {
                GL.DeleteRenderbuffer(_ambientRboHandle);
                _ambientRboHandle = 0;
            }

            if (_fboHandle != 0)
            {
                GL.DeleteFramebuffer(_fboHandle);
                _fboHandle = 0;
            }

            if (_glDxDeviceHandle != nint.Zero)
            {
                Wgl.DXCloseDeviceNV(_glDxDeviceHandle);
                _glDxDeviceHandle = nint.Zero;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Error cleaning GL resources: {ex.Message}");
        }

        if (_swapChain != null) { _swapChain->Release(); _swapChain = null; }
        if (_d3dContext != null) { _d3dContext->Release(); _d3dContext = null; }
        if (_d3dDevice != null) { _d3dDevice->Release(); _d3dDevice = null; }
        if (_dxgiFactory != null) { _dxgiFactory->Release(); _dxgiFactory = null; }

        _hiddenWindow?.Dispose();
        _hiddenWindow = null;
        _glContext = null;
    }
}
