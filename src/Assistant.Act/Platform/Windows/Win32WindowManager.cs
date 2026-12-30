using System.ComponentModel;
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
/// <param name="hasOwnWindows">This program has windows of its own that can be used by voice (<see cref="HostProgram"/>).</param>
internal sealed class Win32WindowManager(bool hasOwnWindows = false) : IWindowManager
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
            if (title.Length == 0 || IsEmptyShell(hwnd)) continue;
            var processId = ProcessIdOf(Handle(hwnd));
            if (!names.TryGetValue(processId, out var name)) names[processId] = name = ProcessName(processId);
            // In a program with windows of its own, the bar and the overlays next to them are no windows to anybody.
            if (hasOwnWindows && IsOverlay(Handle(hwnd))) continue;
            windows.Add(new TopWindow(Handle(hwnd), processId, name, title, ClassName(hwnd)));
        }
        return windows;
    }

    /// <summary>
    /// The frame that is left of a Store app which has ended: Windows still shows its last picture, and nothing takes keys any more (29 Dec 2026: Calculator showed
    /// the sum of half an hour before, and "work out 4500 times 2" said done). A minimised app has its window outside its frame, too, and is one.
    /// </summary>
    private static bool IsEmptyShell(HWND hwnd)
    {
        if (PInvoke.IsIconic(hwnd) || ClassName(hwnd) != "ApplicationFrameWindow") return false;
        var lives = false;
        PInvoke.EnumChildWindows(hwnd, (child, _) => !(lives = ClassName(child) == "Windows.UI.Core.CoreWindow"), default);
        return !lives;
    }

    /// <summary>Empty at two looks: a frame gets its window a moment after it comes.</summary>
    public int CloseEmptyShells(string title)
    {
        List<HWND> Empty()
        {
            var found = new List<HWND>();
            PInvoke.EnumWindows((hwnd, _) =>
            {
                if (PInvoke.IsWindowVisible(hwnd) && !IsCloaked(hwnd) && Title(hwnd).Equals(title, StringComparison.OrdinalIgnoreCase) && IsEmptyShell(hwnd)) found.Add(hwnd);
                return true;
            }, default);
            return found;
        }
        var first = Empty();
        if (first.Count == 0) return 0;
        Thread.Sleep(300);
        var left = Empty().Where(first.Contains).ToList();
        foreach (var shell in left) PInvoke.PostMessage(shell, PInvoke.WM_CLOSE, default, default);
        if (left.Count > 0) Thread.Sleep(500);
        return left.Count;
    }

    public bool Exists(nint window) => window != 0 && PInvoke.IsWindow(Hwnd(window)) && PInvoke.IsWindowVisible(Hwnd(window));

    public bool IsMinimized(nint window) => PInvoke.IsIconic(Hwnd(window));

    public void Restore(nint window) => PInvoke.ShowWindow(Hwnd(window), SHOW_WINDOW_CMD.SW_RESTORE);

    public void Minimize(nint window) => PInvoke.ShowWindow(Hwnd(window), SHOW_WINDOW_CMD.SW_MINIMIZE);

    public bool IsMaximized(nint window) => PInvoke.IsZoomed(Hwnd(window));

    public void Maximize(nint window) => PInvoke.ShowWindow(Hwnd(window), SHOW_WINDOW_CMD.SW_MAXIMIZE);

    /// <summary>
    /// Windows only lets the foreground process change the foreground window. A synthetic Alt
    /// tap counts as the user's last input, which lifts that rule for the next call.
    /// </summary>
    public bool BringToFront(nint window)
    {
        var hwnd = Hwnd(window);
        if (PInvoke.IsIconic(hwnd)) PInvoke.ShowWindow(hwnd, SHOW_WINDOW_CMD.SW_RESTORE);
        // Already in front: nothing to do. A lone Alt would land in that window, and since Windows
        // 26300 Notepad's menu bar answers it by taking keyboard focus (the "File" menu), so the
        // editor stops being the focused text field.
        if (PInvoke.GetForegroundWindow() == hwnd) return true;
        // Lift the lock with input no app reads as a key (a mouse move of zero); the Alt tap only if
        // Windows still refuses.
        Span<INPUT> nudge = [MarkedInput.Move()];
        PInvoke.SendInput(nudge, Marshal.SizeOf<INPUT>());
        if (Settle(hwnd)) return true;
        TapAlt();
        return Settle(hwnd);
    }

    private static bool Settle(HWND hwnd)
    {
        PInvoke.SetForegroundWindow(hwnd);
        for (var i = 0; i < 10; i++)
        {
            if (PInvoke.GetForegroundWindow() == hwnd) return true;
            Thread.Sleep(30);
        }
        return PInvoke.GetForegroundWindow() == hwnd;
    }

    public void PostClose(nint window) => PInvoke.PostMessage(Hwnd(window), PInvoke.WM_CLOSE, default, default);

    /// <summary><see cref="FrontWindows.Seen"/>, skipping tool windows and windows that refuse activation, as Alt+Tab does.</summary>
    public nint SeenInFront() => FrontWindows.Seen(this, IsAppWindow);

    /// <summary>They are tool windows, or refuse activation; the program's ordinary windows are neither.</summary>
    public bool IsOverlay(nint window) => ProcessIdOf(window) == Environment.ProcessId && !(hasOwnWindows && IsAppWindow(window));

    private const int ToolWindowStyle = 0x00000080;   // WS_EX_TOOLWINDOW
    private const int NoActivateStyle = 0x08000000;   // WS_EX_NOACTIVATE

    private static bool IsAppWindow(nint window)
    {
        var style = PInvoke.GetWindowLong(Hwnd(window), WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        return (style & (ToolWindowStyle | NoActivateStyle)) == 0;
    }

    public uint ClipboardSequence() => PInvoke.GetClipboardSequenceNumber();

    string IWindowManager.ClassName(nint window) => window == 0 ? "" : ClassName(Hwnd(window));

    public unsafe string FocusedClass()
    {
        var info = new GUITHREADINFO { cbSize = (uint)sizeof(GUITHREADINFO) };
        return PInvoke.GetGUIThreadInfo(0, ref info) && !info.hwndFocus.IsNull ? ClassName(info.hwndFocus) : "";
    }

    public nint RootOwner(nint window)
    {
        var root = PInvoke.GetAncestor(Hwnd(window), GET_ANCESTOR_FLAGS.GA_ROOTOWNER);
        return root.IsNull ? window : Handle(root);
    }

    private static void TapAlt()
    {
        Span<INPUT> inputs =
        [
            MarkedInput.Key(VIRTUAL_KEY.VK_MENU, KEYBD_EVENT_FLAGS.KEYEVENTF_EXTENDEDKEY),
            MarkedInput.Key(VIRTUAL_KEY.VK_MENU, KEYBD_EVENT_FLAGS.KEYEVENTF_EXTENDEDKEY | KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP),
        ];
        PInvoke.SendInput(inputs, Marshal.SizeOf<INPUT>());
    }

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
/// keys, and GetAsyncKeyState for held modifiers. Every event carries <see cref="OwnInput.Marker"/>.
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
    /// released and type "a" for Ctrl+A. Sent by us rather than FlaUI's Keyboard.Press/Release,
    /// which cannot carry <see cref="OwnInput.Marker"/>.
    /// </summary>
    public void Press(params Key[] chord)
    {
        if (Brightness.Step(chord) is int step) { Brightness.Change(step); return; }
        // Windows takes Win+L from a real keyboard only, so "lock the computer" did nothing (29 Dec 2026).
        if (chord is [Key.Win, Key.L])
        {
            if (!PInvoke.LockWorkStation()) throw new Win32Exception(Marshal.GetLastWin32Error());
            return;
        }
        var keys = chord.Select(ToVirtualKey).ToList();
        foreach (var key in keys)
        {
            SendKey(key, up: false);
            Thread.Sleep(gap);
            // A busy app must see Ctrl still down when it gets to the V: until then nothing is let go.
            WaitTaken(PressWait);
        }
        for (var i = keys.Count - 1; i >= 0; i--)
        {
            SendKey(keys[i], up: true);
            Thread.Sleep(gap);
        }
    }

    /// <summary>
    /// The chord's other keys down (a pause after each), then its last key pressed and released
    /// <paramref name="times"/> times in one SendInput each with one pause after it (the pace
    /// <see cref="Type"/> keeps), then the others up in reverse order. "Shift+Left" x 40 selects
    /// the last dictation in 1 s, not the 4 s that 40 separate chords would take.
    /// </summary>
    public int Repeat(int times, CancellationToken cancel, params Key[] chord)
    {
        if (times <= 0 || chord.Length == 0) return 0;
        if (Brightness.Step(chord) is int step) { Brightness.Change(step * times); return times; }
        var keys = chord.Select(ToVirtualKey).ToList();
        var held = keys.Take(keys.Count - 1).ToList();
        var key = keys[^1];
        var pressed = 0;
        foreach (var modifier in held)
        {
            SendKey(modifier, up: false);
            Thread.Sleep(gap);
        }
        try
        {
            for (; pressed < times && !cancel.IsCancellationRequested; pressed++)
            {
                KEYBD_EVENT_FLAGS flags = MarkedInput.IsExtended(key) ? KEYBD_EVENT_FLAGS.KEYEVENTF_EXTENDEDKEY : default;
                Span<INPUT> tap = [MarkedInput.Key(key, flags), MarkedInput.Key(key, flags | KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP)];
                if (PInvoke.SendInput(tap, Marshal.SizeOf<INPUT>()) != 2)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }
                if (cancel.WaitHandle.WaitOne(gap)) break;
            }
        }
        finally
        {
            for (var i = held.Count - 1; i >= 0; i--)
            {
                SendKey(held[i], up: true);
                Thread.Sleep(gap);
            }
        }
        return pressed;
    }

    /// <summary>One virtual key down or up. Arrows and the other extended keys get KEYEVENTF_EXTENDEDKEY, as on a real keyboard.</summary>
    private static void SendKey(VIRTUAL_KEY key, bool up)
    {
        KEYBD_EVENT_FLAGS flags = MarkedInput.IsExtended(key) ? KEYBD_EVENT_FLAGS.KEYEVENTF_EXTENDEDKEY : default;
        if (up) flags |= KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP;
        Span<INPUT> inputs = [MarkedInput.Key(key, flags)];
        if (PInvoke.SendInput(inputs, Marshal.SizeOf<INPUT>()) != 1)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    /// <summary>
    /// Each character as a Unicode key event (KEYEVENTF_UNICODE): the event carries the character,
    /// so there is no Shift to lose and no keyboard layout involved (FlaUI Keyboard.Type typed
    /// "thursday" for "Thursday" in Windows 11 Notepad). A surrogate pair goes in one SendInput.
    /// A slow app takes a later character for an earlier one: it fetches all the keys that wait, and
    /// then asks for the character of each, which is the last one's (27 Dec 2026: a word of five letters
    /// came out as its last letter five times). The pause alone does not keep an app from that that is
    /// busy for longer, so the next character goes only when the app has taken the one before.
    /// Dictated text has no line breaks: new_line and new_paragraph are actions.
    /// </summary>
    public void Type(string text, CancellationToken cancel) => Type(text, null, cancel);

    public int Type(string text, Func<int, AfterLook>? look, CancellationToken cancel)
    {
        for (var i = 0; i < text.Length; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var units = char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]) ? 2 : 1;
            var inputs = new INPUT[units * 2];
            for (var u = 0; u < units; u++)
            {
                inputs[2 * u] = MarkedInput.Unicode(text[i + u], KEYBD_EVENT_FLAGS.KEYEVENTF_UNICODE);
                inputs[(2 * u) + 1] = MarkedInput.Unicode(text[i + u], KEYBD_EVENT_FLAGS.KEYEVENTF_UNICODE | KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP);
            }
            var sent = PInvoke.SendInput(inputs, Marshal.SizeOf<INPUT>());
            if (sent != inputs.Length)
            {
                // Something blocked the input part-way (UIPI, a secure desktop): never report it as typed.
                throw new InvalidOperationException($"SendInput took {sent} of {inputs.Length} key events after {i} characters");
            }
            i += units - 1;
            if (cancel.WaitHandle.WaitOne(gap)) cancel.ThrowIfCancellationRequested();
            for (var waited = System.Diagnostics.Stopwatch.StartNew(); !WaitTaken(TimeSpan.FromMilliseconds(200));)
            {
                cancel.ThrowIfCancellationRequested();
                // What it has not taken may still come: more would only make it worse.
                if (waited.Elapsed > TakenWait) throw Assistant.Act.Execution.ActException.NotResponding(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"it has not taken the keys for {waited.Elapsed.TotalSeconds:0} s, after {i + 1} characters"));
            }
            if (look is null || look(i + 1) is not (var then and not AfterLook.GoOn)) continue;
            if (then == AfterLook.Stop) return i + 1;
            look = null;
        }
        return text.Length;
    }

    /// <summary>So long a key may take in an app that is busy, before typing gives up.</summary>
    private static readonly TimeSpan TakenWait = TimeSpan.FromSeconds(8);

    private static readonly TimeSpan PressWait = TimeSpan.FromSeconds(1);

    /// <summary>
    /// A message that says nothing is sent to the window with the keyboard, twice. It is only answered when that window's thread asks for its next message. The
    /// first answer can come just before the thread fetches the last key; by the second one it has dealt with it.
    /// </summary>
    public unsafe bool WaitTaken(TimeSpan longest)
    {
        var info = new GUITHREADINFO { cbSize = (uint)sizeof(GUITHREADINFO) };
        var window = PInvoke.GetGUIThreadInfo(0, ref info) && !info.hwndFocus.IsNull ? (nint)info.hwndFocus.Value : (nint)PInvoke.GetForegroundWindow().Value;
        if (window == 0) return true;
        var since = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 2; i++)
        {
            var left = Math.Max(1, (longest - since.Elapsed).TotalMilliseconds);
            if (SendMessageTimeoutW(window, 0, 0, 0, 0, (uint)left, out _) != 0) continue;
            // Another reason than time, such as a window that is gone or runs as administrator: that says nothing about the keys.
            if (Marshal.GetLastWin32Error() is not (0 or 1460)) return true;
            return false;
        }
        return true;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SendMessageTimeoutW(nint window, uint message, nint w, nint l, uint flags, uint milliseconds, out nint result);

    private static bool Down(VIRTUAL_KEY key) => (PInvoke.GetAsyncKeyState((int)key) & 0x8000) != 0;

    private static VIRTUAL_KEY ToVirtualKey(Key key) => key switch
    {
        Platform.Key.Ctrl => VIRTUAL_KEY.VK_CONTROL,
        Platform.Key.Shift => VIRTUAL_KEY.VK_SHIFT,
        Platform.Key.Alt => VIRTUAL_KEY.VK_MENU,
        Platform.Key.Tab => VIRTUAL_KEY.VK_TAB,
        Platform.Key.Enter => VIRTUAL_KEY.VK_RETURN,
        Platform.Key.Left => VIRTUAL_KEY.VK_LEFT,
        Platform.Key.A => (VIRTUAL_KEY)'A',
        Platform.Key.C => (VIRTUAL_KEY)'C',
        Platform.Key.V => (VIRTUAL_KEY)'V',
        Platform.Key.Z => (VIRTUAL_KEY)'Z',
        Platform.Key.Backspace => VIRTUAL_KEY.VK_BACK,
        Platform.Key.Right => VIRTUAL_KEY.VK_RIGHT,
        Platform.Key.Home => VIRTUAL_KEY.VK_HOME,
        Platform.Key.End => VIRTUAL_KEY.VK_END,
        Platform.Key.Delete => VIRTUAL_KEY.VK_DELETE,
        Platform.Key.B => (VIRTUAL_KEY)'B',
        Platform.Key.I => (VIRTUAL_KEY)'I',
        Platform.Key.U => (VIRTUAL_KEY)'U',
        Platform.Key.N => (VIRTUAL_KEY)'N',
        Platform.Key.D1 => (VIRTUAL_KEY)'1',
        Platform.Key.D2 => (VIRTUAL_KEY)'2',
        Platform.Key.D3 => (VIRTUAL_KEY)'3',
        // press_keys (2026-12-09, review issue 5)
        Platform.Key.Win => VIRTUAL_KEY.VK_LWIN,
        Platform.Key.Escape => VIRTUAL_KEY.VK_ESCAPE,
        Platform.Key.Space => VIRTUAL_KEY.VK_SPACE,
        Platform.Key.Insert => VIRTUAL_KEY.VK_INSERT,
        Platform.Key.PageUp => VIRTUAL_KEY.VK_PRIOR,
        Platform.Key.PageDown => VIRTUAL_KEY.VK_NEXT,
        Platform.Key.Up => VIRTUAL_KEY.VK_UP,
        Platform.Key.Down => VIRTUAL_KEY.VK_DOWN,
        >= Platform.Key.D and <= Platform.Key.Y => (VIRTUAL_KEY)char.ToUpperInvariant(key.ToString()[0]),
        Platform.Key.D0 or (>= Platform.Key.D4 and <= Platform.Key.D9) => (VIRTUAL_KEY)key.ToString()[1],
        >= Platform.Key.F1 and <= Platform.Key.F12 => (VIRTUAL_KEY)((int)VIRTUAL_KEY.VK_F1 + (key - Platform.Key.F1)),
        Platform.Key.CapsLock => VIRTUAL_KEY.VK_CAPITAL,
        Platform.Key.VolumeUp => VIRTUAL_KEY.VK_VOLUME_UP,
        Platform.Key.VolumeDown => VIRTUAL_KEY.VK_VOLUME_DOWN,
        Platform.Key.VolumeMute => VIRTUAL_KEY.VK_VOLUME_MUTE,
        Platform.Key.MediaPlayPause => VIRTUAL_KEY.VK_MEDIA_PLAY_PAUSE,
        Platform.Key.MediaNext => VIRTUAL_KEY.VK_MEDIA_NEXT_TRACK,
        Platform.Key.MediaPrevious => VIRTUAL_KEY.VK_MEDIA_PREV_TRACK,
        Platform.Key.Plus => VIRTUAL_KEY.VK_ADD,
        Platform.Key.Minus => VIRTUAL_KEY.VK_SUBTRACT,
        Platform.Key.Period => VIRTUAL_KEY.VK_OEM_PERIOD,
        Platform.Key.Comma => VIRTUAL_KEY.VK_OEM_COMMA,
        Platform.Key.Slash => VIRTUAL_KEY.VK_OEM_2,
        Platform.Key.EqualSign => VIRTUAL_KEY.VK_OEM_PLUS,
        Platform.Key.PrintScreen => VIRTUAL_KEY.VK_SNAPSHOT,
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, null),
    };
}

