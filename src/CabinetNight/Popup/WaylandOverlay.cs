using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace CabinetNight.Popup;

[System.Runtime.Versioning.SupportedOSPlatform("linux")]
sealed unsafe class WaylandOverlay : ICabinetOverlay
{
    const string LibWayland = "libwayland-client.so.0";
    const string LibC = "libc";

    const uint WlDisplayGetRegistry = 1;
    const uint WlRegistryBind = 0;
    const uint WlCompositorCreateSurface = 0;
    const uint WlCompositorCreateRegion = 1;
    const uint WlSurfaceDestroy = 0;
    const uint WlSurfaceAttach = 1;
    const uint WlSurfaceDamage = 2;
    const uint WlSurfaceSetInputRegion = 5;
    const uint WlSurfaceCommit = 6;
    const uint WlSurfaceSetBufferScale = 8;
    const uint WlRegionDestroy = 0;
    const uint WlShmCreatePool = 0;
    const uint WlShmPoolCreateBuffer = 0;
    const uint WlShmPoolDestroy = 1;
    const uint WlBufferDestroy = 0;
    const uint LayerShellGetLayerSurface = 0;
    const uint LayerSurfaceSetSize = 0;
    const uint LayerSurfaceSetAnchor = 1;
    const uint LayerSurfaceSetMargin = 3;
    const uint LayerSurfaceSetKeyboardInteractivity = 4;
    const uint LayerSurfaceAckConfigure = 6;
    const uint LayerSurfaceDestroy = 7;

    const uint LayerOverlay = 3;
    const uint AnchorTop = 1, AnchorBottom = 2, AnchorLeft = 4, AnchorRight = 8;
    const uint ShmFormatArgb8888 = 0;
    const uint OutputModeCurrent = 1;
    const uint MarshalDestroy = 1;
    const int MfdCloexec = 1;
    const int ProtRead = 1, ProtWrite = 2, MapShared = 1;
    const short PollIn = 1;

    static readonly IntPtr RegistryInterface, CompositorInterface, ShmInterface, ShmPoolInterface, SurfaceInterface,
        RegionInterface, BufferInterface, OutputInterface, LayerShellInterface, LayerSurfaceInterface;
    static readonly IntPtr RegistryListener, OutputListener, LayerSurfaceListener;
    static readonly ConcurrentDictionary<IntPtr, WaylandOverlay> Instances = new();

    readonly ILogger _log;
    readonly ConcurrentQueue<Action> _work = new();
    readonly Thread? _thread;
    readonly ManualResetEventSlim _ready = new();
    readonly CancellationTokenSource _stop = new();
    readonly IntPtr _self;

    IntPtr _display, _registry, _compositor, _shm, _layerShell, _output;
    uint _layerShellVersion;
    int _outputWidth, _outputHeight, _outputScale = 1;
    IntPtr _surface, _layerSurface, _buffer;
    bool _configured;
    CancellationTokenSource? _hideCts;

    public bool Supported { get; private set; }
    public string? Reason { get; private set; }
    public int ScreenHeight => _outputHeight > 0 ? _outputHeight : 1080;
    int ScreenWidth => _outputWidth > 0 ? _outputWidth : 1920;

