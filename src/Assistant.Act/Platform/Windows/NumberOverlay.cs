using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace Assistant.Act.Platform.Windows;

/// <summary>
/// The numbers overlay for "show numbers" / "click 5" (screen perception plan, Week 1, 16 Dec 2026).
/// One layered, click-through, topmost tool window per monitor that has numbers, drawn with per-pixel
/// alpha in physical pixels on a thread of its own. It never takes focus (WS_EX_NOACTIVATE), never
/// takes a click (WS_EX_TRANSPARENT), stays out of Alt+Tab (WS_EX_TOOLWINDOW) and is left out of
/// screen captures (WDA_EXCLUDEFROMCAPTURE), so OCR never reads the numbers as text. Number N is
/// drawn on the rect it is given; the numbering itself is Part 2's (control "cN").
/// </summary>
public sealed class NumberOverlay : INumberOverlay, IDisposable
{
    private const string ClassName = "VoicePcNumberOverlay";
    private const uint WmApp = 0x8000;
    private const uint WmQuit = 0x0012;

    private readonly ConcurrentQueue<Action> _work = new();
    private readonly Thread _thread;
    private readonly WndProc _wndProc = WindowProc; // kept alive: Windows calls it
    private readonly Dictionary<string, nint> _windows = new(StringComparer.Ordinal); // by monitor bounds
    private uint _threadId;
    private volatile bool _shown;
    private bool _disposed;

