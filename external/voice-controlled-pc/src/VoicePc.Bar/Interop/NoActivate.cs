using System.Windows;
using System.Windows.Interop;

namespace VoicePc.Bar.Interop;

/// <summary>
/// Makes a WPF window a tool palette that never takes focus (architecture doc, Layer 9:
/// WS_EX_NOACTIVATE, WS_EX_TOPMOST, WS_EX_TOOLWINDOW). Clicking it does not move keyboard focus away
/// from the app the user is dictating into, so the mode, which follows focus, does not change either.
/// It stays out of Alt+Tab and the taskbar.
/// </summary>
internal static class NoActivate
{
    /// <summary>Call from <see cref="Window.SourceInitialized"/>.</summary>
    public static IntPtr Apply(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        long style = Native.GetExStyle(hwnd);
        style |= Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW;
        style &= ~Native.WS_EX_APPWINDOW;
        Native.SetExStyle(hwnd, style);
        HwndSource.FromHwnd(hwnd)?.AddHook(Hook);
        return hwnd;
    }

    private static IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_MOUSEACTIVATE)
        {
            // Deliver the click, but do not activate the window.
            handled = true;
            return new IntPtr(Native.MA_NOACTIVATE);
        }
        return IntPtr.Zero;
    }
}
