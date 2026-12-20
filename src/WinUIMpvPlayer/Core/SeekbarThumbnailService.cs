using System.Globalization;
using System.Runtime.InteropServices;

namespace WinUIMpvPlayer.Core;

public sealed record ThumbnailFrame(
    string MediaPath,
    int BucketSeconds,
    int Width,
    int Height,
    byte[] BgraPixels);

/// <summary>
/// Ultra-lightweight background libmpv SW thumbnail decoder for instant seekbar hover previews.
/// - Lazy-initialized only on first hover of a local video (0 startup / idle overhead)
/// - Dedicated low-priority background thread (zero impact on main GPU playback)
/// - 2-second bucket LRU cache (max 40 frames ~= 4.4 MB RAM) + latest-request coalescing
/// </summary>
public sealed unsafe class SeekbarThumbnailService : IDisposable
{
    public const int ThumbWidth = 240;
    public const int ThumbHeight = 135;
    public const int HeroWidth = 1600;
    public const int HeroHeight = 900;
    private const int MaxCacheEntries = 40;
    private const int MaxHeroCacheEntries = 3;
    private const int BucketStepSeconds = 2;

    private readonly object _sync = new();
    private readonly Dictionary<(string Path, int Bucket, bool Hero), LinkedListNode<ThumbnailFrame>> _cacheMap = new();
    private readonly LinkedList<ThumbnailFrame> _lruList = new();

    private Thread? _workerThread;
    private nint _mpvHandle;
    private nint _renderContext;
    private string? _loadedPath;

    private string? _pendingPath;
    private int _pendingBucket = -1;
    private bool _pendingHero;
    private int _requestGeneration;
    private volatile bool _isDisposed;

    public event Action<ThumbnailFrame>? ThumbnailReady;

