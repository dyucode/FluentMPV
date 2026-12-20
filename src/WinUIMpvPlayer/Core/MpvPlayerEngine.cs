using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace WinUIMpvPlayer.Core;

public sealed unsafe class MpvPlayerEngine : IDisposable
{
    private nint _mpvHandle;
    private nint _renderContext;
    private Thread? _eventThread;
    private volatile bool _isDisposed;
    private volatile bool _isInitialized;
    private volatile bool _eofSignaledForCurrentFile;
    private long _lastTimeEmitTickMs;
    private double _lastTimeEmitPos = -100;
    private readonly object _renderLock = new();

    // Keep delegates pinned for the lifetime of the render context so GC never collects them
    private MpvNative.MpvOpenGLGetProcAddressDelegate? _getProcAddrDelegate;
    private MpvNative.MpvRenderUpdateCallbackDelegate? _renderUpdateDelegate;

    public bool IsInitialized => _isInitialized && !_isDisposed;
    public bool HasRenderContext => _renderContext != nint.Zero;
    public bool IsPaused { get; private set; } = true;
    public bool IsMuted { get; private set; }
    public bool HasMedia { get; private set; }
    public double Position { get; private set; }
    public double Duration { get; private set; }
    public double Volume { get; private set; } = 100;
    public double Speed { get; private set; } = 1.0;
    public int VideoWidth { get; private set; }
    public int VideoHeight { get; private set; }
    public string MediaTitle { get; private set; } = string.Empty;
    public HardwareDecodeMode DecodeMode { get; private set; } = HardwareDecodeMode.Auto;
    public string ActiveHwdec { get; private set; } = string.Empty;
    public string ActiveShaderProfile { get; private set; } = ShaderManager.ProfileNone;
    public int SecondarySubtitleTrackId { get; private set; }
    public bool IsAudioOnly { get; private set; }

    public event Action? RenderFrameRequested;
    public event Action<bool>? PauseChanged;
    public event Action<double, double>? TimeChanged;
    public event Action<double, bool>? VolumeChanged;
    public event Action<double>? SpeedChanged;
    public event Action<string>? TitleChanged;
    public event Action<int, int>? VideoSizeChanged;
    public event Action<IReadOnlyList<TrackItem>, IReadOnlyList<TrackItem>>? TracksChanged;
    public event Action<IReadOnlyList<ChapterItem>>? ChaptersChanged;
    public event Action<bool>? BufferingChanged;
    public event Action? FileLoaded;
    public event Action<bool>? MediaEnded; // bool = natural EOF

    public void Initialize()
    {
        if (_isInitialized)
        {
            return;
        }

        _mpvHandle = MpvNative.mpv_create();
        if (_mpvHandle == nint.Zero)
        {
            throw new InvalidOperationException("Failed to create libmpv instance. Ensure libmpv-2.dll is present.");
        }

        // Core video / rendering configuration tuned for Windows 11 + WinUI 3 SwapChainPanel
        // Use auto-copy (d3d11va-copy / nvdec-copy) with vo=libmpv + WGL_NV_DX_interop2 to keep full GPU
        // hardware decoding while preventing double-interop driver crashes when switching codecs/videos.
        MpvNative.SetOptionString(_mpvHandle, "vo", "libmpv");
        MpvNative.SetOptionString(_mpvHandle, "hwdec", "auto-copy");
        MpvNative.SetOptionString(_mpvHandle, "hwdec-codecs", "all");
        MpvNative.SetOptionString(_mpvHandle, "vd-lavc-threads", "0");
        MpvNative.SetOptionString(_mpvHandle, "fbo-format", "rgba8");
        MpvNative.SetOptionString(_mpvHandle, "demuxer-max-bytes", "150MiB");
        MpvNative.SetOptionString(_mpvHandle, "demuxer-max-back-bytes", "75MiB");
        MpvNative.SetOptionString(_mpvHandle, "keep-open", "yes");
        MpvNative.SetOptionString(_mpvHandle, "osc", "no");
        MpvNative.SetOptionString(_mpvHandle, "osd-level", "0");
        MpvNative.SetOptionString(_mpvHandle, "input-default-bindings", "no");
        MpvNative.SetOptionString(_mpvHandle, "input-vo-keyboard", "no");
        MpvNative.SetOptionString(_mpvHandle, "hr-seek", "yes");
        MpvNative.SetOptionString(_mpvHandle, "audio-pitch-correction", "yes");
        MpvNative.SetOptionString(_mpvHandle, "sub-auto", "fuzzy");
        MpvNative.SetOptionString(_mpvHandle, "slang", "zh,zh-CN,chi,zho,chs,sc,en");
        MpvNative.SetOptionString(_mpvHandle, "alang", "zh,zh-CN,chi,zho,jpn,ja,en");
        MpvNative.SetOptionString(_mpvHandle, "ytdl", "yes");
        MpvNative.SetOptionString(_mpvHandle, "volume-max", "150");

        // Clean modern subtitle typography defaults (non-ASS SRT/VTT)
        MpvNative.SetOptionString(_mpvHandle, "sub-font", "Microsoft YaHei UI");
        MpvNative.SetOptionString(_mpvHandle, "sub-font-size", "44");
        MpvNative.SetOptionString(_mpvHandle, "sub-border-size", "2.0");
        MpvNative.SetOptionString(_mpvHandle, "sub-shadow-offset", "1.2");
        MpvNative.SetOptionString(_mpvHandle, "sub-shadow-color", "#99000000");
        MpvNative.SetOptionString(_mpvHandle, "sub-margin-y", "36");

        var err = MpvNative.mpv_initialize(_mpvHandle);
        if (err < 0)
        {
            MpvNative.mpv_terminate_destroy(_mpvHandle);
            _mpvHandle = nint.Zero;
            throw new InvalidOperationException($"mpv_initialize failed: {MpvNative.GetErrorString(err)}");
        }

        _isInitialized = true;

        // Always capture libmpv warnings/errors into the in-memory flight recorder (upgraded to 'info' in Debug Mode)
        SetLogVerbosity(CrashDiagnostics.IsDebugModeEnabled ? "info" : "warn");

        // Observe playback properties
        MpvNative.ObserveProperty(_mpvHandle, 1, "pause", MpvNative.MpvFormat.Flag);
        MpvNative.ObserveProperty(_mpvHandle, 2, "time-pos", MpvNative.MpvFormat.Double);
        MpvNative.ObserveProperty(_mpvHandle, 3, "duration", MpvNative.MpvFormat.Double);
        MpvNative.ObserveProperty(_mpvHandle, 4, "volume", MpvNative.MpvFormat.Double);
        MpvNative.ObserveProperty(_mpvHandle, 5, "mute", MpvNative.MpvFormat.Flag);
        MpvNative.ObserveProperty(_mpvHandle, 6, "speed", MpvNative.MpvFormat.Double);
        MpvNative.ObserveProperty(_mpvHandle, 7, "media-title", MpvNative.MpvFormat.String);
        MpvNative.ObserveProperty(_mpvHandle, 8, "paused-for-cache", MpvNative.MpvFormat.Flag);
        MpvNative.ObserveProperty(_mpvHandle, 9, "video-params/w", MpvNative.MpvFormat.Int64);
        MpvNative.ObserveProperty(_mpvHandle, 10, "video-params/h", MpvNative.MpvFormat.Int64);
        MpvNative.ObserveProperty(_mpvHandle, 11, "track-list/count", MpvNative.MpvFormat.Int64);
        MpvNative.ObserveProperty(_mpvHandle, 12, "eof-reached", MpvNative.MpvFormat.Flag);
        MpvNative.ObserveProperty(_mpvHandle, 13, "chapter-list/count", MpvNative.MpvFormat.Int64);

        _eventThread = new Thread(EventLoop)
        {
            Name = "MpvEventLoop",
            IsBackground = true
        };
        _eventThread.Start();
    }

