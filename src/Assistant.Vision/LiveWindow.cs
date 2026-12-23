using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Assistant.Vision;

/// <summary>What the live window writes over the picture (--gesture-window).</summary>
/// <param name="Seen">What the camera makes of the hand ("two fingers up", "open palm", "no hand in view").</param>
/// <param name="Engaged">A touchpad pose (two, three or four fingers, the thumb) held long enough that it counts.</param>
/// <param name="Ratios">Index, middle, ring, little finger: tip-to-wrist over middle-joint-to-wrist (up at <paramref name="UpAt"/> or more).</param>
/// <param name="HeldBack">Why gestures are held back now (gestures off, the user's own keys or mouse, by name), or null: shown, never logged.</param>
/// <param name="Last">The last gesture that fired or was held back, and when (Environment.TickCount64).</param>
public sealed record LiveInfo(string Seen, bool Engaged, IReadOnlyList<double>? Ratios, double UpAt, string? HeldBack, string? Last, long LastAtMs);

/// <summary>
/// --gesture-window (21 Dec 2026, for testing): the camera's picture, mirrored, with the hand's 21 points and
/// lines, which fingers read as up, and what the gestures make of it. The picture stays in memory: it is never
/// written anywhere, and the window is left out of screenshots and screen sharing (as the overlay). A small
/// topmost tool window that never takes focus (not in Alt+Tab), so swipes and scrolls act on the apps under it;
/// closing it hides it until the next start. Drawn on a thread of its own from the latest frame.
/// </summary>
public sealed class LiveWindow : IDisposable
{
    private const string ClassName = "VoicePcVisionLiveWindow";
    private const string Title = "Hand gestures: live view (never saved)";
    private const uint WmApp = 0x8000;
    private const uint WmQuit = 0x0012;
    private const int Width = 640;
    private const int Height = 360;
    private static LiveWindow? _current;

    private static readonly (int A, int B)[] Bones =
    [
        (0, 1), (1, 2), (2, 3), (3, 4), (0, 5), (5, 6), (6, 7), (7, 8), (5, 9), (9, 10), (10, 11), (11, 12),
        (9, 13), (13, 14), (14, 15), (15, 16), (13, 17), (0, 17), (17, 18), (18, 19), (19, 20),
    ];

    private readonly Thread _thread;
    private readonly WndProc _wndProc = WindowProc;
    private readonly Lock _gate = new();
    private byte[] _incoming = [];
    private byte[] _drawing = [];
    private int _frameWidth, _frameHeight, _stride;
    private bool _frameNew;
    private long _frameAtMs;
    private float[]? _landmarks;
    private LiveInfo? _info;
    private bool _posted;
    private bool _closed;
    private bool _disposed;
    private uint _threadId;
    private nint _hwnd;
    private Bitmap? _back;

    /// <summary>The user has closed it. On its own thread.</summary>
    public event Action? Closed;