    static WaylandOverlay()
    {
        if (!NativeLibrary.TryLoad(LibWayland, out var lib)) return;
        IntPtr Export(string name) => NativeLibrary.TryGetExport(lib, name, out var p) ? p : IntPtr.Zero;
        RegistryInterface = Export("wl_registry_interface");
        CompositorInterface = Export("wl_compositor_interface");
        ShmInterface = Export("wl_shm_interface");
        ShmPoolInterface = Export("wl_shm_pool_interface");
        SurfaceInterface = Export("wl_surface_interface");
        RegionInterface = Export("wl_region_interface");
        BufferInterface = Export("wl_buffer_interface");
        OutputInterface = Export("wl_output_interface");

        LayerSurfaceInterface = Interface("zwlr_layer_surface_v1", 4,
        [
            ("set_size", "uu", []),
            ("set_anchor", "u", []),
            ("set_exclusive_zone", "i", []),
            ("set_margin", "iiii", []),
            ("set_keyboard_interactivity", "u", []),
            ("get_popup", "o", [IntPtr.Zero]),
            ("ack_configure", "u", []),
            ("destroy", "", []),
            ("set_layer", "2u", []),
        ],
        [
            ("configure", "uuu", []),
            ("closed", "", []),
        ]);
        LayerShellInterface = Interface("zwlr_layer_shell_v1", 4,
        [
            ("get_layer_surface", "no?ous", [LayerSurfaceInterface, SurfaceInterface, OutputInterface, IntPtr.Zero, IntPtr.Zero]),
            ("destroy", "3", []),
        ], []);

        RegistryListener = Listener(
            (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, byte*, uint, void>)&OnGlobal,
            (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, void>)&OnGlobalRemove);
        OutputListener = Listener(
            (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, int, int, int, int, int, byte*, byte*, int, void>)&OnOutputGeometry,
            (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, int, int, int, void>)&OnOutputMode,
            (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, void>)&OnOutputDone,
            (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, int, void>)&OnOutputScale);
        LayerSurfaceListener = Listener(
            (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, uint, uint, void>)&OnConfigure,
            (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, void>)&OnClosed);
    }

