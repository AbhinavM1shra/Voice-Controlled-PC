using Assistant.Act.Execution;
using Assistant.Act.Platform;
using Assistant.Act.Resolve;
using Assistant.Contracts;

namespace Assistant.Act.Handlers;

/// <summary>toggle: args.state on | off | flip (missing = flip). Reads the state first; already there = already.</summary>
public sealed class ToggleHandler(ActPlatform platform) : OsHandler(platform)
{
    protected override async Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        var (element, failure) = await TargetAsync(context, cancel).ConfigureAwait(false);
        if (failure is not null) return failure;
        if (element!.ToggleState is null && context.Arg(FlipLabel.Arg) is { } what && context.Arg("state")?.ToLowerInvariant() is "on" or "off")
            return await PressLabelAsync(context, element, what, context.Arg("state")!.Equals("on", StringComparison.OrdinalIgnoreCase), cancel).ConfigureAwait(false);
        return await FlipAsync(context, element, context.Arg("state"), cancel).ConfigureAwait(false);
    }

    /// <summary>
    /// 19 Dec 2026 (desktop bench all-on6: "turn on night light" pressed "Turn on now" twice and ended off):
    /// a button named for what pressing it does (<see cref="FlipLabel"/>). When it offers the opposite, the
    /// thing is already the way asked for and nothing is pressed; else it is pressed once, and the check is
    /// that the opposite label shows. Only with the planner's flip_label arg.
    /// </summary>
    private async Task<ActOutcome> PressLabelAsync(ActContext context, IUiElement element, string what, bool on, CancellationToken cancel)
    {
        if (FlipLabel.Parse(element.Name) is not { } label) return PatternMissing(context);
        var name = what.Length > 0 ? what : context.TargetName;
        if (label.Offers != on)
            return ActOutcome.Already(ExecMethod.UiAutomation, Say.Name(on ? SayKeys.ToggleAlreadyOn : SayKeys.ToggleAlreadyOff, name), on ? "on" : "off");

        var method = ExecMethod.UiAutomation;
        if (element.CanInvoke) element.Invoke(Timings.InvokeWait);
        else if (element.TryClick()) method = ExecMethod.Mouse;
        else return PatternMissing(context);

        bool reached;
        using (context.Verifying())
        {
            // Windows may put a new button there instead of renaming this one: look for the other label.
            reached = await WaitForAsync(() => Shows(label.Opposite), Timings.ChangeWait * 4, cancel).ConfigureAwait(false);
        }
        return ActOutcome.Done(method, Say.Name(on ? SayKeys.ToggleOn : SayKeys.ToggleOff, name), verified: reached) with
        {
            StateBefore = on ? "off" : "on",
            StateAfter = reached ? on ? "on" : "off" : null,
        };
    }

    private bool Shows(string name)
    {
        try
        {
            return Platform.ForegroundWindow() is { } root && Platform.Tree.FindFirst(root, new ElementQuery(null, name, null)) is not null;
        }
        catch (ActException)
        {
            return false;
        }
    }

    /// <summary>
    /// Sets a Toggle-pattern element to <paramref name="state"/> (on, off, or null = flip) and checks
    /// it got there. Also used by invoke for "click Bold" on a toggle button (review issue 6).
    /// </summary>
    internal async Task<ActOutcome> FlipAsync(ActContext context, IUiElement element, string? state, CancellationToken cancel)
    {
        if (element.ToggleState is not { } before) return PatternMissing(context);

        var wanted = state?.ToLowerInvariant() switch
        {
            "on" => ToggleValue.On,
            "off" => ToggleValue.Off,
            _ => before == ToggleValue.On ? ToggleValue.Off : ToggleValue.On,
        };
        var name = context.TargetName;
        if (before == wanted)
        {
            return ActOutcome.Already(ExecMethod.UiAutomation,
                Say.Name(wanted == ToggleValue.On ? SayKeys.ToggleAlreadyOn : SayKeys.ToggleAlreadyOff, name), Wire(before));
        }

        element.Toggle();
        ToggleValue? after = null;
        bool reached;
        using (context.Verifying())
        {
            reached = await WaitForAsync(() => (after = element.ToggleState) == wanted, Timings.ChangeWait, cancel).ConfigureAwait(false);
        }
        if (!reached && after == ToggleValue.Indeterminate)
        {
            // A three-state control can stop at indeterminate on the way: one more press.
            element.Toggle();
            using (context.Verifying())
            {
                reached = await WaitForAsync(() => (after = element.ToggleState) == wanted, Timings.ChangeWait, cancel).ConfigureAwait(false);
            }
        }
        if (!reached) return NotChanged(context, ExecMethod.UiAutomation, Wire(before), after is { } a ? Wire(a) : null);

        return ActOutcome.Done(ExecMethod.UiAutomation,
            Say.Name(wanted == ToggleValue.On ? SayKeys.ToggleOn : SayKeys.ToggleOff, name), verified: true) with
        {
            StateBefore = Wire(before),
            StateAfter = Wire(wanted),
            Undo = before == ToggleValue.Indeterminate ? null : Undo.Of(IntentAction.Toggle, ("state", Wire(before))),
        };
    }

    private static string Wire(ToggleValue value) => value switch
    {
        ToggleValue.On => "on",
        ToggleValue.Off => "off",
        _ => "indeterminate",
    };
}

