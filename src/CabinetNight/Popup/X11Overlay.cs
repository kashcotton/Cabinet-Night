using System.Runtime.InteropServices;
using SkiaSharp;

namespace CabinetNight.Popup;

[System.Runtime.Versioning.SupportedOSPlatform("linux")]
sealed class X11Overlay : ICabinetOverlay
{
    const string LibX11 = "libX11.so.6";
    const string LibXext = "libXext.so.6";

    const int TrueColor = 4;
    const int InputOutput = 1;
    const int ZPixmap = 2;
    const int ShapeBounding = 0, ShapeInput = 2, ShapeSet = 0, Unsorted = 0;
    const ulong CWBackPixel = 1 << 1, CWBorderPixel = 1 << 3, CWOverrideRedirect = 1 << 9, CWColormap = 1 << 13;

    readonly ILogger _log;
    readonly object _gate = new();
    readonly XErrorHandler _errorHandler;
    readonly bool _shapeAvailable;
    readonly int _screen;
    IntPtr _display;
    IntPtr _window;
    IntPtr _pixmap;
    int _depth;
    IntPtr _visual;
    IntPtr _colormap;
    CancellationTokenSource? _hideCts;
    Timer? _raiseTimer;

    public bool Supported => _display != IntPtr.Zero;
    public string? Reason { get; }
    public int ScreenHeight { get; }
    int ScreenWidth { get; }

    public X11Overlay(ILogger log)
    {
        _log = log;
        _errorHandler = OnXError;

        if (!NativeLibrary.TryLoad(LibX11, out _))
        {
            Reason = "The cabinet popup needs libX11 (install libx11-6). Until then, use join-qr.png from the data folder.";
            return;
        }
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
        {
            Reason = string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"))
                ? "No display found. The popup needs the plugin to run inside the cabinet's desktop session."
                : "This is a Wayland session without XWayland, so the popup can't draw. Enable XWayland, or use join-qr.png from the data folder.";
            return;
        }
        _shapeAvailable = NativeLibrary.TryLoad(LibXext, out _);

        XInitThreads();
        XSetErrorHandler(_errorHandler);
        _display = XOpenDisplay(IntPtr.Zero);
        if (_display == IntPtr.Zero)
        {
            Reason = "Couldn't connect to the X display " + Environment.GetEnvironmentVariable("DISPLAY") + ".";
            return;
        }
        _screen = XDefaultScreen(_display);
        ScreenWidth = XDisplayWidth(_display, _screen);
        ScreenHeight = XDisplayHeight(_display, _screen);
        CreateWindow();
    }

    void CreateWindow()
    {
        var root = XRootWindow(_display, _screen);
        if (XMatchVisualInfo(_display, _screen, 32, TrueColor, out var info) != 0)
        {
            _visual = info.visual;
            _depth = 32;
        }
        else
        {
            _visual = XDefaultVisual(_display, _screen);
            _depth = XDefaultDepth(_display, _screen);
        }
        _colormap = XCreateColormap(_display, root, _visual, 0);

        var attrs = new XSetWindowAttributes { override_redirect = 1, colormap = _colormap };
        _window = XCreateWindow(_display, root, 0, 0, 1, 1, 0, _depth, InputOutput, _visual,
            (UIntPtr)(CWOverrideRedirect | CWColormap | CWBackPixel | CWBorderPixel), ref attrs);
        XStoreName(_display, _window, "Cabinet Night");

        if (_shapeAvailable)
            XShapeCombineRectangles(_display, _window, ShapeInput, 0, 0, IntPtr.Zero, 0, ShapeSet, Unsorted);
        XFlush(_display);
        _log.LogInformation("cabinet popup: X11 overlay ready ({W}x{H}, depth {Depth}, shape {Shape})",
            ScreenWidth, ScreenHeight, _depth, _shapeAvailable);
    }

    public void Show(SKBitmap card, PopupCorner corner, TimeSpan duration)
    {
        if (_display == IntPtr.Zero) return;
        lock (_gate)
        {
            var (x, y) = OverlayPlacement.Position(corner, ScreenWidth, ScreenHeight, card.Width, card.Height);
            XUnmapWindow(_display, _window);
            XMoveResizeWindow(_display, _window, x, y, (uint)card.Width, (uint)card.Height);
            UploadCard(card);
            if (_shapeAvailable) ApplyBoundingShape(card);
            XMapRaised(_display, _window);
            XFlush(_display);
        }

        _raiseTimer?.Dispose();
        _raiseTimer = new Timer(_ => Raise(), null, TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(500));
        _hideCts?.Cancel();
        var cts = _hideCts = new CancellationTokenSource();
        _ = Task.Delay(duration, cts.Token).ContinueWith(t => { if (!t.IsCanceled) Hide(); }, TaskScheduler.Default);
    }

