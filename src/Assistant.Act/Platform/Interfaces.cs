namespace Assistant.Act.Platform;

// The only way handlers reach Windows. Real implementations live in Platform/Windows; tests use
// fakes. Calls may throw ActException (target_gone, app_not_responding).

public enum ToggleValue { Off, On, Indeterminate }

public enum ExpandValue { Collapsed, Expanded, PartiallyExpanded, LeafNode }

public enum WindowVisual { Normal, Maximized, Minimized }

/// <summary>How an Invoke call ended.</summary>
public enum InvokeOutcome
{
    Completed,
    /// <summary>Still running after the wait: usually a modal dialog it opened. Counts as invoked.</summary>
    StillRunning,
}

/// <summary>One UI Automation element.</summary>
public interface IUiElement
{
    string Name { get; }
    string AutomationId { get; }
    /// <summary>The UI Automation control type name, for example "Button" or "Window".</summary>
    string ControlType { get; }
    bool IsEnabled { get; }
    bool IsPassword { get; }
    int ProcessId { get; }
    /// <summary>Its native window handle; 0 if it has none.</summary>
    nint WindowHandle { get; }
    /// <summary>23 Dec 2026: [x, y, width, height] in screen pixels now; null when not known.</summary>
    IReadOnlyList<int>? Rect => null;
    IUiElement? Parent { get; }
    bool SameAs(IUiElement other);

    /// <summary>Null: no Toggle pattern.</summary>
    ToggleValue? ToggleState { get; }
    void Toggle();

    bool CanInvoke { get; }
    InvokeOutcome Invoke(TimeSpan wait);

    /// <summary>Has the SelectionItem pattern.</summary>
    bool CanSelect { get; }
    void Select();

    /// <summary>Clicks its clickable point with the mouse. False: it has none (off screen).</summary>
    bool TryClick();

    /// <summary>Null: no ExpandCollapse pattern.</summary>
    ExpandValue? ExpandState { get; }
    void Expand();
    void Collapse();

    void SetFocus();

    /// <summary>0-100. Null: no Scroll pattern, or it cannot scroll vertically.</summary>
    double? VerticalScrollPercent { get; }
    /// <summary>One small step (a line): down = SmallIncrement, up = SmallDecrement.</summary>
    void ScrollVertical(bool down);
    /// <summary>29 Dec 2026: how much of the content shows, 0-100; null: not known.</summary>
    double? VerticalViewSize => null;
    /// <summary>29 Dec 2026: moves the content so that <see cref="VerticalScrollPercent"/> is this. False: it cannot.</summary>
    bool TryScrollTo(double percent) => false;

    /// <summary>Null: no Window pattern.</summary>
    WindowVisual? WindowState { get; }
    void SetWindowState(WindowVisual state);
    void CloseWindow();

    // ---- Phase 3 (10 Dec 2026): ui_set_value and ui_scroll_to. Defaults: not supported. ----

    /// <summary>The Value pattern's text, or null: no Value pattern.</summary>
    string? Value => null;
    /// <summary>20 Dec 2026: the text in it, at most this many characters (Text pattern, else the value); null: none.</summary>
    string? ReadText(int maxChars) => Value;
    /// <summary>Sets the Value pattern's text; false: no Value pattern, or it is read-only.</summary>
    bool TrySetValue(string text) => false;
    /// <summary>The RangeValue pattern's (value, minimum, maximum), or null.</summary>
    (double Value, double Min, double Max)? Range => null;
    /// <summary>Sets the RangeValue pattern's value; false: none, or read-only.</summary>
    bool TrySetRange(double value) => false;
    /// <summary>ScrollItem pattern: brings the control into view; false: no ScrollItem pattern.</summary>
    bool TryScrollIntoView() => false;
    /// <summary>SelectionItem pattern: whether it is selected, or null.</summary>
    bool? IsSelected => null;

    /// <summary>Direct children of control type Window: dialogs shown inside this window.</summary>
    int ChildWindowCount();
}

/// <param name="AutomationId">Null or empty: any.</param>
/// <param name="ControlType">Null or empty: any. A UI Automation control type name.</param>
public sealed record ElementQuery(string? AutomationId, string? Name, string? ControlType);

/// <summary>23 Dec 2026: one of the elements a query matched, with its name and place read in the same call.</summary>
/// <param name="Rect">[x, y, width, height] in screen pixels; null when not known.</param>
public sealed record FoundElement(IUiElement Element, string Name, IReadOnlyList<int>? Rect);