    /// <summary>
    /// Must be called on the thread where the OpenGL context is current.
    /// </summary>
    public void InitializeRenderContext(Func<string, nint> getProcAddress)
    {
        if (!IsInitialized)
        {
            throw new InvalidOperationException("Call Initialize() before InitializeRenderContext().");
        }

        lock (_renderLock)
        {
            if (_renderContext != nint.Zero)
            {
                return;
            }

            _getProcAddrDelegate = (_, namePtr) =>
            {
                var name = MpvNative.PtrToStringUtf8(namePtr);
                return string.IsNullOrEmpty(name) ? nint.Zero : getProcAddress(name);
            };

            var initParams = new MpvNative.MpvOpenGLInitParams
            {
                GetProcAddress = Marshal.GetFunctionPointerForDelegate(_getProcAddrDelegate),
                GetProcAddressCtx = nint.Zero
            };

            var apiTypePtr = Marshal.StringToCoTaskMemUTF8("opengl");
            try
            {
                var renderParams = stackalloc MpvNative.MpvRenderParam[3];
                renderParams[0] = new MpvNative.MpvRenderParam
                {
                    Type = MpvNative.MpvRenderParamType.ApiType,
                    Data = apiTypePtr
                };
                renderParams[1] = new MpvNative.MpvRenderParam
                {
                    Type = MpvNative.MpvRenderParamType.OpenGLInitParams,
                    Data = (nint)(&initParams)
                };
                renderParams[2] = new MpvNative.MpvRenderParam
                {
                    Type = MpvNative.MpvRenderParamType.Invalid,
                    Data = nint.Zero
                };

                var err = MpvNative.mpv_render_context_create(out _renderContext, _mpvHandle, renderParams);
                if (err < 0)
                {
                    throw new InvalidOperationException($"mpv_render_context_create failed: {MpvNative.GetErrorString(err)}");
                }

                _renderUpdateDelegate = _ => RenderFrameRequested?.Invoke();
                MpvNative.mpv_render_context_set_update_callback(
                    _renderContext,
                    Marshal.GetFunctionPointerForDelegate(_renderUpdateDelegate),
                    nint.Zero);
            }
            finally
            {
                Marshal.FreeCoTaskMem(apiTypePtr);
            }
        }
    }

    public bool ShouldRenderFrame()
    {
        lock (_renderLock)
        {
            if (_renderContext == nint.Zero || _isDisposed)
            {
                return false;
            }

            var flags = MpvNative.mpv_render_context_update(_renderContext);
            return (flags & (ulong)MpvNative.MpvRenderUpdateFlag.Frame) != 0;
        }
    }