/// <summary>
/// invoke: InvokePattern (1 s; still running counts as invoked, a modal dialog can block it),
/// else SelectionItem.Select, else a click on its clickable point. Verified when the foreground
/// window, the window count or the focused element changes within 500 ms; otherwise verified
/// false, still done.
/// </summary>
public sealed class InvokeHandler(ActPlatform platform) : OsHandler(platform)
{
    /// <summary>The intent arg (set by the planner's File Explorer recipe) that asks for SelectionItem.Select, never Invoke.</summary>
    public const string SelectOnlyArg = "select_only";

    private readonly ToggleHandler _toggle = new(platform);

    protected override async Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        // Screen perception, Week 2: text OCR read has no element; it is clicked where it was seen.
        if (ActionTargets.Classify(context) == TargetKind.Point) return await ClickAtAsync(context, cancel).ConfigureAwait(false);
        var (element, failure) = await TargetAsync(context, cancel).ConfigureAwait(false);
        if (failure is { Error: ActionErrors.TargetGone } && CanClickWhereSeen(context))
        {
            // A text label, or an element OCR named, that UI Automation cannot find by name (a label
            // merged from several nodes, an icon button's name that is OCR's): click where it was.
            context.Note("not found through UI Automation: clicked where it was seen");
            return await ClickAtAsync(context, cancel).ConfigureAwait(false);
        }
        if (failure is not null) return failure;
        // A toggle button ("click Bold"): flip it with the Toggle pattern and check the new state
        // (review issue 6). Invoke would press it too, but could not say whether it changed.
        if (element!.ToggleState is not null) return await _toggle.FlipAsync(context, element, null, cancel).ConfigureAwait(false);

        var foreground = Windows.Foreground();
        var windowCount = Windows.TopLevelWindows().Count;
        var focused = FocusedOrNull();
        var uiaBusy = false;
        Platform.Watch?.Before(context.Intent.IntentId);

        ExecMethod method;
        if (context.Intent.Args[SelectOnlyArg] is System.Text.Json.Nodes.JsonValue only && only.TryGetValue<bool>(out var o) && o && element!.CanSelect)
        {
            // 18 Dec 2026 (goal bench, File Explorer recipes): a file's Invoke opens it; the recipe only
            // selects it, then puts the keyboard on it so F2, Delete or Ctrl+C act on that file.
            method = ExecMethod.UiAutomation;
            element.Select();
            try { element.SetFocus(); } catch (ActException) { context.Note("selected, but could not move the keyboard focus"); }
        }
        else if (element!.CanInvoke)
        {
            method = ExecMethod.UiAutomation;
            // Before the call: it can take a second when a window opens, and the user reaches for the mouse meanwhile.
            context.Acted = ActOutcome.Done(method, Say.Name(SayKeys.InvokeDone, context.TargetName));
            if (element.Invoke(Timings.InvokeWait) == InvokeOutcome.StillRunning)
            {
                uiaBusy = true; // the UIA thread is still inside Invoke: check with Win32 only
                context.Note("Invoke still running after the wait (a modal dialog?): treated as invoked");
            }
        }
        else if (element.CanSelect)
        {
            method = ExecMethod.UiAutomation;
            element.Select();
        }
        else if (element.TryClick())
        {
            method = ExecMethod.Mouse;
        }
        else
        {
            return PatternMissing(context);
        }
        context.Acted = ActOutcome.Done(method, Say.Name(SayKeys.InvokeDone, context.TargetName));