/// <summary>Finding elements.</summary>
public interface IUiTree
{
    IUiElement? FromHandle(nint window);
    IUiElement? FocusedElement();
    /// <summary>The first matching descendant, preferring one that is on screen.</summary>
    IUiElement? FindFirst(IUiElement root, ElementQuery query);
    /// <summary>
    /// 23 Dec 2026 (same-named controls): every matching descendant that is on screen, or every one when none is.
    /// Default: only the first.
    /// </summary>
    IReadOnlyList<FoundElement> FindAll(IUiElement root, ElementQuery query) =>
        FindFirst(root, query) is { } first ? [new FoundElement(first, first.Name, null)] : [];
    /// <summary>20 Dec 2026: the address of the page in a browser window (its document's value), or null.</summary>
    string? PageAddress(nint window) => null;
    /// <summary>The first descendant that can scroll vertically.</summary>
    IUiElement? FindFirstScrollable(IUiElement root);
    /// <summary>29 Dec 2026: the element at a point of the screen, or null.</summary>
    IUiElement? ElementAt(int x, int y) => null;
    /// <summary>29 Dec 2026: what scrolls vertically of the element itself and all that it lies in, the innermost first.</summary>
    IReadOnlyList<IUiElement> ScrollableAround(IUiElement element)
    {
        var found = new List<IUiElement>();
        var current = element;
        for (var depth = 0; current is not null && depth < 30; depth++, current = current.Parent)
        {
            if (current.VerticalScrollPercent is not null) found.Add(current);
        }
        return found;
    }
}

/// <summary>A visible, titled top-level window.</summary>
/// <param name="ProcessName">Without ".exe", for example "WINWORD".</param>
public sealed record TopWindow(nint Handle, int ProcessId, string ProcessName, string Title, string ClassName);

/// <summary>Top-level windows and processes (Win32).</summary>
public interface IWindowManager
{
    nint Foreground();
    int ProcessIdOf(nint window);
    /// <summary>Without ".exe"; "" if unknown.</summary>
    string ProcessName(int processId);
    /// <summary>Runs as administrator. If its token cannot be read, true.</summary>
    bool IsElevated(int processId);
    bool SelfIsElevated { get; }
    /// <summary>Visible, titled, not cloaked; front to back.</summary>
    IReadOnlyList<TopWindow> TopLevelWindows();
    bool Exists(nint window);
    bool IsMinimized(nint window);
    /// <summary>Maximised (IsZoomed). Added 2026-12-09 (review issue 5).</summary>
    bool IsMaximized(nint window);
    /// <summary>Normal size, from minimised or maximised (SW_RESTORE).</summary>
    void Restore(nint window);
    void Minimize(nint window);
    /// <summary>SW_MAXIMIZE. Added 2026-12-09 (review issue 5).</summary>
    void Maximize(nint window);
    /// <summary>SetForegroundWindow after input that lifts the foreground lock (a zero mouse move, else an Alt tap), then checks GetForegroundWindow; true at once when it is already in front.</summary>
    bool BringToFront(nint window);
    void PostClose(nint window);
    uint ClipboardSequence();

    // 20 Dec 2026 (dictation targets). Defaults: not known.
    /// <summary>The window's class ("Progman": the desktop), or "".</summary>
    string ClassName(nint window) => "";
    /// <summary>The class of the control with the keyboard in the window in front, or "".</summary>
    string FocusedClass() => "";
    /// <summary>The window at the top of its chain of owners: a dialog's main window, or the window itself.</summary>
    nint RootOwner(nint window) => window;
}

public enum Key
{
    Ctrl, Shift, Alt, Tab, Enter, Left, A, C, V, Z, Backspace, Right, Home, End, Delete, B, I, U, N, D1, D2, D3,
    // press_keys (2026-12-09, review issue 5): the rest of the keys a person can name.
    Win, Escape, Space, Insert, PageUp, PageDown, Up, Down,
    D, E, F, G, H, J, K, L, M, O, P, Q, R, S, T, W, X, Y,
    D0, D4, D5, D6, D7, D8, D9,
    F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12,
    // 10 Dec 2026 (field run 14:12: "increase the volume", "turn on caps lock"): system keys.
    CapsLock, VolumeUp, VolumeDown, VolumeMute, MediaPlayPause, MediaNext, MediaPrevious,
    // No key on Windows: the built-in screen's brightness through WMI, 10% a press (Win32Input).
    BrightnessUp, BrightnessDown,
    // 29 Dec 2026 ("zoom in"): those of the number pad.
    Plus, Minus,
    // Shift and these two change how fast YouTube plays, Ctrl and the slash comments code out. Where they lie on an English keyboard.
    Period, Comma, Slash,
    // The key of "=" and "+" beside the digits: Excel's Alt and "=" adds up.
    EqualSign,