    public NumberOverlay()
    {
        var ready = new ManualResetEventSlim();
        _thread = new Thread(() => Loop(ready)) { IsBackground = true, Name = "Numbers overlay" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        ready.Wait(TimeSpan.FromSeconds(5));
    }

    /// <summary>The design's look, asked for each time something is drawn, on the overlay's thread; null: the console's.</summary>
    public Func<NumbersLook?>? Look { get; set; }

    public bool IsShown => _shown;

    /// <summary>The numbers or the grid came or went. Raised on the thread that did it.</summary>
    public event Action? Changed;

    /// <summary>How long the last drawing took, in milliseconds (for the console).</summary>
    public long LastDrawMs { get; private set; }

    /// <summary>How many numbers the last drawing put on screen (numbers on no monitor are left out).</summary>
    public int LastDrawn { get; private set; }

    public IReadOnlyCollection<int>? Subset => _subset;

    private volatile IReadOnlyCollection<int>? _subset;

    public void Show(IReadOnlyList<(int Number, IReadOnlyList<int> Rect)> numbers) => Show(numbers, null);

    public void Show(IReadOnlyList<(int Number, IReadOnlyList<int> Rect)> numbers, IReadOnlyCollection<int>? subset)
    {
        _subset = subset is null ? null : [.. subset];
        _grid = false;
        _shown = true;
        var copy = numbers.ToList();
        Post(() => Draw(copy));
        Changed?.Invoke();
    }

    public void Hide()
    {
        _shown = false;
        _subset = null;
        _grid = false;
        Post(HideAll);
        Changed?.Invoke();
    }

    public bool GridShown => _shown && _grid;

    private volatile bool _grid;

    /// <summary>Week 3: the mouse grid, cell outlines with the number in the middle of each.</summary>
    public void ShowGrid(IReadOnlyList<(int Number, IReadOnlyList<int> Rect)> cells)
    {
        _subset = null;
        _grid = true;
        _shown = true;
        var copy = cells.ToList();
        Post(() => DrawGrid(copy));
        Changed?.Invoke();
    }

    private void DrawGrid(IReadOnlyList<(int Number, IReadOnlyList<int> Rect)> cells)
    {
        if (!_shown || !_grid) return;
        var started = System.Diagnostics.Stopwatch.StartNew();
        var monitors = Displays.All();
        var area = ScreenRect.Union(cells.Select(c => c.Rect));
        if (area is null) return;
        var index = ScreenRect.MonitorOf(area, monitors);
        if (index < 0) return;
        var monitor = monitors[index];
        var key = string.Join(',', monitor.Bounds);
        if (!_windows.TryGetValue(key, out var hwnd))
        {
            hwnd = CreateOverlayWindow();
            if (hwnd == 0) return;
            _windows[key] = hwnd;
        }
        if (Look?.Invoke() is { } look) PaintGridAsDesigned(hwnd, cells, area, monitor.Scale, look);
        else PaintGrid(hwnd, cells, area, monitor.Scale);
        foreach (var (other, window) in _windows)
        {
            if (other != key) ShowWindow(window, SwHide);
        }
        LastDrawn = cells.Count;
        LastDrawMs = started.ElapsedMilliseconds;
    }

    // ---- The design's look -----------------------------------------------------------------------------------------

    /// <summary>How far the shadow under a label goes.</summary>
    private const int ShadowAround = 6;

    private void PaintAsDesigned(nint hwnd, IReadOnlyList<Badge> badges, double scale, NumbersLook look)
    {
        var around = (int)Math.Ceiling(ShadowAround * scale);
        var area = ScreenRect.Union(badges.Select(b => (IReadOnlyList<int>)[b.X - around, b.Y - around, b.Width + 2 * around, b.Height + 2 * around]));
        if (area is null) return;
        using var bitmap = new Bitmap(area[2], area[3], PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            Prepare(g);
            using var font = NumberFont(look, 12 * scale);
            foreach (var b in badges) Label(g, new RectangleF(b.X - area[0], b.Y - area[1], b.Width, b.Height), b.Number, font, scale, look);
        }
        Present(hwnd, bitmap, area);
    }

    private void PaintGridAsDesigned(nint hwnd, IReadOnlyList<(int Number, IReadOnlyList<int> Rect)> cells, IReadOnlyList<int> area, double scale, NumbersLook look)
    {
        using var bitmap = new Bitmap(area[2], area[3], PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            Prepare(g);
            using var tint = new SolidBrush(Color.FromArgb(20, look.Fill));
            using var halo = new Pen(Color.FromArgb(150, look.Text), (float)Math.Max(3, 3 * scale));
            using var line = new Pen(look.Fill, (float)Math.Max(1.5, 1.5 * scale));
            g.FillRectangle(tint, 0, 0, area[2], area[3]);
            // The lines first, so that none runs over a number. A light one under each, for a dark app.
            foreach (var pen in (Pen[])[halo, line])
                foreach (var (_, rect) in cells) g.DrawRectangle(pen, rect[0] - area[0] + 1, rect[1] - area[1] + 1, rect[2] - 2, rect[3] - 2);
            foreach (var (number, rect) in cells)
            {
                // As large as its square allows: from the size of a label to twice that.
                var size = Math.Clamp(Math.Min(rect[2], rect[3]) * 0.25 / 22, scale, 2 * scale);
                var (width, height) = NumberBadges.DesignSize(number, size);
                using var font = NumberFont(look, 12 * size);
                Label(g, new RectangleF(rect[0] - area[0] + (rect[2] - width) / 2f, rect[1] - area[1] + (rect[3] - height) / 2f, width, height), number, font, size, look);
            }
        }
        Present(hwnd, bitmap, area);
    }

    private static void Prepare(Graphics g)
    {
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
    }

    private static void Label(Graphics g, RectangleF box, int number, Font font, double scale, NumbersLook look)
    {
        // The design's shadow is a soft one of 6 px, 2 px down: some faint shapes over each other look the same.
        using var shadow = new SolidBrush(Color.FromArgb(14, 0, 0, 0));
        for (var i = 1; i <= 3; i++)
        {
            var wide = RectangleF.Inflate(box, (float)(i * scale), (float)(i * scale));
            wide.Offset(0, (float)scale);
            using var around = Rounded(wide, wide.Height / 2);
            g.FillPath(shadow, around);
        }
        using var fill = new SolidBrush(look.Fill);
        using var text = new SolidBrush(look.Text);
        using var path = Rounded(box, box.Height / 2);
        using var format = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.FillPath(fill, path);
        g.DrawString(number.ToString(System.Globalization.CultureInfo.InvariantCulture), font, text, box, format);
    }

    private PrivateFontCollection? _fonts;
    private nint _fontFile;

    private Font NumberFont(NumbersLook look, double size)
    {
        if (look.Font is { } file && _fonts is null)
        {
            // Windows reads it from this memory for as long as the font is used.
            _fontFile = Marshal.AllocCoTaskMem(file.Length);
            Marshal.Copy(file, 0, _fontFile, file.Length);
            _fonts = new PrivateFontCollection();
            _fonts.AddMemoryFont(_fontFile, file.Length);
        }
        if (_fonts?.Families is [var family, ..])
            foreach (var style in (FontStyle[])[FontStyle.Regular, FontStyle.Bold])
                if (family.IsStyleAvailable(style)) return new Font(family, (float)size, style, GraphicsUnit.Pixel);
        return new Font("Segoe UI Semibold", (float)size, FontStyle.Regular, GraphicsUnit.Pixel);
    }

    /// <summary>The picture of the labels, for the tests: the same drawing without a window.</summary>
    public Bitmap Picture(IReadOnlyList<(int Number, IReadOnlyList<int> Rect)> numbers, int width, int height, NumbersLook look)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        Prepare(g);
        using var font = NumberFont(look, 12);
        foreach (var b in NumberBadges.PlaceAsDesigned(numbers, [new ScreenMonitor([0, 0, width, height], 1)])) Label(g, new RectangleF(b.X, b.Y, b.Width, b.Height), b.Number, font, 1, look);
        return bitmap;
    }