        bool changed;
        using (context.Verifying())
        {
            changed = await ClickChangedAsync(context, () =>
                Windows.Foreground() != foreground
                || Windows.TopLevelWindows().Count != windowCount
                || (!uiaBusy && FocusMoved(focused)), cancel).ConfigureAwait(false);
        }
        return ActOutcome.Done(method, Say.Name(SayKeys.InvokeDone, context.TargetName), verified: changed);
    }

    private bool FocusMoved(IUiElement? before)
    {
        var now = FocusedOrNull();
        return now is not null && (before is null || !now.SameAs(before));
    }

    /// <summary>A target seen on screen with a rect, that UI Automation could not hand over: a text label or an OCR-named element.</summary>
    private bool CanClickWhereSeen(ActContext context) =>
        Platform.Pointer is not null && context.TargetControl is { } seen && ScreenRect.IsUsable(seen.Rect)
        && (seen.Source is not null || (seen.ControlType == "Text" && seen.Patterns.Count == 0));

    /// <summary>Window rects closer than this (pixels) are the same place: the text read is still where it was.</summary>
    public const int SamePlaceTolerance = 4;

    /// <summary>
    /// Week 2: a left click at the centre of the target's rect, as read with its snapshot. Refused
    /// (target_gone) when the window has moved or resized since, or another window is over the spot.
    /// Verified as invoke is: the foreground window, the window count or the focus changes within
    /// ChangeWait; otherwise done, verified false (a click on plain text may change nothing visible).
    /// </summary>
    internal async Task<ActOutcome> ClickAtAsync(ActContext context, CancellationToken cancel)
    {
        if (Platform.Pointer is not { } pointer) return ActOutcome.NotSupported(context.Intent.Action);
        if (context.TargetControl is not { } seen || !ScreenRect.IsUsable(seen.Rect)) return Gone(context, "no place on screen is known for it");
        var foreground = Windows.Foreground();
        if (foreground == 0) return Gone(context, "no window is in front");

        if (context.TargetWindowRect is { Count: 4 } windowThen && pointer.WindowRect(foreground) is { } windowNow && !SamePlace(windowThen, windowNow))
        {
            return Gone(context, "the window moved or changed size since the text was read");
        }

        var (x, y) = PerceptionFusion.ClickPoint(seen.Rect);
        if (!InFront(pointer.WindowAt(x, y), foreground))
        {
            // The numbers are click-through, but hide them and look again before giving up.
            if (Platform.Overlay is { IsShown: true } overlay)
            {
                overlay.Hide();
                await Task.Delay(Timings.Poll, cancel).ConfigureAwait(false);
            }
            if (pointer.WindowAt(x, y) is var over && !InFront(over, foreground)) return Gone(context, $"another window is over that spot ({Covering(over)})");
        }

        var windowCount = Windows.TopLevelWindows().Count;
        var focused = FocusedOrNull();
        Platform.Watch?.Before(context.Intent.IntentId);
        if (!pointer.Click(x, y)) return ActOutcome.Failed(ActionErrors.NotChanged, CheckFailed(context, "Windows did not take the click"), ExecMethod.Mouse);
        context.Note($"clicked at {x},{y} ({seen.Source ?? "uia"} target)");

        bool changed;
        using (context.Verifying())
        {
            changed = await ClickChangedAsync(context, () =>
                Windows.Foreground() != foreground
                || Windows.TopLevelWindows().Count != windowCount
                || FocusMoved(focused), cancel).ConfigureAwait(false);
        }
        return ActOutcome.Done(ExecMethod.Mouse, Say.Name(SayKeys.InvokeDone, context.TargetName), verified: changed);
    }

    private string Covering(nint under) => Covering(Windows, under);

    /// <summary>
    /// 17 Dec 2026 (log: three clicks refused as "another window is over that spot", with no way to
    /// tell what was there): the process of the window over the spot, for the act log's note.
    /// </summary>
    internal static string Covering(IWindowManager windows, nint under)
    {
        if (under == 0) return "no window";
        try
        {
            var pid = windows.ProcessIdOf(under);
            return pid == Environment.ProcessId ? "this assistant's own window" : windows.ProcessName(pid) is { Length: > 0 } name ? name : $"process {pid}";
        }
        catch (Exception)
        {
            return "unknown";
        }
    }

    private bool InFront(nint under, nint foreground) =>
        under != 0 && (under == foreground || Windows.ProcessIdOf(under) == Windows.ProcessIdOf(foreground));

    private static bool SamePlace(IReadOnlyList<int> a, IReadOnlyList<int> b) =>
        Enumerable.Range(0, 4).All(i => Math.Abs(a[i] - b[i]) <= SamePlaceTolerance);

    private static ActOutcome Gone(ActContext context, string why)
    {
        context.Note($"not clicked: {why}");
        return ActOutcome.Failed(ActionErrors.TargetGone, Say.Name(SayKeys.FailedTargetGone, context.TargetName));
    }
}

