using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Assistant.Act.Execution;
using Assistant.Contracts;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUI.Core.Exceptions;
using FlaUI.UIA3;
using UiaControlType = FlaUI.Core.Definitions.ControlType;

namespace Assistant.Act.Platform.Windows;

/// <summary>
/// The one thread that makes UI Automation calls, with the one <see cref="UIA3Automation"/>.
/// Never the console or a UI thread. Callers block until their call is done or the wait runs out.
/// </summary>
internal sealed class UiaThread : IDisposable
{
    private readonly BlockingCollection<Action> _work = new();
    private readonly Thread _thread;
    private readonly TimeSpan _callWait;

    /// <param name="before">For the tests: first thing on its thread, such as moving it to their desktop.</param>
    public UiaThread(TimeSpan uiaTimeout, TimeSpan callWait, Action? before = null)
    {
        _callWait = callWait;
        var ready = new TaskCompletionSource<UIA3Automation>(TaskCreationOptions.RunContinuationsAsynchronously);
        _thread = new Thread(() =>
        {
            before?.Invoke();
            Loop(uiaTimeout, ready);
        }) { IsBackground = true, Name = "Assistant.Act UI Automation" };
        _thread.SetApartmentState(ApartmentState.MTA); // UIA clients are meant to run in the MTA
        _thread.Start();
        Automation = ready.Task.GetAwaiter().GetResult();
    }

    public UIA3Automation Automation { get; }

    /// <summary>Runs <paramref name="call"/> on the UIA thread and waits for it (at most the call wait).</summary>
    public T Run<T>(Func<T> call) => Run(call, _callWait);

    /// <summary>As <see cref="Run{T}(Func{T})"/>, waiting at most <paramref name="wait"/>.</summary>
    public T Run<T>(Func<T> call, TimeSpan wait) =>
        Wait(Post(call), wait) is { Done: true } r ? r.Value! : throw ActException.NotResponding("UI Automation did not answer in time");

    public void Run(Action call) => Run(() =>
    {
        call();
        return true;
    });

    /// <summary>Queues <paramref name="call"/> on the UIA thread.</summary>
    public Task<T> Post<T>(Func<T> call)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Thread.CurrentThread == _thread)
        {
            Complete(done, call);
            return done.Task;
        }
        _work.Add(() => Complete(done, call));
        return done.Task;
    }

    /// <summary>Waits for a posted call. Done false: still running. Rethrows its exception, mapped.</summary>
    public static (bool Done, T? Value) Wait<T>(Task<T> task, TimeSpan wait)
    {
        try
        {
            if (!task.Wait(wait)) return (false, default);
        }
        catch (AggregateException)
        {
            // rethrown below as the original exception
        }
        try
        {
            return (true, task.GetAwaiter().GetResult());
        }
        catch (Exception e) when (Map(e) is { } mapped)
        {
            throw mapped;
        }
    }

    public void Dispose() => _work.CompleteAdding();

    /// <summary>UI Automation failures as action errors: element gone, or the app not answering.</summary>
    public static ActException? Map(Exception e) => e switch
    {
        ActException => null,
        ElementNotAvailableException => ActException.TargetGone("the element is no longer available", e),
        COMException { HResult: UiaElementNotAvailable } => ActException.TargetGone("the element is no longer available", e),
        TimeoutException => ActException.NotResponding("UI Automation timed out", e),
        COMException { HResult: UiaTimeout } => ActException.NotResponding("UI Automation timed out", e),
        _ => null,
    };

    private const int UiaElementNotAvailable = unchecked((int)0x80040201);
    private const int UiaTimeout = unchecked((int)0x80131505);

    private static void Complete<T>(TaskCompletionSource<T> done, Func<T> call)
    {
        try
        {
            done.SetResult(call());
        }
        catch (Exception e)
        {
            done.SetException(e);
        }
    }

    private void Loop(TimeSpan uiaTimeout, TaskCompletionSource<UIA3Automation> ready)
    {
        UIA3Automation automation;
        try
        {
            automation = new UIA3Automation();
            automation.ConnectionTimeout = uiaTimeout;
            automation.TransactionTimeout = uiaTimeout;
        }
        catch (Exception e)
        {
            ready.SetException(e);
            return;
        }
        ready.SetResult(automation);
        foreach (var item in _work.GetConsumingEnumerable()) item(); // each item catches its own exceptions
        automation.Dispose();
        _work.Dispose();
    }
}

