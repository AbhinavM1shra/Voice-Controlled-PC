using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Assistant.Bar;

/// <summary>
/// A window over all others that never takes the keyboard, also not when it is clicked: whoever is typing goes on typing. Windows sends clicks on what
/// is fully see-through to the app below, so only what is drawn can be clicked. The shadow is drawn, too: it is a window of its own that lets every click
/// through (<see cref="ShadowWindow"/>). Neither is in the task bar or in Alt+Tab.
/// <para>It is placed in the pixels of the main screen, and again when the screens, their scale or the taskbar change.</para>
/// </summary>
internal class OnTopWindow : Window
{
    private readonly ShadowWindow? _shadow;
    private readonly DispatcherTimer _settled;
    private bool _placing;

    /// <param name="look">The theme's resources and colours, for all windows of the bar.</param>
    /// <param name="shadow">The shadow's name in the theme; null: none.</param>
    /// <param name="corner">How round the shadow is.</param>
    /// <param name="clicksGoThrough">It is only for looking at.</param>
    public OnTopWindow(string name, ResourceDictionary look, string? shadow = null, double corner = 0, bool clicksGoThrough = false)
    {
        Title = name;
        Resources = look;
        (WindowStyle, ResizeMode, AllowsTransparency, Background) = (WindowStyle.None, ResizeMode.NoResize, true, Brushes.Transparent);
        (ShowActivated, ShowInTaskbar, Topmost, Focusable) = (false, false, true, false);
        (SizeToContent, WindowStartupLocation, UseLayoutRounding) = (SizeToContent.WidthAndHeight, WindowStartupLocation.Manual, true);
        if (shadow is not null) _shadow = new ShadowWindow(look, shadow, corner);
        // Windows needs a moment to move its own things after the screens have changed.
        _settled = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        _settled.Tick += (_, _) =>
        {
            _settled.Stop();
            Place();
        };
        SourceInitialized += (_, _) =>
        {
            Native.NeverActivate(Handle, clicksGoThrough);
            HwndSource.FromHwnd(Handle)!.AddHook(OnMessage);
        };
        SizeChanged += (_, _) => Place();
        DpiChanged += (_, _) => PlaceSoon();
        Closed += (_, _) =>
        {
            _settled.Stop();
            _shadow?.Close();
        };
    }

    public nint Handle => new WindowInteropHelper(this).Handle;

    /// <summary>This one and its shadow.</summary>
    public IEnumerable<nint> Handles => _shadow is null ? [Handle] : [Handle, new WindowInteropHelper(_shadow).Handle];

    /// <summary>Where it belongs on the screen, in the design's pixels; null: it stays where it is.</summary>
    public Func<Size, Point>? Where { get; set; }

    /// <summary>Its place on the screen in the design's pixels, as it was last put there.</summary>
    public Rect OnScreen { get; private set; }

    /// <summary>On or off the screen. Hidden, it stays as it is.</summary>
    public void Show(bool on)
    {
        if (on == IsVisible) return;
        if (!on)
        {
            Hide();
            _shadow?.Hide();
            return;
        }
        if (_shadow is not null)
        {
            _shadow.Show();
            // What belongs to another window is always in front of it.
            var helper = new WindowInteropHelper(this);
            if (helper.Owner == 0) helper.Owner = new WindowInteropHelper(_shadow).Handle;
        }
        Show();
        Place();
    }

    /// <summary>Puts it where it belongs now.</summary>
    public void Place()
    {
        if (Handle == 0 || Where is null || _placing || !(ActualWidth > 0)) return;
        _placing = true;
        try
        {
            var screen = MainScreen.Now;
            // Its size in pixels, whatever scale the window believes it is at.
            var size = new Size(ActualWidth, ActualHeight);
            var at = Where(size);
            OnScreen = new Rect(at, size);
            Native.Move(Handle, screen.ToPixels(at));
            _shadow?.Follow(OnScreen, screen);
        }
        finally
        {
            _placing = false;
        }
    }

    private void PlaceSoon()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Background, Place);
        _settled.Stop();
        _settled.Start();
    }

    private nint OnMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int screensChanged = 0x007E, settingChanged = 0x001A;
        if (message is screensChanged or settingChanged) PlaceSoon();
        return 0;
    }
}

/// <summary>
/// The shadow around a window of the bar. It is drawn only outside of what throws it, because the bar is a little see-through. Every click goes through it.
/// </summary>
internal sealed class ShadowWindow : Window
{
    /// <summary>How far the largest shadow goes.</summary>
    private const double Around = 36;

    private readonly System.Windows.Controls.Border _caster;
    private readonly System.Windows.Controls.Grid _all;
    private readonly double _corner;