    void UploadCard(SKBitmap card)
    {
        var info = new SKImageInfo(card.Width, card.Height, SKColorType.Bgra8888,
            _depth == 32 ? SKAlphaType.Premul : SKAlphaType.Opaque);
        using var pixels = new SKBitmap(info);
        using (var canvas = new SKCanvas(pixels))
        {
            canvas.Clear(_depth == 32 ? SKColors.Transparent : new SKColor(0x0A, 0x09, 0x15));
            using var source = SKImage.FromBitmap(card);
            canvas.DrawImage(source, 0, 0, SKSamplingOptions.Default);
        }

        if (_pixmap != IntPtr.Zero) XFreePixmap(_display, _pixmap);
        _pixmap = XCreatePixmap(_display, _window, (uint)card.Width, (uint)card.Height, (uint)_depth);
        var gc = XCreateGC(_display, _pixmap, UIntPtr.Zero, IntPtr.Zero);
        var image = XCreateImage(_display, _visual, (uint)_depth, ZPixmap, 0, pixels.GetPixels(),
            (uint)card.Width, (uint)card.Height, 32, pixels.RowBytes);
        try
        {
            XPutImage(_display, _pixmap, gc, image, 0, 0, 0, 0, (uint)card.Width, (uint)card.Height);
        }
        finally
        {
            XFree(image);
            XFreeGC(_display, gc);
        }
        XSetWindowBackgroundPixmap(_display, _window, _pixmap);
        XClearWindow(_display, _window);
    }

    void ApplyBoundingShape(SKBitmap card)
    {
        var rects = new List<XRectangle>(card.Height);
        for (var row = 0; row < card.Height; row++)
        {
            var left = -1;
            var right = -1;
            for (var col = 0; col < card.Width; col++)
            {
                if (card.GetPixel(col, row).Alpha < 128) continue;
                if (left < 0) left = col;
                right = col;
            }
            if (left >= 0)
                rects.Add(new XRectangle { x = (short)left, y = (short)row, width = (ushort)(right - left + 1), height = 1 });
        }
        var array = rects.ToArray();
        var handle = GCHandle.Alloc(array, GCHandleType.Pinned);
        try
        {
            XShapeCombineRectangles(_display, _window, ShapeBounding, 0, 0, handle.AddrOfPinnedObject(), array.Length, ShapeSet, Unsorted);
        }
        finally { handle.Free(); }
    }

    void Raise()
    {
        lock (_gate)
        {
            if (_display == IntPtr.Zero) return;
            XRaiseWindow(_display, _window);
            XFlush(_display);
        }
    }

    public void Hide()
    {
        _raiseTimer?.Dispose();
        _raiseTimer = null;
        lock (_gate)
        {
            if (_display == IntPtr.Zero) return;
            XUnmapWindow(_display, _window);
            XFlush(_display);
        }
    }

    public void Dispose()
    {
        _hideCts?.Cancel();
        _raiseTimer?.Dispose();
        lock (_gate)
        {
            if (_display == IntPtr.Zero) return;
            if (_pixmap != IntPtr.Zero) XFreePixmap(_display, _pixmap);
            XDestroyWindow(_display, _window);
            XFreeColormap(_display, _colormap);
            XCloseDisplay(_display);
            _display = IntPtr.Zero;
        }
    }

    int OnXError(IntPtr display, ref XErrorEvent error)
    {
        _log.LogWarning("cabinet popup: X error {Code} on request {Request}", error.error_code, error.request_code);
        return 0;
    }

    delegate int XErrorHandler(IntPtr display, ref XErrorEvent error);