/// <summary>
/// Input events stamped with <see cref="OwnInput.Marker"/>, and the left click that replaces
/// FlaUI's Mouse.Click (which, like FlaUI's Keyboard, cannot carry the marker).
/// </summary>
internal static class MarkedInput
{
    private static readonly object ClickGate = new();
    private static long lastClickTimestamp;
    private static System.Drawing.Point lastClickAt = new(int.MinValue, int.MinValue);

    public static INPUT Key(VIRTUAL_KEY key, KEYBD_EVENT_FLAGS flags) => new()
    {
        type = INPUT_TYPE.INPUT_KEYBOARD,
        Anonymous = new INPUT._Anonymous_e__Union { ki = new KEYBDINPUT { wVk = key, wScan = ScanOf(key), dwFlags = flags, dwExtraInfo = OwnInput.Marker } },
    };

    /// <summary>
    /// Letters, digits, the signs beside them, Ctrl and Shift carry their scan code, as a real key press does: Chromium apps read
    /// the key from it, and without one VS Code's terminal does not see Ctrl+V as paste (20 Dec 2026, from Hex).
    /// </summary>
    private static ushort ScanOf(VIRTUAL_KEY key) =>
        key is VIRTUAL_KEY.VK_CONTROL or VIRTUAL_KEY.VK_SHIFT or VIRTUAL_KEY.VK_OEM_PERIOD or VIRTUAL_KEY.VK_OEM_COMMA or VIRTUAL_KEY.VK_OEM_2 or VIRTUAL_KEY.VK_OEM_PLUS || (ushort)key is (>= '0' and <= '9') or (>= 'A' and <= 'Z')
            ? (ushort)PInvoke.MapVirtualKey((uint)key, MAP_VIRTUAL_KEY_TYPE.MAPVK_VK_TO_VSC)
            : (ushort)0;

