using System.Runtime.InteropServices;
using System.Text;

namespace WinUIMpvPlayer.Core;

internal static unsafe class MpvNative
{
    public const string DllName = "libmpv-2.dll";

    public enum MpvError : int
    {
        Success = 0,
        EventQueueFull = -1,
        NoMem = -2,
        Uninitialized = -3,
        InvalidParameter = -4,
        OptionNotFound = -5,
        OptionFormat = -6,
        OptionError = -7,
        PropertyNotFound = -8,
        PropertyFormat = -9,
        PropertyUnavailable = -10,
        PropertyError = -11,
        Command = -12,
        LoadingFailed = -13,
        AoInitFailed = -14,
        VoInitFailed = -15,
        NothingToPlay = -16,
        UnknownFormat = -17,
        Unsupported = -18,
        NotImplemented = -19,
        Generic = -20
    }

    public enum MpvFormat : int
    {
        None = 0,
        String = 1,
        OsdString = 2,
        Flag = 3,
        Int64 = 4,
        Double = 5,
        Node = 6
    }

    public enum MpvEventId : int
    {
        None = 0,
        Shutdown = 1,
        LogMessage = 2,
        GetPropertyReply = 3,
        SetPropertyReply = 4,
        CommandReply = 5,
        StartFile = 6,
        EndFile = 7,
        FileLoaded = 8,
        Idle = 11,
        VideoReconfig = 17,
        AudioReconfig = 18,
        Seek = 20,
        PlaybackRestart = 21,
        PropertyChange = 22,
        QueueOverflow = 24,
        Hook = 25
    }

    public enum MpvEndFileReason : int
    {
        Eof = 0,
        Stop = 2,
        Quit = 3,
        Error = 4,
        Redirect = 5
    }

    public enum MpvRenderParamType : int
    {
        Invalid = 0,
        ApiType = 1,
        OpenGLInitParams = 2,
        OpenGLFbo = 3,
        FlipY = 4,
        Depth = 5,
        IccProfile = 6,
        AmbientLight = 7,
        X11Display = 8,
        WlDisplay = 9,
        AdvancedControl = 10,
        NextFrameInfo = 11,
        BlockForTargetTime = 12,
        SkipRendering = 13,
        SwSize = 17,
        SwFormat = 18,
        SwStride = 19,
        SwPointer = 20
    }

