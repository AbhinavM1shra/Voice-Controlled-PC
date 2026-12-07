using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.Security;
using Windows.Win32.System.Threading;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Assistant.Act.Platform.Windows;

/// <summary>Top-level windows and processes through Win32 (CsWin32).</summary>
internal sealed class Win32WindowManager : IWindowManager
{
    public nint Foreground() => Handle(PInvoke.GetForegroundWindow());

    public unsafe int ProcessIdOf(nint window)
    {
        uint processId = 0;
        PInvoke.GetWindowThreadProcessId(Hwnd(window), &processId);
        return (int)processId;
    }

    public string ProcessName(int processId)
    {
        if (processId <= 0) return "";
        try
        {
            using var process = Process.GetProcessById(processId);
            return process.ProcessName;
        }
        catch (ArgumentException)
        {
            return ""; // exited
        }
        catch (InvalidOperationException)
        {
            return "";
        }
    }

    public bool SelfIsElevated => Environment.IsPrivilegedProcess;

    public unsafe bool IsElevated(int processId)
    {
        using var process = PInvoke.OpenProcess_SafeHandle(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)processId);
        if (process.IsInvalid) return true; // cannot even query it: assume admin
        if (!PInvoke.OpenProcessToken(process, TOKEN_ACCESS_MASK.TOKEN_QUERY, out var token)) return true; // denied: elevated
        using (token)
        {
            TOKEN_ELEVATION elevation;
            uint size;
            if (!PInvoke.GetTokenInformation(token, TOKEN_INFORMATION_CLASS.TokenElevation, &elevation, (uint)sizeof(TOKEN_ELEVATION), out size))
            {
                return true;
            }
            return elevation.TokenIsElevated != 0;
        }
    }

    public IReadOnlyList<TopWindow> TopLevelWindows()
    {
        var handles = new List<HWND>();
        PInvoke.EnumWindows((hwnd, _) =>
        {
            handles.Add(hwnd);
            return true;
        }, default);

        var names = new Dictionary<int, string>();
        var windows = new List<TopWindow>();
        foreach (var hwnd in handles)
        {
            if (!PInvoke.IsWindowVisible(hwnd) || IsCloaked(hwnd)) continue;
            var title = Title(hwnd);
            if (title.Length == 0) continue;
            var processId = ProcessIdOf(Handle(hwnd));
            if (!names.TryGetValue(processId, out var name)) names[processId] = name = ProcessName(processId);
            windows.Add(new TopWindow(Handle(hwnd), processId, name, title, ClassName(hwnd)));
        }
        return windows;
    }

    public bool Exists(nint window) => window != 0 && PInvoke.IsWindow(Hwnd(window)) && PInvoke.IsWindowVisible(Hwnd(window));

    public bool IsMinimized(nint window) => PInvoke.IsIconic(Hwnd(window));

    public void Restore(nint window) => PInvoke.ShowWindow(Hwnd(window), SHOW_WINDOW_CMD.SW_RESTORE);

    public void Minimize(nint window) => PInvoke.ShowWindow(Hwnd(window), SHOW_WINDOW_CMD.SW_MINIMIZE);

    /// <summary>
    /// Windows only lets the foreground process change the foreground window. A synthetic Alt
    /// tap counts as the user's last input, which lifts that rule for the next call.
    /// </summary>
    public bool BringToFront(nint window)
    {
        var hwnd = Hwnd(window);
        if (PInvoke.IsIconic(hwnd)) PInvoke.ShowWindow(hwnd, SHOW_WINDOW_CMD.SW_RESTORE);
        TapAlt();
        PInvoke.SetForegroundWindow(hwnd);
        for (var i = 0; i < 10; i++)
        {
            if (PInvoke.GetForegroundWindow() == hwnd) return true;
            Thread.Sleep(30);
        }
        return PInvoke.GetForegroundWindow() == hwnd;
    }

    public void PostClose(nint window) => PInvoke.PostMessage(Hwnd(window), PInvoke.WM_CLOSE, default, default);

    public uint ClipboardSequence() => PInvoke.GetClipboardSequenceNumber();

    private static void TapAlt()
    {
        Span<INPUT> inputs =
        [
            Key(VIRTUAL_KEY.VK_MENU, KEYBD_EVENT_FLAGS.KEYEVENTF_EXTENDEDKEY),
            Key(VIRTUAL_KEY.VK_MENU, KEYBD_EVENT_FLAGS.KEYEVENTF_EXTENDEDKEY | KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP),
        ];
        PInvoke.SendInput(inputs, Marshal.SizeOf<INPUT>());
    }

    private static INPUT Key(VIRTUAL_KEY key, KEYBD_EVENT_FLAGS flags) => new()
    {
        type = INPUT_TYPE.INPUT_KEYBOARD,
        Anonymous = new INPUT._Anonymous_e__Union { ki = new KEYBDINPUT { wVk = key, dwFlags = flags } },
    };

    private static unsafe bool IsCloaked(HWND hwnd)
    {
        int cloaked = 0;
        var hr = PInvoke.DwmGetWindowAttribute(hwnd, DWMWINDOWATTRIBUTE.DWMWA_CLOAKED, &cloaked, sizeof(int));
        return hr.Succeeded && cloaked != 0;
    }

    private static unsafe string Title(HWND hwnd)
    {
        var length = PInvoke.GetWindowTextLength(hwnd);
        if (length <= 0) return "";
        var buffer = new char[length + 1];
        fixed (char* p = buffer)
        {
            var copied = PInvoke.GetWindowText(hwnd, p, buffer.Length);
            return new string(p, 0, Math.Max(0, copied));
        }
    }

    private static unsafe string ClassName(HWND hwnd)
    {
        var buffer = stackalloc char[256];
        var copied = PInvoke.GetClassName(hwnd, buffer, 256);
        return new string(buffer, 0, Math.Max(0, copied));
    }

    private static unsafe HWND Hwnd(nint window) => new((void*)window);

    private static unsafe nint Handle(HWND hwnd) => (nint)hwnd.Value;
}

