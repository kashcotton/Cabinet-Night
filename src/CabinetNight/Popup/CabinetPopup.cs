using System.Runtime.InteropServices;
using CabinetNight.Config;
using SkiaSharp;

namespace CabinetNight.Popup;

public enum PopupCorner { BottomRight, BottomLeft, TopRight, TopLeft, Center }

public interface ICabinetOverlay : IDisposable
{
    bool Supported { get; }
    string? Reason { get; }
    void Show(SKBitmap card, PopupCorner corner, TimeSpan duration);
    void Hide();
    int ScreenHeight { get; }
}

public sealed class CabinetPopup : IDisposable
{
    readonly ICabinetOverlay _overlay;
    readonly Func<AppSettings> _settings;
    readonly Func<bool> _gameRunning;
    readonly Func<(string Url, string Pin)> _join;
    readonly ILogger _log;

    public CabinetPopup(Func<AppSettings> settings, Func<bool> gameRunning, Func<(string Url, string Pin)> join, ILogger log, ICabinetOverlay? overlay = null)
    {
        _settings = settings;
        _gameRunning = gameRunning;
        _join = join;
        _log = log;
        _overlay = overlay ?? CreatePlatformOverlay(log);
    }

    public bool Supported => _overlay.Supported;
    public string? Reason => _overlay.Reason;

    static ICabinetOverlay CreatePlatformOverlay(ILogger log)
    {
        if (OperatingSystem.IsWindows())
        {
            try { return new WindowsOverlay(log); }
            catch (Exception ex) { return new NoOverlay("The cabinet popup couldn't start: " + ex.Message); }
        }
        if (OperatingSystem.IsLinux()) return CreateLinuxOverlay(log);
        return new NoOverlay("The cabinet popup only runs on the cabinet (Windows or Linux).");
    }

    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    static ICabinetOverlay CreateLinuxOverlay(ILogger log)
    {
        string? waylandReason = null;
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
        {
            try
            {
                var wayland = new WaylandOverlay(log);
                if (wayland.Supported) return wayland;
                waylandReason = wayland.Reason;
                wayland.Dispose();
            }
            catch (Exception ex) { waylandReason = ex.Message; }
            log.LogInformation("cabinet popup: Wayland overlay unavailable ({Reason}), trying X11", waylandReason);
        }
        try
        {
            var x11 = new X11Overlay(log);
            if (x11.Supported) return x11;
            return new NoOverlay(waylandReason is null ? x11.Reason ?? "The cabinet popup couldn't start." : waylandReason + " " + x11.Reason);
        }
        catch (Exception ex) { return new NoOverlay("The cabinet popup couldn't start: " + ex.Message); }
    }

    public string? Show(string? headline = null, bool force = false)
    {
        var s = _settings();
        if (!_overlay.Supported) return _overlay.Reason;
        if (!s.CabinetQrPopup && !force) return "The cabinet popup is turned off in the plugin settings.";
        if (_gameRunning() && !force) return "A game is running, so the popup waits. It never covers a run.";
        try
        {
            var (url, pin) = _join();
            var height = (int)(_overlay.ScreenHeight * (s.CabinetQrCorner == PopupCorner.Center ? 0.62 : 0.46));
            using var card = PopupCard.Render(url, pin, headline, height);
            _overlay.Show(card, s.CabinetQrCorner, TimeSpan.FromSeconds(s.CabinetQrSeconds));
            return null;
        }
        catch (Exception ex)
        {
            _log.LogWarning("cabinet popup failed: {Msg}", ex.Message);
            return "The popup failed: " + ex.Message;
        }
    }

    public string? ShowUpNext(string title, string? system, IReadOnlyList<string> players)
    {
        var s = _settings();
        if (!_overlay.Supported) return _overlay.Reason;
        if (!s.CabinetUpNextPopup) return "The up-next card is turned off in the plugin settings.";
        if (_gameRunning()) return "A game is running, so the card waits.";
        try
        {
            var height = (int)(_overlay.ScreenHeight * (s.CabinetQrCorner == PopupCorner.Center ? 0.62 : 0.46));
            using var card = PopupCard.RenderUpNext(title, system, players, height);
            _overlay.Show(card, s.CabinetQrCorner, TimeSpan.FromSeconds(Math.Max(12, s.CabinetQrSeconds)));
            return null;
        }
        catch (Exception ex)
        {
            _log.LogWarning("up-next card failed: {Msg}", ex.Message);
            return "The card failed: " + ex.Message;
        }
    }

    public void Hide() => _overlay.Hide();

    public void Dispose() => _overlay.Dispose();

    sealed class NoOverlay(string reason) : ICabinetOverlay
    {
        public bool Supported => false;
        public string? Reason => reason;
        public int ScreenHeight => 1080;
        public void Show(SKBitmap card, PopupCorner corner, TimeSpan duration) { }
        public void Hide() { }
        public void Dispose() { }
    }
}

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
sealed class WindowsOverlay : ICabinetOverlay
{
    readonly ILogger _log;
    readonly Thread _thread;
    readonly ManualResetEventSlim _ready = new();
    IntPtr _hwnd;
    WndProc? _proc;
    CancellationTokenSource? _hideCts;
    string? _error;