    [Flags]
    public enum MpvRenderUpdateFlag : ulong
    {
        None = 0,
        Frame = 1UL << 0
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MpvEvent
    {
        public MpvEventId EventId;
        public int Error;
        public ulong ReplyUserdata;
        public nint Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MpvEventProperty
    {
        public nint Name;
        public MpvFormat Format;
        public nint Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MpvEventEndFile
    {
        public MpvEndFileReason Reason;
        public int Error;
        public long PlaylistEntryId;
        public long PlaylistInsertId;
        public int PlaylistInsertNumEntries;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MpvEventLogMessage
    {
        public nint Prefix;
        public nint Level;
        public nint Text;
        public int LogLevel;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MpvRenderParam
    {
        public MpvRenderParamType Type;
        public nint Data;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate nint MpvOpenGLGetProcAddressDelegate(nint ctx, nint name);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void MpvRenderUpdateCallbackDelegate(nint ctx);

    [StructLayout(LayoutKind.Sequential)]
    public struct MpvOpenGLInitParams
    {
        public nint GetProcAddress;
        public nint GetProcAddressCtx;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MpvOpenGLFbo
    {
        public int Fbo;
        public int W;
        public int H;
        public int InternalFormat;
    }

    // --- Client API ---
    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint mpv_create();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_initialize(nint ctx);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_terminate_destroy(nint ctx);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_wakeup(nint ctx);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint mpv_wait_event(nint ctx, double timeout);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_free(nint data);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint mpv_error_string(int error);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_set_option_string(nint ctx, byte* name, byte* data);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_set_property(nint ctx, byte* name, MpvFormat format, void* data);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_set_property_string(nint ctx, byte* name, byte* data);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_get_property(nint ctx, byte* name, MpvFormat format, void* data);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern nint mpv_get_property_string(nint ctx, byte* name);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_observe_property(nint ctx, ulong replyUserdata, byte* name, MpvFormat format);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_unobserve_property(nint ctx, ulong registeredReplyUserdata);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_command(nint ctx, nint* args);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_command_async(nint ctx, ulong replyUserdata, nint* args);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_request_log_messages(nint ctx, byte* minLevel);

    // --- Render API ---
    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_render_context_create(out nint res, nint mpv, MpvRenderParam* paramsPtr);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_render_context_free(nint ctx);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_render_context_set_update_callback(nint ctx, nint callback, nint callbackCtx);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern ulong mpv_render_context_update(nint ctx);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern int mpv_render_context_render(nint ctx, MpvRenderParam* paramsPtr);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    public static extern void mpv_render_context_report_swap(nint ctx);

    // --- UTF-8 Helpers ---
    public static byte[] ToUtf8Bytes(string value)
    {
        var count = Encoding.UTF8.GetByteCount(value);
        var bytes = new byte[count + 1];
        Encoding.UTF8.GetBytes(value, 0, value.Length, bytes, 0);
        bytes[count] = 0;
        return bytes;
    }

    public static string? PtrToStringUtf8(nint ptr)
    {
        return ptr == nint.Zero ? null : Marshal.PtrToStringUTF8(ptr);
    }

    public static string GetErrorString(int error)
    {
        return PtrToStringUtf8(mpv_error_string(error)) ?? $"Error {error}";
    }

    public static int SetOptionString(nint ctx, string name, string value)
    {
        var n = ToUtf8Bytes(name);
        var v = ToUtf8Bytes(value);
        fixed (byte* np = n)
        fixed (byte* vp = v)
        {
            return mpv_set_option_string(ctx, np, vp);
        }
    }

    public static int SetPropertyString(nint ctx, string name, string value)
    {
        var n = ToUtf8Bytes(name);
        var v = ToUtf8Bytes(value);
        fixed (byte* np = n)
        fixed (byte* vp = v)
        {
            return mpv_set_property_string(ctx, np, vp);
        }
    }

    public static string? GetPropertyString(nint ctx, string name)
    {
        var n = ToUtf8Bytes(name);
        fixed (byte* np = n)
        {
            var ptr = mpv_get_property_string(ctx, np);
            if (ptr == nint.Zero)
            {
                return null;
            }

            try
            {
                return Marshal.PtrToStringUTF8(ptr);
            }
            finally
            {
                mpv_free(ptr);
            }
        }
    }

    public static int ObserveProperty(nint ctx, ulong userdata, string name, MpvFormat format)
    {
        var n = ToUtf8Bytes(name);
        fixed (byte* np = n)
        {
            return mpv_observe_property(ctx, userdata, np, format);
        }
    }

    public static int Command(nint ctx, params string[] args)
    {
        var ptrs = new nint[args.Length + 1];
        try
        {
            for (int i = 0; i < args.Length; i++)
            {
                ptrs[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
            }
            ptrs[args.Length] = nint.Zero;

            fixed (nint* p = ptrs)
            {
                return mpv_command(ctx, p);
            }
        }
        finally
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (ptrs[i] != nint.Zero)
                {
                    Marshal.FreeCoTaskMem(ptrs[i]);
                }
            }
        }
    }

    public static int CommandAsync(nint ctx, ulong userdata, params string[] args)
    {
        var ptrs = new nint[args.Length + 1];
        try
        {
            for (int i = 0; i < args.Length; i++)
            {
                ptrs[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
            }
            ptrs[args.Length] = nint.Zero;

            fixed (nint* p = ptrs)
            {
                return mpv_command_async(ctx, userdata, p);
            }
        }
        finally
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (ptrs[i] != nint.Zero)
                {
                    Marshal.FreeCoTaskMem(ptrs[i]);
                }
            }
        }
    }
}
