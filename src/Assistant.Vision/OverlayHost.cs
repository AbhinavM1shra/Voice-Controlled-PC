using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using Assistant.Act.Platform;
using Assistant.Act.Platform.Windows;

namespace Assistant.Vision;

/// <summary>What the overlay shows now (Step 4). Screen pixels.</summary>
/// <param name="Cursor">Where the head pointer is (the ring and the label go round it); null: nothing near the pointer.</param>
/// <param name="Target">The snapped control's rectangle, outlined.</param>
/// <param name="Dwell">0-1: the dwell ring.</param>
/// <param name="Label">A fired gesture's name, shown until <paramref name="LabelUntilMs"/>.</param>
/// <param name="Camera">The camera dot: null hidden, true a face is followed, false no face.</param>
/// <param name="Calibration">Calibration's point to look at and its progress.</param>
public sealed record OverlayState((int X, int Y)? Cursor, IReadOnlyList<int>? Target, double Dwell, string? Label, long LabelUntilMs, bool? Camera,
    ((int X, int Y) At, double Progress)? Calibration)
{
    public static OverlayState Empty { get; } = new(null, null, 0, null, 0, null, null);
}

/// <summary>
/// The vision lane's overlay (Step 4): the snapped control's outline, the dwell ring, a fired gesture's name for
/// pointer.label_ms, the camera dot (top right of the primary screen) and calibration's points. Layered,
/// click-through, topmost tool windows that never take focus and are left out of screen captures (as the numbers
/// overlay), drawn on a thread of their own; only the latest state is drawn.
/// </summary>
public sealed class OverlayHost : IDisposable
{
    private const string ClassName = "VoicePcVisionOverlay";
    private const uint WmApp = 0x8000;
    private const uint WmQuit = 0x0012;
    private readonly Thread _thread;
    private readonly WndProc _wndProc = WindowProc;
    private readonly Lock _gate = new();
    private OverlayState _state = OverlayState.Empty;
    private OverlayState? _drawn;
    private string? _pointerKey;
    private bool _posted;
    private uint _threadId;
    private nint _pointer;
    private nint _dot;
    private nint _calibration;
    private bool _disposed;

    /// <summary>The colours of the program around it, asked for each time something is drawn; null: the console's look, with the camera dot and the gestures' names.</summary>
    public Func<LaneColors?>? Colors { get; set; }

