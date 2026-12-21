using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Act.Platform;
using Assistant.Contracts;

namespace Assistant.Act.Handlers;

/// <summary>
/// Vision lane (18 Dec 2026): click_point, scroll_point, pointer_down, pointer_move and pointer_up, from pointing
/// ("click here", "right click this", "drag this here") and from gestures. They act at args.x, args.y (physical
/// pixels), after the usual pre-flight checks, through <see cref="IPointer"/>: every event carries
/// <see cref="OwnInput.Marker"/>. A point no window of the app in front covers is still clicked (pointing at a window
/// behind brings it up, as a click would), except over this process's own windows.
/// </summary>
public sealed class PointerHandler(ActPlatform platform) : OsHandler(platform)
{
    public static IReadOnlyList<IntentAction> Actions { get; } =
        [IntentAction.ClickPoint, IntentAction.ScrollPoint, IntentAction.PointerDown, IntentAction.PointerMove, IntentAction.PointerUp];

    protected override async Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        if (Platform.Pointer is not { } pointer) return ActOutcome.NotSupported(context.Intent.Action);
        if (context.IntArg("x") is not { } x || context.IntArg("y") is not { } y)
            return ActOutcome.Failed(ActionErrors.TargetGone, Say.Name(SayKeys.FailedTargetGone, context.TargetName));
        if (pointer.WindowAt(x, y) is var under and not 0 && Windows.ProcessIdOf(under) == Environment.ProcessId && context.Intent.Action != IntentAction.PointerMove)
        {
            // The status bar or the overlay of this assistant: never acted on.
            context.Note("not done: the point is on the assistant's own window");
            return ActOutcome.Blocked(ActionErrors.FocusChanged, Say.Name(SayKeys.FailedTargetGone, context.TargetName));
        }
        var button = context.Arg("button") is { Length: > 0 } b ? b : "left";
        var name = context.Intent.Target?.Name ?? "";
        switch (context.Intent.Action)
        {
            case IntentAction.ClickPoint:
            {
                var clicks = Math.Clamp(context.IntArg("clicks") ?? 1, 1, 2);
                var foreground = Windows.Foreground();
                var windowCount = Windows.TopLevelWindows().Count;
                var focused = FocusedOrNull();
                if (!pointer.Click(x, y, button, clicks)) return Refused(context);
                context.Note($"{button} click x{clicks} at {x},{y}");
                bool changed;
                using (context.Verifying())
                {
                    changed = await WaitForAsync(() => Windows.Foreground() != foreground || Windows.TopLevelWindows().Count != windowCount
                        || FocusMovedFrom(focused), Timings.ChangeWait, cancel).ConfigureAwait(false);
                }
                // A click on plain text, or a right click that opens a menu UI Automation does not report, may change
                // nothing it can see: done, verified only when something did.
                return ActOutcome.Done(ExecMethod.Mouse, Say.Name(SayKeys.InvokeDone, name.Length > 0 ? name : "the spot"), verified: changed ? true : null);
            }
            case IntentAction.ScrollPoint:
            {
                var down = context.Arg("direction") != "up";
                var amount = Math.Clamp(context.IntArg("amount") ?? 3, 1, 50);
                // args.modifier "ctrl" (21 Dec 2026, the pinch zoom gesture): Ctrl+wheel, zoom (up: in, down: out).
                var ctrl = context.Arg("modifier") == "ctrl";
                if (!(ctrl ? pointer.CtrlWheel(x, y, down ? -amount : amount) : pointer.Wheel(x, y, down ? -amount : amount))) return Refused(context);
                context.Note($"{(ctrl ? "ctrl+" : "")}wheel {(down ? "down" : "up")} {amount} at {x},{y}");
                return ActOutcome.Done(ExecMethod.Mouse, Say.Of(SayKeys.ScrollDone, ("direction", down ? "down" : "up"), ("amount", amount)));
            }
            case IntentAction.PointerDown:
                if (!pointer.Down(x, y, button)) return Refused(context);
                context.Note($"{button} button down at {x},{y}");
                return ActOutcome.Done(ExecMethod.Mouse, null);
            case IntentAction.PointerMove:
                if (!pointer.MoveTo(x, y)) return Refused(context);
                return ActOutcome.Done(ExecMethod.Mouse, null);
            case IntentAction.PointerUp:
                if (!pointer.Up(x, y, button)) return Refused(context);
                context.Note($"{button} button up at {x},{y}");
                return ActOutcome.Done(ExecMethod.Mouse, Say.Name(SayKeys.DragDone, name));
            default:
                return ActOutcome.NotSupported(context.Intent.Action);
        }
    }

    private bool FocusMovedFrom(IUiElement? before)
    {
        var now = FocusedOrNull();
        try
        {
            return now is not null && (before is null || !now.SameAs(before));
        }
        catch (ActException)
        {
            return false;
        }
    }

    private static ActOutcome Refused(ActContext context) =>
        ActOutcome.Failed(ActionErrors.NotChanged, Say.Name(SayKeys.FailedNotChanged, context.TargetName), ExecMethod.Mouse);
}