    public ShadowWindow(ResourceDictionary look, string shadow, double corner)
    {
        _corner = corner;
        Title = "";
        Resources = look;
        (WindowStyle, ResizeMode, AllowsTransparency, Background) = (WindowStyle.None, ResizeMode.NoResize, true, Brushes.Transparent);
        (ShowActivated, ShowInTaskbar, Topmost, Focusable, IsHitTestVisible) = (false, false, true, false, false);
        (SizeToContent, WindowStartupLocation, UseLayoutRounding) = (SizeToContent.WidthAndHeight, WindowStartupLocation.Manual, true);
        _caster = new System.Windows.Controls.Border { Margin = new Thickness(Around), CornerRadius = new CornerRadius(corner), Background = Brushes.Black };
        _caster.SetResourceReference(EffectProperty, shadow);
        Content = _all = new System.Windows.Controls.Grid { Children = { _caster } };
        SourceInitialized += (_, _) => Native.NeverActivate(new WindowInteropHelper(this).Handle, clicksGoThrough: true);
    }

    public void Follow(Rect place, MainScreen screen)
    {
        if (_caster.Width != place.Width || _caster.Height != place.Height)
        {
            (_caster.Width, _caster.Height) = (place.Width, place.Height);
            var hole = new RectangleGeometry(new Rect(Around, Around, place.Width, place.Height), _corner, _corner);
            _all.Clip = Geometry.Combine(new RectangleGeometry(new Rect(0, 0, place.Width + 2 * Around, place.Height + 2 * Around)), hole, GeometryCombineMode.Exclude, null);
            UpdateLayout();
        }
        Native.Move(new WindowInteropHelper(this).Handle, screen.ToPixels(new Point(place.X - Around, place.Y - Around)));
    }
}

/// <summary>The main screen without the taskbar, and its scale.</summary>
/// <param name="Left">In real pixels, as the other three.</param>
/// <param name="Scale">1.5 at 150%.</param>
internal readonly record struct MainScreen(int Left, int Top, int Width, int Height, double Scale)
{
    /// <summary>The tests put something else here.</summary>
    internal static Func<MainScreen> Look { get; set; } = Native.MainScreenNow;

    public static MainScreen Now => Look();

    /// <summary>Its size in the design's pixels.</summary>
    public Size Room => new(Width / Scale, Height / Scale);

    /// <summary>A place in the design's pixels, from the top left of <see cref="Room"/>.</summary>
    public (int X, int Y) ToPixels(Point at) => (Left + (int)Math.Round(at.X * Scale), Top + (int)Math.Round(at.Y * Scale));

    /// <summary>Something on the screen in real pixels, in the design's pixels from the top left of <see cref="Room"/>.</summary>
    public Rect FromPixels(double x, double y, double width, double height) => new((x - Left) / Scale, (y - Top) / Scale, width / Scale, height / Scale);
}

/// <summary>The few things that WPF can't ask of Windows.</summary>
internal static class Native
{
    /// <summary>A window that is never the active one, and is not in Alt+Tab.</summary>
    public static void NeverActivate(nint window, bool clicksGoThrough)
    {
        // Small windows that seldom change. For drawing them with the graphics card Windows kept about 60 MB at rest and 190 more with the panel and the
        // cards (25 Dec 2026). Without it the processor needs the same at rest, and twice as much for a change.
        if (HwndSource.FromHwnd(window)?.CompositionTarget is { } target) target.RenderMode = RenderMode.SoftwareOnly;
        const int extended = -20;
        const long noActivate = 0x08000000, tool = 0x80, taskbar = 0x40000, transparent = 0x20;
        var style = (GetWindowLongPtrW(window, extended) | noActivate | tool) & ~taskbar;
        SetWindowLongPtrW(window, extended, (nint)(clicksGoThrough ? style | transparent : style));
        HwndSource.FromHwnd(window)?.AddHook(OnMessage);
    }

    /// <summary>The one exception: the user has clicked into a box to type there. False: as it was.</summary>
    public static void MayActivate(nint window, bool may)
    {
        const int extended = -20;
        const long noActivate = 0x08000000;
        if (window == 0) return;
        var style = GetWindowLongPtrW(window, extended);
        SetWindowLongPtrW(window, extended, (nint)(may ? style & ~noActivate : style | noActivate));
    }

    public static nint Foreground() => GetForegroundWindow();

    /// <summary>Windows allows it when the user has just clicked on one of our windows, or one of them has the keyboard.</summary>
    public static void Activate(nint window) => SetForegroundWindow(window);