    public WaylandOverlay(ILogger log)
    {
        _log = log;
        _self = (IntPtr)GCHandle.Alloc(this, GCHandleType.Weak);
        if (RegistryInterface == IntPtr.Zero)
        {
            Reason = "The Wayland popup needs libwayland-client.";
            return;
        }
        _thread = new Thread(Run) { IsBackground = true, Name = "CabinetPopupWayland" };
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(5));
        if (!Supported) Reason ??= "Couldn't connect to the Wayland compositor.";
    }

    void Run()
    {
        try
        {
            _display = wl_display_connect(IntPtr.Zero);
            if (_display == IntPtr.Zero) { Reason = "Couldn't connect to the Wayland display."; return; }
            Instances[_display] = this;
            _registry = Marshal(_display, WlDisplayGetRegistry, RegistryInterface, wl_proxy_get_version(_display), 0, [default]);
            wl_proxy_add_listener(_registry, RegistryListener, _self);
            wl_display_roundtrip(_display);
            if (_output != IntPtr.Zero) wl_display_roundtrip(_display);

            if (_layerShell == IntPtr.Zero || _compositor == IntPtr.Zero || _shm == IntPtr.Zero)
            {
                Reason = _layerShell == IntPtr.Zero
                    ? "This Wayland desktop doesn't allow overlays (no layer-shell support, as on GNOME). Cabinet Night falls back to XWayland when it's available."
                    : "The Wayland compositor is missing required interfaces.";
                return;
            }
            Supported = true;
            _log.LogInformation("cabinet popup: Wayland layer-shell overlay ready ({W}x{H} @{Scale}x, layer-shell v{V})",
                ScreenWidth, ScreenHeight, _outputScale, _layerShellVersion);
        }
        catch (Exception ex) { Reason = ex.Message; }
        finally { _ready.Set(); }

        if (!Supported) { Disconnect(); return; }
        Loop();
    }

    void Loop()
    {
        var fd = wl_display_get_fd(_display);
        while (!_stop.IsCancellationRequested)
        {
            while (_work.TryDequeue(out var job))
            {
                try { job(); }
                catch (Exception ex) { _log.LogWarning("cabinet popup: {Msg}", ex.Message); }
            }
            while (wl_display_prepare_read(_display) != 0) wl_display_dispatch_pending(_display);
            if (wl_display_flush(_display) < 0 && System.Runtime.InteropServices.Marshal.GetLastPInvokeError() != 11) { wl_display_cancel_read(_display); break; }
            var pfd = new PollFd { Fd = fd, Events = PollIn };
            var ready = poll(&pfd, 1, 100);
            if (ready > 0 && (pfd.Revents & PollIn) != 0)
            {
                if (wl_display_read_events(_display) < 0) break;
            }
            else wl_display_cancel_read(_display);
            if (wl_display_dispatch_pending(_display) < 0) break;
        }
        DestroySurface();
        Disconnect();
    }

    public void Show(SKBitmap card, PopupCorner corner, TimeSpan duration)
    {
        if (!Supported) return;
        var copy = card.Copy(SKColorType.Bgra8888);
        _work.Enqueue(() =>
        {
            using (copy) Present(copy, corner);
        });
        _hideCts?.Cancel();
        var cts = _hideCts = new CancellationTokenSource();
        _ = Task.Delay(duration, cts.Token).ContinueWith(t => { if (!t.IsCanceled) Hide(); }, TaskScheduler.Default);
    }

    public void Hide()
    {
        if (Supported) _work.Enqueue(DestroySurface);
    }

    void Present(SKBitmap card, PopupCorner corner)
    {
        DestroySurface();
        var scale = Math.Max(1, _outputScale);
        var width = card.Width / scale * scale;
        var height = card.Height / scale * scale;
        var stride = width * 4;
        var size = stride * height;

        var memfd = memfd_create("cabinet-night-card", MfdCloexec);
        if (memfd < 0) throw new InvalidOperationException("memfd_create failed");
        try
        {
            if (ftruncate(memfd, size) != 0) throw new InvalidOperationException("ftruncate failed");
            var map = mmap(IntPtr.Zero, (nuint)size, ProtRead | ProtWrite, MapShared, memfd, 0);
            if (map == new IntPtr(-1)) throw new InvalidOperationException("mmap failed");
            try
            {
                var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
                using var target = new SKBitmap();
                target.InstallPixels(info, map, stride);
                using var canvas = new SKCanvas(target);
                canvas.Clear(SKColors.Transparent);
                using var image = SKImage.FromBitmap(card);
                canvas.DrawImage(image, 0, 0, SKSamplingOptions.Default);
                canvas.Flush();
            }
            finally { munmap(map, (nuint)size); }

            var pool = Marshal(_shm, WlShmCreatePool, ShmPoolInterface, wl_proxy_get_version(_shm), 0,
                [default, Fd(memfd), Int(size)]);
            _buffer = Marshal(pool, WlShmPoolCreateBuffer, BufferInterface, wl_proxy_get_version(pool), 0,
                [default, Int(0), Int(width), Int(height), Int(stride), Uint(ShmFormatArgb8888)]);
            Marshal(pool, WlShmPoolDestroy, IntPtr.Zero, wl_proxy_get_version(pool), MarshalDestroy, []);
        }
        finally { close(memfd); }

        _surface = Marshal(_compositor, WlCompositorCreateSurface, SurfaceInterface, wl_proxy_get_version(_compositor), 0, [default]);
        var region = Marshal(_compositor, WlCompositorCreateRegion, RegionInterface, wl_proxy_get_version(_compositor), 0, [default]);
        Marshal(_surface, WlSurfaceSetInputRegion, IntPtr.Zero, wl_proxy_get_version(_surface), 0, [Obj(region)]);
        Marshal(region, WlRegionDestroy, IntPtr.Zero, wl_proxy_get_version(region), MarshalDestroy, []);
        if (scale > 1 && wl_proxy_get_version(_surface) >= 3)
            Marshal(_surface, WlSurfaceSetBufferScale, IntPtr.Zero, wl_proxy_get_version(_surface), 0, [Int(scale)]);

        var ns = System.Runtime.InteropServices.Marshal.StringToCoTaskMemUTF8("cabinet-night");
        try
        {
            _layerSurface = Marshal(_layerShell, LayerShellGetLayerSurface, LayerSurfaceInterface, _layerShellVersion, 0,
                [default, Obj(_surface), Obj(IntPtr.Zero), Uint(LayerOverlay), Str(ns)]);
        }
        finally { System.Runtime.InteropServices.Marshal.FreeCoTaskMem(ns); }
        wl_proxy_add_listener(_layerSurface, LayerSurfaceListener, _self);

        var logicalW = width / scale;
        var logicalH = height / scale;
        var margin = (int)(ScreenHeight / scale * 0.03);
        var anchor = corner switch
        {
            PopupCorner.BottomLeft => AnchorBottom | AnchorLeft,
            PopupCorner.TopRight => AnchorTop | AnchorRight,
            PopupCorner.TopLeft => AnchorTop | AnchorLeft,
            PopupCorner.Center => 0u,
            _ => AnchorBottom | AnchorRight,
        };
        var v = _layerShellVersion;
        Marshal(_layerSurface, LayerSurfaceSetSize, IntPtr.Zero, v, 0, [Uint((uint)logicalW), Uint((uint)logicalH)]);
        Marshal(_layerSurface, LayerSurfaceSetAnchor, IntPtr.Zero, v, 0, [Uint(anchor)]);
        if (anchor != 0) Marshal(_layerSurface, LayerSurfaceSetMargin, IntPtr.Zero, v, 0, [Int(margin), Int(margin), Int(margin), Int(margin)]);
        Marshal(_layerSurface, LayerSurfaceSetKeyboardInteractivity, IntPtr.Zero, v, 0, [Uint(0)]);
        _configured = false;
        Marshal(_surface, WlSurfaceCommit, IntPtr.Zero, wl_proxy_get_version(_surface), 0, []);
        wl_display_roundtrip(_display);
        if (_layerSurface == IntPtr.Zero || !_configured) return;

        Marshal(_surface, WlSurfaceAttach, IntPtr.Zero, wl_proxy_get_version(_surface), 0, [Obj(_buffer), Int(0), Int(0)]);
        Marshal(_surface, WlSurfaceDamage, IntPtr.Zero, wl_proxy_get_version(_surface), 0, [Int(0), Int(0), Int(logicalW), Int(logicalH)]);
        Marshal(_surface, WlSurfaceCommit, IntPtr.Zero, wl_proxy_get_version(_surface), 0, []);
        wl_display_flush(_display);
    }

    void DestroySurface()
    {
        if (_layerSurface != IntPtr.Zero)
        {
            Marshal(_layerSurface, LayerSurfaceDestroy, IntPtr.Zero, _layerShellVersion, MarshalDestroy, []);
            _layerSurface = IntPtr.Zero;
        }
        if (_surface != IntPtr.Zero)
        {
            Marshal(_surface, WlSurfaceDestroy, IntPtr.Zero, wl_proxy_get_version(_surface), MarshalDestroy, []);
            _surface = IntPtr.Zero;
        }
        if (_buffer != IntPtr.Zero)
        {
            Marshal(_buffer, WlBufferDestroy, IntPtr.Zero, wl_proxy_get_version(_buffer), MarshalDestroy, []);
            _buffer = IntPtr.Zero;
        }
        if (_display != IntPtr.Zero) wl_display_flush(_display);
    }

    void Disconnect()
    {
        if (_display == IntPtr.Zero) return;
        Instances.TryRemove(_display, out _);
        wl_display_disconnect(_display);
        _display = IntPtr.Zero;
    }

    public void Dispose()
    {
        _hideCts?.Cancel();
        _stop.Cancel();
    }

    static WaylandOverlay? From(IntPtr data) =>
        data == IntPtr.Zero ? null : GCHandle.FromIntPtr(data).Target as WaylandOverlay;

    [UnmanagedCallersOnly]
    static void OnGlobal(IntPtr data, IntPtr registry, uint name, byte* iface, uint version)
    {
        var self = From(data);
        if (self is null) return;
        var id = new string((sbyte*)iface);
        switch (id)
        {
            case "wl_compositor":
                self._compositor = Bind(registry, name, CompositorInterface, "wl_compositor", Math.Min(version, 4));
                break;
            case "wl_shm":
                self._shm = Bind(registry, name, ShmInterface, "wl_shm", 1);
                break;
            case "zwlr_layer_shell_v1":
                self._layerShellVersion = Math.Min(version, 4);
                self._layerShell = Bind(registry, name, LayerShellInterface, "zwlr_layer_shell_v1", self._layerShellVersion);
                break;
            case "wl_output" when self._output == IntPtr.Zero:
                self._output = Bind(registry, name, OutputInterface, "wl_output", Math.Min(version, 2));
                wl_proxy_add_listener(self._output, OutputListener, data);
                break;
        }
    }

    [UnmanagedCallersOnly]
    static void OnGlobalRemove(IntPtr data, IntPtr registry, uint name) { }

    [UnmanagedCallersOnly]
    static void OnOutputGeometry(IntPtr data, IntPtr output, int x, int y, int physW, int physH, int subpixel, byte* make, byte* model, int transform) { }

    [UnmanagedCallersOnly]
    static void OnOutputMode(IntPtr data, IntPtr output, uint flags, int width, int height, int refresh)
    {
        if ((flags & OutputModeCurrent) == 0 || From(data) is not { } self) return;
        self._outputWidth = width;
        self._outputHeight = height;
    }

    [UnmanagedCallersOnly]
    static void OnOutputDone(IntPtr data, IntPtr output) { }

    [UnmanagedCallersOnly]
    static void OnOutputScale(IntPtr data, IntPtr output, int factor)
    {
        if (From(data) is { } self) self._outputScale = Math.Max(1, factor);
    }

    [UnmanagedCallersOnly]
    static void OnConfigure(IntPtr data, IntPtr layerSurface, uint serial, uint width, uint height)
    {
        Marshal(layerSurface, LayerSurfaceAckConfigure, IntPtr.Zero, wl_proxy_get_version(layerSurface), 0, [Uint(serial)]);
        if (From(data) is { } self) self._configured = true;
    }

    [UnmanagedCallersOnly]
    static void OnClosed(IntPtr data, IntPtr layerSurface)
    {
        if (From(data) is not { } self || self._layerSurface != layerSurface) return;
        self._work.Enqueue(self.DestroySurface);
    }

    static IntPtr Bind(IntPtr registry, uint name, IntPtr iface, string ifaceName, uint version)
    {
        var str = System.Runtime.InteropServices.Marshal.StringToCoTaskMemUTF8(ifaceName);
        try { return Marshal(registry, WlRegistryBind, iface, version, 0, [Uint(name), Str(str), Uint(version), default]); }
        finally { System.Runtime.InteropServices.Marshal.FreeCoTaskMem(str); }
    }

    static IntPtr Marshal(IntPtr proxy, uint opcode, IntPtr iface, uint version, uint flags, ReadOnlySpan<long> args)
    {
        Span<long> buffer = stackalloc long[Math.Max(1, args.Length)];
        args.CopyTo(buffer);
        fixed (long* p = buffer) return wl_proxy_marshal_array_flags(proxy, opcode, iface, version, flags, p);
    }

    static long Uint(uint v) => v;
    static long Int(int v) => (uint)v;
    static long Fd(int v) => (uint)v;
    static long Obj(IntPtr p) => (long)p;
    static long Str(IntPtr p) => (long)p;

    static IntPtr Interface(string name, int version, (string Name, string Signature, IntPtr[] Types)[] requests, (string Name, string Signature, IntPtr[] Types)[] events)
    {
        static IntPtr Messages((string Name, string Signature, IntPtr[] Types)[] list)
        {
            if (list.Length == 0) return IntPtr.Zero;
            var table = (IntPtr*)NativeMemory.AllocZeroed((nuint)(list.Length * 3 * sizeof(IntPtr)));
            for (var i = 0; i < list.Length; i++)
            {
                var (n, sig, types) = list[i];
                var argCount = sig.Count(c => char.IsLetter(c));
                var typeTable = (IntPtr*)NativeMemory.AllocZeroed((nuint)(Math.Max(1, argCount) * sizeof(IntPtr)));
                for (var t = 0; t < types.Length && t < argCount; t++) typeTable[t] = types[t];
                table[i * 3] = System.Runtime.InteropServices.Marshal.StringToCoTaskMemUTF8(n);
                table[i * 3 + 1] = System.Runtime.InteropServices.Marshal.StringToCoTaskMemUTF8(sig);
                table[i * 3 + 2] = (IntPtr)typeTable;
            }
            return (IntPtr)table;
        }

        var iface = (WlInterface*)NativeMemory.AllocZeroed((nuint)sizeof(WlInterface));
        iface->Name = System.Runtime.InteropServices.Marshal.StringToCoTaskMemUTF8(name);
        iface->Version = version;
        iface->MethodCount = requests.Length;
        iface->Methods = Messages(requests);
        iface->EventCount = events.Length;
        iface->Events = Messages(events);
        return (IntPtr)iface;
    }

    static IntPtr Listener(params IntPtr[] callbacks)
    {
        var table = (IntPtr*)NativeMemory.AllocZeroed((nuint)(callbacks.Length * sizeof(IntPtr)));
        for (var i = 0; i < callbacks.Length; i++) table[i] = callbacks[i];
        return (IntPtr)table;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WlInterface
    {
        public IntPtr Name;
        public int Version;
        public int MethodCount;
        public IntPtr Methods;
        public int EventCount;
        public IntPtr Events;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PollFd { public int Fd; public short Events; public short Revents; }

    [DllImport(LibWayland)] static extern IntPtr wl_display_connect(IntPtr name);
    [DllImport(LibWayland)] static extern void wl_display_disconnect(IntPtr display);
    [DllImport(LibWayland)] static extern int wl_display_roundtrip(IntPtr display);
    [DllImport(LibWayland)] static extern int wl_display_get_fd(IntPtr display);
    [DllImport(LibWayland)] static extern int wl_display_prepare_read(IntPtr display);
    [DllImport(LibWayland)] static extern int wl_display_read_events(IntPtr display);
    [DllImport(LibWayland)] static extern void wl_display_cancel_read(IntPtr display);
    [DllImport(LibWayland)] static extern int wl_display_dispatch_pending(IntPtr display);
    [DllImport(LibWayland, SetLastError = true)] static extern int wl_display_flush(IntPtr display);
    [DllImport(LibWayland)] static extern uint wl_proxy_get_version(IntPtr proxy);
    [DllImport(LibWayland)] static extern int wl_proxy_add_listener(IntPtr proxy, IntPtr implementation, IntPtr data);
    [DllImport(LibWayland)]
    static extern IntPtr wl_proxy_marshal_array_flags(IntPtr proxy, uint opcode, IntPtr iface, uint version, uint flags, long* args);

    [DllImport(LibC, SetLastError = true)] static extern int memfd_create(string name, int flags);
    [DllImport(LibC, SetLastError = true)] static extern int ftruncate(int fd, long length);
    [DllImport(LibC, SetLastError = true)] static extern IntPtr mmap(IntPtr addr, nuint length, int prot, int flags, int fd, long offset);
    [DllImport(LibC)] static extern int munmap(IntPtr addr, nuint length);
    [DllImport(LibC)] static extern int close(int fd);
    [DllImport(LibC, SetLastError = true)] static extern int poll(PollFd* fds, ulong count, int timeout);
}
