using Assistant.Act.Capabilities;
using Assistant.Act.Execution;
using Assistant.Contracts;

namespace Assistant.Act.Platform;

/// <summary>
/// For tests that really click and type (24 Dec 2026): it lets them happen in the windows of one program and nowhere else. Everything that a handler
/// can do to Windows goes through <see cref="ActPlatform"/>, and <see cref="Around(ActPlatform)"/> puts this in front of each of those doors.
/// It looks again before every key and every click. When any other window is in front then, nothing is sent, and nothing is ever again: it is
/// <see cref="Broken"/> until the program ends. What reaches beyond a window (starting, closing and arranging apps, the Windows key, Alt, volume, brightness)
/// is refused always, whatever is in front.
/// </summary>
/// <param name="program">The name of its process, without ".exe".</param>
/// <param name="windows">Windows as it is, not what <see cref="Around(ActPlatform)"/> makes of it.</param>
public sealed class Fence(string program, IWindowManager windows)
{
    private readonly Lock _gate = new();
    private volatile string? _broken;
    private int _sent;

    /// <summary>The error of an action that was refused.</summary>
    public const string Error = "outside_the_fence";

    public string Program { get; } = program is { Length: > 0 } ? program : throw new ArgumentException("It needs the name of a program.", nameof(program));

    /// <summary>Why nothing is done any more; null: it is as it should be.</summary>
    public string? Broken => _broken;

    /// <summary>It has just broken: the run has to stop. Raised once, on the thread that wanted to act.</summary>
    public event Action<string>? Broke;

    /// <summary>How many keys, clicks and other acts were let through.</summary>
    public int Sent => Volatile.Read(ref _sent);

    /// <summary>The window belongs to the program.</summary>
    public bool IsInside(nint window) => window != 0 && IsProgram(windows.ProcessIdOf(window));

    private bool IsProgram(int process) => process > 0 && windows.ProcessName(process).Equals(Program, StringComparison.OrdinalIgnoreCase);

    /// <summary>Nothing may happen any more, such as when a person uses the mouse or the keyboard.</summary>
    public void Break(string why)
    {
        lock (_gate)
        {
            if (_broken is not null) return;
            _broken = why;
        }
        Broke?.Invoke(why);
    }

    /// <summary>Why nothing can be done now; null: it can. When another window is in front the fence breaks.</summary>
    public string? WhyNot()
    {
        if (_broken is { } why) return why;
        var front = windows.Foreground();
        if (IsInside(front)) return null;
        Break(front == 0 ? "no window is in front" : $"another program is in front: {windows.ProcessName(windows.ProcessIdOf(front))}");
        return _broken;
    }

    /// <summary>Right before something is sent to the window in front.</summary>
    internal void Pass()
    {
        if (WhyNot() is { } why) throw Refused(why);
        Interlocked.Increment(ref _sent);
    }

    /// <summary>The same, for what is done to one control or window.</summary>
    internal void Pass(int process)
    {
        if (!IsProgram(process)) throw Refused("it belongs to another program");
        Pass();
    }

    /// <summary>The same, for what is done at a place on the screen.</summary>
    internal bool Passes(nint windowThere)
    {
        if (!IsInside(windowThere) || WhyNot() is not null) return false;
        Interlocked.Increment(ref _sent);
        return true;
    }

    internal static ActException Refused(string why) => new(ActionStatus.Failed, Error, $"not done: {why}");

    /// <summary>The same platform, where nothing outside can be done.</summary>
    public ActPlatform Around(ActPlatform platform) => platform with
    {
        Tree = new FencedTree(this, platform.Tree, platform.Pointer is { } finds ? finds.WindowAt : null),
        Windows = new FencedWindows(this, platform.Windows),
        Input = new FencedInput(this, platform.Input),
        Launcher = new NoLauncher(),
        Pointer = platform.Pointer is { } pointer ? new FencedPointer(this, pointer) : null,
    };

    /// <summary>The user's clipboard is not touched when nothing can be pasted anyway.</summary>
    public IClipboard Around(IClipboard clipboard) => new FencedClipboard(this, clipboard);

    /// <summary>The volume, the brightness and the colours of Windows are not there.</summary>
    public static CapabilityRegistry Capabilities => CapabilityRegistry.Empty;

    /// <summary>The keys that do something in a window. The Windows key, Alt, F-keys, volume, brightness and media are not among them.</summary>
    private static readonly HashSet<Key> Plain =
    [
        Key.Shift, Key.Tab, Key.Enter, Key.Escape, Key.Space, Key.Insert, Key.Delete, Key.Backspace, Key.Left, Key.Right, Key.Up, Key.Down, Key.Home, Key.End, Key.PageUp, Key.PageDown,
    ];