/// <summary>expand / collapse: ExpandCollapse pattern, falling back to Invoke. Undo = the opposite.</summary>
public sealed class ExpandCollapseHandler(ActPlatform platform, bool expand) : OsHandler(platform)
{
    protected override async Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        var (element, failure) = await TargetAsync(context, cancel).ConfigureAwait(false);
        if (failure is not null) return failure;

        var name = context.TargetName;
        var wanted = expand ? ExpandValue.Expanded : ExpandValue.Collapsed;
        var undo = Undo.Of(expand ? IntentAction.Collapse : IntentAction.Expand);
        if (element!.ExpandState is { } before && before != ExpandValue.LeafNode)
        {
            if (before == wanted) return ActOutcome.Already(ExecMethod.UiAutomation, Say.Name(expand ? SayKeys.ExpandAlready : SayKeys.CollapseAlready, name), Wire(before));
            if (expand) element.Expand();
            else element.Collapse();

            ExpandValue? after = null;
            bool reached;
            using (context.Verifying())
            {
                reached = await WaitForAsync(() => (after = element.ExpandState) == wanted, Timings.ChangeWait, cancel).ConfigureAwait(false);
            }
            if (!reached) return NotChanged(context, ExecMethod.UiAutomation, Wire(before), after is { } a ? Wire(a) : null);
            return ActOutcome.Done(ExecMethod.UiAutomation, Say.Name(expand ? SayKeys.ExpandDone : SayKeys.CollapseDone, name), verified: true) with
            {
                StateBefore = Wire(before),
                StateAfter = Wire(wanted),
                Undo = undo,
            };
        }

        if (element.CanInvoke)
        {
            context.Note("no ExpandCollapse pattern: invoked instead (state cannot be read)");
            element.Invoke(Timings.InvokeWait);
            return ActOutcome.Done(ExecMethod.UiAutomation, Say.Name(expand ? SayKeys.ExpandDone : SayKeys.CollapseDone, name)) with { Undo = undo };
        }
        return PatternMissing(context);
    }

    private static string Wire(ExpandValue value) => value switch
    {
        ExpandValue.Expanded => "expanded",
        ExpandValue.Collapsed => "collapsed",
        ExpandValue.PartiallyExpanded => "partially_expanded",
        _ => "leaf",
    };
}

/// <summary>
/// focus: args.direction next / previous presses Tab / Shift+Tab and checks focus moved;
/// otherwise sets focus on the control and checks it (or something inside it) has focus.
/// </summary>
public sealed class FocusHandler(ActPlatform platform) : OsHandler(platform)
{
    protected override async Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        var direction = context.Arg("direction")?.ToLowerInvariant();
        if (direction is "next" or "previous") return await MoveAsync(context, direction == "next", cancel).ConfigureAwait(false);