    [StructLayout(LayoutKind.Sequential)]
    struct XErrorEvent
    {
        public int type;
        public IntPtr display;
        public UIntPtr resourceid;
        public UIntPtr serial;
        public byte error_code;
        public byte request_code;
        public byte minor_code;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct XVisualInfo
    {
        public IntPtr visual;
        public UIntPtr visualid;
        public int screen;
        public int depth;
        public int @class;
        public UIntPtr red_mask, green_mask, blue_mask;
        public int colormap_size;
        public int bits_per_rgb;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct XSetWindowAttributes
    {
        public IntPtr background_pixmap;
        public UIntPtr background_pixel;
        public IntPtr border_pixmap;
        public UIntPtr border_pixel;
        public int bit_gravity;
        public int win_gravity;
        public int backing_store;
        public UIntPtr backing_planes;
        public UIntPtr backing_pixel;
        public int save_under;
        public IntPtr event_mask;
        public IntPtr do_not_propagate_mask;
        public int override_redirect;
        public IntPtr colormap;
        public IntPtr cursor;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct XRectangle { public short x, y; public ushort width, height; }

    [DllImport(LibX11)] static extern int XInitThreads();
    [DllImport(LibX11)] static extern IntPtr XSetErrorHandler(XErrorHandler handler);
    [DllImport(LibX11)] static extern IntPtr XOpenDisplay(IntPtr name);
    [DllImport(LibX11)] static extern int XCloseDisplay(IntPtr display);
    [DllImport(LibX11)] static extern int XDefaultScreen(IntPtr display);
    [DllImport(LibX11)] static extern int XDisplayWidth(IntPtr display, int screen);
    [DllImport(LibX11)] static extern int XDisplayHeight(IntPtr display, int screen);
    [DllImport(LibX11)] static extern IntPtr XRootWindow(IntPtr display, int screen);
    [DllImport(LibX11)] static extern IntPtr XDefaultVisual(IntPtr display, int screen);
    [DllImport(LibX11)] static extern int XDefaultDepth(IntPtr display, int screen);
    [DllImport(LibX11)] static extern int XMatchVisualInfo(IntPtr display, int screen, int depth, int @class, out XVisualInfo info);
    [DllImport(LibX11)] static extern IntPtr XCreateColormap(IntPtr display, IntPtr window, IntPtr visual, int alloc);
    [DllImport(LibX11)] static extern int XFreeColormap(IntPtr display, IntPtr colormap);
    [DllImport(LibX11)]
    static extern IntPtr XCreateWindow(IntPtr display, IntPtr parent, int x, int y, uint width, uint height, uint border,
        int depth, int @class, IntPtr visual, UIntPtr valueMask, ref XSetWindowAttributes attributes);
    [DllImport(LibX11)] static extern int XDestroyWindow(IntPtr display, IntPtr window);
    [DllImport(LibX11)] static extern int XStoreName(IntPtr display, IntPtr window, string name);
    [DllImport(LibX11)] static extern int XMoveResizeWindow(IntPtr display, IntPtr window, int x, int y, uint width, uint height);
    [DllImport(LibX11)] static extern int XMapRaised(IntPtr display, IntPtr window);
    [DllImport(LibX11)] static extern int XUnmapWindow(IntPtr display, IntPtr window);
    [DllImport(LibX11)] static extern int XRaiseWindow(IntPtr display, IntPtr window);
    [DllImport(LibX11)] static extern int XClearWindow(IntPtr display, IntPtr window);
    [DllImport(LibX11)] static extern int XSetWindowBackgroundPixmap(IntPtr display, IntPtr window, IntPtr pixmap);
    [DllImport(LibX11)] static extern IntPtr XCreatePixmap(IntPtr display, IntPtr drawable, uint width, uint height, uint depth);
    [DllImport(LibX11)] static extern int XFreePixmap(IntPtr display, IntPtr pixmap);
    [DllImport(LibX11)] static extern IntPtr XCreateGC(IntPtr display, IntPtr drawable, UIntPtr valueMask, IntPtr values);
    [DllImport(LibX11)] static extern int XFreeGC(IntPtr display, IntPtr gc);
    [DllImport(LibX11)]
    static extern IntPtr XCreateImage(IntPtr display, IntPtr visual, uint depth, int format, int offset, IntPtr data,
        uint width, uint height, int bitmapPad, int bytesPerLine);
    [DllImport(LibX11)]
    static extern int XPutImage(IntPtr display, IntPtr drawable, IntPtr gc, IntPtr image, int srcX, int srcY, int dstX, int dstY, uint width, uint height);
    [DllImport(LibX11)] static extern int XFree(IntPtr data);
    [DllImport(LibX11)] static extern int XFlush(IntPtr display);
    [DllImport(LibXext)]
    static extern void XShapeCombineRectangles(IntPtr display, IntPtr window, int kind, int xOff, int yOff, IntPtr rectangles, int count, int op, int ordering);
}

static class OverlayPlacement
{
    public static (int X, int Y) Position(PopupCorner corner, int screenWidth, int screenHeight, int width, int height)
    {
        var margin = (int)(screenHeight * 0.03);
        return corner switch
        {
            PopupCorner.BottomLeft => (margin, screenHeight - height - margin),
            PopupCorner.TopRight => (screenWidth - width - margin, margin),
            PopupCorner.TopLeft => (margin, margin),
            PopupCorner.Center => ((screenWidth - width) / 2, (screenHeight - height) / 2),
            _ => (screenWidth - width - margin, screenHeight - height - margin),
        };
    }
}
