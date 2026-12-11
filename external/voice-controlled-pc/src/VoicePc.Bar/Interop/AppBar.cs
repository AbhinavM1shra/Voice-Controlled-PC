using System.Windows.Interop;
using System.Windows.Threading;

namespace VoicePc.Bar.Interop;

/// <summary>
/// Docks a window to the top edge of its monitor as a Windows app bar (SHAppBarMessage), as Voice
/// Access's bar does: the shell reserves the strip, so maximised windows and the desktop's work area
/// move below it and nothing is hidden under the bar. Handles the shell's notifications (another app
/// bar moved; a full-screen app opened, when the bar steps back from topmost), DPI and display changes,
/// and Explorer restarting. Always removed on exit, or the reserved strip would stay empty.
/// </summary>
internal sealed class AppBar : IDisposable
{
    private static readonly uint TaskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");

    private readonly IntPtr hwnd;
    private readonly double heightDip;
    private readonly Dispatcher dispatcher;
    private readonly uint callbackMessage;
    private bool registered;
    private bool disposed;

    public AppBar(IntPtr hwnd, double heightDip, Dispatcher dispatcher)
    {
        this.hwnd = hwnd;
        this.heightDip = heightDip;
        this.dispatcher = dispatcher;
        callbackMessage = Native.RegisterWindowMessage("VoicePc.Bar.AppBarMessage");
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
    }

    /// <summary>A full-screen app (video, slide show, game) opened or closed on this monitor.</summary>
    public event Action<bool>? FullScreenChanged;

    public bool IsDocked => registered;

    /// <summary>Registers the app bar and moves the window into the reserved strip.</summary>
    public bool Dock()
    {
        if (disposed)
        {
            return false;
        }
        if (!registered)
        {
            var data = NewData();
            data.uCallbackMessage = callbackMessage;
            if (Native.SHAppBarMessage(Native.ABM_NEW, ref data) == UIntPtr.Zero)
            {
                return false;
            }
            registered = true;
        }
        Position();
        return true;
    }

    /// <summary>Gives the strip back to the desktop.</summary>
    public void Undock()
    {
        if (!registered)
        {
            return;
        }
        var data = NewData();
        Native.SHAppBarMessage(Native.ABM_REMOVE, ref data);
        registered = false;
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        Undock();
        disposed = true;
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        HwndSource.FromHwnd(hwnd)?.RemoveHook(WndProc);
    }

    private void Position()
    {
        if (!registered)
        {
            return;
        }
        var monitor = Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTOPRIMARY);
        var info = new Native.MONITORINFO { cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
        if (!Native.GetMonitorInfo(monitor, ref info))
        {
            return;
        }
        uint dpi = Native.GetDpiForWindow(hwnd);
        int height = (int)Math.Round(heightDip * (dpi == 0 ? 96 : dpi) / 96.0);

        var data = NewData();
        data.uEdge = Native.ABE_TOP;
        data.rc = new Native.RECT
        {
            Left = info.rcMonitor.Left,
            Right = info.rcMonitor.Right,
            Top = info.rcMonitor.Top,
            Bottom = info.rcMonitor.Top + height,
        };
        // The shell may move the proposal down (another bar, a taskbar at the top); keep our height.
        Native.SHAppBarMessage(Native.ABM_QUERYPOS, ref data);
        data.rc.Bottom = data.rc.Top + height;
        Native.SHAppBarMessage(Native.ABM_SETPOS, ref data);
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, data.rc.Left, data.rc.Top, data.rc.Right - data.rc.Left, data.rc.Bottom - data.rc.Top,
            Native.SWP_NOACTIVATE);
    }

    private IntPtr WndProc(IntPtr window, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == TaskbarCreated && TaskbarCreated != 0)
        {
            // Explorer restarted and forgot every app bar: register again.
            if (registered)
            {
                registered = false;
                dispatcher.InvokeAsync(() => Dock(), DispatcherPriority.Background);
            }
            return IntPtr.Zero;
        }
        if (!registered)
        {
            return IntPtr.Zero;
        }
        if (msg == callbackMessage)
        {
            switch (wParam.ToInt32())
            {
                case Native.ABN_POSCHANGED:
                    Position();
                    break;
                case Native.ABN_FULLSCREENAPP:
                    FullScreenChanged?.Invoke(lParam != IntPtr.Zero);
                    break;
            }
            handled = true;
            return IntPtr.Zero;
        }
        switch (msg)
        {
            case Native.WM_ACTIVATE:
            {
                var data = NewData();
                Native.SHAppBarMessage(Native.ABM_ACTIVATE, ref data);
                break;
            }
            case Native.WM_WINDOWPOSCHANGED:
            {
                var data = NewData();
                Native.SHAppBarMessage(Native.ABM_WINDOWPOSCHANGED, ref data);
                break;
            }
            case Native.WM_DISPLAYCHANGE:
            case Native.WM_DPICHANGED:
                // Let WPF finish its own handling first, then claim the strip again at the new size.
                dispatcher.InvokeAsync(Position, DispatcherPriority.Background);
                break;
        }
        return IntPtr.Zero;
    }

    private void OnProcessExit(object? sender, EventArgs e) => Undock();

    private Native.APPBARDATA NewData() => new()
    {
        cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.APPBARDATA>(),
        hWnd = hwnd,
    };
}