        var (element, failure) = await TargetAsync(context, cancel).ConfigureAwait(false);
        if (failure is not null) return failure;
        var before = FocusedOrNull();
        element!.SetFocus();
        bool focused;
        using (context.Verifying())
        {
            focused = await WaitForAsync(() => FocusedOrNull() is { } now && IsInside(now, element), Timings.ChangeWait, cancel).ConfigureAwait(false);
        }
        if (!focused) return NotChanged(context, ExecMethod.UiAutomation, before?.Name, FocusedOrNull()?.Name);
        return ActOutcome.Done(ExecMethod.UiAutomation, Say.Name(SayKeys.FocusDone, context.TargetName), verified: true) with
        {
            StateBefore = before?.Name,
            StateAfter = context.TargetName,
        };
    }

    private async Task<ActOutcome> MoveAsync(ActContext context, bool next, CancellationToken cancel)
    {
        var before = FocusedOrNull();
        if (next) Platform.Input.Press(Key.Tab);
        else Platform.Input.Press(Key.Shift, Key.Tab);

        IUiElement? after = null;
        bool moved;
        using (context.Verifying())
        {
            moved = await WaitForAsync(() => (after = FocusedOrNull()) is { } now && (before is null || !now.SameAs(before)),
                Timings.ChangeWait, cancel).ConfigureAwait(false);
        }
        if (!moved) return NotChanged(context, ExecMethod.Keyboard, before?.Name, before?.Name);
        return ActOutcome.Done(ExecMethod.Keyboard, Say.Name(SayKeys.FocusDone, after!.Name), verified: true) with
        {
            StateBefore = before?.Name,
            StateAfter = after.Name,
            Undo = Undo.Of(IntentAction.Focus, ("direction", next ? "previous" : "next")),
        };
    }

    /// <summary>The element or one of its descendants has focus.</summary>
    private static bool IsInside(IUiElement focused, IUiElement target)
    {
        var current = focused;
        for (var depth = 0; current is not null && depth < 30; depth++, current = current.Parent)
        {
            if (current.SameAs(target)) return true;
        }
        return false;
    }
}

/// <summary>
/// scroll: args.direction up / down, args.amount lines (default 1). Uses the target's Scroll
/// pattern, else the nearest scrollable ancestor of the focused element, else the first
/// scrollable element in the window, else the mouse wheel over the window. Already at 0 or 100 = already.
/// </summary>
public sealed class ScrollHandler(ActPlatform platform) : OsHandler(platform)
{
    protected override async Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        var down = context.Arg("direction")?.ToLowerInvariant() != "up";
        var direction = down ? "down" : "up";
        var amount = Math.Clamp(context.IntArg("amount") ?? 1, 1, 50);

        var kind = ActionTargets.Classify(context);
        var target = await Resolver.ResolveAsync(context, kind, cancel).ConfigureAwait(false);
        if (kind == TargetKind.Control && target is null)
        {
            return ActOutcome.Failed(ActionErrors.TargetGone, Say.Name(SayKeys.FailedTargetGone, context.TargetName));
        }

        var scrollable = target?.VerticalScrollPercent is not null ? target : null;
        scrollable ??= ScrollableAncestor(FocusedOrNull());
        scrollable ??= Platform.ForegroundWindow() is { } window ? Platform.Tree.FindFirstScrollable(window) : null;
        if (scrollable?.VerticalScrollPercent is not { } before) return WithTheWheel(context, down, amount) ?? PatternMissing(context);

        if (down ? before >= 99.95 : before <= 0.05)
        {
            return ActOutcome.Already(ExecMethod.UiAutomation, Say.Of(SayKeys.ScrollAlready, ("direction", direction)), Percent(before));
        }
        for (var i = 0; i < amount; i++) scrollable.ScrollVertical(down);

        double? after = null;
        bool moved;
        using (context.Verifying())
        {
            moved = await WaitForAsync(() => (after = scrollable.VerticalScrollPercent) is { } now && Math.Abs(now - before) > 0.01,
                Timings.ChangeWait, cancel).ConfigureAwait(false);
        }
        if (!moved) return NotChanged(context, ExecMethod.UiAutomation, Percent(before), after is { } a ? Percent(a) : null);
        return ActOutcome.Done(ExecMethod.UiAutomation, Say.Of(SayKeys.ScrollDone, ("direction", direction), ("amount", amount)), verified: true) with
        {
            StateBefore = Percent(before),
            StateAfter = Percent(after!.Value),
            Undo = Undo.Of(IntentAction.Scroll, ("direction", down ? "up" : "down"), ("amount", amount)),
        };
    }

    /// <summary>
    /// Nothing in the window says that it scrolls (the Microsoft Store, 28 Dec 2026): the mouse wheel over its middle, as a hand would. Whether anything
    /// moved is not known then, so it is not called checked. Null: another window is over that spot, or there is no mouse.
    /// </summary>
    private ActOutcome? WithTheWheel(ActContext context, bool down, int amount)
    {
        if (Platform.Pointer is not { } pointer || Windows.Foreground() is not (var front and not 0) || pointer.VisibleRect(front) is not { Count: 4 } r) return null;
        var (x, y) = (r[0] + r[2] / 2, r[1] + r[3] / 2);
        if (pointer.WindowAt(x, y) is not (var under and not 0) || under != front && Windows.ProcessIdOf(under) != Windows.ProcessIdOf(front)) return null;
        var notches = Math.Max(3, amount);
        if (!pointer.Wheel(x, y, down ? -notches : notches)) return null;
        context.Note($"nothing says that it scrolls: wheel {(down ? "down" : "up")} {notches} at {x},{y}");
        return ActOutcome.Done(ExecMethod.Mouse, Say.Of(SayKeys.ScrollDone, ("direction", down ? "down" : "up"), ("amount", amount)), verified: null);
    }

    private static IUiElement? ScrollableAncestor(IUiElement? start)
    {
        var current = start;
        for (var depth = 0; current is not null && depth < 30; depth++, current = current.Parent)
        {
            if (current.VerticalScrollPercent is not null) return current;
        }
        return null;
    }
}