/// <summary>An <see cref="IUiElement"/> over a FlaUI element. Every call runs on the UIA thread.</summary>
internal sealed class UiaElement(UiaThread uia, AutomationElement element) : IUiElement
{
    public AutomationElement Raw { get; } = element;

    public string Name => uia.Run(() => Raw.Properties.Name.ValueOrDefault ?? "");
    public string AutomationId => uia.Run(() => Raw.Properties.AutomationId.ValueOrDefault ?? "");
    public string ControlType => uia.Run(() => Raw.Properties.ControlType.ValueOrDefault.ToString());
    public bool IsEnabled => uia.Run(() => Raw.Properties.IsEnabled.ValueOrDefault);
    public bool IsPassword => uia.Run(() => Raw.Properties.IsPassword.ValueOrDefault);
    public int ProcessId => uia.Run(() => Raw.Properties.ProcessId.ValueOrDefault);
    public nint WindowHandle => uia.Run(() => (nint)Raw.Properties.NativeWindowHandle.ValueOrDefault);
    public IReadOnlyList<int>? Rect => uia.Run<IReadOnlyList<int>>(() =>
    {
        var r = Raw.Properties.BoundingRectangle.ValueOrDefault;
        return [r.X, r.Y, r.Width, r.Height];
    });

    public IUiElement? Parent => uia.Run(() => Raw.Parent) is { } parent ? new UiaElement(uia, parent) : null;

    /// <summary>
    /// Same element. 16 Dec 2026 (PowerPoint "Blank Presentation"): when one of the two has gone
    /// (its window closed after the click), comparing throws "element not available"; that is
    /// not the same element, not a failed action.
    /// </summary>
    public bool SameAs(IUiElement other)
    {
        if (other is not UiaElement o) return false;
        try
        {
            return uia.Run(() => Raw.Equals(o.Raw));
        }
        catch (ActException e) when (e.Error == ActionErrors.TargetGone)
        {
            return false;
        }
    }

    public ToggleValue? ToggleState => uia.Run(() => Raw.Patterns.Toggle.PatternOrDefault?.ToggleState.ValueOrDefault) switch
    {
        null => null,
        FlaUI.Core.Definitions.ToggleState.On => ToggleValue.On,
        FlaUI.Core.Definitions.ToggleState.Off => ToggleValue.Off,
        _ => ToggleValue.Indeterminate,
    };

    public void Toggle() => uia.Run(() => Pattern(Raw.Patterns.Toggle.PatternOrDefault, "Toggle").Toggle());

    public bool CanInvoke => uia.Run(() => Raw.Patterns.Invoke.IsSupported);

    public InvokeOutcome Invoke(TimeSpan wait)
    {
        var call = uia.Post(() =>
        {
            Pattern(Raw.Patterns.Invoke.PatternOrDefault, "Invoke").Invoke();
            return true;
        });
        return UiaThread.Wait(call, wait).Done ? InvokeOutcome.Completed : InvokeOutcome.StillRunning;
    }

    public bool CanSelect => uia.Run(() => Raw.Patterns.SelectionItem.IsSupported);

    public void Select() => uia.Run(() => Pattern(Raw.Patterns.SelectionItem.PatternOrDefault, "SelectionItem").Select());

    public bool TryClick()
    {
        var point = uia.Run(() => Raw.TryGetClickablePoint(out var p) ? p : (System.Drawing.Point?)null);
        if (point is not { } clickAt) return false;
        using var through = Win32Pointer.LetOwnThrough(clickAt.X, clickAt.Y);
        MarkedInput.LeftClick(clickAt); // not FlaUI's Mouse.Click: its events cannot carry OwnInput.Marker
        if (through is not null) Thread.Sleep(IPointer.TakenWithin);
        return true;
    }