    public static INPUT Unicode(char character, KEYBD_EVENT_FLAGS flags) => new()
    {
        type = INPUT_TYPE.INPUT_KEYBOARD,
        Anonymous = new INPUT._Anonymous_e__Union { ki = new KEYBDINPUT { wVk = 0, wScan = character, dwFlags = flags, dwExtraInfo = OwnInput.Marker } },
    };

    /// <summary>A relative mouse move of zero: input that lifts the foreground lock and moves nothing.</summary>
    public static INPUT Move() => Button(MOUSE_EVENT_FLAGS.MOUSEEVENTF_MOVE);

    private static INPUT Button(MOUSE_EVENT_FLAGS flags) => new()
    {
        type = INPUT_TYPE.INPUT_MOUSE,
        Anonymous = new INPUT._Anonymous_e__Union { mi = new MOUSEINPUT { dwFlags = flags, dwExtraInfo = OwnInput.Marker } },
    };

    /// <summary>Vision lane: a marked mouse event (a button, or the wheel with <paramref name="data"/>).</summary>
    public static INPUT Mouse(MOUSE_EVENT_FLAGS flags, int data = 0) => new()
    {
        type = INPUT_TYPE.INPUT_MOUSE,
        Anonymous = new INPUT._Anonymous_e__Union { mi = new MOUSEINPUT { dwFlags = flags, mouseData = unchecked((uint)data), dwExtraInfo = OwnInput.Marker } },
    };

