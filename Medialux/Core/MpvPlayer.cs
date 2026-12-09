using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Medialux.Core;

/// <summary>A minimal libmpv wrapper for in-window video: mpv decodes and plays the audio, and renders each frame in
/// software into a BGRA buffer, so no native window embedding is needed (works on Wayland).</summary>
internal sealed class MpvPlayer : IDisposable
{
    private const string Lib = "mpv";

    [DllImport(Lib)] private static extern IntPtr mpv_create();
    [DllImport(Lib)] private static extern int mpv_initialize(IntPtr ctx);
    [DllImport(Lib)] private static extern void mpv_terminate_destroy(IntPtr ctx);
    [DllImport(Lib)] private static extern int mpv_set_option_string(IntPtr ctx, byte[] name, byte[] value);
    [DllImport(Lib)] private static extern int mpv_set_property_string(IntPtr ctx, byte[] name, byte[] value);
    [DllImport(Lib)] private static extern IntPtr mpv_get_property_string(IntPtr ctx, byte[] name);
    [DllImport(Lib)] private static extern void mpv_free(IntPtr data);
    [DllImport(Lib)] private static extern int mpv_command(IntPtr ctx, IntPtr[] args);
    [DllImport(Lib)] private static extern int mpv_render_context_create(out IntPtr res, IntPtr mpv, RenderParam[] args);
    [DllImport(Lib)] private static extern ulong mpv_render_context_update(IntPtr ctx);
    [DllImport(Lib)] private static extern int mpv_render_context_render(IntPtr ctx, RenderParam[] args);
    [DllImport(Lib)] private static extern void mpv_render_context_free(IntPtr ctx);
    [DllImport("libc")] private static extern IntPtr setlocale(int category, byte[] locale);

    [StructLayout(LayoutKind.Sequential)]
    private struct RenderParam
    {
        public int Type;
        public IntPtr Data;
        public RenderParam(int type, IntPtr data) { Type = type; Data = data; }
    }

    static MpvPlayer()
    {
        NativeLibrary.SetDllImportResolver(typeof(MpvPlayer).Assembly, Resolve);
    }