    public LiveWindow()
    {
        _current = this;
        var ready = new ManualResetEventSlim();
        _thread = new Thread(() => Loop(ready)) { IsBackground = true, Name = "Vision live window" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        ready.Wait(TimeSpan.FromSeconds(5));
    }

    /// <summary>A camera frame, on the frame thread before it goes back to the camera: copied, in memory only.</summary>
    public void PushFrame(VideoFrame frame)
    {
        lock (_gate)
        {
            if (_closed || _disposed) return;
            var bytes = frame.Stride * frame.Height;
            if (_incoming.Length != bytes) _incoming = new byte[bytes];
            Buffer.BlockCopy(frame.Bgra, 0, _incoming, 0, Math.Min(bytes, frame.Bgra.Length));
            (_frameWidth, _frameHeight, _stride) = (frame.Width, frame.Height, frame.Stride);
            _frameNew = true;
            _frameAtMs = Environment.TickCount64;
        }
        Post();
    }

    /// <summary>The frame's hand (its 21 points, image pixels) and what the gestures make of it.</summary>
    public void PushInfo(HandObservation? hand, LiveInfo info)
    {
        lock (_gate)
        {
            if (_closed || _disposed) return;
            _landmarks = hand is { Landmarks.Length: >= 63 } ? (float[])hand.Landmarks.Clone() : null;
            _info = info;
        }
        Post();
    }

    private void Post()
    {
        lock (_gate)
        {
            if (_posted || _hwnd == 0 || _disposed) return;
            _posted = true;
        }
        // To the window, not the thread: a window message still arrives while the window is being moved (Windows'
        // own move loop drops thread messages, which froze the picture until the next start).
        if (!PostMessageW(_hwnd, WmApp, 0, 0))
        {
            lock (_gate) _posted = false;
        }
    }

    /// <summary>The window thread: the latest frame drawn and shown.</summary>
    private void Redraw()
    {
        lock (_gate) _posted = false;
        try
        {
            Render();
            using var g = Graphics.FromHwnd(_hwnd);
            if (_back is not null) Blit(g, _hwnd, _back);
        }
        catch (Exception e) when (e is ExternalException or ArgumentException or InvalidOperationException)
        {
            // A failed drawing keeps the last one; the next frame draws again.
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        if (_threadId != 0) PostThreadMessageW(_threadId, WmQuit, 0, 0);
        _thread.Join(TimeSpan.FromSeconds(2));
        if (ReferenceEquals(_current, this)) _current = null;
    }

    private void Loop(ManualResetEventSlim ready)
    {
        _ = PeekMessageW(out _, 0, 0, 0, 0);
        var wc = new WndClassEx
        {
            Size = (uint)Marshal.SizeOf<WndClassEx>(),
            WndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            Instance = GetModuleHandleW(null),
            ClassName = ClassName,
            Cursor = LoadCursorW(0, IdcArrow),
        };
        _ = RegisterClassExW(ref wc);
        // 560x315 at 100% scaling, larger with the display's scaling (the picture is drawn at 640x360 and scaled).
        var dpi = GetDpiForSystem();
        var scale = (dpi == 0 ? 96 : dpi) / 96.0 * 0.875;
        var rect = new RectStruct { Right = (int)(Width * scale), Bottom = (int)(Height * scale) };
        const uint style = WsCaption | WsSysMenu | WsPopup;
        const uint exStyle = WsExTopmost | WsExToolWindow | WsExNoActivate;
        _ = AdjustWindowRectExForDpi(ref rect, style, false, exStyle, dpi == 0 ? 96 : dpi);
        var (w, h) = (rect.Right - rect.Left, rect.Bottom - rect.Top);
        // Bottom right of the primary screen's work area, clear of the taskbar.
        var area = new RectStruct();
        _ = SystemParametersInfoW(SpiGetWorkArea, 0, ref area, 0);
        _hwnd = CreateWindowExW(exStyle, ClassName, Title, style, area.Right - w - 16, area.Bottom - h - 16, w, h, 0, 0, GetModuleHandleW(null), 0);
        if (_hwnd != 0)
        {
            _ = SetWindowDisplayAffinity(_hwnd, WdaExcludeFromCapture);
            Render();
            ShowWindow(_hwnd, SwShowNoActivate);
        }
        _threadId = GetCurrentThreadId();
        ready.Set();
        while (GetMessageW(out var msg, 0, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
        if (_hwnd != 0) DestroyWindow(_hwnd);
        _back?.Dispose();
    }

    /// <summary>Draws the latest frame, hand and words into the back buffer.</summary>
    private void Render()
    {
        float[]? points;
        LiveInfo? info;
        int fw, fh, stride;
        long frameAt;
        lock (_gate)
        {
            if (_frameNew)
            {
                (_incoming, _drawing) = (_drawing, _incoming);
                _frameNew = false;
            }
            points = _landmarks;
            info = _info;
            (fw, fh, stride, frameAt) = (_frameWidth, _frameHeight, _stride, _frameAtMs);
        }
        _back ??= new Bitmap(Width, Height, PixelFormat.Format32bppRgb);
        var now = Environment.TickCount64;
        var live = fw > 0 && _drawing.Length >= stride * fh && now - frameAt < 1500;
        Paint(_back, live ? new VideoFrame(_drawing, fw, fh, stride, 0) : null, points, info, now);
    }

    /// <summary>
    /// The window's picture (640x360): the frame mirrored (as a mirror: the user's right hand on the right), the
    /// hand's points over it, and the words. No frame: "Camera off". Static, for the tests (with made-up frames).
    /// </summary>
    public static void Paint(Bitmap target, VideoFrame? frame, float[]? points, LiveInfo? info, long nowMs)
    {
        using var g = Graphics.FromImage(target);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(Color.FromArgb(24, 24, 24));
        if (frame is { } f)
        {
            var pin = GCHandle.Alloc(f.Bgra, GCHandleType.Pinned);
            var saved = g.Save();
            try
            {
                using var picture = new Bitmap(f.Width, f.Height, f.Stride, PixelFormat.Format32bppRgb, pin.AddrOfPinnedObject());
                g.TranslateTransform(Width, 0);
                g.ScaleTransform(-1, 1);
                g.DrawImage(picture, new Rectangle(0, 0, Width, Height), 0, 0, f.Width, f.Height, GraphicsUnit.Pixel);
            }
            finally
            {
                g.Restore(saved);
                pin.Free();
            }
            if (points is { Length: >= 63 }) DrawHand(g, points, info, f.Width, f.Height);
        }
        DrawWords(g, info, frame is not null, nowMs);
    }

    private static void DrawHand(Graphics g, float[] points, LiveInfo? info, int fw, int fh)
    {
        var sx = Width / (float)fw;
        var sy = Height / (float)fh;
        PointF At(int i) => new(Width - points[i * 3] * sx, points[i * 3 + 1] * sy);
        // A finger's bones green when it reads as up, grey when down; the palm white.
        bool Up(int finger) => info?.Ratios is { Count: 4 } r && finger is >= 0 and < 4 && r[finger] >= info.UpAt;
        int FingerOf(int point) => point switch { >= 5 and <= 8 => 0, >= 9 and <= 12 => 1, >= 13 and <= 16 => 2, >= 17 and <= 20 => 3, _ => -1 };
        using var up = new Pen(Color.FromArgb(240, 60, 220, 90), 3f);
        using var down = new Pen(Color.FromArgb(220, 170, 170, 170), 3f);
        using var palm = new Pen(Color.FromArgb(230, 255, 255, 255), 2f);
        foreach (var (a, b) in Bones)
        {
            var finger = Math.Max(FingerOf(a), FingerOf(b));
            var palmBone = a == 0 || (FingerOf(a) != FingerOf(b) && a % 4 == 1) || (a, b) is (5, 9) or (9, 13) or (13, 17);
            var pen = palmBone || finger < 0 ? palm : Up(finger) ? up : down;
            g.DrawLine(pen, At(a), At(b));
        }
        using var dot = new SolidBrush(Color.FromArgb(240, 230, 40, 40));
        for (var i = 0; i < 21; i++)
        {
            var p = At(i);
            g.FillEllipse(dot, p.X - 3.5f, p.Y - 3.5f, 7, 7);
        }
    }

    private static void DrawWords(Graphics g, LiveInfo? info, bool live, long now)
    {
        using var big = new Font("Segoe UI Semibold", 22, FontStyle.Regular, GraphicsUnit.Pixel);
        using var small = new Font("Segoe UI", 13, FontStyle.Regular, GraphicsUnit.Pixel);
        using var shade = new SolidBrush(Color.FromArgb(170, 0, 0, 0));
        void Text(string text, Font font, Color color, float x, float y, bool wrap = false)
        {
            var size = g.MeasureString(text, font, wrap ? (int)(Width - 2 * x) : int.MaxValue);
            g.FillRectangle(shade, x - 4, y - 2, size.Width + 8, size.Height + 2);
            using var brush = new SolidBrush(color);
            g.DrawString(text, font, brush, new RectangleF(x, y, size.Width + 1, size.Height + 1));
        }
        if (!live)
        {
            Text("Camera off, or no picture yet", big, Color.White, 12, 12);
        }
        else if (info is not null)
        {
            var color = info.Engaged ? Color.FromArgb(80, 230, 100) : info.Seen.StartsWith("no hand", StringComparison.Ordinal) ? Color.White : Color.FromArgb(255, 210, 70);
            Text(info.Seen + (info.Engaged ? "  (engaged)" : ""), big, color, 12, 10);
            if (info.Ratios is { Count: 4 } r)
            {
                string[] names = ["index", "middle", "ring", "little"];
                var line = string.Join("   ", names.Select((n, i) => string.Create(CultureInfo.InvariantCulture, $"{n} {r[i]:0.00}{(r[i] >= info.UpAt ? " up" : "")}")));
                Text(line + string.Create(CultureInfo.InvariantCulture, $"   (up at {info.UpAt:0.00})"), small, Color.White, 12, 46);
            }
            // Wrapped: it can name two keys and the mouse.
            if (info.HeldBack is { } why) Text($"Held back: {why}", small, Color.FromArgb(255, 160, 120), 12, 68, wrap: true);
            if (info.Last is { } last && now - info.LastAtMs < 2000)
                Text(last, big, Color.FromArgb(120, 200, 255), 12, Height - 74);
        }
        Text("Live view for testing: never saved, hidden from screenshots. Close it to hide it.", small, Color.FromArgb(200, 200, 200), 12, Height - 26);
    }

    /// <summary>The 640x360 picture scaled to the window's client area.</summary>
    private static void Blit(Graphics g, nint hwnd, Bitmap back)
    {
        _ = GetClientRect(hwnd, out var client);
        g.InterpolationMode = InterpolationMode.Bilinear;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(back, new Rectangle(0, 0, client.Right - client.Left, client.Bottom - client.Top));
    }

    private static nint WindowProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case WmClose:
                // Hidden until the next start; the gestures go on.
                if (_current is { } window)
                {
                    lock (window._gate) window._closed = true;
                }
                ShowWindow(hwnd, SwHide);
                _current?.Closed?.Invoke();
                return 0;
            case WmEraseBkgnd:
                return 1;
            case WmApp:
                _current?.Redraw();
                return 0;
            case WmPaint:
            {
                var dc = BeginPaint(hwnd, out var ps);
                try
                {
                    if (_current?._back is { } back)
                    {
                        using var g = Graphics.FromHdc(dc);
                        Blit(g, hwnd, back);
                    }
                }
                catch (Exception e) when (e is ExternalException or ArgumentException or InvalidOperationException)
                {
                    // Painted at the next frame.
                }
                finally
                {
                    EndPaint(hwnd, ref ps);
                }
                return 0;
            }
            default:
                return DefWindowProcW(hwnd, msg, wParam, lParam);
        }
    }

    // ---- Win32 -------------------------------------------------------------------------------------

    private const uint WsPopup = 0x80000000;
    private const uint WsCaption = 0x00C00000;
    private const uint WsSysMenu = 0x00080000;
    private const uint WsExTopmost = 0x00000008;
    private const uint WsExToolWindow = 0x00000080;
    private const uint WsExNoActivate = 0x08000000;
    private const uint WdaExcludeFromCapture = 0x00000011;
    private const uint SpiGetWorkArea = 0x0030;
    private const int SwHide = 0;
    private const int SwShowNoActivate = 4;
    private const uint WmClose = 0x0010;
    private const uint WmPaint = 0x000F;
    private const uint WmEraseBkgnd = 0x0014;
    private static readonly nint IdcArrow = 32512;

    private delegate nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint Size;
        public uint Style;
        public nint WndProc;
        public int ClsExtra;
        public int WndExtra;
        public nint Instance;
        public nint Icon;
        public nint Cursor;
        public nint Background;
        public string? MenuName;
        public string ClassName;
        public nint IconSmall;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public nint Hwnd;
        public uint Message;
        public nint WParam;
        public nint LParam;
        public uint Time;
        public int PtX;
        public int PtY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectStruct
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PaintStruct
    {
        public nint Hdc;
        public int Erase;
        public RectStruct Paint;
        public int Restore;
        public int IncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] Reserved;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WndClassEx wc);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string windowName, uint style, int x, int y, int width, int height,
        nint parent, nint menu, nint instance, nint param);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustWindowRectExForDpi(ref RectStruct rect, uint style, [MarshalAs(UnmanagedType.Bool)] bool menu, uint exStyle, uint dpi);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint hwnd, out RectStruct rect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(uint action, uint param, ref RectStruct rect, uint winIni);

    [DllImport("user32.dll")]
    private static extern nint DefWindowProcW(nint hwnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out Msg msg, nint hwnd, uint min, uint max);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessageW(out Msg msg, nint hwnd, uint min, uint max, uint remove);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref Msg msg);

    [DllImport("user32.dll")]
    private static extern nint DispatchMessageW(ref Msg msg);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessageW(uint threadId, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint hwnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint hwnd, int command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(nint hwnd, uint affinity);

    [DllImport("user32.dll")]
    private static extern nint BeginPaint(nint hwnd, out PaintStruct paint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EndPaint(nint hwnd, ref PaintStruct paint);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint LoadCursorW(nint instance, nint name);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? name);
}