    public (int X, int Y)? ClickPoint => uia.Run(() => Raw.TryGetClickablePoint(out var p) ? (p.X, p.Y) : ((int, int)?)null);

    public ExpandValue? ExpandState => uia.Run(() => Raw.Patterns.ExpandCollapse.PatternOrDefault?.ExpandCollapseState.ValueOrDefault) switch
    {
        null => null,
        ExpandCollapseState.Expanded => ExpandValue.Expanded,
        ExpandCollapseState.Collapsed => ExpandValue.Collapsed,
        ExpandCollapseState.PartiallyExpanded => ExpandValue.PartiallyExpanded,
        _ => ExpandValue.LeafNode,
    };

    public void Expand() => uia.Run(() => Pattern(Raw.Patterns.ExpandCollapse.PatternOrDefault, "ExpandCollapse").Expand());

    public void Collapse() => uia.Run(() => Pattern(Raw.Patterns.ExpandCollapse.PatternOrDefault, "ExpandCollapse").Collapse());

    public void SetFocus() => uia.Run(() => Raw.Focus());

    // Phase 3 (10 Dec 2026).
    public string? Value => uia.Run(() => Raw.Patterns.Value.PatternOrDefault?.Value.ValueOrDefault);

    public string? ReadText(int maxChars) => uia.Run(() => Raw.Patterns.Text.PatternOrDefault is { } text
        ? text.DocumentRange.GetText(maxChars)
        : Raw.Patterns.Value.PatternOrDefault?.Value.ValueOrDefault);

    public BeforeCursor SelectBeforeCursor(string text) => Reading(() => CaretText.Select(Raw, text), BeforeCursor.CantRead);

    public CaretPlace? ReadCursor() => Reading(() => CaretText.Read(Raw), null);

    // An app that can't answer says it in many ways, and none of them is a failed action here.
    private T Reading<T>(Func<T> read, T otherwise)
    {
        try
        {
            return uia.Run(read);
        }
        catch (Exception e) when (e is ActException or InvalidOperationException or System.NotSupportedException or FlaUI.Core.Exceptions.FlaUIException or ArgumentException or TimeoutException or System.Runtime.InteropServices.COMException)
        {
            return otherwise;
        }
    }

    public bool TrySetValue(string text) => uia.Run(() =>
    {
        if (Raw.Patterns.Value.PatternOrDefault is not { } value || value.IsReadOnly.ValueOrDefault) return false;
        value.SetValue(text);
        return true;
    });

    public (double Value, double Min, double Max)? Range => uia.Run(() =>
        Raw.Patterns.RangeValue.PatternOrDefault is { } r ? (r.Value.ValueOrDefault, r.Minimum.ValueOrDefault, r.Maximum.ValueOrDefault) : ((double, double, double)?)null);

    public bool TrySetRange(double value) => uia.Run(() =>
    {
        if (Raw.Patterns.RangeValue.PatternOrDefault is not { } r || r.IsReadOnly.ValueOrDefault) return false;
        r.SetValue(Math.Clamp(value, r.Minimum.ValueOrDefault, r.Maximum.ValueOrDefault));
        return true;
    });

    public bool TryScrollIntoView() => uia.Run(() =>
    {
        if (Raw.Patterns.ScrollItem.PatternOrDefault is not { } item) return false;
        item.ScrollIntoView();
        return true;
    });

    public bool? IsSelected => uia.Run(() => Raw.Patterns.SelectionItem.PatternOrDefault is { } s ? s.IsSelected.ValueOrDefault : (bool?)null);

    public double? VerticalScrollPercent => uia.Run(() =>
        Raw.Patterns.Scroll.PatternOrDefault is { } scroll && scroll.VerticallyScrollable.ValueOrDefault
            ? scroll.VerticalScrollPercent.ValueOrDefault
            : (double?)null);

    public void ScrollVertical(bool down) => uia.Run(() =>
        Pattern(Raw.Patterns.Scroll.PatternOrDefault, "Scroll")
            .Scroll(ScrollAmount.NoAmount, down ? ScrollAmount.SmallIncrement : ScrollAmount.SmallDecrement));

