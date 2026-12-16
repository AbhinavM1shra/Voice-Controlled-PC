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
        return await FlipAsync(context, element!, context.Arg("state"), cancel).ConfigureAwait(false);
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

        ExecMethod method;
        if (element!.CanInvoke)
        {
            method = ExecMethod.UiAutomation;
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

        bool changed;
        using (context.Verifying())
        {
            changed = await WaitForAsync(() =>
                Windows.Foreground() != foreground
                || Windows.TopLevelWindows().Count != windowCount
                || (!uiaBusy && FocusMoved(focused)), Timings.ChangeWait, cancel).ConfigureAwait(false);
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
            if (!InFront(pointer.WindowAt(x, y), foreground)) return Gone(context, "another window is over that spot");
        }

        var windowCount = Windows.TopLevelWindows().Count;
        var focused = FocusedOrNull();
        if (!pointer.Click(x, y)) return ActOutcome.Failed(ActionErrors.NotChanged, CheckFailed(context, "Windows did not take the click"), ExecMethod.Mouse);
        context.Note($"clicked at {x},{y} ({seen.Source ?? "uia"} target)");

        bool changed;
        using (context.Verifying())
        {
            changed = await WaitForAsync(() =>
                Windows.Foreground() != foreground
                || Windows.TopLevelWindows().Count != windowCount
                || FocusMoved(focused), Timings.ChangeWait, cancel).ConfigureAwait(false);
        }
        return ActOutcome.Done(ExecMethod.Mouse, Say.Name(SayKeys.InvokeDone, context.TargetName), verified: changed);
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
/// scrollable element in the window. Already at 0 or 100 = already.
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
        if (scrollable?.VerticalScrollPercent is not { } before) return PatternMissing(context);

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