    /// <summary>The logical button's down flag (left and right swap with the system setting, as LeftClick does).</summary>
    public static MOUSE_EVENT_FLAGS DownFlag(string button) => (button, FlaUI.Core.Input.Mouse.AreButtonsSwapped) switch
    {
        ("right", false) or ("left", true) => MOUSE_EVENT_FLAGS.MOUSEEVENTF_RIGHTDOWN,
        ("middle", _) => MOUSE_EVENT_FLAGS.MOUSEEVENTF_MIDDLEDOWN,
        _ => MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTDOWN,
    };

    public static MOUSE_EVENT_FLAGS UpFlag(string button) => (button, FlaUI.Core.Input.Mouse.AreButtonsSwapped) switch
    {
        ("right", false) or ("left", true) => MOUSE_EVENT_FLAGS.MOUSEEVENTF_RIGHTUP,
        ("middle", _) => MOUSE_EVENT_FLAGS.MOUSEEVENTF_MIDDLEUP,
        _ => MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTUP,
    };

    /// <summary>The keys a real keyboard sends with the extended-key flag (navigation block, right-hand modifiers, Windows keys, ...).</summary>
    public static bool IsExtended(VIRTUAL_KEY key) => key is VIRTUAL_KEY.VK_INSERT or VIRTUAL_KEY.VK_DELETE
        or VIRTUAL_KEY.VK_HOME or VIRTUAL_KEY.VK_END or VIRTUAL_KEY.VK_PRIOR or VIRTUAL_KEY.VK_NEXT
        or VIRTUAL_KEY.VK_LEFT or VIRTUAL_KEY.VK_UP or VIRTUAL_KEY.VK_RIGHT or VIRTUAL_KEY.VK_DOWN
        or VIRTUAL_KEY.VK_SNAPSHOT or VIRTUAL_KEY.VK_NUMLOCK or VIRTUAL_KEY.VK_RCONTROL or VIRTUAL_KEY.VK_RMENU
        or VIRTUAL_KEY.VK_LWIN or VIRTUAL_KEY.VK_RWIN or VIRTUAL_KEY.VK_APPS or VIRTUAL_KEY.VK_DIVIDE;