    /// <summary>And with Ctrl: to select, copy, paste, undo and format. Not Ctrl+Esc, Ctrl+S, Ctrl+O, Ctrl+W and the like.</summary>
    private static readonly HashSet<Key> WithCtrl =
    [
        Key.Ctrl, Key.Shift, Key.A, Key.C, Key.V, Key.X, Key.Y, Key.Z, Key.B, Key.I, Key.U, Key.Left, Key.Right, Key.Up, Key.Down, Key.Home, Key.End, Key.Backspace, Key.Delete,
    ];

    /// <summary>The keys stay in the window.</summary>
    public static bool StaysInside(IReadOnlyList<Key> chord) => chord.Count > 0 && chord.All((chord.Contains(Key.Ctrl) ? WithCtrl : Plain).Contains);

    private sealed class FencedInput(Fence fence, IInput input) : IInput
    {
        public IReadOnlyList<string> HeldModifiers() => input.HeldModifiers();

        public void Press(params Key[] chord)
        {
            Check(chord);
            input.Press(chord);
        }

        public bool WaitTaken(TimeSpan longest) => input.WaitTaken(longest);

        public void Type(string text, CancellationToken cancel) => Type(text, null, cancel);

        /// <summary>Character by character: another window can come to the front in between.</summary>
        public int Type(string text, Func<int, AfterLook>? look, CancellationToken cancel)
        {
            for (var i = 0; i < text.Length; i++)
            {
                var length = char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]) ? 2 : 1;
                cancel.ThrowIfCancellationRequested();
                fence.Pass();
                input.Type(text.Substring(i, length), cancel);
                i += length - 1;
                if (look is null || look(i + 1) is not (var then and not AfterLook.GoOn)) continue;
                if (then == AfterLook.Stop) return i + 1;
                look = null;
            }
            return text.Length;
        }

        /// <summary>A few at a time, so that it is looked at in between.</summary>
        public int Repeat(int times, CancellationToken cancel, params Key[] chord)
        {
            const int AtOnce = 8;
            var pressed = 0;
            while (pressed < times && !cancel.IsCancellationRequested)
            {
                Check(chord);
                var wanted = Math.Min(AtOnce, times - pressed);
                var went = input.Repeat(wanted, cancel, chord);
                pressed += went;
                if (went < wanted) break;
            }
            return pressed;
        }

        private void Check(Key[] chord)
        {
            if (!StaysInside(chord)) throw Refused($"{string.Join("+", chord)} reaches beyond the window");
            fence.Pass();
        }
    }

    private sealed class FencedPointer(Fence fence, IPointer pointer) : IPointer
    {
        public nint WindowAt(int x, int y) => pointer.WindowAt(x, y);
        public IReadOnlyList<int>? WindowRect(nint window) => pointer.WindowRect(window);
        public IReadOnlyList<int>? VisibleRect(nint window) => pointer.VisibleRect(window);
        public bool Click(int x, int y) => Passes(x, y) && pointer.Click(x, y);
        public bool Click(int x, int y, string button, int clicks) => Passes(x, y) && pointer.Click(x, y, button, clicks);
        public bool Wheel(int x, int y, int notches) => Passes(x, y) && pointer.Wheel(x, y, notches);
        public bool Turn(int x, int y, int notches) => Passes(x, y) && pointer.Turn(x, y, notches);
        public bool CtrlWheel(int x, int y, int notches) => Passes(x, y) && pointer.CtrlWheel(x, y, notches);
        public bool Down(int x, int y, string button) => Passes(x, y) && pointer.Down(x, y, button);
        public bool MoveTo(int x, int y) => Passes(x, y) && pointer.MoveTo(x, y);

        /// <summary>A button that is held must always come up again.</summary>
        public bool Up(int x, int y, string button) => pointer.Up(x, y, button);

        private bool Passes(int x, int y) => fence.Passes(pointer.WindowAt(x, y));
    }

    private sealed class FencedWindows(Fence fence, IWindowManager windows) : IWindowManager
    {
        public nint Foreground() => windows.Foreground();
        public int ProcessIdOf(nint window) => windows.ProcessIdOf(window);
        public string ProcessName(int processId) => windows.ProcessName(processId);
        public bool IsElevated(int processId) => windows.IsElevated(processId);
        public bool SelfIsElevated => windows.SelfIsElevated;
        public IReadOnlyList<TopWindow> TopLevelWindows() => windows.TopLevelWindows();
        public bool Exists(nint window) => windows.Exists(window);
        public bool IsMinimized(nint window) => windows.IsMinimized(window);
        public bool IsMaximized(nint window) => windows.IsMaximized(window);
        public uint ClipboardSequence() => windows.ClipboardSequence();
        public bool IsOverlay(nint window) => windows.IsOverlay(window);
        public string ClassName(nint window) => windows.ClassName(window);
        public string FocusedClass() => windows.FocusedClass();
        public nint RootOwner(nint window) => windows.RootOwner(window);
        public nint SeenInFront() => windows.SeenInFront();

        // Arranging and closing windows is no part of any of these tests.
        public void Restore(nint window) => throw Refused("it changes a window");
        public void Minimize(nint window) => throw Refused("it changes a window");
        public void Maximize(nint window) => throw Refused("it changes a window");
        public void PostClose(nint window) => throw Refused("it closes a window");
        public int CloseEmptyShells(string title) => 0;

        /// <summary>Only between windows of the program, such as from its dialog back to its main window.</summary>
        public bool BringToFront(nint window)
        {
            fence.Pass(windows.ProcessIdOf(window));
            return windows.BringToFront(window);
        }
    }

    private sealed class NoLauncher : IAppLauncher
    {
        public void Start(string fileOrUri, string arguments) => throw Refused("it starts a program");
    }

    private sealed class FencedClipboard(Fence fence, IClipboard clipboard) : IClipboard
    {
        public uint Sequence => clipboard.Sequence;
        public object? Save() => fence.WhyNot() is null ? clipboard.Save() : null;
        public bool SetText(string text, bool passing) => passing && fence.WhyNot() is null && clipboard.SetText(text, passing);

        /// <summary>What the user had comes back, whatever is in front.</summary>
        public bool Restore(object saved, uint onlyIf) => clipboard.Restore(saved, onlyIf);
    }

    private sealed class FencedTree(Fence fence, IUiTree tree, Func<int, int, nint>? windowAt) : IUiTree
    {
        public IUiElement? FromHandle(nint window) => Of(tree.FromHandle(window));
        public IUiElement? FocusedElement() => Of(tree.FocusedElement());
        public IUiElement? FindFirst(IUiElement root, ElementQuery query) => Of(tree.FindFirst(Inner(root), query));
        public string? PageAddress(nint window) => tree.PageAddress(window);
        public IUiElement? FindFirstScrollable(IUiElement root) => Of(tree.FindFirstScrollable(Inner(root)));
        private IUiElement? Of(IUiElement? element) => element is null ? null : new FencedElement(fence, element, windowAt);
    }

    private static IUiElement Inner(IUiElement element) => element is FencedElement fenced ? fenced.Element : element;

    private sealed class FencedElement(Fence fence, IUiElement element, Func<int, int, nint>? windowAt) : IUiElement
    {
        public IUiElement Element => element;

        public string Name => element.Name;
        public string AutomationId => element.AutomationId;
        public string ControlType => element.ControlType;
        public bool IsEnabled => element.IsEnabled;
        public bool IsPassword => element.IsPassword;
        public int ProcessId => element.ProcessId;
        public nint WindowHandle => element.WindowHandle;
        public IReadOnlyList<int>? Rect => element.Rect;
        public IUiElement? Parent => element.Parent is { } parent ? new FencedElement(fence, parent, windowAt) : null;
        public bool SameAs(IUiElement other) => element.SameAs(Inner(other));
        public ToggleValue? ToggleState => element.ToggleState;
        public bool CanInvoke => element.CanInvoke;
        public bool CanSelect => element.CanSelect;
        public ExpandValue? ExpandState => element.ExpandState;
        public double? VerticalScrollPercent => element.VerticalScrollPercent;
        public WindowVisual? WindowState => element.WindowState;
        public string? Value => element.Value;
        public string? ReadText(int maxChars) => element.ReadText(maxChars);
        public CaretPlace? ReadCursor() => element.ReadCursor();
        public BeforeCursor SelectBeforeCursor(string text) => Inside().SelectBeforeCursor(text);
        public (double Value, double Min, double Max)? Range => element.Range;
        public bool? IsSelected => element.IsSelected;
        public int ChildWindowCount() => element.ChildWindowCount();

        public void Toggle() => Inside().Toggle();
        public InvokeOutcome Invoke(TimeSpan wait) => Inside().Invoke(wait);
        public void Select() => Inside().Select();

        /// <summary>What is on the screen at that place counts: something else may be in front of the control.</summary>
        public bool TryClick() => element.ClickPoint is { } at && windowAt is not null && fence.Passes(windowAt(at.X, at.Y)) && element.TryClick();

        public void Expand() => Inside().Expand();
        public void Collapse() => Inside().Collapse();
        public void SetFocus() => Inside().SetFocus();
        public void ScrollVertical(bool down) => Inside().ScrollVertical(down);
        public bool TrySetValue(string text) => Inside().TrySetValue(text);
        public bool TrySetRange(double value) => Inside().TrySetRange(value);
        public bool TryScrollIntoView() => Inside().TryScrollIntoView();
        public void SetWindowState(WindowVisual state) => throw Refused("it changes a window");
        public void CloseWindow() => throw Refused("it closes a window");

        private IUiElement Inside()
        {
            fence.Pass(element.ProcessId);
            return element;
        }
    }
}
