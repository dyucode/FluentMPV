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

namespace WinUIMpvPlayer.Rendering;

/// <summary>
/// Zero-copy GPU bridge between libmpv (OpenGL FBO) and WinUI 3 SwapChainPanel (Direct3D 11)
/// using WGL_NV_DX_interop2 with persistent Depth/Color renderbuffers (zero per-frame VRAM churn).
/// </summary>
public sealed unsafe class MpvGlRenderHost : IDisposable
{
    private struct CachedBackBuffer
    {
        public nint TexturePtr;
        public int ColorRbo;
        public nint InteropHandle;
    }

    private NativeWindow? _hiddenWindow;
    private IGraphicsContext? _glContext;
    private IBindingsContext? _bindingsContext;

    private IDXGIFactory2* _dxgiFactory;
    private ID3D11Device* _d3dDevice;
    private ID3D11DeviceContext* _d3dContext;
    private IDXGISwapChain1* _swapChain;

    private nint _glDxDeviceHandle;
    private int _fboHandle;
    private int _depthRboHandle;
    private readonly CachedBackBuffer[] _cache = new CachedBackBuffer[2];
    private int _nextCacheEvictIndex;
    private nint _lockedInteropHandle;

    private bool _isDisposed;

    public int PixelWidth { get; private set; }
    public int PixelHeight { get; private set; }
    public int FboHandle => _fboHandle;
    public nint SwapChainPtr => (nint)_swapChain;
    public bool IsReady => _swapChain != null && _glDxDeviceHandle != nint.Zero && !_isDisposed;

    public void InitializeDevice()
    {
        if (_d3dDevice != null)
        {
            return;
        }

        // 1. Create DXGI Factory2
        IDXGIFactory2* factory;
        var factoryGuid = typeof(IDXGIFactory2).GetTypeInfo().GUID;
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
        RecreateDepthBuffer();
        ApplyScaleMatrix(scaleX, scaleY);
        return (nint)_swapChain;
    }

    public void Resize(double logicalWidth, double logicalHeight, double scaleX, double scaleY)
    {
        if (_swapChain == null || _isDisposed)
        {
            return;
        }

        var newW = Math.Max(1, (int)Math.Round(logicalWidth * scaleX));
        var newH = Math.Max(1, (int)Math.Round(logicalHeight * scaleY));

        if (newW == PixelWidth && newH == PixelHeight)
        {
            ApplyScaleMatrix(scaleX, scaleY);
            return;
        }

        PixelWidth = newW;
        PixelHeight = newH;

        // Must release all WGL-DX registered buffer handles BEFORE ResizeBuffers!
        _glContext?.MakeCurrent();
        ClearRenderTargets();

        var hr = _swapChain->ResizeBuffers(2, (uint)PixelWidth, (uint)PixelHeight, Format.FormatUnknown, 0);
        if (hr < 0)
        {
            Debug.WriteLine($"SwapChain ResizeBuffers failed: 0x{hr:X8}");
            return;
        }

        RecreateDepthBuffer();
        ApplyScaleMatrix(scaleX, scaleY);
    }

    private void RecreateDepthBuffer()
    {
        _glContext?.MakeCurrent();
        if (_depthRboHandle != 0)
        {
            GL.DeleteRenderbuffer(_depthRboHandle);
            _depthRboHandle = 0;
        }

        _depthRboHandle = GL.GenRenderbuffer();
        GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _depthRboHandle);
        GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.Depth24Stencil8, PixelWidth, PixelHeight);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _fboHandle);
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

    private void ClearRenderTargets()
    {
        if (_lockedInteropHandle != nint.Zero && _glDxDeviceHandle != nint.Zero)
        {
            Wgl.DXUnlockObjectsNV(_glDxDeviceHandle, 1, new[] { _lockedInteropHandle });
            _lockedInteropHandle = nint.Zero;
        }

        for (int i = 0; i < _cache.Length; i++)
        {
            if (_cache[i].InteropHandle != nint.Zero && _glDxDeviceHandle != nint.Zero)
            {
                Wgl.DXUnregisterObjectNV(_glDxDeviceHandle, _cache[i].InteropHandle);
            }
            if (_cache[i].ColorRbo != 0)
            {
                GL.DeleteRenderbuffer(_cache[i].ColorRbo);
            }
            _cache[i] = default;
        }

        if (_depthRboHandle != 0)
        {
            GL.DeleteRenderbuffer(_depthRboHandle);
            _depthRboHandle = 0;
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
        var guid = typeof(IDXGISwapChain2).GetTypeInfo().GUID;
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

        ID3D11Texture2D* backBuffer;
        var texGuid = typeof(ID3D11Texture2D).GetTypeInfo().GUID;
        var hr = _swapChain->GetBuffer(0, &texGuid, (void**)&backBuffer);
        if (hr < 0 || backBuffer == null)
        {
            return false;
        }

        nint texPtr = (nint)backBuffer;
        int slot = -1;
        for (int i = 0; i < _cache.Length; i++)
        {
            if (_cache[i].TexturePtr == texPtr && _cache[i].InteropHandle != nint.Zero)
            {
                slot = i;
                break;
            }
        }

        if (slot < 0)
        {
            slot = _nextCacheEvictIndex;
            _nextCacheEvictIndex = (_nextCacheEvictIndex + 1) % _cache.Length;

            if (_cache[slot].InteropHandle != nint.Zero)
            {
                Wgl.DXUnregisterObjectNV(_glDxDeviceHandle, _cache[slot].InteropHandle);
            }
            if (_cache[slot].ColorRbo != 0)
            {
                GL.DeleteRenderbuffer(_cache[slot].ColorRbo);
            }

            int colorRbo = GL.GenRenderbuffer();
            nint interop = Wgl.DXRegisterObjectNV(
                _glDxDeviceHandle,
                texPtr,
                (uint)colorRbo,
                (uint)RenderbufferTarget.Renderbuffer,
                WGL_NV_DX_interop.AccessReadWrite);

            if (interop == nint.Zero)
            {
                backBuffer->Release();
                GL.DeleteRenderbuffer(colorRbo);
                _cache[slot] = default;
                return false;
            }

            _cache[slot] = new CachedBackBuffer
            {
                TexturePtr = texPtr,
                ColorRbo = colorRbo,
                InteropHandle = interop
            };
        }

        backBuffer->Release();

        var entry = _cache[slot];
        if (!Wgl.DXLockObjectsNV(_glDxDeviceHandle, 1, new[] { entry.InteropHandle }))
        {
            return false;
        }

        _lockedInteropHandle = entry.InteropHandle;

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, _fboHandle);
        GL.FramebufferRenderbuffer(
            FramebufferTarget.Framebuffer,
            FramebufferAttachment.ColorAttachment0,
            RenderbufferTarget.Renderbuffer,
            entry.ColorRbo);
        GL.Viewport(0, 0, PixelWidth, PixelHeight);
        GL.ClearColor(0f, 0f, 0f, 1f);
        GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);

        return true;
    }

    public void EndFrame()
    {
        if (!IsReady)
        {
            return;
        }

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);

        if (_lockedInteropHandle != nint.Zero)
        {
            Wgl.DXUnlockObjectsNV(_glDxDeviceHandle, 1, new[] { _lockedInteropHandle });
            _lockedInteropHandle = nint.Zero;
        }

        _swapChain->Present(0, 0);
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
            ClearRenderTargets();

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
