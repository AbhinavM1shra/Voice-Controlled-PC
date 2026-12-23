using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Assistant.App.Saved;

/// <summary>Where a window was, in the screen's own pixels, as it is when it is not maximised.</summary>
/// <param name="Percent">The scale of the screen it was on. On another scale the same window has another number of pixels.</param>
internal sealed record WindowPlace(int X, int Y, int Width, int Height, int Percent, bool IsMaximised)
{
    /// <summary>The place of a window that is there, also when it is minimised or maximised now. Null when Windows doesn't say.</summary>
    public static WindowPlace? Of(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var placement = new Placement { Length = Marshal.SizeOf<Placement>() };
        if (handle == 0 || !GetWindowPlacement(handle, ref placement) || !GetWindowRect(handle, out var at)) return null;
        // A minimised window comes back maximised when it was so before.
        var maximised = window.WindowState == WindowState.Maximized || (window.WindowState == WindowState.Minimized && (placement.Flags & RestoreToMaximized) != 0);
        if (window.WindowState != WindowState.Normal)
        {
            // Windows counts this one from the corner of the free part of the first screen, and not of the screen.
            var first = Screen(MonitorFromPoint(default, Primary));
            at = placement.Normal;
            var (right, down) = (first.Free.Left - first.All.Left, first.Free.Top - first.All.Top);
            at = new Box { Left = at.Left + right, Top = at.Top + down, Right = at.Right + right, Bottom = at.Bottom + down };
        }
        return new WindowPlace(at.Left, at.Top, at.Right - at.Left, at.Bottom - at.Top, (int)(GetDpiForWindow(handle) * 100 / 96), maximised);
    }

    /// <summary>Puts a window there before it is shown: whole on the nearest screen that there is now.</summary>
    /// <param name="least">The least size, in the window's own units.</param>
    public void Apply(Window window, Size least) => window.SourceInitialized += (_, _) =>
    {
        var handle = new WindowInteropHelper(window).Handle;
        var here = new Box { Left = X, Top = Y, Right = X + Width, Bottom = Y + Height };
        var monitor = MonitorFromRect(ref here, Nearest);
        var free = Screen(monitor).Free;
        if (GetDpiForMonitor(monitor, 0, out var dpi, out _) != 0) dpi = GetDpiForSystem();
        var place = Fit(new Int32Rect(free.Left, free.Top, free.Right - free.Left, free.Bottom - free.Top), (int)(dpi * 100 / 96), least);
        // Twice: when the first step takes it to a screen with another scale, Windows changes its size.
        for (var i = 0; i < 2; i++) SetWindowPos(handle, 0, place.X, place.Y, place.Width, place.Height, NoOrder | NoActivate);
        if (IsMaximised) window.WindowState = WindowState.Maximized;
    };

    /// <summary>This place on a screen: in the size for its scale, not larger than the screen, and no part outside it.</summary>
    /// <param name="free">The screen without the taskbar, in pixels.</param>
    internal Int32Rect Fit(Int32Rect free, int percent, Size least)
    {
        var width = Math.Min(free.Width, Math.Max((int)(least.Width * percent / 100), Width * percent / Percent));
        var height = Math.Min(free.Height, Math.Max((int)(least.Height * percent / 100), Height * percent / Percent));
        return new Int32Rect(Math.Clamp(X, free.X, free.X + free.Width - width), Math.Clamp(Y, free.Y, free.Y + free.Height - height), width, height);
    }

    private static MonitorInfo Screen(nint monitor)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        GetMonitorInfo(monitor, ref info);
        return info;
    }

    private const int RestoreToMaximized = 2, Primary = 1, Nearest = 2, NoOrder = 4, NoActivate = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    private struct Box
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Dot
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Placement
    {
        public int Length, Flags, Show;
        public Dot Minimised, Maximised;
        public Box Normal;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Box All, Free;
        public int Flags;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowPlacement(nint window, ref Placement placement);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint window, out Box at);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, int flags);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromRect(ref Box at, int otherwise);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(Dot at, int otherwise);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(nint monitor, int kind, out uint x, out uint y);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();
}