    private static void PaintGrid(nint hwnd, IReadOnlyList<(int Number, IReadOnlyList<int> Rect)> cells, IReadOnlyList<int> area, double scale)
    {
        using var bitmap = new Bitmap(area[2], area[3], PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var tint = new SolidBrush(Color.FromArgb(28, 0, 84, 166));
            using var dark = new Pen(Color.FromArgb(200, 0, 40, 90), (float)Math.Max(2, 2 * scale));
            using var light = new Pen(Color.FromArgb(230, 255, 255, 255), (float)Math.Max(1, scale));
            using var fill = new SolidBrush(Color.FromArgb(235, 0, 84, 166));
            using var text = new SolidBrush(Color.White);
            using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.FillRectangle(tint, 0, 0, area[2], area[3]);
            foreach (var (number, rect) in cells)
            {
                var box = new RectangleF(rect[0] - area[0] + 1, rect[1] - area[1] + 1, rect[2] - 2, rect[3] - 2);
                g.DrawRectangle(dark, box.X, box.Y, box.Width, box.Height);
                g.DrawRectangle(light, box.X, box.Y, box.Width, box.Height);
                var size = (float)Math.Clamp(Math.Min(rect[2], rect[3]) * 0.22, 11.5 * scale, 28 * scale);
                using var font = new Font("Segoe UI Semibold", size, FontStyle.Regular, GraphicsUnit.Pixel);
                var side = size * 1.8f;
                var badge = new RectangleF(box.X + (box.Width - side) / 2, box.Y + (box.Height - side) / 2, side, side);
                using var path = Rounded(badge, (float)(6 * scale));
                g.FillPath(fill, path);
                g.DrawPath(light, path);
                g.DrawString(number.ToString(System.Globalization.CultureInfo.InvariantCulture), font, text, badge, format);
            }
        }
        Present(hwnd, bitmap, area);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _shown = false;
        if (_threadId != 0) PostThreadMessageW(_threadId, WmQuit, 0, 0);
        _thread.Join(TimeSpan.FromSeconds(2));
        _fonts?.Dispose();
        if (_fontFile != 0) Marshal.FreeCoTaskMem(_fontFile);
    }

    private void Post(Action action)
    {
        if (_disposed || _threadId == 0) return;
        _work.Enqueue(action);
        PostThreadMessageW(_threadId, WmApp, 0, 0);
    }

