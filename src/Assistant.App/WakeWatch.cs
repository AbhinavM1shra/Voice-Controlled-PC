using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Assistant.App;

/// <summary>Hears from Windows that the PC has woken up. Use it on the window's thread.</summary>
internal sealed class WakeWatch : IDisposable
{
    private readonly HwndSource _window;
    private readonly Action _wokeUp;
    private readonly nint _registered;

    public WakeWatch(Action wokeUp)
    {
        _wokeUp = wokeUp;
        // Never shown. Windows sends the message to every window that is not a "message-only" one.
        _window = new HwndSource(new HwndSourceParameters("Wake up", 0, 0) { WindowStyle = Popup, ExtendedWindowStyle = ToolWindow });
        _window.AddHook(Listen);
        // Newer laptops don't really sleep but only rest ("modern standby"): there only who asks for it is told.
        _registered = RegisterSuspendResumeNotification(_window.Handle, ToWindow);
    }

    internal nint Handle => _window.Handle;

    public void Dispose()
    {
        if (_registered != 0) UnregisterSuspendResumeNotification(_registered);
        _window.Dispose();
    }

    private nint Listen(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        // It comes twice when the user woke the PC: whoever listens sorts that out.
        if (message == PowerChange && wParam is ResumeAutomatic or ResumeSuspend) _wokeUp();
        return 0;
    }

    internal const int PowerChange = 0x218, ResumeAutomatic = 0x12, ResumeSuspend = 7;
    private const int Popup = unchecked((int)0x80000000), ToolWindow = 0x80, ToWindow = 0;

    [DllImport("user32.dll")]
    private static extern nint RegisterSuspendResumeNotification(nint window, int kind);

    [DllImport("user32.dll")]
    private static extern bool UnregisterSuspendResumeNotification(nint registered);
}