    /// <summary>With the Windows key, a picture of the whole screen.</summary>
    PrintScreen,
}

/// <summary>Synthetic keyboard input.</summary>
public interface IInput
{
    /// <summary>Modifiers physically down right now: any of "shift", "ctrl", "alt", "win".</summary>
    IReadOnlyList<string> HeldModifiers();
    /// <summary>Presses the keys together, releases them in reverse order.</summary>
    void Press(params Key[] chord);
    /// <summary>Types the text one character at a time (see <see cref="ActTimings.KeyGap"/>); stops when cancelled.</summary>
    void Type(string text, CancellationToken cancel);
    /// <summary>
    /// The last key of <paramref name="chord"/> pressed <paramref name="times"/> times while the
    /// others stay held ("Shift+Left" x 12 selects 12 characters), at typing pace: one
    /// <see cref="ActTimings.KeyGap"/> per press. Stops when cancelled; returns how many went.
    /// </summary>
    int Repeat(int times, CancellationToken cancel, params Key[] chord);
}

/// <summary>Starts apps.</summary>
public interface IAppLauncher
{
    /// <summary>Shell-executes a file name or URI ("notepad.exe", "ms-settings:") with command-line arguments ("" for none).</summary>
    void Start(string fileOrUri, string arguments);
}

/// <summary>Waits and timeouts the handlers use.</summary>
public sealed record ActTimings
{
    public TimeSpan Poll { get; init; } = TimeSpan.FromMilliseconds(100);
    /// <summary>Finding a control by id or name gives up after this (target_gone).</summary>
    public TimeSpan FindTimeout { get; init; } = TimeSpan.FromMilliseconds(1500);
    /// <summary>Waits this long for held modifiers to be released (keys_held).</summary>
    public TimeSpan KeysHeldWait { get; init; } = TimeSpan.FromMilliseconds(300);
    /// <summary>InvokePattern.Invoke can block while a modal dialog is open; after this, it counts as invoked.</summary>
    public TimeSpan InvokeWait { get; init; } = TimeSpan.FromSeconds(1);
    /// <summary>How long to watch for a change after acting (state, focus, windows, clipboard).</summary>
    public TimeSpan ChangeWait { get; init; } = TimeSpan.FromMilliseconds(500);
    /// <summary>23 Dec 2026: how long the field a plan clicked has to take the cursor before the plan types into it, and a browser's address bar after Ctrl+T.</summary>
    public TimeSpan FieldWait { get; init; } = TimeSpan.FromMilliseconds(600);
    /// <summary>28 Dec 2026: how long the bar stays out of the way after a click through it.</summary>
    public TimeSpan ClickThrough { get; init; } = IPointer.TakenWithin;
    /// <summary>close_window: how long the window has to disappear.</summary>
    public TimeSpan CloseWait { get; init; } = TimeSpan.FromMilliseconds(1500);
    /// <summary>open_app: how long the new window has to appear.</summary>
    public TimeSpan OpenWait { get; init; } = TimeSpan.FromSeconds(8);
    /// <summary>
    /// Pause after each typed character and each key of a shortcut. Windows 11 Notepad reads
    /// injected keys late: at 15 ms a character it sometimes typed the wrong one (a later
    /// character, or a capital lost its Shift); at 20 ms it was right every time. 100 characters
    /// take about 3 s.
    /// </summary>
    public TimeSpan KeyGap { get; init; } = TimeSpan.FromMilliseconds(25);
}

/// <summary>
/// A numbers overlay for "show numbers" / "click 5" (2026-12-09, review issue 5). Not built yet.
/// The numbering is fixed by Part 2, not by the overlay: number N is the snapshot's control
/// "cN" (screen.controls[N-1]), so the overlay must draw N at that control's rect, and redraw
/// from each new snapshot while it is shown, or "click 5" and the 5 on screen disagree.
/// </summary>
public interface INumberOverlay
{
    /// <summary>Draw each number at its rect ([x, y, width, height], screen pixels), replacing any shown.</summary>
    void Show(IReadOnlyList<(int Number, IReadOnlyList<int> Rect)> numbers);

    void Hide();

    bool IsShown { get; }

