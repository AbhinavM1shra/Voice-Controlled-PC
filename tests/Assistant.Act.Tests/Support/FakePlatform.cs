using Assistant.Act.Execution;
using Assistant.Act.Platform;
using Assistant.Contracts;

namespace Assistant.Act.Tests.Support;

/// <summary>A UI element the test controls. Default behaviour mimics a well-behaved app.</summary>
public sealed class FakeUiElement : IUiElement
{
    public string Name { get; set; } = "";
    public string AutomationId { get; set; } = "";
    public string ControlType { get; set; } = "Button";
    public bool IsEnabled { get; set; } = true;
    public bool IsPassword { get; set; }
    public int ProcessId { get; set; } = 100;
    public nint WindowHandle { get; set; }
    /// <summary>What it does with keys; null: it holds no text, or doesn't say.</summary>
    public FakeEditor? Editor { get; set; }
    public CaretPlace? ReadCursor() => Editor?.Place;
    public BeforeCursor SelectBeforeCursor(string text) => Editor?.Select(text) ?? BeforeCursor.CantRead;
    /// <summary>[x, y, width, height]; null: it is not to be seen.</summary>
    public int[]? Place { get; set; }
    IReadOnlyList<int>? IUiElement.Rect => Place;
    public IUiElement? Parent { get; set; }
    public List<string> Calls { get; } = [];

    public bool SameAs(IUiElement other) => ReferenceEquals(this, other);

    public ToggleValue? ToggleState { get; set; }
    /// <summary>Replaces the default (flip between on and off).</summary>
    public Action? OnToggle { get; set; }

    public void Toggle()
    {
        Calls.Add("Toggle");
        if (OnToggle is not null) OnToggle();
        else ToggleState = ToggleState == ToggleValue.On ? ToggleValue.Off : ToggleValue.On;
    }

    public bool CanInvoke { get; set; }
    public InvokeOutcome InvokeResult { get; set; } = InvokeOutcome.Completed;
    public Action? OnInvoke { get; set; }

    public InvokeOutcome Invoke(TimeSpan wait)
    {
        Calls.Add("Invoke");
        OnInvoke?.Invoke();
        return InvokeResult;
    }

    public bool CanSelect { get; set; }
    public Action? OnSelect { get; set; }

    public void Select()
    {
        Calls.Add("Select");
        OnSelect?.Invoke();
    }

    // Phase 3: Value, RangeValue and ScrollItem patterns.
    public string? TextValue { get; set; }
    public bool ValueSticks { get; set; } = true;
    string? IUiElement.Value => TextValue;

    public bool TrySetValue(string text)
    {
        Calls.Add("SetValue");
        if (TextValue is null) return false;
        if (ValueSticks) TextValue = text;
        return true;
    }

    public (double Value, double Min, double Max)? RangeState { get; set; }
    (double Value, double Min, double Max)? IUiElement.Range => RangeState;

    public bool TrySetRange(double value)
    {
        Calls.Add($"SetRange {value}");
        if (RangeState is not { } r) return false;
        if (ValueSticks) RangeState = (Math.Clamp(value, r.Min, r.Max), r.Min, r.Max);
        return true;
    }

    public bool CanScrollIntoView { get; set; }

    public bool TryScrollIntoView()
    {
        Calls.Add("ScrollIntoView");
        return CanScrollIntoView;
    }

    public bool Clickable { get; set; }
    public Action? OnClick { get; set; }

    public bool TryClick()
    {
        Calls.Add("Click");
        if (Clickable) OnClick?.Invoke();
        return Clickable;
    }

    public ExpandValue? ExpandState { get; set; }
    public bool ExpandCollapseWorks { get; set; } = true;

    public void Expand()
    {
        Calls.Add("Expand");
        if (ExpandCollapseWorks) ExpandState = ExpandValue.Expanded;
    }

    public void Collapse()
    {
        Calls.Add("Collapse");
        if (ExpandCollapseWorks) ExpandState = ExpandValue.Collapsed;
    }

    public Action? OnFocus { get; set; }

    public void SetFocus()
    {
        Calls.Add("SetFocus");
        OnFocus?.Invoke();
    }

    public double? VerticalScrollPercent { get; set; }
    public double ScrollStep { get; set; } = 10;