    public double? VerticalViewSize => uia.Run(() => Raw.Patterns.Scroll.PatternOrDefault?.VerticalViewSize.ValueOrDefault);

    public bool TryScrollTo(double percent) => uia.Run(() =>
    {
        if (Raw.Patterns.Scroll.PatternOrDefault is not { } scroll || !scroll.VerticallyScrollable.ValueOrDefault) return false;
        try
        {
            // Sideways it stays where it is; what cannot move sideways says -1, "do not".
            scroll.SetScrollPercent(scroll.HorizontallyScrollable.ValueOrDefault ? scroll.HorizontalScrollPercent.ValueOrDefault : -1, percent);
            return true;
        }
        catch (Exception e) when (UiaThread.Map(e) is null)
        {
            return false; // some only know steps
        }
    });

    public WindowVisual? WindowState => uia.Run(() => Raw.Patterns.Window.PatternOrDefault?.WindowVisualState.ValueOrDefault) switch
    {
        null => null,
        WindowVisualState.Minimized => WindowVisual.Minimized,
        WindowVisualState.Maximized => WindowVisual.Maximized,
        _ => WindowVisual.Normal,
    };

    public void SetWindowState(WindowVisual state) => uia.Run(() =>
        Pattern(Raw.Patterns.Window.PatternOrDefault, "Window").SetWindowVisualState(state switch
        {
            WindowVisual.Minimized => WindowVisualState.Minimized,
            WindowVisual.Maximized => WindowVisualState.Maximized,
            _ => WindowVisualState.Normal,
        }));

    public void CloseWindow() => uia.Run(() => Pattern(Raw.Patterns.Window.PatternOrDefault, "Window").Close());

    public int ChildWindowCount() => uia.Run(() => Raw.FindAllChildren(cf => cf.ByControlType(UiaControlType.Window)).Length);

    private static T Pattern<T>(T? pattern, string name) where T : class =>
        pattern ?? throw new InvalidOperationException($"The element has no {name} pattern.");
}

/// <summary>Finding elements with FlaUI, on the UIA thread.</summary>
internal sealed class UiaTree(UiaThread uia) : IUiTree
{
    public IUiElement? FromHandle(nint window) =>
        window == 0 ? null : Wrap(uia.Run(() => uia.Automation.FromHandle(window)));

    public IUiElement? FocusedElement() => Wrap(uia.Run(() => uia.Automation.FocusedElement()));

    public IUiElement? FindFirst(IUiElement root, ElementQuery query)
    {
        var raw = Raw(root);
        return Wrap(uia.Run(() =>
        {
            var cf = uia.Automation.ConditionFactory;
            var parts = new List<ConditionBase>();
            if (!string.IsNullOrEmpty(query.AutomationId)) parts.Add(cf.ByAutomationId(query.AutomationId));
            if (!string.IsNullOrEmpty(query.Name)) parts.Add(cf.ByName(query.Name, PropertyConditionFlags.IgnoreCase));
            UiaControlType? wanted = null;
            if (!string.IsNullOrEmpty(query.ControlType))
            {
                if (!Enum.TryParse<UiaControlType>(query.ControlType, ignoreCase: true, out var type)) return null;
                wanted = type;
                parts.Add(cf.ByControlType(type));
            }
            if (parts.Count == 0) return null;
            ConditionBase condition = parts.Count == 1 ? parts[0] : new AndCondition([.. parts]);
            var found = raw.FindAllDescendants(condition);
            if (found.Length == 0 && query is { AutomationId: null or "", Name.Length: > 0 }) found = AsRead(raw, query.Name, wanted);
            if (query.At is { } at && found.Length > 1)
            {
                var there = SameName.At([.. found.Select(e => e.Properties.IsOffscreen.ValueOrDefault ? null : Place(e))], at);
                return there < 0 ? null : found[there];
            }
            return found.FirstOrDefault(e => !e.Properties.IsOffscreen.ValueOrDefault) ?? found.FirstOrDefault();
        }));
    }