    /// <summary>The mouse pointer, in real pixels.</summary>
    public static (int X, int Y) Pointer() => GetCursorPos(out var at) ? (at.X, at.Y) : default;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out Spot at);

    // A click is delivered, and the window stays inactive.
    private static nint OnMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int mouseActivates = 0x0021, noActivate = 3, extended = -20;
        if (message != mouseActivates || (GetWindowLongPtrW(window, extended) & 0x08000000) == 0) return 0;
        handled = true;
        return noActivate;
    }

    public static void Move(nint window, (int X, int Y) to)
    {
        const uint noSize = 0x1, noOrder = 0x4, noActivate = 0x10, noOwnerOrder = 0x200;
        if (window != 0) SetWindowPos(window, 0, to.X, to.Y, 0, 0, noSize | noOrder | noActivate | noOwnerOrder);
    }

    /// <summary>Makes a window of a thread that hangs invisible. Windows would ask that thread for anything else.</summary>
    public static void Vanish(nint window)
    {
        const uint alpha = 2;
        if (window == 0) return;
        var none = new Blend { SourceConstantAlpha = 0, AlphaFormat = 1 };
        UpdateLayeredWindow(window, 0, 0, 0, 0, 0, 0, ref none, alpha);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blend
    {
        public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateLayeredWindow(nint window, nint screen, nint at, nint size, nint picture, nint from, uint key, ref Blend blend, uint how);

    /// <summary>The scale of the screen at a place: 1.5 at 150%.</summary>
    public static double ScaleAt(int x, int y)
    {
        const uint nearest = 2;
        return GetDpiForMonitor(MonitorFromPoint(new Spot { X = x, Y = y }, nearest), 0, out var dots, out _) == 0 ? dots / 96.0 : 1;
    }

    public static void Place(nint window, int x, int y, int width, int height)
    {
        const uint noOrder = 0x4, noActivate = 0x10, noOwnerOrder = 0x200;
        // Twice: on a screen with another scale the first one makes Windows change its size again.
        for (var i = 0; i < 2; i++) SetWindowPos(window, 0, x, y, width, height, noOrder | noActivate | noOwnerOrder);
    }

    private const int Previous = 3;

    /// <summary>Nothing that can be seen is between the two.</summary>
    public static bool IsDirectlyAbove(nint window, nint other)
    {
        for (var above = GetWindow(other, Previous); above != 0; above = GetWindow(above, Previous))
        {
            if (above == window) return true;
            if (IsWindowVisible(above)) return false;
        }
        return false;
    }

    /// <summary>Moves a window to a place directly above another one, and so below all that are above that. False: it could not get there.</summary>
    public static bool PutAbove(nint window, nint other, int x, int y)
    {
        const uint noSize = 0x1, noActivate = 0x10, noOwnerOrder = 0x200;
        var above = GetWindow(other, Previous);
        if (above == window) above = GetWindow(window, Previous);
        SetWindowPos(window, above, x, y, 0, 0, noSize | noActivate | noOwnerOrder);
        return IsDirectlyAbove(window, other);
    }

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint window, int which);

    /// <summary>A window's place; null: it is gone, hidden or minimized.</summary>
    public static (int, int, int, int)? WhereIs(nint window) =>
        window != 0 && IsWindowVisible(window) && !IsIconic(window) && GetWindowRect(window, out var at) ? (at.Left, at.Top, at.Right, at.Bottom) : null;

    /// <summary>It is the window in front, or one of this program's is, which never is by itself.</summary>
    public static bool IsInFront(nint window)
    {
        var front = GetForegroundWindow();
        if (front == window || front == 0) return true;
        _ = GetWindowThreadProcessId(front, out var program);
        return program == Environment.ProcessId;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out Box place);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out int program);

    public static MainScreen MainScreenNow()
    {
        const uint primary = 1;
        var screen = MonitorFromPoint(default, primary);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(screen, ref info)) return new MainScreen(0, 0, 1920, 1080, 1);
        var scale = GetDpiForMonitor(screen, 0, out var dots, out _) == 0 ? dots / 96.0 : 1;
        var work = info.Work;
        return new MainScreen(work.Left, work.Top, work.Right - work.Left, work.Bottom - work.Top, scale);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Box
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Box All, Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Spot
    {
        public int X, Y;
    }

    [DllImport("user32.dll")]
    private static extern long GetWindowLongPtrW(nint window, int which);

    [DllImport("user32.dll")]
    private static extern nint SetWindowLongPtrW(nint window, int which, nint value);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint how);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(Spot at, uint otherwise);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint screen, ref MonitorInfo info);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(nint screen, int kind, out uint x, out uint y);
}