/// <summary>
/// click_number: control "cN" (an invoke, Part 2 resolved the target), or, with args.grid (Week 3),
/// a cell of the mouse grid.
/// </summary>
public sealed class ClickNumberHandler(IActionHandler invoke, IActionHandler grid, IActionHandler? point = null) : IActionHandler
{
    public Task<ActOutcome> ExecuteAsync(ActContext context, CancellationToken cancel) =>
        context.Intent.Args["grid"] is System.Text.Json.Nodes.JsonValue g && g.TryGetValue<bool>(out var isGrid) && isGrid
            ? grid.ExecuteAsync(context, cancel)
            : point is not null && context.Intent.Target is null && context.Intent.Args["point"] is System.Text.Json.Nodes.JsonArray
                ? point.ExecuteAsync(context, cancel)
                : invoke.ExecuteAsync(context, cancel);
}

/// <summary>
/// Vision, Week 2 (17 Dec 2026): a click at a point the vision model chose where no control was
/// (click_number with no target and args.point [x, y] in physical screen pixels; args.window_rect,
/// the window's visible frame when the image was taken; args.name, what is there). Refused
/// (target_gone) when the window in front has moved or resized since, the point is outside it, or
/// another window covers the spot. Checked as invoke is: the foreground window, the window count or
/// the focus changes within ChangeWait; otherwise done, verified false.
/// </summary>
public sealed class PointHandler(ActPlatform platform) : OsHandler(platform)
{
    protected override async Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        if (Platform.Pointer is not { } pointer) return ActOutcome.NotSupported(context.Intent.Action);
        if (context.Intent.Args["point"] is not System.Text.Json.Nodes.JsonArray { Count: 2 } p) return Refused(context, "no point given");
        var x = p[0]!.GetValue<int>();
        var y = p[1]!.GetValue<int>();
        var foreground = Windows.Foreground();
        if (foreground == 0) return Refused(context, "no window is in front");
        var visible = pointer.VisibleRect(foreground);
        if (context.Intent.Args["window_rect"] is System.Text.Json.Nodes.JsonArray { Count: 4 } then && visible is { Count: 4 } now
            && !Enumerable.Range(0, 4).All(i => Math.Abs(then[i]!.GetValue<int>() - now[i]) <= InvokeHandler.SamePlaceTolerance))
        {
            return Refused(context, "the window moved or changed size since it was looked at");
        }
        if (visible is { Count: 4 } r && (x < r[0] || y < r[1] || x >= r[0] + r[2] || y >= r[1] + r[3]))
        {
            return Refused(context, "the point is outside the window in front");
        }
        if (Platform.Overlay is { IsShown: true } overlay)
        {
            overlay.Hide();
            await Task.Delay(Timings.Poll, cancel).ConfigureAwait(false);
        }
        var under = pointer.WindowAt(x, y);
        if (under == 0 || (under != foreground && Windows.ProcessIdOf(under) != Windows.ProcessIdOf(foreground)))
        {
            return Refused(context, $"another window is over that spot ({InvokeHandler.Covering(Windows, under)})");
        }

