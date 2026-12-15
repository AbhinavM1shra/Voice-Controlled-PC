using System.Runtime.InteropServices;
using Assistant.Understand.Config;

namespace Assistant.Feedback;

/// <summary>
/// Feedback experiment 1, step 5 (15 Dec 2026): the mark hotkey (feedback.mark_hotkey, Ctrl+Alt+W
/// by default), registered with Windows on its own thread. The tester selects text in the app and
/// presses it: the dictated words in the selection are marked wrong. Windows gives the combination
/// to this program only, so it never reaches the app.
/// </summary>
public sealed partial class MarkHotkey : IDisposable
{
    private const int Id = 0x4657; // "FW"
    private const uint WmHotkey = 0x0312;
    private const uint WmQuit = 0x0012;
    private const uint ModNoRepeat = 0x4000;

    private readonly Thread _thread;
    private uint _threadId;

    private MarkHotkey(Hotkey hotkey, Action pressed, TaskCompletionSource<bool> registered)
    {
        _thread = new Thread(() => Loop(hotkey, pressed, registered)) { IsBackground = true, Name = "Assistant.Feedback mark hotkey" };
        _thread.Start();
    }

    /// <summary>Registers <paramref name="hotkey"/>; null when Windows refuses it (another program has it).</summary>
    public static MarkHotkey? Register(Hotkey hotkey, Action pressed)
    {
        var registered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var mark = new MarkHotkey(hotkey, pressed, registered);
        if (registered.Task.GetAwaiter().GetResult()) return mark;
        mark._thread.Join();
        return null;
    }

    /// <summary>RegisterHotKey's modifier flags (MOD_ALT 1, MOD_CONTROL 2, MOD_SHIFT 4, MOD_WIN 8) for a hotkey's modifiers.</summary>
    public static uint Modifiers(HotkeyModifiers modifiers) =>
        (modifiers.HasFlag(HotkeyModifiers.Alt) ? 1u : 0) | (modifiers.HasFlag(HotkeyModifiers.Ctrl) ? 2u : 0)
        | (modifiers.HasFlag(HotkeyModifiers.Shift) ? 4u : 0) | (modifiers.HasFlag(HotkeyModifiers.Win) ? 8u : 0);

    /// <summary>The virtual-key code of a hotkey's key: a letter, a digit or F1-F24 (as Hotkey.Parse allows).</summary>
    public static uint VirtualKey(string key)
    {
        var k = key.Trim().ToUpperInvariant();
        if (k.Length == 1 && k[0] is >= 'A' and <= 'Z' or >= '0' and <= '9') return k[0];
        if (k.Length >= 2 && k[0] == 'F' && int.TryParse(k[1..], out var n) && n is >= 1 and <= 24) return (uint)(0x70 + n - 1);
        throw new ArgumentException($"'{key}' is not a letter, a digit or F1-F24.", nameof(key));
    }

    public void Dispose()
    {
        if (_threadId != 0) PostThreadMessageW(_threadId, WmQuit, 0, 0);
        _thread.Join(TimeSpan.FromSeconds(2));
    }

    private void Loop(Hotkey hotkey, Action pressed, TaskCompletionSource<bool> registered)
    {
        _threadId = GetCurrentThreadId();
        // With no window, WM_HOTKEY comes to this thread's queue.
        if (!RegisterHotKey(0, Id, Modifiers(hotkey.Modifiers) | ModNoRepeat, VirtualKey(hotkey.Key)))
        {
            registered.SetResult(false);
            return;
        }
        registered.SetResult(true);
        try
        {
            while (GetMessageW(out var message, 0, 0, 0) > 0)
            {
                if (message.Message == WmHotkey && message.WParam == Id) pressed();
            }
        }
        finally
        {
            UnregisterHotKey(0, Id);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public nint Hwnd;
        public uint Message;
        public nint WParam;
        public nint LParam;
        public uint Time;
        public int X;
        public int Y;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterHotKey(nint hwnd, int id);

    [LibraryImport("user32.dll")]
    private static partial int GetMessageW(out Msg message, nint hwnd, uint min, uint max);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostThreadMessageW(uint threadId, uint message, nint wParam, nint lParam);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();
}