    /// <summary>
    /// Renders the current video frame into the active OpenGL framebuffer.
    /// Must be called on the OpenGL context thread.
    /// </summary>
    public void RenderFrame(int fboId, int width, int height)
    {
        lock (_renderLock)
        {
            if (_renderContext == nint.Zero || _isDisposed || width <= 0 || height <= 0)
            {
                return;
            }

            var fbo = new MpvNative.MpvOpenGLFbo
            {
                Fbo = fboId,
                W = width,
                H = height,
                InternalFormat = 0
            };

            // WGL_NV_DX_interop2 already maps GL framebuffer orientation to D3D11 SwapChain top-down
            int flipY = 0;

            var renderParams = stackalloc MpvNative.MpvRenderParam[3];
            renderParams[0] = new MpvNative.MpvRenderParam
            {
                Type = MpvNative.MpvRenderParamType.OpenGLFbo,
                Data = (nint)(&fbo)
            };
            renderParams[1] = new MpvNative.MpvRenderParam
            {
                Type = MpvNative.MpvRenderParamType.FlipY,
                Data = (nint)(&flipY)
            };
            renderParams[2] = new MpvNative.MpvRenderParam
            {
                Type = MpvNative.MpvRenderParamType.Invalid,
                Data = nint.Zero
            };

            int rc = MpvNative.mpv_render_context_render(_renderContext, renderParams);
            if (rc < 0)
            {
                AppLogger.Info($"mpv_render_context_render returned {rc}");
            }
        }
    }

    public void ReportSwap()
    {
        lock (_renderLock)
        {
            if (_renderContext != nint.Zero && !_isDisposed)
            {
                MpvNative.mpv_render_context_report_swap(_renderContext);
            }
        }
    }

    public void FreeRenderContext()
    {
        lock (_renderLock)
        {
            if (_renderContext != nint.Zero)
            {
                MpvNative.mpv_render_context_set_update_callback(_renderContext, nint.Zero, nint.Zero);
                MpvNative.mpv_render_context_free(_renderContext);
                _renderContext = nint.Zero;
            }
        }
    }

    // --- Playback Commands ---
    public void LoadFile(string pathOrUrl)
    {
        if (!IsInitialized || string.IsNullOrWhiteSpace(pathOrUrl))
        {
            return;
        }

        _eofSignaledForCurrentFile = false;
        _lastTimeEmitTickMs = 0;
        _lastTimeEmitPos = -100;
        Position = 0;
        Duration = 0;
        HasMedia = true;
        MpvNative.CommandAsync(_mpvHandle, 0, "loadfile", pathOrUrl, "replace");
        SetPaused(false);
    }

    public void StopPlayback()
    {
        if (!IsInitialized) return;

        _eofSignaledForCurrentFile = true;
        HasMedia = false;
        Position = 0;
        Duration = 0;
        MpvNative.CommandAsync(_mpvHandle, 0, "stop");
    }

    public void SetPaused(bool paused)
    {
        if (!IsInitialized) return;
        int flag = paused ? 1 : 0;
        SetPropertyFlag("pause", flag);
    }

    public void TogglePause()
    {
        if (!IsInitialized || !HasMedia) return;
        // If reached EOF with keep-open=yes, restart from beginning on Play
        if (IsPaused && Duration > 0 && Position >= Duration - 0.3)
        {
            SeekAbsolute(0);
        }
        SetPaused(!IsPaused);
    }

    public void SeekAbsolute(double seconds, bool exact = true)
    {
        if (!IsInitialized || !HasMedia || double.IsNaN(seconds) || double.IsInfinity(seconds)) return;
        var maxPos = Duration > 1.0 ? Duration - 0.35 : Math.Max(0, Duration);
        var clamped = Math.Clamp(seconds, 0, maxPos);
        _eofSignaledForCurrentFile = false;
        var mode = exact ? "absolute+exact" : "absolute+keyframes";
        MpvNative.CommandAsync(_mpvHandle, 0, "seek", clamped.ToString("F3", CultureInfo.InvariantCulture), mode);
    }

    public void SeekRelative(double deltaSeconds)
    {
        if (!IsInitialized || !HasMedia || double.IsNaN(deltaSeconds) || double.IsInfinity(deltaSeconds)) return;
        _eofSignaledForCurrentFile = false;
        MpvNative.CommandAsync(_mpvHandle, 0, "seek", deltaSeconds.ToString("F3", CultureInfo.InvariantCulture), "relative+keyframes");
    }

    public void SetVolume(double volume)
    {
        if (!IsInitialized) return;
        var clamped = Math.Clamp(volume, 0, 150);
        SetPropertyDouble("volume", clamped);
        if (clamped > 0 && IsMuted)
        {
            SetMuted(false);
        }
    }

    public void SetMuted(bool muted)
    {
        if (!IsInitialized) return;
        SetPropertyFlag("mute", muted ? 1 : 0);
    }

    public void ToggleMute() => SetMuted(!IsMuted);

    public void SetSpeed(double speed)
    {
        if (!IsInitialized) return;
        var clamped = Math.Clamp(speed, 0.25, 4.0);
        SetPropertyDouble("speed", clamped);
    }

    public void FrameStep()
    {
        if (!IsInitialized || !HasMedia) return;
        MpvNative.CommandAsync(_mpvHandle, 0, "frame-step");
    }

    public void FrameBackStep()
    {
        if (!IsInitialized || !HasMedia) return;
        MpvNative.CommandAsync(_mpvHandle, 0, "frame-back-step");
    }

    public void SetAudioTrack(int trackId)
    {
        if (!IsInitialized) return;
        MpvNative.SetPropertyString(_mpvHandle, "aid", trackId <= 0 ? "no" : trackId.ToString(CultureInfo.InvariantCulture));
        RefreshTracks();
    }

    public void SetSubtitleTrack(int trackId)
    {
        if (!IsInitialized) return;
        SetPropertyAsync("sid", trackId <= 0 ? "no" : trackId.ToString(CultureInfo.InvariantCulture));
        RefreshTracks();
    }