    const int WM_APP_SHOW = 0x8001, WM_APP_HIDE = 0x8002, WM_APP_QUIT = 0x8003;
    const int WM_MOUSEACTIVATE = 0x0021, MA_NOACTIVATE = 3;
    const uint WS_POPUP = 0x80000000;
    const uint WS_EX_LAYERED = 0x00080000, WS_EX_TOPMOST = 0x00000008, WS_EX_TOOLWINDOW = 0x00000080,
        WS_EX_NOACTIVATE = 0x08000000, WS_EX_TRANSPARENT = 0x00000020;
    const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4;
    const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010, SWP_SHOWWINDOW = 0x0040;
    const byte AC_SRC_ALPHA = 1;
    const int ULW_ALPHA = 2;
    static readonly IntPtr HWND_TOPMOST = new(-1);
    readonly object _gate = new();
    (SKBitmap Bmp, PopupCorner Corner)? _pending;

    public bool Supported => _hwnd != IntPtr.Zero;
    public string? Reason => _error;
    public int ScreenHeight { get; private set; } = 1080;

    public WindowsOverlay(ILogger log)
    {
        _log = log;
        _thread = new Thread(Run) { IsBackground = true, Name = "CabinetPopup" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(5));
        if (_hwnd == IntPtr.Zero) _error ??= "Could not create the popup window (is the plugin running in a desktop session?).";
    }

    void Run()
    {
        try
        {
            try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }
            ScreenHeight = GetSystemMetrics(1);
            var hInst = GetModuleHandle(null);
            _proc = WindowProcedure;
            var wc = new WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
                hInstance = hInst,
                lpszClassName = "CabinetNightPopup",
            };
            RegisterClassEx(ref wc);
            const uint exStyle = WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT;
            _hwnd = CreateWindowEx(exStyle, "CabinetNightPopup", "Cabinet Night", WS_POPUP, 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, hInst, IntPtr.Zero);
            if (_hwnd == IntPtr.Zero) _error = $"CreateWindowEx failed ({Marshal.GetLastWin32Error()}).";
        }
        catch (Exception ex) { _error = ex.Message; }
        finally { _ready.Set(); }

        if (_hwnd == IntPtr.Zero) return;
        while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessage(ref msg);
        }
    }

    IntPtr WindowProcedure(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WM_APP_SHOW:
                (SKBitmap Bmp, PopupCorner Corner)? job;
                lock (_gate) { job = _pending; _pending = null; }
                if (job is { } j) { Present(j.Bmp, j.Corner); j.Bmp.Dispose(); }
                return IntPtr.Zero;
            case WM_APP_HIDE:
                ShowWindow(hwnd, SW_HIDE);
                return IntPtr.Zero;
            case WM_APP_QUIT:
                DestroyWindow(hwnd);
                PostQuitMessage(0);
                return IntPtr.Zero;
            case WM_MOUSEACTIVATE:
                return new IntPtr(MA_NOACTIVATE);
        }
        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    public void Show(SKBitmap card, PopupCorner corner, TimeSpan duration)
    {
        if (_hwnd == IntPtr.Zero) return;
        var copy = card.Copy(SKColorType.Bgra8888);
        lock (_gate) { _pending?.Bmp.Dispose(); _pending = (copy, corner); }
        PostMessage(_hwnd, WM_APP_SHOW, IntPtr.Zero, IntPtr.Zero);

        _hideCts?.Cancel();
        var cts = _hideCts = new CancellationTokenSource();
        _ = Task.Delay(duration, cts.Token).ContinueWith(t => { if (!t.IsCanceled) Hide(); }, TaskScheduler.Default);
    }

    public void Hide()
    {
        if (_hwnd != IntPtr.Zero) PostMessage(_hwnd, WM_APP_HIDE, IntPtr.Zero, IntPtr.Zero);
    }

    void Present(SKBitmap bmp, PopupCorner corner)
    {
        var (x, y) = OverlayPlacement.Position(corner, GetSystemMetrics(0), GetSystemMetrics(1), bmp.Width, bmp.Height);

        var screenDc = GetDC(IntPtr.Zero);
        var memDc = CreateCompatibleDC(screenDc);
        var bi = new BITMAPINFO
        {
            biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = bmp.Width,
            biHeight = -bmp.Height,
            biPlanes = 1,
            biBitCount = 32,
        };
        var dib = CreateDIBSection(memDc, ref bi, 0, out var bits, IntPtr.Zero, 0);
        try
        {
            unsafe
            {
                Buffer.MemoryCopy((void*)bmp.GetPixels(), (void*)bits, (long)bmp.ByteCount, bmp.ByteCount);
            }
            var old = SelectObject(memDc, dib);
            var pos = new POINT { X = x, Y = y };
            var size = new SIZE { cx = bmp.Width, cy = bmp.Height };
            var src = new POINT();
            var blend = new BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = 255, AlphaFormat = AC_SRC_ALPHA };
            UpdateLayeredWindow(_hwnd, screenDc, ref pos, ref size, memDc, ref src, 0, ref blend, ULW_ALPHA);
            SelectObject(memDc, old);
            SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
            ShowWindow(_hwnd, SW_SHOWNOACTIVATE);
        }
        finally
        {
            DeleteObject(dib);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    public void Dispose()
    {
        _hideCts?.Cancel();
        if (_hwnd != IntPtr.Zero) PostMessage(_hwnd, WM_APP_QUIT, IntPtr.Zero, IntPtr.Zero);
    }

    delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WNDCLASSEX
    {
        public uint cbSize, style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string? lpszMenuName, lpszClassName; public IntPtr hIconSm;
    }
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER { public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount; public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant; }
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFO { public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount; public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant; public uint bmiColors; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateWindowEx(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref MSG msg);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr dst, ref POINT pos, ref SIZE size, IntPtr src, ref POINT srcPos, uint key, ref BLENDFUNCTION blend, uint flags);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFO bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);
}
