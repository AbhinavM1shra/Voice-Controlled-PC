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

    /// <summary>Null: no Window pattern.</summary>
    WindowVisual? WindowState { get; }
    void SetWindowState(WindowVisual state);
    void CloseWindow();

    /// <summary>Direct children of control type Window: dialogs shown inside this window.</summary>
    int ChildWindowCount();
}

/// <param name="AutomationId">Null or empty: any.</param>
/// <param name="ControlType">Null or empty: any. A UI Automation control type name.</param>
public sealed record ElementQuery(string? AutomationId, string? Name, string? ControlType);

/// <summary>Finding elements.</summary>
public interface IUiTree
{
    IUiElement? FromHandle(nint window);
    IUiElement? FocusedElement();
    /// <summary>The first matching descendant, preferring one that is on screen.</summary>
    IUiElement? FindFirst(IUiElement root, ElementQuery query);
    /// <summary>The first descendant that can scroll vertically.</summary>
    IUiElement? FindFirstScrollable(IUiElement root);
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
    void Restore(nint window);
    void Minimize(nint window);
    /// <summary>Alt tap, SetForegroundWindow, then checks GetForegroundWindow.</summary>
    bool BringToFront(nint window);
    void PostClose(nint window);
    uint ClipboardSequence();
}

public enum Key { Ctrl, Shift, Alt, Tab, Enter, Left, A, C, V, Z, Backspace }

/// <summary>Synthetic keyboard input.</summary>
public interface IInput
{
    /// <summary>Modifiers physically down right now: any of "shift", "ctrl", "alt", "win".</summary>
    IReadOnlyList<string> HeldModifiers();
    /// <summary>Presses the keys together, releases them in reverse order.</summary>
    void Press(params Key[] chord);
    /// <summary>Types the text one character at a time (see <see cref="ActTimings.KeyGap"/>); stops when cancelled.</summary>
    void Type(string text, CancellationToken cancel);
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

/// <summary>Everything a handler may touch.</summary>
public sealed record ActPlatform(IUiTree Tree, IWindowManager Windows, IInput Input, IAppLauncher Launcher, ActTimings Timings)
{
    /// <summary>The foreground window as an element, or null.</summary>
    public IUiElement? ForegroundWindow()
    {
        var handle = Windows.Foreground();
        return handle == 0 ? null : Tree.FromHandle(handle);
    }
}