    public OverlayHost()
    {
        var ready = new ManualResetEventSlim();
        _thread = new Thread(() => Loop(ready)) { IsBackground = true, Name = "Vision overlay" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        ready.Wait(TimeSpan.FromSeconds(5));
    }

    /// <summary>Shows this state (from any thread); a state equal to the last drawn one draws nothing.</summary>
    public void Show(OverlayState state)
    {
        lock (_gate)
        {
            _state = state;
            if (_posted || _threadId == 0 || _disposed) return;
            _posted = true;
        }
        PostThreadMessageW(_threadId, WmApp, 0, 0);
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
    }

    private void Loop(ManualResetEventSlim ready)
    {
        Dpi.UsePerMonitorV2OnThisThread();
        _ = PeekMessageW(out _, 0, 0, 0, 0);
        var wc = new WndClassEx
        {
            Size = (uint)Marshal.SizeOf<WndClassEx>(),
            WndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            Instance = GetModuleHandleW(null),
            ClassName = ClassName,
        };
        _ = RegisterClassExW(ref wc);
        _pointer = Create();
        _dot = Create();
        _calibration = Create();
        _threadId = GetCurrentThreadId();
        ready.Set();
        while (GetMessageW(out var msg, 0, 0, 0) > 0)
        {
            if (msg.Hwnd == 0 && msg.Message == WmApp)
            {
                OverlayState state;
                lock (_gate)
                {
                    state = _state;
                    _posted = false;
                }
                try
                {
                    Draw(state);
                }
                catch (Exception e) when (e is ExternalException or ArgumentException or InvalidOperationException)
                {
                    // A failed drawing leaves the last one; the next state draws again.
                }
                continue;
            }
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
        foreach (var hwnd in new[] { _pointer, _dot, _calibration }) if (hwnd != 0) DestroyWindow(hwnd);
    }

    private static nint Create()
    {
        var hwnd = CreateWindowExW(WsExLayered | WsExTransparent | WsExToolWindow | WsExNoActivate | WsExTopmost,
            ClassName, "Voice vision overlay", WsPopup, 0, 0, 1, 1, 0, 0, GetModuleHandleW(null), 0);
        if (hwnd != 0) _ = SetWindowDisplayAffinity(hwnd, WdaExcludeFromCapture);
        return hwnd;
    }

    private void Draw(OverlayState state)
    {
        // The program around it says itself that the camera is on, and what a gesture did. What the calibration asks for stays.
        var colors = Colors?.Invoke();
        if (colors is not null) state = state with { Camera = null, Label = state.LabelUntilMs == long.MaxValue ? state.Label : null };
        var last = _drawn;
        _drawn = state;
        var now = Environment.TickCount64;
        // The pointer window depends on the cursor only while it shows the ring or a label: redraw when what it
        // draws changes (the dwell ring in 2% steps), not on every frame the head moves.
        var label = state.Label is not null && state.LabelUntilMs > now ? state.Label : null;
        var ring = state.Cursor is not null && state.Dwell > 0.01;
        var key = string.Join('|', state.Target is { } t ? string.Join(',', t) : "-", ring || label is not null ? state.Cursor.ToString() : "-",
            ring ? Math.Round(state.Dwell * 50).ToString(System.Globalization.CultureInfo.InvariantCulture) : "-", label ?? "-");
        var scale = 1.0;
        if (key != _pointerKey || last?.Camera != state.Camera || last?.Calibration != state.Calibration) scale = Primary().Scale;
        if (key != _pointerKey)
        {
            _pointerKey = key;
            DrawPointer(state, scale, now, colors);
        }
        if (last?.Camera != state.Camera) DrawDot(state.Camera, scale);
        if (last?.Calibration != state.Calibration) DrawCalibration(state.Calibration, scale, colors);
    }

    private static ScreenMonitor Primary() =>
        Displays.All().FirstOrDefault(m => m.Bounds[0] <= 0 && m.Bounds[1] <= 0 && m.Bounds[0] + m.Bounds[2] > 0 && m.Bounds[1] + m.Bounds[3] > 0)
        ?? new ScreenMonitor([0, 0, 1920, 1080], 1);

    private static Color Of(uint color) => Color.FromArgb(unchecked((int)color));

    private void DrawPointer(OverlayState state, double scale, long now, LaneColors? colors)
    {
        var label = state.Label is not null && state.LabelUntilMs > now ? state.Label : null;
        var ring = state.Cursor is not null && state.Dwell > 0.01;
        if (state.Target is null && !ring && (label is null || state.Cursor is null))
        {
            ShowWindow(_pointer, SwHide);
            return;
        }
        var pad = (int)(30 * scale);
        var radius = (float)(18 * scale);
        var boxes = new List<Rectangle>();
        if (state.Target is { } t) boxes.Add(new Rectangle(t[0], t[1], t[2], t[3]));
        if (state.Cursor is { } c) boxes.Add(new Rectangle(c.X - (int)radius, c.Y - (int)radius, (int)(radius * 2), (int)(radius * 2)));
        if (label is not null && state.Cursor is { } lc)
        {
            using var probe = new Bitmap(1, 1);
            using var pg = Graphics.FromImage(probe);
            using var probeFont = new Font("Segoe UI Semibold", (float)(14 * scale), FontStyle.Regular, GraphicsUnit.Pixel);
            var measured = pg.MeasureString(label, probeFont);
            boxes.Add(new Rectangle(lc.X + (int)(16 * scale), lc.Y + (int)(16 * scale), (int)(measured.Width + 16 * scale), (int)(measured.Height + 10 * scale)));
        }
        var area = boxes.Aggregate(Rectangle.Union);
        area.Inflate(pad, pad);
        using var bitmap = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            if (state.Target is { } own && colors is { } design) DrawDesign(g, new RectangleF(own[0] - area.X, own[1] - area.Y, own[2], own[3]), (float)scale, design);
            else if (state.Target is { } r)
            {
                using var halo = new Pen(Color.FromArgb(150, 255, 255, 255), (float)(5 * scale));
                using var pen = new Pen(Color.FromArgb(240, 0, 120, 212), (float)(2.5 * scale));
                var box = new RectangleF(r[0] - area.X - 3 * (float)scale, r[1] - area.Y - 3 * (float)scale, r[2] + 6 * (float)scale, r[3] + 6 * (float)scale);
                g.DrawRectangle(halo, box.X, box.Y, box.Width, box.Height);
                g.DrawRectangle(pen, box.X, box.Y, box.Width, box.Height);
            }
            if (ring && state.Cursor is { } still && colors is { } its) DrawRing(g, new PointF(still.X - area.X, still.Y - area.Y), state.Dwell, (float)scale, its);
            else if (ring && state.Cursor is { } p)
            {
                var circle = new RectangleF(p.X - area.X - radius, p.Y - area.Y - radius, radius * 2, radius * 2);
                using var back = new Pen(Color.FromArgb(120, 255, 255, 255), (float)(4 * scale));
                using var arc = new Pen(Color.FromArgb(240, 0, 120, 212), (float)(4 * scale));
                g.DrawEllipse(back, circle);
                g.DrawArc(arc, circle, -90, (float)(360 * Math.Clamp(state.Dwell, 0, 1)));
            }
            if (label is not null && state.Cursor is { } q)
            {
                using var font = new Font("Segoe UI Semibold", (float)(14 * scale), FontStyle.Regular, GraphicsUnit.Pixel);
                var size = g.MeasureString(label, font);
                var box = new RectangleF(q.X - area.X + 16 * (float)scale, q.Y - area.Y + 16 * (float)scale, size.Width + 12 * (float)scale, size.Height + 6 * (float)scale);
                using var fill = new SolidBrush(colors is null ? Color.FromArgb(230, 32, 32, 32) : Of(colors.Line));
                using var text = new SolidBrush(colors is null ? Color.White : Of(colors.OnLine));
                g.FillRectangle(fill, box);
                g.DrawString(label, font, text, box.X + 6 * (float)scale, box.Y + 3 * (float)scale);
            }
        }
        Put(_pointer, bitmap, area.X, area.Y);
    }

    /// <summary>design/ui-v8/face-and-hands/09: a line of 3 px, 1 px away from the control, and a halo of 4 px around it.</summary>
    internal static void DrawDesign(Graphics g, RectangleF control, float scale, LaneColors colors)
    {
        using var halo = new Pen(Of(colors.Halo), 4 * scale);
        using var line = new Pen(Of(colors.Line), 3 * scale);
        // A pen draws half to each side of its path. Without this one the paths would be in the middle of the pixels.
        g.PixelOffsetMode = PixelOffsetMode.Half;
        Round(g, halo, RectangleF.Inflate(control, 6 * scale, 6 * scale), 10 * scale);
        Round(g, line, RectangleF.Inflate(control, 2.5f * scale, 2.5f * scale), 6.5f * scale);
    }

    /// <summary>design/ui-v8/face-and-hands/08: a ring of 28 px, 5 px wide, that fills clockwise from the top.</summary>
    internal static void DrawRing(Graphics g, PointF at, double full, float scale, LaneColors colors)
    {
        var radius = 11.5f * scale;
        var circle = new RectangleF(at.X - radius, at.Y - radius, 2 * radius, 2 * radius);
        using var empty = new Pen(Of(colors.Halo), 5 * scale);
        using var part = new Pen(Of(colors.Line), 5 * scale);
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawEllipse(empty, circle);
        g.DrawArc(part, circle, -90, (float)(360 * Math.Clamp(full, 0, 1)));
    }

    private static void Round(Graphics g, Pen pen, RectangleF r, float radius)
    {
        var d = Math.Min(2 * radius, Math.Min(r.Width, r.Height));
        using var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        g.DrawPath(pen, path);
    }

    private void DrawDot(bool? camera, double scale)
    {
        if (camera is null)
        {
            ShowWindow(_dot, SwHide);
            return;
        }
        var screen = Primary().Bounds;
        var size = (int)(14 * scale);
        var inset = (int)(10 * scale);
        using var bitmap = new Bitmap(size + 4, size + 4, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var fill = new SolidBrush(camera.Value ? Color.FromArgb(230, 46, 160, 67) : Color.FromArgb(230, 219, 154, 4));
            using var edge = new Pen(Color.FromArgb(220, 255, 255, 255), 1.5f);
            g.FillEllipse(fill, 2, 2, size, size);
            g.DrawEllipse(edge, 2, 2, size, size);
        }
        Put(_dot, bitmap, screen[0] + screen[2] - inset - size, screen[1] + inset);
    }

    private void DrawCalibration(((int X, int Y) At, double Progress)? point, double scale, LaneColors? colors)
    {
        if (point is not { } p)
        {
            ShowWindow(_calibration, SwHide);
            return;
        }
        var radius = (int)(26 * scale);
        using var bitmap = new Bitmap(radius * 2 + 8, radius * 2 + 8, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var fill = new SolidBrush(colors is null ? Color.FromArgb(200, 0, 120, 212) : Of(colors.Line));
            using var centre = new SolidBrush(colors is null ? Color.White : Of(colors.OnLine));
            using var arc = new Pen(colors is null ? Color.FromArgb(250, 255, 255, 255) : Of(colors.OnLine), (float)(4 * scale));
            g.FillEllipse(fill, 4, 4, radius * 2, radius * 2);
            g.FillEllipse(centre, 4 + radius - 4, 4 + radius - 4, 8, 8);
            if (p.Progress > 0) g.DrawArc(arc, 6, 6, radius * 2 - 4, radius * 2 - 4, -90, (float)(360 * p.Progress));
        }
        Put(_calibration, bitmap, p.At.X - radius - 4, p.At.Y - radius - 4);
    }

    private static void Put(nint hwnd, Bitmap bitmap, int x, int y)
    {
        var screenDc = GetDC(0);
        var memDc = CreateCompatibleDC(screenDc);
        var hBitmap = bitmap.GetHbitmap(Color.FromArgb(0));
        var old = SelectObject(memDc, hBitmap);
        try
        {
            var size = new SizeStruct { Cx = bitmap.Width, Cy = bitmap.Height };
            var source = new PointStruct();
            var dest = new PointStruct { X = x, Y = y };
            var blend = new BlendFunction { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
            _ = UpdateLayeredWindow(hwnd, screenDc, ref dest, ref size, memDc, ref source, 0, ref blend, UlwAlpha);
            ShowWindow(hwnd, SwShowNoActivate);
            _ = SetWindowPos(hwnd, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
        }
        finally
        {
            SelectObject(memDc, old);
            DeleteObject(hBitmap);
            DeleteDC(memDc);
            _ = ReleaseDC(0, screenDc);
        }
    }

    private static nint WindowProc(nint hwnd, uint msg, nint wParam, nint lParam) =>
        msg == WmNcHitTest ? HtTransparent : DefWindowProcW(hwnd, msg, wParam, lParam);

    // ---- Win32 (as NumberOverlay) ----------------------------------------------------------------

    private const uint WsPopup = 0x80000000;
    private const uint WsExLayered = 0x00080000;
    private const uint WsExTransparent = 0x00000020;
    private const uint WsExToolWindow = 0x00000080;
    private const uint WsExNoActivate = 0x08000000;
    private const uint WsExTopmost = 0x00000008;
    private const uint WdaExcludeFromCapture = 0x00000011;
    private const int SwHide = 0;
    private const int SwShowNoActivate = 4;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const uint UlwAlpha = 0x00000002;
    private const uint WmNcHitTest = 0x0084;
    private static readonly nint HtTransparent = -1;
    private static readonly nint HwndTopmost = -1;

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
    private struct PointStruct
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SizeStruct
    {
        public int Cx;
        public int Cy;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BlendFunction
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WndClassEx wc);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string windowName, uint style, int x, int y, int width, int height,
        nint parent, nint menu, nint instance, nint param);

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
    private static extern bool DestroyWindow(nint hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint hwnd, int command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(nint hwnd, uint affinity);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateLayeredWindow(nint hwnd, nint dstDc, ref PointStruct dst, ref SizeStruct size, nint srcDc, ref PointStruct src,
        uint key, ref BlendFunction blend, uint flags);

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint hwnd, nint dc);

    [DllImport("gdi32.dll")]
    private static extern nint CreateCompatibleDC(nint dc);

    [DllImport("gdi32.dll")]
    private static extern nint SelectObject(nint dc, nint obj);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint obj);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(nint dc);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? name);
}