    public void SetSecondarySubtitleTrack(int trackId)
    {
        SecondarySubtitleTrackId = Math.Max(0, trackId);
        if (!IsInitialized) return;
        CrashDiagnostics.RecordBreadcrumb("CORE", "INFO", $"SetSecondarySubtitleTrack({SecondarySubtitleTrackId})");
        SetPropertyAsync("secondary-sid", SecondarySubtitleTrackId <= 0 ? "no" : SecondarySubtitleTrackId.ToString(CultureInfo.InvariantCulture));
    }

    public void ApplySubtitleStyle(string fontFamily, double fontSize, string colorHex, int marginY, double secondaryScale)
    {
        if (!IsInitialized) return;
        SetPropertyAsync("sub-font", string.IsNullOrWhiteSpace(fontFamily) ? "Microsoft YaHei UI" : fontFamily);
        SetPropertyAsync("sub-font-size", Math.Clamp(fontSize, 24, 76).ToString("F0", CultureInfo.InvariantCulture));
        SetPropertyAsync("sub-color", string.IsNullOrWhiteSpace(colorHex) ? "#FFFFFFFF" : colorHex);
        SetPropertyAsync("sub-margin-y", Math.Clamp(marginY, 8, 140).ToString(CultureInfo.InvariantCulture));
        // Secondary subtitle sits cleanly near top of viewport
        SetPropertyAsync("secondary-sub-pos", "8");
        SetPropertyAsync("sub-scale", "1.0");
    }

    public void ApplyGlslShaderProfile(string profile)
    {
        var normalized = string.IsNullOrWhiteSpace(profile) ? ShaderManager.ProfileNone : profile;
        ActiveShaderProfile = normalized;
        if (!IsInitialized) return;

        try
        {
            var shaderPath = ShaderManager.EnsureShaderFile(normalized);
            CrashDiagnostics.RecordBreadcrumb("CORE", "INFO", $"ApplyGlslShaderProfile({normalized})");
            if (string.IsNullOrEmpty(shaderPath))
            {
                MpvNative.CommandAsync(_mpvHandle, 0, "change-list", "glsl-shaders", "clr", "");
            }
            else
            {
                MpvNative.CommandAsync(_mpvHandle, 0, "change-list", "glsl-shaders", "set", shaderPath);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error($"ApplyGlslShaderProfile({normalized}) failed", ex);
        }
    }

    public void ApplyPersistedSettings(AppSettings settings)
    {
        if (!IsInitialized) return;
        settings.Normalize();
        SetVolume(settings.DefaultVolume);
        SetHardwareDecodeMode(PlaybackStatsSnapshot.ParseDecodeModeTag(settings.DecodeMode));
        ApplyVisualPreset(settings.VisualPreset);
        ApplyGlslShaderProfile(settings.ShaderProfile);
        ApplySubtitleStyle(
            settings.SubtitleFontFamily,
            settings.SubtitleFontSize,
            settings.SubtitleColor,
            settings.SubtitleMarginY,
            settings.SecondarySubtitleScale);
    }

    public (bool IsAudioOnly, string Title, string Artist, string Album, string FormatInfo) QueryAudioMetadata(string? fallbackPath)
    {
        if (!IsInitialized)
        {
            return (false, string.Empty, string.Empty, string.Empty, string.Empty);
        }

        // Check whether the active file has no real video stream (or only static album art)
        var vidProp = MpvNative.GetPropertyString(_mpvHandle, "vid");
        bool hasVideoStream = !string.IsNullOrWhiteSpace(vidProp) &&
                              !string.Equals(vidProp, "no", StringComparison.OrdinalIgnoreCase);

        var ext = string.IsNullOrWhiteSpace(fallbackPath) ? "" : Path.GetExtension(fallbackPath);
        bool isAudioExt = ext.Equals(".mp3", StringComparison.OrdinalIgnoreCase) ||
                          ext.Equals(".flac", StringComparison.OrdinalIgnoreCase) ||
                          ext.Equals(".wav", StringComparison.OrdinalIgnoreCase) ||
                          ext.Equals(".aac", StringComparison.OrdinalIgnoreCase) ||
                          ext.Equals(".ogg", StringComparison.OrdinalIgnoreCase) ||
                          ext.Equals(".m4a", StringComparison.OrdinalIgnoreCase) ||
                          ext.Equals(".opus", StringComparison.OrdinalIgnoreCase);

        IsAudioOnly = isAudioExt || (!hasVideoStream && VideoWidth <= 0);

        var title = MpvNative.GetPropertyString(_mpvHandle, "metadata/by-key/title");
        if (string.IsNullOrWhiteSpace(title))
        {
            title = !string.IsNullOrWhiteSpace(MediaTitle)
                ? MediaTitle
                : (string.IsNullOrWhiteSpace(fallbackPath) ? "Audio Track" : Path.GetFileNameWithoutExtension(fallbackPath));
        }

        var artist = MpvNative.GetPropertyString(_mpvHandle, "metadata/by-key/artist")
                     ?? MpvNative.GetPropertyString(_mpvHandle, "metadata/by-key/album_artist")
                     ?? "Unknown Artist";
        var album = MpvNative.GetPropertyString(_mpvHandle, "metadata/by-key/album") ?? string.Empty;

        var codec = (MpvNative.GetPropertyString(_mpvHandle, "audio-codec-name") ?? "").ToUpperInvariant();
        var sr = GetPropertyDouble("audio-params/samplerate");
        var ch = (int)GetPropertyInt64("audio-params/channel-count");
        var bitrate = GetPropertyDouble("audio-bitrate");

        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(codec)) parts.Add(codec);
        if (sr > 0) parts.Add($"{sr / 1000.0:0.#} kHz");
        if (ch > 0) parts.Add(ch == 2 ? "Stereo" : ch == 1 ? "Mono" : $"{ch}ch");
        if (bitrate > 1000) parts.Add(PlaybackStatsSnapshot.FormatBitrate(bitrate));

        return (IsAudioOnly, title, artist, album, string.Join(" · ", parts));
    }