    public void ScrollVertical(bool down)
    {
        Calls.Add(down ? "ScrollDown" : "ScrollUp");
        if (VerticalScrollPercent is { } p) VerticalScrollPercent = Math.Clamp(p + (down ? ScrollStep : -ScrollStep), 0, 100);
    }

    /// <summary>How much of the content shows; null: it does not say, and only knows steps.</summary>
    public double? VerticalViewSize { get; set; }
    /// <summary>Scrolling to a place is taken but nothing moves.</summary>
    public bool IgnoresPlaces { get; set; }

    public bool TryScrollTo(double percent)
    {
        Calls.Add($"ScrollTo:{percent.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}");
        if (VerticalScrollPercent is null) return false;
        if (!IgnoresPlaces) VerticalScrollPercent = percent;
        return true;
    }

    public WindowVisual? WindowState { get; set; }
    /// <summary>Replaces the default (the state is set).</summary>
    public Action<WindowVisual>? OnSetWindowState { get; set; }

    public void SetWindowState(WindowVisual state)
    {
        Calls.Add($"SetWindowState:{state}");
        if (OnSetWindowState is not null) OnSetWindowState(state);
        else WindowState = state;
    }

    public Action? OnClose { get; set; }

    public void CloseWindow()
    {
        Calls.Add("CloseWindow");
        OnClose?.Invoke();
    }

    public int ChildWindows { get; set; }

    public int ChildWindowCount() => ChildWindows;
}

/// <summary>Window elements by handle, a focused element, and a flat list FindFirst searches.</summary>
public sealed class FakeUiTree : IUiTree
{
    public Dictionary<nint, FakeUiElement> Windows { get; } = [];
    public IUiElement? Focused { get; set; }
    public List<FakeUiElement> Descendants { get; } = [];
    public List<ElementQuery> Queries { get; } = [];

    public IUiElement? FromHandle(nint window) => Windows.GetValueOrDefault(window);

    /// <summary>So many times it can't say which box has the cursor.</summary>
    public int Unsure { get; set; }

    public IUiElement? FocusedElement() => Unsure > 0 && Unsure-- > 0 ? null : Focused;

    public IUiElement? FindFirst(IUiElement root, ElementQuery query)
    {
        lock (Queries) Queries.Add(query);
        lock (Descendants)
        {
            var found = Descendants.Where(e => Matches(e, query)).ToList();
            if (query.At is not { } at || found.Count < 2) return found.FirstOrDefault();
            return SameName.At([.. found.Select(e => e.Place)], at) is >= 0 and var there ? found[there] : null;
        }
    }

    public IUiElement? FindFirstScrollable(IUiElement root)
    {
        lock (Descendants) return Descendants.FirstOrDefault(e => e.VerticalScrollPercent is not null);
    }

    /// <summary>What lies at any point of the screen.</summary>
    public IUiElement? InTheMiddle { get; set; }
    public IUiElement? ElementAt(int x, int y) => InTheMiddle;