        var windowCount = Windows.TopLevelWindows().Count;
        var focused = FocusedOrNull();
        Platform.Watch?.Before(context.Intent.IntentId);
        if (!pointer.Click(x, y)) return ActOutcome.Failed(ActionErrors.NotChanged, CheckFailed(context, "Windows did not take the click"), ExecMethod.Mouse);
        context.Note($"clicked at {x},{y} (vision point)");
        bool changed;
        using (context.Verifying())
        {
            changed = await ClickChangedAsync(context, () =>
                Windows.Foreground() != foreground
                || Windows.TopLevelWindows().Count != windowCount
                || (FocusedOrNull() is { } now && (focused is null || !now.SameAs(focused))), cancel).ConfigureAwait(false);
        }
        return ActOutcome.Done(ExecMethod.Mouse, Say.Name(SayKeys.InvokeDone, Name(context)), verified: changed);
    }

    private static string Name(ActContext context) => context.Arg("name") is { Length: > 0 } name ? name : "that spot";

    private static ActOutcome Refused(ActContext context, string why)
    {
        context.Note($"not clicked: {why}");
        return ActOutcome.Failed(ActionErrors.TargetGone, Say.Name(SayKeys.FailedTargetGone, Name(context)));
    }
}

/// <summary>
/// Week 3 (16 Dec 2026): a number while the mouse grid is shown. args.zoom (a bare number): zoom
/// into the cell, unless it is too small to split, then click it. Otherwise click the cell's
/// centre, take the grid down, and check as invoke does (the window, the window count or the focus
/// changes). Refused (target_gone) when another window now covers the spot or the window in front is
/// not the one the grid was laid over.
/// </summary>
public sealed class GridHandler(ActPlatform platform) : OsHandler(platform)
{
    protected override async Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        var number = context.Intent.Args["number"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<int>(out var n) ? n : 0;
        if (Platform.Grid is not { } grid || Platform.Pointer is not { } pointer || Platform.Overlay is not { } overlay)
        {
            return ActOutcome.NotSupported(IntentAction.ClickNumber);
        }
        if (!grid.IsActive || !overlay.GridShown || grid.Cell(number) is not { } cell)
        {
            return ActOutcome.Failed(ActionErrors.TargetGone, Say.Of(SayKeys.FailedNoSuchNumber, ("number", number)));
        }

        var zoom = context.Intent.Args["zoom"] is System.Text.Json.Nodes.JsonValue z && z.TryGetValue<bool>(out var wantsZoom) && wantsZoom;
        if (zoom && grid.Zoom(number) is { } cells)
        {
            overlay.ShowGrid(cells);
            return ActOutcome.Done(ExecMethod.Internal, Say.Of(SayKeys.GridZoomed, ("number", number))) with { StateAfter = "zoomed" };
        }

        var foreground = Windows.Foreground();
        if (foreground != grid.Window)
        {
            context.Note("not clicked: the window in front is not the one the grid was laid over");
            return ActOutcome.Failed(ActionErrors.TargetGone, Say.Of(SayKeys.FailedNoSuchNumber, ("number", number)));
        }
        var (x, y) = PerceptionFusion.ClickPoint(cell);
        overlay.Hide(); // the grid goes before the click, as in Voice Access
        grid.Stop();
        await Task.Delay(Timings.Poll, cancel).ConfigureAwait(false);
        var under = pointer.WindowAt(x, y);
        if (under == 0 || (under != foreground && Windows.ProcessIdOf(under) != Windows.ProcessIdOf(foreground)))
        {
            context.Note("not clicked: another window is over that spot");
            return ActOutcome.Failed(ActionErrors.TargetGone, Say.Of(SayKeys.FailedNoSuchNumber, ("number", number)));
        }

        var windowCount = Windows.TopLevelWindows().Count;
        var focused = FocusedOrNull();
        Platform.Watch?.Before(context.Intent.IntentId);
        if (!pointer.Click(x, y)) return ActOutcome.Failed(ActionErrors.NotChanged, CheckFailed(context, "Windows did not take the click"), ExecMethod.Mouse);
        context.Note($"clicked grid cell {number} at {x},{y}");
        bool changed;
        using (context.Verifying())
        {
            changed = await ClickChangedAsync(context, () =>
                Windows.Foreground() != foreground
                || Windows.TopLevelWindows().Count != windowCount
                || (FocusedOrNull() is { } now && (focused is null || !now.SameAs(focused))), cancel).ConfigureAwait(false);
        }
        return ActOutcome.Done(ExecMethod.Mouse, Say.Of(SayKeys.GridClicked, ("number", number)), verified: changed);
    }
}