    public void AddExternalSubtitle(string subtitlePath)
    {
        if (!IsInitialized || !HasMedia || string.IsNullOrWhiteSpace(subtitlePath)) return;
        MpvNative.CommandAsync(_mpvHandle, 0, "sub-add", subtitlePath, "select");
    }

    public void SetSubtitleDelay(double deltaSeconds)
    {
        if (!IsInitialized || !HasMedia) return;
        MpvNative.CommandAsync(_mpvHandle, 0, "add", "sub-delay", deltaSeconds.ToString("F3", CultureInfo.InvariantCulture));
    }

    private void SetPropertyAsync(string name, string value)
    {
        if (!IsInitialized) return;
        MpvNative.CommandAsync(_mpvHandle, 0, "set", name, value);
    }

    public void ApplyVisualPreset(string preset)
    {
        if (!IsInitialized) return;

        // Queue all shader/EQ mutations asynchronously via libmpv's command queue so they never
        // deadlock or race with the active OpenGL render context on the UI thread.
        // Avoid hdr-compute-peak=yes (compute shader SSBOs can crash OpenGL Compat + WGL interop drivers).
        SetPropertyAsync("brightness", "0");
        SetPropertyAsync("contrast", "0");
        SetPropertyAsync("saturation", "0");
        SetPropertyAsync("gamma", "0");
        SetPropertyAsync("sharpen", "0");
        SetPropertyAsync("hdr-compute-peak", "no");

        switch (preset)
        {
            case "cinema-hdr":
            case "original":
                SetPropertyAsync("scale", "spline36");
                SetPropertyAsync("cscale", "spline36");
                SetPropertyAsync("dscale", "mitchell");
                SetPropertyAsync("deband", "yes");
                SetPropertyAsync("tone-mapping", "bt.2390");
                break;

            case "cinema":
                // Warm film look (§4.6.2 胶片暖调)
                SetPropertyAsync("scale", "spline36");
                SetPropertyAsync("deband", "yes");
                SetPropertyAsync("tone-mapping", "bt.2390");
                SetPropertyAsync("contrast", "5");
                SetPropertyAsync("saturation", "8");
                SetPropertyAsync("gamma", "4");
                break;

            case "noir":
                // Classic Monochrome Noir (§4.6.2 黑白 Noir)
                SetPropertyAsync("scale", "spline36");
                SetPropertyAsync("saturation", "-100");
                SetPropertyAsync("contrast", "14");
                SetPropertyAsync("brightness", "-2");
                break;

            case "anime-crisp":
                SetPropertyAsync("scale", "lanczos");
                SetPropertyAsync("cscale", "spline36");
                SetPropertyAsync("dscale", "mitchell");
                SetPropertyAsync("deband", "yes");
                SetPropertyAsync("sharpen", "0.35");
                SetPropertyAsync("saturation", "5");
                break;

            case "vivid":
                SetPropertyAsync("scale", "spline36");
                SetPropertyAsync("cscale", "bilinear");
                SetPropertyAsync("deband", "yes");
                SetPropertyAsync("contrast", "6");
                SetPropertyAsync("saturation", "14");
                SetPropertyAsync("gamma", "3");
                break;

            case "low-power":
                SetPropertyAsync("scale", "bilinear");
                SetPropertyAsync("cscale", "bilinear");
                SetPropertyAsync("dscale", "bilinear");
                SetPropertyAsync("deband", "no");
                SetPropertyAsync("tone-mapping", "auto");
                break;

            default: // balanced
                SetPropertyAsync("scale", "bilinear");
                SetPropertyAsync("cscale", "bilinear");
                SetPropertyAsync("dscale", "bilinear");
                SetPropertyAsync("deband", "no");
                SetPropertyAsync("tone-mapping", "auto");
                break;
        }
    }

    public void SetAspectRatio(string aspect)
    {
        if (!IsInitialized) return;
        if (aspect == "stretch")
        {
            SetPropertyAsync("keepaspect", "no");
            SetPropertyAsync("video-aspect-override", "-1");
        }
        else
        {
            SetPropertyAsync("keepaspect", "yes");
            SetPropertyAsync("video-aspect-override", aspect == "auto" ? "-1" : aspect);
        }
    }

    public void SetVideoRotate(int degrees)
    {
        if (!IsInitialized) return;
        var norm = ((degrees % 360) + 360) % 360;
        SetPropertyAsync("video-rotate", norm.ToString(CultureInfo.InvariantCulture));
    }

    public void SetSubtitleMarginY(int marginY)
    {
        if (!IsInitialized) return;
        SetPropertyAsync("sub-margin-y", Math.Clamp(marginY, 8, 220).ToString(CultureInfo.InvariantCulture));
    }