    private static bool Matches(FakeUiElement e, ElementQuery q) =>
        (string.IsNullOrEmpty(q.AutomationId) || e.AutomationId == q.AutomationId)
        && (string.IsNullOrEmpty(q.Name) || string.Equals(e.Name, q.Name, StringComparison.OrdinalIgnoreCase))
        && (string.IsNullOrEmpty(q.ControlType) || string.Equals(e.ControlType, q.ControlType, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Top-level windows and processes the test sets up.</summary>
public sealed class FakeWindowManager : IWindowManager
{
    public nint ForegroundHandle { get; set; }
    public Dictionary<nint, int> ProcessIds { get; } = [];
    public Dictionary<int, string> ProcessNames { get; } = [];
    public HashSet<int> Elevated { get; } = [];
    public bool SelfIsElevated { get; set; }
    public List<TopWindow> Windows { get; } = [];
    public HashSet<nint> Minimized { get; } = [];
    public bool BringToFrontWorks { get; set; } = true;
    public uint Clipboard { get; set; } = 7;
    public List<string> Calls { get; } = [];
    public Action<nint>? OnPostClose { get; set; }

    public nint Foreground() => ForegroundHandle;

    public int ProcessIdOf(nint window) => ProcessIds.GetValueOrDefault(window);

    public string ProcessName(int processId) => ProcessNames.GetValueOrDefault(processId, "");

    public bool IsElevated(int processId) => Elevated.Contains(processId);

    public IReadOnlyList<TopWindow> TopLevelWindows()
    {
        lock (Windows) return [.. Windows];
    }

    public bool Exists(nint window)
    {
        lock (Windows) return Windows.Any(w => w.Handle == window);
    }

    public bool IsMinimized(nint window) => Minimized.Contains(window);

    public void Restore(nint window)
    {
        Calls.Add($"Restore:{window}");
        Minimized.Remove(window);
        Maximized.Remove(window);
    }

    public void Minimize(nint window)
    {
        Calls.Add($"Minimize:{window}");
        Maximized.Remove(window);
        Minimized.Add(window);
    }

    public HashSet<nint> Maximized { get; } = [];

    public bool IsMaximized(nint window) => Maximized.Contains(window);

    public void Maximize(nint window)
    {
        Calls.Add($"Maximize:{window}");
        Minimized.Remove(window);
        Maximized.Add(window);
    }

    public bool BringToFront(nint window)
    {
        Calls.Add($"BringToFront:{window}");
        if (BringToFrontWorks) ForegroundHandle = window;
        return BringToFrontWorks;
    }

    public void PostClose(nint window)
    {
        Calls.Add($"PostClose:{window}");
        OnPostClose?.Invoke(window);
    }

    public uint ClipboardSequence() => Clipboard;

    /// <summary>Which windows of this process are the bar or an overlay; null: all of them, as in the voice console.</summary>
    public HashSet<nint>? Overlays { get; set; }

    public bool IsOverlay(nint window) => Overlays?.Contains(window) ?? ProcessIdOf(window) == Environment.ProcessId;

    public string FocusedClassName { get; set; } = "";

    public string ClassName(nint window)
    {
        lock (Windows) return Windows.FirstOrDefault(w => w.Handle == window)?.ClassName ?? "";
    }

    public string FocusedClass() => FocusedClassName;

    /// <summary>A dialog's main window, by handle.</summary>
    public Dictionary<nint, nint> Owners { get; } = [];

    public nint RootOwner(nint window) => Owners.GetValueOrDefault(window, window);

    /// <summary>Adds a top-level window and its process.</summary>
    public TopWindow Add(nint handle, int processId, string process, string title, string className = "")
    {
        var window = new TopWindow(handle, processId, process, title, className);
        lock (Windows) Windows.Add(window);
        ProcessIds[handle] = processId;
        ProcessNames[processId] = process;
        return window;
    }

    public void Remove(nint handle)
    {
        lock (Windows) Windows.RemoveAll(w => w.Handle == handle);
    }
}

/// <summary>Records keys and typing; the test sets which modifiers are held.</summary>
public sealed class FakeInput : IInput
{
    /// <summary>Called on every check; default: nothing held.</summary>
    public Func<IReadOnlyList<string>> Held { get; set; } = () => [];
    public List<string> Pressed { get; } = [];
    public List<string> Typed { get; } = [];
    public Action<Key[]>? OnPress { get; set; }

    /// <summary>The box that has the keyboard.</summary>
    public Func<FakeEditor?> Into { get; set; } = () => null;

    public IReadOnlyList<string> HeldModifiers() => Held();

    public void Press(params Key[] chord)
    {
        Pressed.Add(string.Join('+', chord));
        Into()?.Press(chord);
        OnPress?.Invoke(chord);
    }

    /// <summary>Runs while typing (after the text is recorded): a test can block it until cancelled.</summary>
    public Action<CancellationToken>? OnType { get; set; }

    public void Type(string text, CancellationToken cancel)
    {
        Typed.Add(text);
        Into()?.Type(text);
        OnType?.Invoke(cancel);
    }

    /// <summary>Letter by letter, as the real one does it.</summary>
    public bool ByLetters { get; set; }

    /// <summary>After so many letters of a text: something happens on the screen.</summary>
    public Action<int>? AfterLetter { get; set; }

    public int Type(string text, Func<int, AfterLook>? look, CancellationToken cancel)
    {
        if (!ByLetters)
        {
            Type(text, cancel);
            return text.Length;
        }
        Typed.Add(text);
        for (var i = 0; i < text.Length; i++)
        {
            Into()?.Send(text[i]);
            AfterLetter?.Invoke(i + 1);
            if (look is null || look(i + 1) is not (var then and not AfterLook.GoOn)) continue;
            if (then == AfterLook.Stop) return i + 1;
            look = null;
        }
        return text.Length;
    }

    /// <summary>Recorded as that many presses of the chord ("Shift+Left" x n), so Backspace counts stay per key.</summary>
    public int Repeat(int times, CancellationToken cancel, params Key[] chord)
    {
        var pressed = 0;
        for (; pressed < times && !cancel.IsCancellationRequested; pressed++) Press(chord);
        return pressed;
    }
}

public sealed class FakeLauncher : IAppLauncher
{
    /// <summary>What was started, with its arguments after a space ("winword.exe /w").</summary>
    public List<string> Started { get; } = [];
    public Action<string>? OnStart { get; set; }

    public void Start(string fileOrUri, string arguments)
    {
        Started.Add(arguments.Length == 0 ? fileOrUri : $"{fileOrUri} {arguments}");
        OnStart?.Invoke(fileOrUri);
    }
}

/// <summary>
/// All the fakes, set up as Outlook in front (window 1, process 100) with the Outlook snapshot
/// (id 900) current. Short timings so failure paths finish fast.
/// </summary>
public sealed class FakePlatform
{
    public static readonly ActTimings Fast = new()
    {
        Poll = TimeSpan.FromMilliseconds(5),
        ArriveWait = TimeSpan.FromMilliseconds(120),
        FindTimeout = TimeSpan.FromMilliseconds(60),
        KeysHeldWait = TimeSpan.FromMilliseconds(40),
        InvokeWait = TimeSpan.FromMilliseconds(30),
        ChangeWait = TimeSpan.FromMilliseconds(40),
        FieldWait = TimeSpan.FromMilliseconds(40),
        ClickThrough = TimeSpan.FromMilliseconds(5),
        CloseWait = TimeSpan.FromMilliseconds(80),
        OpenWait = TimeSpan.FromMilliseconds(150),
    };

    public FakePlatform()
    {
        Windows.Add(1, 100, "OUTLOOK", "Re: Quarterly review - Message", "rctrl_renwnd32");
        Windows.ForegroundHandle = 1;
        Window = new FakeUiElement
        {
            Name = "Re: Quarterly review - Message", ControlType = "Window", WindowHandle = 1, ProcessId = 100,
            WindowState = WindowVisual.Normal,
        };
        Tree.Windows[1] = Window;
        Body = new FakeUiElement { Name = "Message body", ControlType = "Document", AutomationId = "Body", Parent = Window, Editor = new FakeEditor() };
        Input.Into = () => (Tree.Focused as FakeUiElement)?.Editor;
        Tree.Focused = Body;
        Tree.Descendants.Add(Body);
    }

    public FakeUiTree Tree { get; } = new();
    public FakeWindowManager Windows { get; } = new();
    public FakeInput Input { get; } = new();
    public FakeLauncher Launcher { get; } = new();
    public ScreenSnapshot Screen { get; set; } = Screens.Outlook();

    /// <summary>The Outlook window element (handle 1).</summary>
    public FakeUiElement Window { get; }

    /// <summary>The focused message body.</summary>
    public FakeUiElement Body { get; }

    /// <summary>How words go in (20 Dec 2026); null: typed, as before.</summary>
    public TextInsertion? Insertion { get; set; }

    /// <summary>The small pictures of the window (23 Dec 2026); null: none are taken, as before.</summary>
    public ScreenWatch? Watch { get; set; }

    /// <summary>The mouse; null: there is none, as before.</summary>
    public IPointer? Pointer { get; set; }

    public ActPlatform Platform => new(Tree, Windows, Input, Launcher, Fast) { Insertion = Insertion, Watch = Watch, Pointer = Pointer };

    public ActContext Context(Intent intent) => new(intent, Screen, TimeProvider.System);

    /// <summary>Adds a control to the Outlook window.</summary>
    public FakeUiElement AddControl(string name, string type = "Button", string automationId = "", int[]? rect = null)
    {
        var control = new FakeUiElement { Name = name, ControlType = type, AutomationId = automationId, Parent = Window, Place = rect };
        lock (Tree.Descendants) Tree.Descendants.Add(control);
        return control;
    }

    /// <summary>Some other app in front (focus has moved since the snapshot).</summary>
    public void FocusOtherApp(string process = "WINWORD", int processId = 200, nint handle = 2)
    {
        Windows.Add(handle, processId, process, "Report.docx - Word", "OpusApp");
        Windows.ForegroundHandle = handle;
    }
}