    /// <summary>
    /// Those called <paramref name="name"/> as the screen is read (<see cref="UiText.Clean"/>, and node by node). UI Automation's own search wants a name to
    /// the letter, and the Microsoft Store calls its tiles "Roblox - Windows. ... Owned " with a space at the end, so 27 of 52 buttons there were read,
    /// chosen and then "not found" (28 Dec 2026). It also leaves out some nodes that can be read, such as the button in the Store's search box.
    /// </summary>
    private AutomationElement[] AsRead(AutomationElement raw, string name, UiaControlType? type)
    {
        name = UiText.Clean(name);
        if (name.Length == 0) return [];
        var element = uia.Automation.PropertyLibrary.Element;
        // Full: or what comes back is only what was read, and can't be pressed.
        var cache = new CacheRequest { TreeScope = FlaUI.Core.Definitions.TreeScope.Subtree, AutomationElementMode = AutomationElementMode.Full };
        cache.Add(element.Name);
        cache.Add(element.ControlType);
        var found = new List<AutomationElement>();
        var seen = 0;
        using (cache.Activate())
        {
            if (raw.FindFirst(FlaUI.Core.Definitions.TreeScope.Element, TrueCondition.Default) is { } root) Walk(root, 0);
        }
        return [.. found.Where(Answers)];

        // One that has gone since it was read gives an error when it is asked itself.
        static bool Answers(AutomationElement e)
        {
            try
            {
                _ = e.Properties.IsOffscreen.ValueOrDefault;
                return true;
            }
            catch (Exception ex) when (ex is COMException or System.ComponentModel.Win32Exception or ElementNotAvailableException)
            {
                return false;
            }
        }

        void Walk(AutomationElement e, int depth)
        {
            if (++seen > LiveScreenModel.MaxNodes || depth > LiveScreenModel.MaxDepth) return;
            if (depth > 0 && (type is null || e.Properties.ControlType.ValueOrDefault == type)
                && string.Equals(UiText.Clean(e.Properties.Name.ValueOrDefault ?? ""), name, StringComparison.OrdinalIgnoreCase)) found.Add(e);
            AutomationElement[] children;
            try
            {
                children = e.CachedChildren;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return; // as in the read itself
            }
            foreach (var child in children) Walk(child, depth + 1);
        }
    }

    private static int[] Place(AutomationElement element) =>
        element.Properties.BoundingRectangle.ValueOrDefault is var r ? [(int)r.X, (int)r.Y, (int)r.Width, (int)r.Height] : [];

    public string? PageAddress(nint window) => window == 0 ? null : uia.Run(() =>
        uia.Automation.FromHandle(window).FindFirstDescendant(cf => cf.ByControlType(UiaControlType.Document))?.Patterns.Value.PatternOrDefault?.Value.ValueOrDefault);

    public IUiElement? FindFirstScrollable(IUiElement root)
    {
        var raw = Raw(root);
        return Wrap(uia.Run(() =>
            raw.FindFirstDescendant(new PropertyCondition(uia.Automation.PropertyLibrary.Scroll.VerticallyScrollable, true))));
    }

    public IUiElement? ElementAt(int x, int y)
    {
        try
        {
            return Wrap(uia.Run(() => uia.Automation.FromPoint(new System.Drawing.Point(x, y))));
        }
        catch (Exception e) when (e is ActException or COMException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>In one go: a web page is easily 40 elements deep, and each question asked on its own would wait its turn.</summary>
    public IReadOnlyList<IUiElement> ScrollableAround(IUiElement element)
    {
        var start = Raw(element);
        return uia.Run(() =>
        {
            var found = new List<IUiElement>();
            var current = start;
            for (var depth = 0; current is not null && depth < 80; depth++, current = current.Parent)
            {
                if (current.Patterns.Scroll.PatternOrDefault?.VerticallyScrollable.ValueOrDefault == true) found.Add(new UiaElement(uia, current));
            }
            return found;
        });
    }

    private UiaElement? Wrap(AutomationElement? element) => element is null ? null : new UiaElement(uia, element);

    private static AutomationElement Raw(IUiElement element) =>
        element is UiaElement uiaElement ? uiaElement.Raw : throw new ArgumentException("Not a UI Automation element.", nameof(element));
}