    public void SetSubtitlePillBackdrop(bool pillBackdrop)
    {
        if (!IsInitialized) return;
        if (pillBackdrop)
        {
            SetPropertyAsync("sub-back-color", "#960A0C12");
            SetPropertyAsync("sub-border-size", "0");
            SetPropertyAsync("sub-shadow-offset", "0");
        }
        else
        {
            SetPropertyAsync("sub-back-color", "#00000000");
            SetPropertyAsync("sub-border-size", "2.4");
            SetPropertyAsync("sub-shadow-offset", "1.4");
        }
    }

    public string QueryDynamicSpecBadge()
    {
        if (!IsInitialized || !HasMedia) return string.Empty;
        var gamma = MpvNative.GetPropertyString(_mpvHandle, "video-params/gamma");
        var primaries = MpvNative.GetPropertyString(_mpvHandle, "video-params/primaries");
        var audioCodec = MpvNative.GetPropertyString(_mpvHandle, "audio-codec-name");
        int ch = (int)GetPropertyInt64("audio-params/channel-count");
        return LumenMediaSpecs.FormatStreamSpecBadge(VideoWidth, VideoHeight, gamma, primaries, audioCodec, ch);
    }

    public void RefreshChapters()
    {
        if (!IsInitialized) return;
        int count = (int)GetPropertyInt64("chapter-list/count");
        if (count <= 0)
        {
            ChaptersChanged?.Invoke(Array.Empty<ChapterItem>());
            return;
        }

        var list = new List<ChapterItem>(Math.Min(count, 120));
        for (int i = 0; i < Math.Min(count, 120); i++)
        {
            var title = MpvNative.GetPropertyString(_mpvHandle, $"chapter-list/{i}/title");
            if (string.IsNullOrWhiteSpace(title)) title = $"Ch.{i + 1}";
            double time = GetPropertyDouble($"chapter-list/{i}/time");
            if (double.IsNaN(time) || time < 0) time = 0;
            list.Add(new ChapterItem(i, title, time));
        }
        ChaptersChanged?.Invoke(list);
    }

    public void SetHardwareDecodeMode(HardwareDecodeMode mode)
    {
        DecodeMode = mode;
        if (!IsInitialized) return;
        var mpvOpt = PlaybackStatsSnapshot.MapDecodeModeToMpvOption(mode);
        CrashDiagnostics.RecordBreadcrumb("CORE", "INFO", $"SetHardwareDecodeMode({mode} -> {mpvOpt})");
        SetPropertyAsync("hwdec", mpvOpt);
    }

    public void SetLogVerbosity(string minLevel)
    {
        if (!IsInitialized) return;
        var bytes = MpvNative.ToUtf8Bytes(minLevel);
        fixed (byte* p = bytes)
        {
            int rc = MpvNative.mpv_request_log_messages(_mpvHandle, p);
            if (rc < 0) AppLogger.Info($"mpv_request_log_messages({minLevel}) returned {rc}");
        }
        CrashDiagnostics.RecordBreadcrumb("MPV", "INFO", $"Log verbosity set to '{minLevel}'.");
    }

    public PlaybackStatsSnapshot GetStatsSnapshot(double processCpuPercent, double processMemoryMB)
    {
        if (!IsInitialized)
        {
            return new PlaybackStatsSnapshot
            {
                ConfiguredDecodeMode = DecodeMode,
                ProcessCpuPercent = processCpuPercent,
                ProcessMemoryMB = processMemoryMB
            };
        }

        var hwdecNow = MpvNative.GetPropertyString(_mpvHandle, "hwdec-current") ?? string.Empty;
        ActiveHwdec = hwdecNow;

        return new PlaybackStatsSnapshot
        {
            FileName = MpvNative.GetPropertyString(_mpvHandle, "filename") ?? MediaTitle,
            FileFormat = MpvNative.GetPropertyString(_mpvHandle, "file-format") ?? string.Empty,
            VideoCodec = MpvNative.GetPropertyString(_mpvHandle, "video-codec") ??
                         MpvNative.GetPropertyString(_mpvHandle, "video-format") ?? string.Empty,
            AudioCodec = MpvNative.GetPropertyString(_mpvHandle, "audio-codec-name") ?? string.Empty,
            VideoWidth = VideoWidth,
            VideoHeight = VideoHeight,
            ContainerFps = GetPropertyDouble("container-fps"),
            EstimatedFps = GetPropertyDouble("estimated-vf-fps"),
            HwdecCurrent = hwdecNow,
            ConfiguredDecodeMode = DecodeMode,
            PixelFormat = MpvNative.GetPropertyString(_mpvHandle, "video-params/hw-pixelformat") ??
                          MpvNative.GetPropertyString(_mpvHandle, "video-params/pixelformat") ?? string.Empty,
            ColorPrimaries = MpvNative.GetPropertyString(_mpvHandle, "video-params/primaries") ?? string.Empty,
            VideoBitrateBps = GetPropertyDouble("video-bitrate"),
            AudioSampleRateHz = GetPropertyDouble("audio-params/samplerate"),
            AudioChannels = (int)GetPropertyInt64("audio-params/channel-count"),
            DroppedFrames = GetPropertyInt64("frame-drop-count") + GetPropertyInt64("decoder-frame-drop-count"),
            AvSyncSeconds = GetPropertyDouble("avsync"),
            CacheAheadSeconds = GetPropertyDouble("demuxer-cache-duration"),
            ColorGamma = MpvNative.GetPropertyString(_mpvHandle, "video-params/gamma") ?? string.Empty,
            DisplayWidth = (int)GetPropertyInt64("video-out-params/dw"),
            DisplayHeight = (int)GetPropertyInt64("video-out-params/dh"),
            EstimatedFrameNumber = GetPropertyInt64("estimated-frame-number"),
            DisplayFps = GetPropertyDouble("display-fps"),
            CacheSpeedBytesPerSec = GetPropertyDouble("cache-speed"),
            CurrentVo = MpvNative.GetPropertyString(_mpvHandle, "current-vo") ?? string.Empty,
            ProcessCpuPercent = processCpuPercent,
            ProcessMemoryMB = processMemoryMB
        };
    }