    /// <summary>
    /// Week 2 ("which one?", 16 Dec 2026): draw <paramref name="numbers"/> and remember that only
    /// <paramref name="subset"/> is meant to be shown (null: all of them), so a redraw after a new
    /// read keeps to it. <see cref="Show(IReadOnlyList{ValueTuple{int, IReadOnlyList{int}}})"/> and
    /// <see cref="Hide"/> forget the subset.
    /// </summary>
    void Show(IReadOnlyList<(int Number, IReadOnlyList<int> Rect)> numbers, IReadOnlyCollection<int>? subset) => Show(numbers);

    /// <summary>The numbers a "which one?" question showed, or null when all are shown (or none).</summary>
    IReadOnlyCollection<int>? Subset => null;

    /// <summary>
    /// Week 3: draws the mouse grid, each cell's outline with its number in the middle, replacing
    /// what is shown. <see cref="Show(IReadOnlyList{ValueTuple{int, IReadOnlyList{int}}})"/> and
    /// <see cref="Hide"/> end grid mode.
    /// </summary>
    void ShowGrid(IReadOnlyList<(int Number, IReadOnlyList<int> Rect)> cells) => Show(cells);

    /// <summary>The overlay shows the mouse grid (not control numbers).</summary>
    bool GridShown => false;
}

/// <summary>
/// Clicks at a point on the screen (screen perception, Week 2): for text OCR read, which has no
/// UI Automation element. Physical pixels (the process is per-monitor DPI aware).
/// </summary>
public interface IPointer
{
    /// <summary>The top-level window under the point (0 for none), not counting click-through windows such as the numbers.</summary>
    nint WindowAt(int x, int y);

    /// <summary>Moves the pointer there and clicks the left button. False when Windows refused the input.</summary>
    bool Click(int x, int y);

    /// <summary>29 Dec 2026: turns the wheel over that point, that many notches down (below 0: up), and puts the pointer back. False: it cannot.</summary>
    bool Wheel(int x, int y, int notches) => false;

    /// <summary>
    /// 28 Dec 2026: clicks pass through this window, as they do through the numbers, until the result is disposed. Null: it
    /// is not this process's own, or it cannot be passed through.
    /// </summary>
    IDisposable? LetThrough(nint window) => null;

    /// <summary>How long a window has to stay out of the way of a click: Windows looks what is under the pointer only when the app takes the click from its queue.</summary>
    static readonly TimeSpan TakenWithin = TimeSpan.FromMilliseconds(200);

    /// <summary>The window's rect [x, y, width, height] as GetWindowRect gives it (as UI Automation reports a window), or null.</summary>
    IReadOnlyList<int>? WindowRect(nint window);

    /// <summary>Week 3: the part of the window that can be seen (its frame without the invisible resize borders, inside its monitor), or null.</summary>
    IReadOnlyList<int>? VisibleRect(nint window) => WindowRect(window);
}

/// <summary>Everything a handler may touch.</summary>
public sealed record ActPlatform(IUiTree Tree, IWindowManager Windows, IInput Input, IAppLauncher Launcher, ActTimings Timings)
{
    /// <summary>The numbers overlay (Block 12's "number + grid overlays"); null until one is built: show_numbers is then not_supported.</summary>
    public INumberOverlay? Overlay { get; init; }

    /// <summary>Clicks by position (Week 2); null: text OCR read cannot be clicked (not_supported).</summary>
    public IPointer? Pointer { get; init; }

    /// <summary>The mouse grid's state (Week 3); null: "show grid" is not_supported.</summary>
    public MouseGrid? Grid { get; init; }

    /// <summary>
    /// Phase 1 of "Reliable planning with Qwen3.5-4B" (17 Dec 2026; understand.yaml act.check_keys,
    /// off by default): press_keys reads the window in front, its title, the window count, the
    /// focused control and its value, and the clipboard before and after; a change marks it checked.
    /// </summary>
    public bool CheckKeys { get; init; }

    /// <summary>
    /// 23 Dec 2026 (understand.yaml act.same_named): of several controls with the target's name, the one where the
    /// target was seen is used. False: the first one in the window, as before.
    /// </summary>
    public bool SameNamed { get; init; } = true;

    /// <summary>
    /// 23 Dec 2026 (understand.yaml act.check_picture): a small picture of the window in front, taken before a click
    /// and compared after it. Null: clicks are checked by window and focus only.
    /// </summary>
    public ScreenWatch? Watch { get; init; }

    /// <summary>How words go in (20 Dec 2026, understand.yaml dictation); null: key by key into whatever is in front.</summary>
    public TextInsertion? Insertion { get; init; }

    /// <summary>The foreground window as an element, or null.</summary>
    public IUiElement? ForegroundWindow()
    {
        var handle = Windows.Foreground();
        return handle == 0 ? null : Tree.FromHandle(handle);
    }
}