    private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? path)
    {
        if (name != Lib) return IntPtr.Zero;
        foreach (var candidate in new[] { "libmpv.so.2", "libmpv-2.dll", "libmpv.2.dylib", "libmpv.so" })
            if (NativeLibrary.TryLoad(candidate, assembly, path, out var handle)) return handle;
        return IntPtr.Zero;
    }

    private readonly IntPtr _mpv;
    private readonly IntPtr _render;
    private readonly Thread _thread;
    private volatile bool _closing;
    private volatile bool _resized;
    private int _width = 640, _height = 360;

    private readonly object _frameGate = new();
    private IntPtr _buffer;
    private int _bufferW, _bufferH;

    /// <summary>A new frame is ready; raised on the render thread.</summary>
    public event Action? FrameReady;

    /// <summary>Throws when libmpv is missing or refuses to start.</summary>
    public MpvPlayer()
    {
        if (OperatingSystem.IsLinux()) setlocale(1 /* LC_NUMERIC */, Utf8("C")); // mpv requires it
        _mpv = mpv_create();
        if (_mpv == IntPtr.Zero) throw new InvalidOperationException("mpv_create failed");
        Option("vo", "libmpv");
        Option("hwdec", "auto-copy-safe");
        Option("keep-open", "yes"); // stay on the last frame at the end
        Option("terminal", "no");
        Option("audio-client-name", "Medialux");
        if (mpv_initialize(_mpv) < 0)
        {
            mpv_terminate_destroy(_mpv);
            throw new InvalidOperationException("mpv_initialize failed");
        }

        var api = Marshal.StringToHGlobalAnsi("sw");
        var created = mpv_render_context_create(out _render, _mpv, [new(1 /* API_TYPE */, api), new(0, IntPtr.Zero)]);
        Marshal.FreeHGlobal(api);
        if (created < 0)
        {
            mpv_terminate_destroy(_mpv);
            throw new InvalidOperationException("mpv software renderer is unavailable");
        }

        _thread = new Thread(RenderLoop) { IsBackground = true, Name = "medialux-video" };
        _thread.Start();
    }

    public void Load(string path) => Command("loadfile", path);
    public void SeekTo(double seconds) => Command("seek", seconds.ToString("0.###", CultureInfo.InvariantCulture), "absolute");

    public bool Paused { get => Get("pause") == "yes"; set => Set("pause", value ? "yes" : "no"); }
    public bool Ended => Get("eof-reached") == "yes";
    public double Position => Number("time-pos");
    public double Duration => Number("duration");
    public void SetSpeed(double speed) => Set("speed", speed.ToString("0.###", CultureInfo.InvariantCulture));
    public void SetVolume(double volume) => Set("volume", volume.ToString("0", CultureInfo.InvariantCulture));

    /// <summary>The size frames are rendered at, in pixels; mpv letterboxes the video inside it.</summary>
    public void Resize(int width, int height)
    {
        width = Math.Clamp(width, 16, 2560);
        height = Math.Clamp(height, 16, 1440);
        if (width == _width && height == _height) return;
        _width = width;
        _height = height;
        _resized = true; // repaints a paused video too
    }

    /// <summary>Hands the latest frame (BGRA, tightly packed) to <paramref name="read"/> while it cannot change.</summary>
    public void ReadFrame(Action<IntPtr, int, int> read)
    {
        lock (_frameGate)
            if (_buffer != IntPtr.Zero) read(_buffer, _bufferW, _bufferH);
    }

    private void RenderLoop()
    {
        var size = Marshal.AllocHGlobal(sizeof(int) * 2);
        var format = Marshal.StringToHGlobalAnsi("bgr0");
        var stride = Marshal.AllocHGlobal(IntPtr.Size);
        var noBlock = Marshal.AllocHGlobal(sizeof(int));
        Marshal.WriteInt32(noBlock, 0);
        try
        {
            while (!_closing)
            {
                var frame = (mpv_render_context_update(_render) & 1) != 0;
                if (!frame && !_resized) { Thread.Sleep(5); continue; }
                _resized = false;
                int w = _width, h = _height;
                lock (_frameGate)
                {
                    if (w != _bufferW || h != _bufferH)
                    {
                        Marshal.FreeHGlobal(_buffer);
                        _buffer = Marshal.AllocHGlobal(w * h * 4);
                        _bufferW = w;
                        _bufferH = h;
                    }
                    Marshal.WriteInt32(size, 0, w);
                    Marshal.WriteInt32(size, sizeof(int), h);
                    Marshal.WriteIntPtr(stride, w * 4);
                    mpv_render_context_render(_render,
                    [
                        new(17 /* SW_SIZE */, size), new(18 /* SW_FORMAT */, format), new(19 /* SW_STRIDE */, stride),
                        new(20 /* SW_POINTER */, _buffer), new(12 /* BLOCK_FOR_TARGET_TIME */, noBlock), new(0, IntPtr.Zero),
                    ]);
                }
                FrameReady?.Invoke();
            }
        }
        finally
        {
            Marshal.FreeHGlobal(size);
            Marshal.FreeHGlobal(format);
            Marshal.FreeHGlobal(stride);
            Marshal.FreeHGlobal(noBlock);
        }
    }

    private static byte[] Utf8(string s) => System.Text.Encoding.UTF8.GetBytes(s + "\0");
    private void Option(string name, string value) => mpv_set_option_string(_mpv, Utf8(name), Utf8(value));
    private void Set(string name, string value) { if (!_closing) mpv_set_property_string(_mpv, Utf8(name), Utf8(value)); }

    private string? Get(string name)
    {
        if (_closing) return null;
        var p = mpv_get_property_string(_mpv, Utf8(name));
        if (p == IntPtr.Zero) return null;
        var value = Marshal.PtrToStringUTF8(p);
        mpv_free(p);
        return value;
    }

    private double Number(string name) =>
        double.TryParse(Get(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;

    private void Command(params string[] args)
    {
        if (_closing) return;
        var pointers = new IntPtr[args.Length + 1];
        for (var i = 0; i < args.Length; i++) pointers[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
        try { mpv_command(_mpv, pointers); }
        finally { foreach (var p in pointers) Marshal.FreeCoTaskMem(p); }
    }

    public void Dispose()
    {
        if (_closing) return;
        _closing = true;
        _thread.Join();
        mpv_render_context_free(_render);
        mpv_terminate_destroy(_mpv);
        lock (_frameGate)
        {
            Marshal.FreeHGlobal(_buffer);
            _buffer = IntPtr.Zero;
        }
    }
}