    private double GetPropertyDouble(string name)
    {
        var n = MpvNative.ToUtf8Bytes(name);
        double val = 0;
        fixed (byte* np = n)
        {
            return MpvNative.mpv_get_property(_mpvHandle, np, MpvNative.MpvFormat.Double, &val) >= 0 &&
                   !double.IsNaN(val) && !double.IsInfinity(val)
                ? val
                : 0;
        }
    }

    private long GetPropertyInt64(string name)
    {
        var n = MpvNative.ToUtf8Bytes(name);
        long val = 0;
        fixed (byte* np = n)
        {
            return MpvNative.mpv_get_property(_mpvHandle, np, MpvNative.MpvFormat.Int64, &val) >= 0 ? val : 0;
        }
    }

    public void SetVideoEq(string prop, double value)
    {
        if (!IsInitialized) return;
        var clamped = Math.Clamp(value, -50, 50);
        SetPropertyAsync(prop, clamped.ToString("F1", CultureInfo.InvariantCulture));
    }

    public void ResetVideoAdjustments()
    {
        if (!IsInitialized) return;
        ApplyVisualPreset("balanced");
        SetAspectRatio("auto");
        SetVideoRotate(0);
    }

    public void TakeScreenshot(string destinationFilePath)
    {
        if (!IsInitialized || !HasMedia) return;
        var dir = Path.GetDirectoryName(destinationFilePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
        MpvNative.CommandAsync(_mpvHandle, 0, "screenshot-to-file", destinationFilePath, "subtitles");
    }

    public void RefreshTracks()
    {
        if (!IsInitialized) return;

        var json = MpvNative.GetPropertyString(_mpvHandle, "track-list");
        var audioTracks = new List<TrackItem>();
        var subTracks = new List<TrackItem>
        {
            new TrackItem { Id = 0, Type = "sub", Title = "Off (No Subtitle)", IsSelected = true }
        };

        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                bool anySubSelected = false;

                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    var type = el.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
                    if (type is not ("audio" or "sub"))
                    {
                        continue;
                    }

                    var id = el.TryGetProperty("id", out var idProp) ? idProp.GetInt32() : 0;
                    var title = el.TryGetProperty("title", out var titleProp) ? titleProp.GetString() : null;
                    var lang = el.TryGetProperty("lang", out var langProp) ? langProp.GetString() : null;
                    var codec = el.TryGetProperty("codec", out var codecProp) ? codecProp.GetString() : null;
                    var selected = el.TryGetProperty("selected", out var selProp) && selProp.GetBoolean();
                    var external = el.TryGetProperty("external", out var extProp) && extProp.GetBoolean();

                    var item = new TrackItem
                    {
                        Id = id,
                        Type = type,
                        Title = title,
                        Lang = lang,
                        Codec = codec,
                        IsSelected = selected,
                        IsExternal = external
                    };

                    if (type == "audio")
                    {
                        audioTracks.Add(item);
                    }
                    else
                    {
                        if (selected) anySubSelected = true;
                        subTracks.Add(item);
                    }
                }

                if (anySubSelected)
                {
                    subTracks[0] = new TrackItem { Id = 0, Type = "sub", Title = "Off (No Subtitle)", IsSelected = false };
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to parse track-list JSON: {ex.Message}");
            }
        }