/// <summary>
/// Keyboard through SendInput, one key at a time with <see cref="ActTimings.KeyGap"/> between
/// keys, and GetAsyncKeyState for held modifiers.
/// </summary>
internal sealed class Win32Input(TimeSpan gap) : IInput
{
    public IReadOnlyList<string> HeldModifiers()
    {
        var held = new List<string>();
        if (Down(VIRTUAL_KEY.VK_SHIFT)) held.Add("shift");
        if (Down(VIRTUAL_KEY.VK_CONTROL)) held.Add("ctrl");
        if (Down(VIRTUAL_KEY.VK_MENU)) held.Add("alt");
        if (Down(VIRTUAL_KEY.VK_LWIN) || Down(VIRTUAL_KEY.VK_RWIN)) held.Add("win");
        return held;
    }

    /// <summary>
    /// Each key down with a pause after it, then each key up in reverse order. Sent all at once
    /// (FlaUI TypeSimultaneously), an app still busy with earlier input can see Ctrl already
    /// released and type "a" for Ctrl+A.
    /// </summary>
    public void Press(params Key[] chord)
    {
        var keys = chord.Select(ToVirtualKey).ToList();
        foreach (var key in keys)
        {
            FlaUI.Core.Input.Keyboard.Press(key);
            Thread.Sleep(gap);
        }
        for (var i = keys.Count - 1; i >= 0; i--)
        {
            FlaUI.Core.Input.Keyboard.Release(keys[i]);
            Thread.Sleep(gap);
        }
    }

    /// <summary>
    /// Each character as a Unicode key event (KEYEVENTF_UNICODE): the event carries the character,
    /// so there is no Shift to lose and no keyboard layout involved (FlaUI Keyboard.Type typed
    /// "thursday" for "Thursday" in Windows 11 Notepad). A surrogate pair goes in one SendInput.
    /// The pause after each character is what keeps a slow app from typing the wrong character.
    /// Dictated text has no line breaks: new_line and new_paragraph are actions.
    /// </summary>
    public void Type(string text, CancellationToken cancel)
    {
        for (var i = 0; i < text.Length; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var units = char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]) ? 2 : 1;
            var inputs = new INPUT[units * 2];
            for (var u = 0; u < units; u++)
            {
                inputs[2 * u] = Unicode(text[i + u], KEYBD_EVENT_FLAGS.KEYEVENTF_UNICODE);
                inputs[(2 * u) + 1] = Unicode(text[i + u], KEYBD_EVENT_FLAGS.KEYEVENTF_UNICODE | KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP);
            }
            var sent = PInvoke.SendInput(inputs, Marshal.SizeOf<INPUT>());
            if (sent != inputs.Length)
            {
                // Something blocked the input part-way (UIPI, a secure desktop): never report it as typed.
                throw new InvalidOperationException($"SendInput took {sent} of {inputs.Length} key events after {i} characters");
            }
            i += units - 1;
            if (cancel.WaitHandle.WaitOne(gap)) cancel.ThrowIfCancellationRequested();
        }
    }

    private static INPUT Unicode(char character, KEYBD_EVENT_FLAGS flags) => new()
    {
        type = INPUT_TYPE.INPUT_KEYBOARD,
        Anonymous = new INPUT._Anonymous_e__Union { ki = new KEYBDINPUT { wVk = 0, wScan = character, dwFlags = flags } },
    };

    private static bool Down(VIRTUAL_KEY key) => (PInvoke.GetAsyncKeyState((int)key) & 0x8000) != 0;

    private static FlaUI.Core.WindowsAPI.VirtualKeyShort ToVirtualKey(Key key) => key switch
    {
        Platform.Key.Ctrl => FlaUI.Core.WindowsAPI.VirtualKeyShort.CONTROL,
        Platform.Key.Shift => FlaUI.Core.WindowsAPI.VirtualKeyShort.SHIFT,
        Platform.Key.Alt => FlaUI.Core.WindowsAPI.VirtualKeyShort.ALT,
        Platform.Key.Tab => FlaUI.Core.WindowsAPI.VirtualKeyShort.TAB,
        Platform.Key.Enter => FlaUI.Core.WindowsAPI.VirtualKeyShort.RETURN,
        Platform.Key.Left => FlaUI.Core.WindowsAPI.VirtualKeyShort.LEFT,
        Platform.Key.A => FlaUI.Core.WindowsAPI.VirtualKeyShort.KEY_A,
        Platform.Key.C => FlaUI.Core.WindowsAPI.VirtualKeyShort.KEY_C,
        Platform.Key.V => FlaUI.Core.WindowsAPI.VirtualKeyShort.KEY_V,
        Platform.Key.Z => FlaUI.Core.WindowsAPI.VirtualKeyShort.KEY_Z,
        Platform.Key.Backspace => FlaUI.Core.WindowsAPI.VirtualKeyShort.BACK,
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, null),
    };
}

/// <summary>Starts apps with the shell. The returned Process is not used: Notepad, Edge and Explorer hand off to another process.</summary>
internal sealed class ShellAppLauncher : IAppLauncher
{
    public void Start(string fileOrUri, string arguments)
    {
        using var _ = Process.Start(new ProcessStartInfo(fileOrUri, arguments) { UseShellExecute = true });
    }
}
