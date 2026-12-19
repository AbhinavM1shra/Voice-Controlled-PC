using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace VoicePc.Platform.Windows.Input;

/// <summary>What the mouse did, as a WH_MOUSE_LL hook saw it.</summary>
public enum MouseHookKind
{
    Move,
    Button,
    Wheel,
}

/// <summary>
/// One mouse event. <see cref="Dx"/> and <see cref="Dy"/> are how far this event moves the pointer
/// from where it is now (0 for buttons and the wheel), so a jump made with SetCursorPos between two
/// events never counts as movement. <see cref="Injected"/>: sent by software (SendInput, including
/// this app and other assistive tools), not by a physical device.
/// </summary>
public readonly record struct MouseHookEvent(MouseHookKind Kind, int Dx, int Dy, bool Injected, nuint ExtraInfo);

/// <summary>
/// A WH_MOUSE_LL hook on its own thread with its own message loop, like
/// <see cref="LowLevelKeyboardHook"/>. Used to notice the user taking the mouse while an action
/// runs. The callback must return fast (Windows removes a slow low-level hook), so the handler only
/// updates state. Never swallows input. One hook per process.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe partial class LowLevelMouseHook : IDisposable
{
    private const int WH_MOUSE_LL = 14;
    private const int HC_ACTION = 0;
    private const uint WM_QUIT = 0x0012;
    private const uint PM_NOREMOVE = 0x0000;
    private const uint LLMHF_INJECTED = 0x01;
    private const uint LLMHF_LOWER_IL_INJECTED = 0x02;
    private const int WM_MOUSEMOVE = 0x0200;
    private const int WM_MOUSEWHEEL = 0x020A;
    private const int WM_MOUSEHWHEEL = 0x020E;

    private static LowLevelMouseHook? instance;

    private readonly Action<MouseHookEvent> handler;
    private readonly Thread thread;
    private readonly ManualResetEventSlim ready = new(false);
    private Exception? startError;
    private uint threadId;
    private nint hook;

    /// <param name="handler">Called for every mouse event on the hook thread. Keep it short.</param>
    public LowLevelMouseHook(Action<MouseHookEvent> handler)
    {
        if (Interlocked.CompareExchange(ref instance, this, null) is not null)
        {
            throw new InvalidOperationException("Only one mouse hook per process.");
        }
        this.handler = handler;
        thread = new Thread(Run) { IsBackground = true, Name = "VoicePc mouse hook", Priority = ThreadPriority.AboveNormal };
        thread.Start();
        ready.Wait();
        if (startError is not null)
        {
            instance = null;
            throw startError;
        }
    }

    public void Dispose()
    {
        if (threadId != 0)
        {
            PostThreadMessageW(threadId, WM_QUIT, 0, 0);
            thread.Join(TimeSpan.FromSeconds(2));
        }
        Interlocked.CompareExchange(ref instance, null, this);
        ready.Dispose();
    }

    private void Run()
    {
        MSG msg;
        try
        {
            threadId = GetCurrentThreadId();
            PeekMessageW(&msg, 0, 0, 0, PM_NOREMOVE);
            hook = SetWindowsHookExW(WH_MOUSE_LL, &HookProc, GetModuleHandleW(null), 0);
            if (hook == 0)
            {
                startError = new Win32Exception(Marshal.GetLastPInvokeError(), "SetWindowsHookEx(WH_MOUSE_LL) failed");
            }
        }
        catch (Exception ex)
        {
            startError = ex;
        }
        ready.Set();
        if (startError is not null)
        {
            return;
        }

        while (GetMessageW(&msg, 0, 0, 0) > 0)
        {
            // No windows on this thread; the loop only exists so Windows can call the hook.
        }
        UnhookWindowsHookEx(hook);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint HookProc(int code, nint wParam, nint lParam)
    {
        if (code == HC_ACTION && instance is { } self)
        {
            try
            {
                var data = (MSLLHOOKSTRUCT*)lParam;
                int message = (int)wParam;
                bool injected = (data->flags & (LLMHF_INJECTED | LLMHF_LOWER_IL_INJECTED)) != 0;
                MouseHookEvent e;
                if (message == WM_MOUSEMOVE)
                {
                    // The pointer has not moved yet: where it is now against where this event takes it.
                    POINT now;
                    int dx = 0, dy = 0;
                    if (GetCursorPos(&now))
                    {
                        dx = data->pt.X - now.X;
                        dy = data->pt.Y - now.Y;
                    }
                    e = new MouseHookEvent(MouseHookKind.Move, dx, dy, injected, data->dwExtraInfo);
                }
                else
                {
                    var kind = message is WM_MOUSEWHEEL or WM_MOUSEHWHEEL ? MouseHookKind.Wheel : MouseHookKind.Button;
                    e = new MouseHookEvent(kind, 0, 0, injected, data->dwExtraInfo);
                }
                self.handler(e);
            }
            catch
            {
                // Never let an exception cross into native code.
            }
        }
        return CallNextHookEx(0, code, wParam, lParam);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public nuint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public nint hwnd;
        public uint message;
        public nuint wParam;
        public nint lParam;
        public uint time;
        public int ptX;
        public int ptY;
        public uint lPrivate;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint SetWindowsHookExW(int idHook, delegate* unmanaged[Stdcall]<int, nint, nint, nint> lpfn, nint hmod, uint dwThreadId);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnhookWindowsHookEx(nint hhk);

    [LibraryImport("user32.dll")]
    private static partial nint CallNextHookEx(nint hhk, int nCode, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(POINT* lpPoint);

    [LibraryImport("user32.dll")]
    private static partial int GetMessageW(MSG* lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PeekMessageW(MSG* lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostThreadMessageW(uint idThread, uint msg, nuint wParam, nint lParam);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandleW(string? lpModuleName);
}