        TracksChanged?.Invoke(audioTracks, subTracks);
    }

    private void SetPropertyFlag(string name, int value)
    {
        var n = MpvNative.ToUtf8Bytes(name);
        fixed (byte* np = n)
        {
            int rc = MpvNative.mpv_set_property(_mpvHandle, np, MpvNative.MpvFormat.Flag, &value);
            if (rc < 0) AppLogger.Info($"mpv_set_property({name}) flag returned {rc}");
        }
    }

    private void SetPropertyDouble(string name, double value)
    {
        var n = MpvNative.ToUtf8Bytes(name);
        fixed (byte* np = n)
        {
            int rc = MpvNative.mpv_set_property(_mpvHandle, np, MpvNative.MpvFormat.Double, &value);
            if (rc < 0) AppLogger.Info($"mpv_set_property({name}) double returned {rc}");
        }
    }

    private void EventLoop()
    {
        while (!_isDisposed && _mpvHandle != nint.Zero)
        {
            try
            {
                var eventPtr = MpvNative.mpv_wait_event(_mpvHandle, 0.25);
                if (eventPtr == nint.Zero)
                {
                    continue;
                }

                var ev = Marshal.PtrToStructure<MpvNative.MpvEvent>(eventPtr);
                switch (ev.EventId)
                {
                    case MpvNative.MpvEventId.None:
                        break;

                    case MpvNative.MpvEventId.Shutdown:
                        return;

                    case MpvNative.MpvEventId.LogMessage:
                        if (ev.Data != nint.Zero)
                        {
                            var log = Marshal.PtrToStructure<MpvNative.MpvEventLogMessage>(ev.Data);
                            var prefix = MpvNative.PtrToStringUtf8(log.Prefix) ?? "mpv";
                            var level = (MpvNative.PtrToStringUtf8(log.Level) ?? "info").ToUpperInvariant();
                            var text = MpvNative.PtrToStringUtf8(log.Text)?.Trim();
                            if (!string.IsNullOrWhiteSpace(text))
                            {
                                CrashDiagnostics.RecordBreadcrumb($"MPV:{prefix}", level, text);
                            }
                        }
                        break;

                    case MpvNative.MpvEventId.FileLoaded:
                        _eofSignaledForCurrentFile = false;
                        HasMedia = true;
                        RefreshTracks();
                        RefreshChapters();
                        FileLoaded?.Invoke();
                        break;

                    case MpvNative.MpvEventId.EndFile:
                        if (ev.Data != nint.Zero)
                        {
                            var endData = Marshal.PtrToStructure<MpvNative.MpvEventEndFile>(ev.Data);
                            if (endData.Reason == MpvNative.MpvEndFileReason.Eof && !_eofSignaledForCurrentFile)
                            {
                                _eofSignaledForCurrentFile = true;
                                MediaEnded?.Invoke(true);
                            }
                        }
                        break;

                    case MpvNative.MpvEventId.PropertyChange:
                        if (ev.Data != nint.Zero)
                        {
                            HandlePropertyChange(Marshal.PtrToStructure<MpvNative.MpvEventProperty>(ev.Data));
                        }
                        break;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("MpvEventLoop caught non-fatal exception", ex);
            }
        }
    }

    private void HandlePropertyChange(MpvNative.MpvEventProperty prop)
    {
        var name = MpvNative.PtrToStringUtf8(prop.Name);
        if (string.IsNullOrEmpty(name) || prop.Data == nint.Zero)
        {
            return;
        }

        switch (name)
        {
            case "pause" when prop.Format == MpvNative.MpvFormat.Flag:
                IsPaused = Marshal.ReadInt32(prop.Data) != 0;
                PauseChanged?.Invoke(IsPaused);
                break;

            case "time-pos" when prop.Format == MpvNative.MpvFormat.Double:
                var pos = *(double*)prop.Data;
                if (!double.IsNaN(pos) && !double.IsInfinity(pos) && pos >= 0)
                {
                    Position = pos;
                    long nowTick = Environment.TickCount64;
                    // Throttle steady playback UI updates to ~5Hz (200ms), but emit immediately on seeks/jumps
                    if (nowTick - _lastTimeEmitTickMs >= 200 || Math.Abs(pos - _lastTimeEmitPos) >= 1.0)
                    {
                        _lastTimeEmitTickMs = nowTick;
                        _lastTimeEmitPos = pos;
                        TimeChanged?.Invoke(Position, Duration);
                    }
                }
                break;

            case "duration" when prop.Format == MpvNative.MpvFormat.Double:
                var dur = *(double*)prop.Data;
                if (!double.IsNaN(dur) && !double.IsInfinity(dur) && dur >= 0)
                {
                    Duration = dur;
                    _lastTimeEmitTickMs = Environment.TickCount64;
                    _lastTimeEmitPos = Position;
                    TimeChanged?.Invoke(Position, Duration);
                }
                break;

            case "volume" when prop.Format == MpvNative.MpvFormat.Double:
                Volume = *(double*)prop.Data;
                VolumeChanged?.Invoke(Volume, IsMuted);
                break;

            case "mute" when prop.Format == MpvNative.MpvFormat.Flag:
                IsMuted = Marshal.ReadInt32(prop.Data) != 0;
                VolumeChanged?.Invoke(Volume, IsMuted);
                break;

            case "speed" when prop.Format == MpvNative.MpvFormat.Double:
                Speed = *(double*)prop.Data;
                SpeedChanged?.Invoke(Speed);
                break;

            case "media-title" when prop.Format == MpvNative.MpvFormat.String:
                var strPtr = Marshal.ReadIntPtr(prop.Data);
                MediaTitle = MpvNative.PtrToStringUtf8(strPtr) ?? string.Empty;
                TitleChanged?.Invoke(MediaTitle);
                break;

            case "paused-for-cache" when prop.Format == MpvNative.MpvFormat.Flag:
                BufferingChanged?.Invoke(Marshal.ReadInt32(prop.Data) != 0);
                break;

            case "video-params/w" when prop.Format == MpvNative.MpvFormat.Int64:
                VideoWidth = (int)Marshal.ReadInt64(prop.Data);
                VideoSizeChanged?.Invoke(VideoWidth, VideoHeight);
                break;

            case "video-params/h" when prop.Format == MpvNative.MpvFormat.Int64:
                VideoHeight = (int)Marshal.ReadInt64(prop.Data);
                VideoSizeChanged?.Invoke(VideoWidth, VideoHeight);
                break;

            case "track-list/count":
                RefreshTracks();
                break;

            case "chapter-list/count":
                RefreshChapters();
                break;

            case "eof-reached" when prop.Format == MpvNative.MpvFormat.Flag:
                var eof = Marshal.ReadInt32(prop.Data) != 0;
                if (eof && !_eofSignaledForCurrentFile)
                {
                    _eofSignaledForCurrentFile = true;
                    MediaEnded?.Invoke(true);
                }
                break;
        }
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        FreeRenderContext();

        if (_mpvHandle != nint.Zero)
        {
            MpvNative.mpv_wakeup(_mpvHandle);
            _eventThread?.Join(500);
            MpvNative.mpv_terminate_destroy(_mpvHandle);
            _mpvHandle = nint.Zero;
        }
    }
}