    private void Loop(ManualResetEventSlim ready)
    {
        Dpi.UsePerMonitorV2OnThisThread();
        _threadId = GetCurrentThreadId();
        _ = PeekMessageW(out _, 0, 0, 0, 0); // creates this thread's message queue before anyone posts to it
        var wc = new WndClassEx
        {
            Size = (uint)Marshal.SizeOf<WndClassEx>(),
            WndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            Instance = GetModuleHandleW(null),
            ClassName = ClassName,
        };
        _ = RegisterClassExW(ref wc); // 0 when already registered by an earlier overlay: CreateWindowEx still finds it
        ready.Set();
        while (GetMessageW(out var msg, 0, 0, 0) > 0)
        {
            if (msg.Hwnd == 0 && msg.Message == WmApp)
            {
                while (_work.TryDequeue(out var action))
                {
                    try
                    {
                        action();
                    }
                    catch (Exception e) when (e is ExternalException or ArgumentException or InvalidOperationException)
                    {
                        // A failed drawing leaves the last one; the next show draws again.
                    }
                }
                continue;
            }
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
        foreach (var hwnd in _windows.Values) DestroyWindow(hwnd);
        _windows.Clear();
    }

    private void Draw(IReadOnlyList<(int Number, IReadOnlyList<int> Rect)> numbers)
    {
        if (!_shown || _grid) return;
        var started = System.Diagnostics.Stopwatch.StartNew();
        var monitors = Displays.All();
        var look = Look?.Invoke();
        var badges = look is null ? NumberBadges.Place(numbers, monitors) : NumberBadges.PlaceAsDesigned(numbers, monitors);
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in badges.GroupBy(b => b.Monitor))
        {
            var monitor = monitors[group.Key];
            var key = string.Join(',', monitor.Bounds);
            used.Add(key);
            if (!_windows.TryGetValue(key, out var hwnd))
            {
                hwnd = CreateOverlayWindow();
                if (hwnd == 0) continue;
                _windows[key] = hwnd;
            }
            if (look is null) Paint(hwnd, [.. group], monitor.Scale);
            else PaintAsDesigned(hwnd, [.. group], monitor.Scale, look);
        }
        foreach (var (key, hwnd) in _windows)
        {
            if (!used.Contains(key)) ShowWindow(hwnd, SwHide);
        }
        LastDrawn = badges.Count;
        LastDrawMs = started.ElapsedMilliseconds;
    }

    private void HideAll()
    {
        foreach (var hwnd in _windows.Values) ShowWindow(hwnd, SwHide);
    }

    private static nint CreateOverlayWindow()
    {
        var hwnd = CreateWindowExW(
            WsExLayered | WsExTransparent | WsExToolWindow | WsExNoActivate | WsExTopmost,
            ClassName, "Voice numbers", WsPopup, 0, 0, 1, 1, 0, 0, GetModuleHandleW(null), 0);
        if (hwnd != 0) _ = SetWindowDisplayAffinity(hwnd, WdaExcludeFromCapture); // fails harmlessly before Windows 10 2004
        return hwnd;
    }

    /// <summary>Draws the badges into one bitmap covering them all and puts it on screen with per-pixel alpha.</summary>
    private static void Paint(nint hwnd, IReadOnlyList<Badge> badges, double scale)
    {
        var area = ScreenRect.Union(badges.Select(b => (IReadOnlyList<int>)[b.X, b.Y, b.Width, b.Height]));
        if (area is null) return;
        using var bitmap = new Bitmap(area[2], area[3], PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit; // ClearType needs an opaque background
            using var font = new Font("Segoe UI Semibold", (float)(11.5 * scale), FontStyle.Regular, GraphicsUnit.Pixel);
            using var fill = new SolidBrush(Color.FromArgb(235, 0, 84, 166));
            using var edge = new Pen(Color.FromArgb(240, 255, 255, 255), (float)Math.Max(1, scale));
            using var text = new SolidBrush(Color.White);
            using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            var radius = (float)(4 * scale);
            foreach (var b in badges)
            {
                var box = new RectangleF(b.X - area[0] + 0.5f, b.Y - area[1] + 0.5f, b.Width - 1, b.Height - 1);
                using var path = Rounded(box, radius);
                g.FillPath(fill, path);
                g.DrawPath(edge, path);
                g.DrawString(b.Number.ToString(System.Globalization.CultureInfo.InvariantCulture), font, text, box, format);
            }
        }
        Present(hwnd, bitmap, area);
    }

    /// <summary>Puts the bitmap on screen at <paramref name="area"/> with per-pixel alpha, topmost, without activating.</summary>
    private static void Present(nint hwnd, Bitmap bitmap, IReadOnlyList<int> area)
    {
        var screenDc = GetDC(0);
        var memDc = CreateCompatibleDC(screenDc);
        var hBitmap = bitmap.GetHbitmap(Color.FromArgb(0));
        var old = SelectObject(memDc, hBitmap);
        try
        {
            var size = new SizeStruct { Cx = area[2], Cy = area[3] };
            var source = new PointStruct();
            var dest = new PointStruct { X = area[0], Y = area[1] };
            var blend = new BlendFunction { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 }; // AC_SRC_OVER, AC_SRC_ALPHA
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

    private static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static nint WindowProc(nint hwnd, uint msg, nint wParam, nint lParam) =>
        msg == WmNcHitTest ? HtTransparent : DefWindowProcW(hwnd, msg, wParam, lParam);

    // ---- Win32 -------------------------------------------------------------------------------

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