    /// <summary>
    /// A left click at a screen point, as FlaUI's Mouse.Click(Point) did: the cursor is placed with
    /// SetCursorPos (FlaUI's Mouse.Position, which retries once across monitors of different DPI),
    /// the logical left button is sent (the physical right one when the buttons are swapped), and a
    /// second click on the same spot within the double-click time waits it out, so two clicks are
    /// never read as a double click.
    /// </summary>
    public static void LeftClick(System.Drawing.Point at)
    {
        lock (ClickGate)
        {
            FlaUI.Core.Input.Mouse.Position = at;
            var doubleClickTime = TimeSpan.FromMilliseconds(FlaUI.Core.WindowsAPI.User32.GetDoubleClickTime());
            var sinceLast = Stopwatch.GetElapsedTime(lastClickTimestamp);
            if (at == lastClickAt && sinceLast < doubleClickTime)
            {
                Thread.Sleep(doubleClickTime - sinceLast + TimeSpan.FromMilliseconds(20));
            }
            var swapped = FlaUI.Core.Input.Mouse.AreButtonsSwapped;
            Span<INPUT> inputs =
            [
                Button(swapped ? MOUSE_EVENT_FLAGS.MOUSEEVENTF_RIGHTDOWN : MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTDOWN),
                Button(swapped ? MOUSE_EVENT_FLAGS.MOUSEEVENTF_RIGHTUP : MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTUP),
            ];
            var sent = PInvoke.SendInput(inputs, Marshal.SizeOf<INPUT>());
            lastClickTimestamp = Stopwatch.GetTimestamp();
            lastClickAt = at;
            if (sent != inputs.Length)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }
    }
}