/// <summary>Vision lane: "what is this". Says the target's name and kind; touches nothing, so no pre-flight.</summary>
public sealed class DescribeHandler : IActionHandler
{
    public Task<ActOutcome> ExecuteAsync(ActContext context, CancellationToken cancel)
    {
        var target = context.Intent.Target;
        if (target is null || target.Name.Length == 0) return Task.FromResult(ActOutcome.Done(ExecMethod.Internal, null));
        var kind = context.Arg("kind") is { Length: > 0 } k ? k : target.ControlType.ToLowerInvariant();
        return Task.FromResult(ActOutcome.Done(ExecMethod.Internal,
            Say.Of(SayKeys.PointerDescribe, ("name", target.Name), ("control_type", target.ControlType), ("kind", kind))));
    }
}

/// <summary>
/// Vision lane: close_window with args.point ("close that"): the tab under the pointer (args.scope tab: a middle
/// click on it, which closes a tab in browsers, Notepad, Explorer and editors), or the window under it. The window in
/// front goes to the ordinary close_window handler; one behind is sent WM_CLOSE. Without args.point, close_window is
/// exactly as before. Block 9 has already asked, as it does for every close_window.
/// </summary>
public sealed class PointedCloseHandler(ActPlatform platform, IActionHandler plain) : IActionHandler
{
    private readonly PointedClose _pointed = new(platform, plain);

    /// <summary>Without args.point: the ordinary close_window handler, untouched (its own pre-flight, once).</summary>
    public Task<ActOutcome> ExecuteAsync(ActContext context, CancellationToken cancel) =>
        context.Intent.Args["point"] is JsonArray { Count: 2 } && platform.Pointer is not null
            ? _pointed.ExecuteAsync(context, cancel)
            : plain.ExecuteAsync(context, cancel);
}

/// <summary>"close that" with a point: after the pre-flight checks.</summary>
internal sealed class PointedClose(ActPlatform platform, IActionHandler plain) : OsHandler(platform)
{
    protected override async Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        var point = (JsonArray)context.Intent.Args["point"]!;
        var pointer = Platform.Pointer!;
        var x = point[0]!.GetValue<int>();
        var y = point[1]!.GetValue<int>();
        var under = pointer.WindowAt(x, y);
        if (under == 0) return ActOutcome.Failed(ActionErrors.TargetGone, Say.Name(SayKeys.FailedTargetGone, context.TargetName));
        if (context.Arg("scope") == "tab")
        {
            var titleBefore = Windows.TopLevelWindows().FirstOrDefault(w => w.Handle == under)?.Title;
            if (!pointer.Click(x, y, "middle", 1)) return ActOutcome.Failed(ActionErrors.NotChanged, Say.Name(SayKeys.FailedNotChanged, context.TargetName), ExecMethod.Mouse);
            context.Note($"middle click on the tab at {x},{y}");
            bool changed;
            using (context.Verifying())
            {
                changed = await WaitForAsync(() => !Windows.Exists(under) || Windows.TopLevelWindows().FirstOrDefault(w => w.Handle == under)?.Title != titleBefore,
                    Timings.ChangeWait, cancel).ConfigureAwait(false);
            }
            return ActOutcome.Done(ExecMethod.Mouse, Say.Name(SayKeys.InvokeDone, context.TargetName), verified: changed ? true : null);
        }
        // The window in front: the ordinary close (its own checks run again; they pass, as these did).
        if (under == Windows.Foreground()) return await plain.ExecuteAsync(context, cancel).ConfigureAwait(false);
        Windows.PostClose(under);
        context.Note("WM_CLOSE to the window under the pointer (not the one in front)");
        bool gone;
        using (context.Verifying())
        {
            gone = await WaitForAsync(() => !Windows.Exists(under), Timings.CloseWait, cancel).ConfigureAwait(false);
        }
        return gone
            ? ActOutcome.Done(ExecMethod.Win32, Say.App(SayKeys.WindowClosed, context.TargetName), verified: true)
            : ActOutcome.Done(ExecMethod.Win32, Say.App(SayKeys.CloseStillOpen, context.TargetName), verified: false);
    }
}
