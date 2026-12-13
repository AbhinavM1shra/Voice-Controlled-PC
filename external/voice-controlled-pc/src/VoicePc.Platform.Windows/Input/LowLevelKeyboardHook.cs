using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using VoicePc.Activation.Input;

namespace VoicePc.Platform.Windows.Input;

/// <summary>
/// A WH_KEYBOARD_LL hook on its own thread with its own message loop (low-level hooks are called on
/// the installing thread, which must pump messages). The callback must return fast: Windows silently
/// removes a low-level hook that exceeds its timeout, so the handler only updates state and queues work.
/// One hook per process.
/// </summary>
/// <remarks>
/// Like any unelevated process, the hook sees no input while an elevated window or the secure desktop
/// (UAC, Ctrl+Alt+Del) has focus; the architecture doc lists those as non-goals.
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed unsafe partial class LowLevelKeyboardHook : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int HC_ACTION = 0;
    private const uint WM_QUIT = 0x0012;
    private const uint PM_NOREMOVE = 0x0000;
    private const uint LLKHF_INJECTED = 0x10;
    private const uint LLKHF_UP = 0x80;

    private static LowLevelKeyboardHook? instance;

    private readonly Func<KeyEvent, bool> handler;
    private readonly Thread thread;
    private readonly ManualResetEventSlim ready = new(false);
    private Exception? startError;
    private uint threadId;
    private nint hook;

    /// <param name="handler">Called for every key event on the hook thread; return true to swallow the key.</param>
    public LowLevelKeyboardHook(Func<KeyEvent, bool> handler)
    {
        if (Interlocked.CompareExchange(ref instance, this, null) is not null)
        {
            throw new InvalidOperationException("Only one keyboard hook per process.");
        }
        this.handler = handler;
        // Above normal, so a busy CPU does not push the hook past Windows' low-level hook timeout.
        thread = new Thread(Run) { IsBackground = true, Name = "VoicePc keyboard hook", Priority = ThreadPriority.AboveNormal };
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
            // Create this thread's message queue now, so a Dispose right after construction can
            // always post WM_QUIT to it.
            PeekMessageW(&msg, 0, 0, 0, PM_NOREMOVE);
            hook = SetWindowsHookExW(WH_KEYBOARD_LL, &HookProc, GetModuleHandleW(null), 0);
            if (hook == 0)
            {
                startError = new Win32Exception(Marshal.GetLastPInvokeError(), "SetWindowsHookEx(WH_KEYBOARD_LL) failed");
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
            var data = (KBDLLHOOKSTRUCT*)lParam;
            var e = new KeyEvent(
                (int)data->vkCode,
                IsUp: (data->flags & LLKHF_UP) != 0,
                Injected: (data->flags & LLKHF_INJECTED) != 0,
                ExtraInfo: data->dwExtraInfo,
                Time: MonoClock.Now);
            bool swallow = false;
            try
            {
                swallow = self.handler(e);
            }
            catch
            {
                // Never let an exception cross into native code.
            }
            if (swallow)
            {
                return 1;
            }
        }
        return CallNextHookEx(0, code, wParam, lParam);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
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