/// <summary>Clicks by position for text OCR read (screen perception, Week 2, 16 Dec 2026).</summary>
internal sealed class Win32Pointer : IPointer
{
    public nint WindowAt(int x, int y) => RootAt(x, y);

    /// <summary>For a click at a control's own point: <see cref="LetThrough(nint)"/> when this app's own bar is over it.</summary>
    public static IDisposable? LetOwnThrough(int x, int y) => RootAt(x, y) is var top and not 0 ? PassOver(top) : null;

    private static unsafe nint RootAt(int x, int y)
    {
        var at = PInvoke.WindowFromPoint(new System.Drawing.Point(x, y));
        if (at.IsNull) return 0;
        var root = PInvoke.GetAncestor(at, GET_ANCESTOR_FLAGS.GA_ROOT);
        return root.IsNull ? (nint)at.Value : (nint)root.Value;
    }

    public bool Click(int x, int y)
    {
        try
        {
            MarkedInput.LeftClick(new System.Drawing.Point(x, y));
            return true;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// The bar is a layered window, and Windows' hit test passes those by while they have WS_EX_TRANSPARENT. Nothing else
    /// about it changes: it stays where it is and goes on drawing.
    /// </summary>
    public IDisposable? LetThrough(nint window) => PassOver(window);

    private static PassedThrough? PassOver(nint window)
    {
        if (GetWindowThreadProcessId(window, out var process) == 0 || process != Environment.ProcessId) return null;
        var style = GetWindowLong(window, GwlExStyle);
        if ((style & WsExLayered) == 0 || (style & WsExTransparent) != 0) return null;
        _ = SetWindowLong(window, GwlExStyle, style | WsExTransparent);
        return new PassedThrough(window);
    }

    private sealed class PassedThrough(nint window) : IDisposable
    {
        public void Dispose() => _ = SetWindowLong(window, GwlExStyle, GetWindowLong(window, GwlExStyle) & ~WsExTransparent);
    }

    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExLayered = 0x00080000;

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out int process);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(nint window, int index, int value);

    /// <summary>DWM's extended frame bounds (no invisible borders), clipped to the monitor the window is mostly on.</summary>
    public unsafe IReadOnlyList<int>? VisibleRect(nint window)
    {
        RECT frame;
        var hr = PInvoke.DwmGetWindowAttribute(new HWND((void*)window), DWMWINDOWATTRIBUTE.DWMWA_EXTENDED_FRAME_BOUNDS, &frame, (uint)sizeof(RECT));
        int[] rect = hr.Succeeded ? [frame.left, frame.top, frame.right - frame.left, frame.bottom - frame.top] : WindowRect(window) is { } r ? [.. r] : [];
        if (!ScreenRect.IsUsable(rect)) return null;
        var monitors = Displays.All();
        var index = ScreenRect.MonitorOf(rect, monitors);
        if (index < 0) return rect;
        var m = monitors[index].Bounds;
        var x0 = Math.Max(rect[0], m[0]);
        var y0 = Math.Max(rect[1], m[1]);
        var x1 = Math.Min(rect[0] + rect[2], m[0] + m[2]);
        var y1 = Math.Min(rect[1] + rect[3], m[1] + m[3]);
        return x1 > x0 && y1 > y0 ? [x0, y0, x1 - x0, y1 - y0] : rect;
    }

    public unsafe IReadOnlyList<int>? WindowRect(nint window) =>
        PInvoke.GetWindowRect(new HWND((void*)window), out var r) ? [r.left, r.top, r.right - r.left, r.bottom - r.top] : null;

    // Vision lane (18 Dec 2026): every event carries OwnInput.Marker, as Block 10's keys do.

    public bool Click(int x, int y, string button, int clicks)
    {
        if (button == "left" && clicks == 1) return Click(x, y);
        return Send(x, y, () =>
        {
            var events = new List<INPUT>();
            for (var i = 0; i < clicks; i++)
            {
                events.Add(MarkedInput.Mouse(MarkedInput.DownFlag(button)));
                events.Add(MarkedInput.Mouse(MarkedInput.UpFlag(button)));
            }
            return events;
        });
    }

    public bool Wheel(int x, int y, int notches) =>
        Send(x, y, () => [MarkedInput.Mouse(MOUSE_EVENT_FLAGS.MOUSEEVENTF_WHEEL, notches * 120)]);

    public bool Turn(int x, int y, int notches)
    {
        var before = FlaUI.Core.Input.Mouse.Position;
        var sent = Send(x, y, () => [.. Enumerable.Repeat(MarkedInput.Mouse(MOUSE_EVENT_FLAGS.MOUSEEVENTF_WHEEL, Math.Sign(notches) * 120), Math.Abs(notches))]);
        // Windows looks what is under the pointer when it hands the wheel on, not when it is sent.
        Thread.Sleep(60);
        FlaUI.Core.Input.Mouse.Position = before;
        return sent;
    }

    public bool CtrlWheel(int x, int y, int notches) =>
        Send(x, y, () => [MarkedInput.Key(VIRTUAL_KEY.VK_CONTROL, 0), MarkedInput.Mouse(MOUSE_EVENT_FLAGS.MOUSEEVENTF_WHEEL, notches * 120),
            MarkedInput.Key(VIRTUAL_KEY.VK_CONTROL, KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP)]);

    public bool Down(int x, int y, string button) => Send(x, y, () => [MarkedInput.Mouse(MarkedInput.DownFlag(button))]);

    public bool MoveTo(int x, int y) => Send(x, y, () => [MarkedInput.Move()]);

    public bool Up(int x, int y, string button) => Send(x, y, () => [MarkedInput.Mouse(MarkedInput.UpFlag(button))]);

    /// <summary>Places the cursor (SetCursorPos, physical pixels: the process is per-monitor DPI aware), then sends the events.</summary>
    private static bool Send(int x, int y, Func<List<INPUT>> events)
    {
        try
        {
            FlaUI.Core.Input.Mouse.Position = new System.Drawing.Point(x, y);
            var list = events();
            Span<INPUT> inputs = [.. list];
            return PInvoke.SendInput(inputs, Marshal.SizeOf<INPUT>()) == inputs.Length;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }
}

/// <summary>Starts apps with the shell. The returned Process is not used: Notepad, Edge and Explorer hand off to another process.</summary>
internal sealed class ShellAppLauncher : IAppLauncher
{
    public void Start(string fileOrUri, string arguments)
    {
        using var _ = Process.Start(new ProcessStartInfo(fileOrUri, arguments) { UseShellExecute = true });
    }
}