    public static int QuantizeSeconds(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0)
        {
            return 0;
        }
        return ((int)Math.Floor(seconds) / BucketStepSeconds) * BucketStepSeconds;
    }

    public static bool CanGenerateForPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("av://", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return File.Exists(path);
    }

    public void ClearMedia()
    {
        lock (_sync)
        {
            _pendingPath = null;
            _pendingBucket = -1;
            _requestGeneration++;
            _cacheMap.Clear();
            _lruList.Clear();
        }
    }

    /// <summary>
    /// Requests a hover thumbnail for the given media path & timestamp.
    /// Returns an immediately cached frame if already decoded, otherwise queues async background decode.
    /// </summary>
    public ThumbnailFrame? RequestThumbnail(string? mediaPath, double seconds) =>
        RequestThumbnail(mediaPath, seconds, false);

    public ThumbnailFrame? RequestThumbnail(string? mediaPath, double seconds, bool hero)
    {
        if (_isDisposed || !CanGenerateForPath(mediaPath))
        {
            return null;
        }

        int bucket = QuantizeSeconds(seconds);
        var key = (mediaPath!, bucket, hero);

        lock (_sync)
        {
            if (_cacheMap.TryGetValue(key, out var node))
            {
                _lruList.Remove(node);
                _lruList.AddFirst(node);
                return node.Value;
            }

            _pendingPath = mediaPath;
            _pendingBucket = bucket;
            _pendingHero = hero;
            _requestGeneration++;
            EnsureWorkerStartedUnlocked();
            Monitor.Pulse(_sync);
        }

        return null;
    }

    private void EnsureWorkerStartedUnlocked()
    {
        if (_workerThread != null || _isDisposed) return;

        _workerThread = new Thread(WorkerLoop)
        {
            Name = "SeekbarThumbnailWorker",
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal
        };
        _workerThread.Start();
    }

    private void WorkerLoop()
    {
        try
        {
            if (!InitializeBackgroundMpv())
            {
                return;
            }

            while (!_isDisposed)
            {
                string? path;
                int bucket;
                int gen;
                bool hero;

                lock (_sync)
                {
                    while (!_isDisposed && (_pendingPath == null || _pendingBucket < 0))
                    {
                        Monitor.Wait(_sync, 500);
                    }
                    if (_isDisposed) break;

                    path = _pendingPath;
                    bucket = _pendingBucket;
                    gen = _requestGeneration;
                    hero = _pendingHero;
                    _pendingPath = null;
                    _pendingBucket = -1;
                }

                if (path == null || bucket < 0) continue;

                // Small 35ms debounce so fast sweeping across the seekbar skips intermediate positions
                Thread.Sleep(35);
                lock (_sync)
                {
                    if (_isDisposed || gen != _requestGeneration)
                    {
                        continue;
                    }
                }

                var frame = DecodeFrameAt(path, bucket, gen, hero);
                if (frame != null && !_isDisposed)
                {
                    PutInCache(frame);
                    ThumbnailReady?.Invoke(frame);
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("SeekbarThumbnailWorker encountered non-fatal error", ex);
        }
        finally
        {
            CleanupBackgroundMpv();
        }
    }

    private bool InitializeBackgroundMpv()
    {
        _mpvHandle = MpvNative.mpv_create();
        if (_mpvHandle == nint.Zero) return false;

        MpvNative.SetOptionString(_mpvHandle, "vo", "libmpv");
        MpvNative.SetOptionString(_mpvHandle, "ao", "null");
        MpvNative.SetOptionString(_mpvHandle, "aid", "no");
        MpvNative.SetOptionString(_mpvHandle, "sid", "no");
        MpvNative.SetOptionString(_mpvHandle, "hwdec", "no");
        MpvNative.SetOptionString(_mpvHandle, "pause", "yes");
        MpvNative.SetOptionString(_mpvHandle, "keep-open", "yes");
        MpvNative.SetOptionString(_mpvHandle, "osc", "no");
        MpvNative.SetOptionString(_mpvHandle, "osd-level", "0");
        MpvNative.SetOptionString(_mpvHandle, "hr-seek", "no");
        MpvNative.SetOptionString(_mpvHandle, "vd-lavc-fast", "yes");
        MpvNative.SetOptionString(_mpvHandle, "vd-lavc-skiploopfilter", "nonkey");
        MpvNative.SetOptionString(_mpvHandle, "vd-lavc-threads", "2");
        MpvNative.SetOptionString(_mpvHandle, "sws-fast", "yes");
        MpvNative.SetOptionString(_mpvHandle, "demuxer-max-bytes", "16MiB");
        MpvNative.SetOptionString(_mpvHandle, "demuxer-max-back-bytes", "4MiB");
        MpvNative.SetOptionString(_mpvHandle, "ytdl", "no");

        if (MpvNative.mpv_initialize(_mpvHandle) < 0)
        {
            MpvNative.mpv_terminate_destroy(_mpvHandle);
            _mpvHandle = nint.Zero;
            return false;
        }

        var apiTypePtr = Marshal.StringToCoTaskMemUTF8("sw");
        try
        {
            var renderParams = stackalloc MpvNative.MpvRenderParam[2];
            renderParams[0] = new MpvNative.MpvRenderParam
            {
                Type = MpvNative.MpvRenderParamType.ApiType,
                Data = apiTypePtr
            };
            renderParams[1] = new MpvNative.MpvRenderParam
            {
                Type = MpvNative.MpvRenderParamType.Invalid,
                Data = nint.Zero
            };

            if (MpvNative.mpv_render_context_create(out _renderContext, _mpvHandle, renderParams) < 0)
            {
                CleanupBackgroundMpv();
                return false;
            }
        }
        finally
        {
            Marshal.FreeCoTaskMem(apiTypePtr);
        }

        return true;
    }

    private ThumbnailFrame? DecodeFrameAt(string mediaPath, int seconds, int generation, bool hero)
    {
        if (_mpvHandle == nint.Zero || _renderContext == nint.Zero) return null;

        if (!string.Equals(_loadedPath, mediaPath, StringComparison.OrdinalIgnoreCase))
        {
            MpvNative.Command(_mpvHandle, "loadfile", mediaPath, "replace");
            if (!WaitForEvent(MpvNative.MpvEventId.FileLoaded, timeoutMs: 2200, generation))
            {
                return null;
            }
            _loadedPath = mediaPath;
        }

        MpvNative.Command(_mpvHandle, "seek", seconds.ToString(CultureInfo.InvariantCulture), "absolute+keyframes");
        WaitForEvent(MpvNative.MpvEventId.PlaybackRestart, timeoutMs: 700, generation);

        // Wait briefly for libmpv SW render context to mark a decoded frame ready
        for (int attempt = 0; attempt < 20 && !_isDisposed; attempt++)
        {
            lock (_sync)
            {
                if (generation != _requestGeneration) return null;
            }

            var flags = MpvNative.mpv_render_context_update(_renderContext);
            if ((flags & (ulong)MpvNative.MpvRenderUpdateFlag.Frame) != 0)
            {
                break;
            }
            Thread.Sleep(15);
        }

        int width = hero ? HeroWidth : ThumbWidth;
        int height = hero ? HeroHeight : ThumbHeight;
        var pixels = new byte[width * height * 4];
        var fmtPtr = Marshal.StringToCoTaskMemUTF8("bgr0");
        try
        {
            var dims = stackalloc int[2];
            dims[0] = width;
            dims[1] = height;
            nuint stride = (nuint)(width * 4);

            fixed (byte* pxPtr = pixels)
            {
                var renderParams = stackalloc MpvNative.MpvRenderParam[5];
                renderParams[0] = new MpvNative.MpvRenderParam { Type = MpvNative.MpvRenderParamType.SwSize, Data = (nint)dims };
                renderParams[1] = new MpvNative.MpvRenderParam { Type = MpvNative.MpvRenderParamType.SwFormat, Data = fmtPtr };
                renderParams[2] = new MpvNative.MpvRenderParam { Type = MpvNative.MpvRenderParamType.SwStride, Data = (nint)(&stride) };
                renderParams[3] = new MpvNative.MpvRenderParam { Type = MpvNative.MpvRenderParamType.SwPointer, Data = (nint)pxPtr };
                renderParams[4] = new MpvNative.MpvRenderParam { Type = MpvNative.MpvRenderParamType.Invalid, Data = nint.Zero };

                int err = MpvNative.mpv_render_context_render(_renderContext, renderParams);
                if (err < 0)
                {
                    return null;
                }
            }
        }
        finally
        {
            Marshal.FreeCoTaskMem(fmtPtr);
        }

        // Set opaque alpha channel (0xFF) for WinUI WriteableBitmap BGRA8
        for (int i = 3; i < pixels.Length; i += 4)
        {
            pixels[i] = 0xFF;
        }

        return new ThumbnailFrame(mediaPath, seconds, width, height, pixels);
    }

    private bool WaitForEvent(MpvNative.MpvEventId targetEvent, int timeoutMs, int generation)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        while (!_isDisposed && Environment.TickCount64 < deadline)
        {
            lock (_sync)
            {
                if (generation != _requestGeneration) return false;
            }

            var evPtr = MpvNative.mpv_wait_event(_mpvHandle, 0.05);
            if (evPtr == nint.Zero) continue;
            var ev = Marshal.PtrToStructure<MpvNative.MpvEvent>(evPtr);
            if (ev.EventId == targetEvent) return true;
            if (ev.EventId == MpvNative.MpvEventId.Shutdown) return false;
            if (ev.EventId == MpvNative.MpvEventId.EndFile && targetEvent == MpvNative.MpvEventId.FileLoaded)
            {
                if (ev.Data == nint.Zero) return false;
                var why = Marshal.PtrToStructure<MpvNative.MpvEventEndFile>(ev.Data).Reason;
                if (why is not (MpvNative.MpvEndFileReason.Stop or MpvNative.MpvEndFileReason.Redirect))
                    return false;
            }
        }
        return false;
    }

    private void PutInCache(ThumbnailFrame frame)
    {
        lock (_sync)
        {
            var key = (frame.MediaPath, frame.BucketSeconds, frame.Width == HeroWidth);
            if (_cacheMap.TryGetValue(key, out var existing))
            {
                _lruList.Remove(existing);
            }

            var node = _lruList.AddFirst(frame);
            _cacheMap[key] = node;

            if (frame.Width == HeroWidth)
            {
                int heroCount = 0;
                for (var candidate = _lruList.First; candidate != null; candidate = candidate.Next)
                {
                    if (candidate.Value.Width != HeroWidth || ++heroCount <= MaxHeroCacheEntries)
                        continue;

                    _cacheMap.Remove((candidate.Value.MediaPath, candidate.Value.BucketSeconds, true));
                    _lruList.Remove(candidate);
                    break;
                }
            }

            while (_lruList.Count > MaxCacheEntries)
            {
                var last = _lruList.Last;
                if (last == null) break;
                _lruList.RemoveLast();
                _cacheMap.Remove((last.Value.MediaPath, last.Value.BucketSeconds, last.Value.Width == HeroWidth));
            }
        }
    }

    private void CleanupBackgroundMpv()
    {
        if (_renderContext != nint.Zero)
        {
            MpvNative.mpv_render_context_free(_renderContext);
            _renderContext = nint.Zero;
        }
        if (_mpvHandle != nint.Zero)
        {
            MpvNative.mpv_terminate_destroy(_mpvHandle);
            _mpvHandle = nint.Zero;
        }
        _loadedPath = null;
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        lock (_sync)
        {
            Monitor.PulseAll(_sync);
        }
        if (_mpvHandle != nint.Zero)
        {
            try { MpvNative.mpv_wakeup(_mpvHandle); } catch { }
        }
        _workerThread?.Join(500);
    }
}
