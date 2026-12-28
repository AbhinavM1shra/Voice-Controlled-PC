using Assistant.Act.Execution;
using Assistant.Act.Platform;
using Assistant.Contracts;

namespace Assistant.Act.Resolve;

/// <summary>What an intent acts on.</summary>
public enum TargetKind
{
    /// <summary>Nothing named (open_app, switch_app).</summary>
    None,
    /// <summary>The foreground window.</summary>
    Window,
    /// <summary>The element with keyboard focus.</summary>
    FocusedField,
    /// <summary>A named control in the foreground window.</summary>
    Control,
    /// <summary>Screen perception, Week 2: a place on screen (text OCR read): clicked by position, no element.</summary>
    Point,
}

/// <summary>Decides the <see cref="TargetKind"/> for an intent. Mirrors the target column of data/commands.yaml.</summary>
public static class ActionTargets
{
    /// <summary>Commands whose target in commands.yaml is focused_window.</summary>
    private static readonly HashSet<IntentAction> WindowActions =
        [IntentAction.CloseWindow, IntentAction.MinimizeWindow, IntentAction.GoBack, IntentAction.MaximizeWindow, IntentAction.RestoreWindow];

    /// <summary>Commands (and dictation) whose target in commands.yaml is focused_field.</summary>
    private static readonly HashSet<IntentAction> FieldActions =
    [
        IntentAction.Select, IntentAction.Delete, IntentAction.Copy, IntentAction.Paste, IntentAction.Undo, IntentAction.Cut, IntentAction.Redo,
        IntentAction.Restore, IntentAction.ListStart, IntentAction.ListNext, IntentAction.ListEnd,
        IntentAction.Indent, IntentAction.Outdent, IntentAction.NewParagraph, IntentAction.NewLine, IntentAction.TypeText,
    ];

    public static TargetKind Classify(ActContext context)
    {
        var intent = context.Intent;
        var target = intent.Target;
        if (target is not null && string.Equals(target.ControlType, "Window", StringComparison.OrdinalIgnoreCase)) return TargetKind.Window;
        if (WindowActions.Contains(intent.Action)) return TargetKind.Window;
        if (FieldActions.Contains(intent.Action)) return TargetKind.FocusedField;
        if (intent.Action == IntentAction.Focus && context.Arg("direction") is not null) return TargetKind.FocusedField;
        if (target is null) return intent.Action == IntentAction.Scroll ? TargetKind.Window : TargetKind.None;
        if (intent.Action is IntentAction.Invoke or IntentAction.ClickNumber && context.TargetControl is { } seen && PerceptionFusion.ByPosition(seen))
        {
            return TargetKind.Point;
        }
        // 23 Dec 2026: with two fields of that name, the one with the keyboard may not be the one meant: found by its place.
        if (context.Snapshot is { FocusedField: { } field } on && field.Name == target.Name && field.ControlType == target.ControlType
            && on.Controls.Count(c => c.Name == target.Name && c.ControlType == target.ControlType) < 2)
        {
            return TargetKind.FocusedField;
        }
        return TargetKind.Control;
    }
}

/// <summary>Finds the element an intent acts on.</summary>
public interface IElementResolver
{
    /// <summary>Null: not found (target_gone).</summary>
    Task<IUiElement?> ResolveAsync(ActContext context, TargetKind kind, CancellationToken cancel);
}

/// <summary>
/// Window: the foreground window. FocusedField: the focused element. Control: when the intent's
/// snapshot is still current, its control's automation_id; the foreground window is searched by
/// automation_id + control type, then name + control type, then name alone, until
/// <see cref="ActTimings.FindTimeout"/>. When several match, the one where the target was seen
/// (<see cref="SameNamed"/>); when none is clearly there, not found.
/// </summary>
public sealed class ElementResolver(ActPlatform platform) : IElementResolver
{
    public async Task<IUiElement?> ResolveAsync(ActContext context, TargetKind kind, CancellationToken cancel) => kind switch
    {
        TargetKind.Window => platform.ForegroundWindow(),
        TargetKind.FocusedField => platform.Tree.FocusedElement(),
        TargetKind.Control => await FindControlAsync(context, cancel).ConfigureAwait(false),
        _ => null,
    };

    public static IReadOnlyList<ElementQuery> Queries(ActContext context)
    {
        var target = context.Intent.Target;
        if (target is null) return [];
        var type = string.IsNullOrWhiteSpace(target.ControlType) ? null : target.ControlType;
        var automationId = context.Snapshot?.Controls.FirstOrDefault(c => c.Id == target.ControlId)?.AutomationId;

        var queries = new List<ElementQuery>();
        if (!string.IsNullOrEmpty(automationId)) queries.Add(new ElementQuery(automationId, null, type));
        if (target.Name.Length > 0)
        {
            if (type is not null) queries.Add(new ElementQuery(null, target.Name, type));
            queries.Add(new ElementQuery(null, target.Name, null));
        }
        return queries;
    }

    private async Task<IUiElement?> FindControlAsync(ActContext context, CancellationToken cancel)
    {
        var queries = Queries(context);
        if (queries.Count == 0) return null;
        if (!context.SnapshotMatches) context.Note("snapshot is not current: finding the target by name");

        string? unsure = null;
        var found = await Waits.UntilAsync(() =>
        {
            unsure = null;
            if (platform.ForegroundWindow() is not { } root) return null;
            var seenAt = SeenAt(context);
            foreach (var query in queries)
            {
                if (seenAt is null)
                {
                    if (platform.Tree.FindFirst(root, query) is { } first) return first;
                    continue;
                }
                var all = platform.Tree.FindAll(root, query);
                if (all.Count == 0) continue;
                if (SameNamed.Nearest(all, context.Intent.Target!.Name, seenAt) is { } nearest)
                {
                    if (all.Count > 1) context.Note($"{all.Count} controls match: the one where it was seen");
                    return nearest.Element;
                }
                // The looser queries only find more of them.
                unsure = $"not used: {all.Count} controls match and none is clearly the one that was seen";
                return null;
            }
            return null;
        }, platform.Timings.FindTimeout, platform.Timings.Poll, cancel).ConfigureAwait(false);
        if (found is null && unsure is not null) context.Note(unsure);
        return found;
    }

    /// <summary>
    /// Where the target should be now: its place in the snapshot the intent was made from, moved with the window.
    /// Null when that is not known, or with act.same_named off.
    /// </summary>
    private IReadOnlyList<int>? SeenAt(ActContext context)
    {
        if (!platform.SameNamed || context.TargetControl is not { } seen || !ScreenRect.IsUsable(seen.Rect)) return null;
        if (context.TargetWindowRect is not { Count: 4 } then || platform.Pointer?.WindowRect(platform.Windows.Foreground()) is not { Count: 4 } now) return seen.Rect;
        return [seen.Rect[0] + now[0] - then[0], seen.Rect[1] + now[1] - then[1], seen.Rect[2], seen.Rect[3]];
    }
}

/// <summary>
/// 23 Dec 2026 (an idea from OpenSkyDrive): two rows each with a "Delete" button. Which of several controls that
/// match by name is the one that was on the screen when the words were understood. No UI Automation here.
/// </summary>
public static class SameNamed
{
    /// <summary>This close (pixels, centre to centre) is the same place.</summary>
    public const double SamePlace = 12;

    /// <summary>
    /// The one of <paramref name="found"/> nearest to <paramref name="seenAt"/>, those named exactly
    /// <paramref name="name"/> first (rows of a list often share an automation id). Null when it cannot be told: the
    /// nearest has moved, and another is less than twice as far away.
    /// </summary>
    public static FoundElement? Nearest(IReadOnlyList<FoundElement> found, string name, IReadOnlyList<int> seenAt)
    {
        var named = found.Where(f => string.Equals(f.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        if (named.Count > 0) found = named;
        if (found.Count <= 1) return found.FirstOrDefault();
        var placed = found.Where(f => ScreenRect.IsUsable(f.Rect)).Select(f => (Found: f, Away: Away(f.Rect!, seenAt))).OrderBy(f => f.Away).ToList();
        if (placed.Count == 0) return found[0]; // no places to tell them apart by: the first, as before
        if (placed.Count == 1 || placed[0].Away <= SamePlace || placed[0].Away * 2 < placed[1].Away) return placed[0].Found;
        return null;
    }

    private static double Away(IReadOnlyList<int> a, IReadOnlyList<int> b)
    {
        var (ax, ay) = ScreenRect.Centre(a);
        var (bx, by) = ScreenRect.Centre(b);
        return Math.Sqrt(((ax - bx) * (ax - bx)) + ((ay - by) * (ay - by)));
    }

    /// <summary>The same control reported twice: the middle of each is inside the other.</summary>
    public static bool SameSpot(IReadOnlyList<int> a, IReadOnlyList<int> b)
    {
        if (!ScreenRect.IsUsable(a) || !ScreenRect.IsUsable(b)) return true;
        var (ax, ay) = ScreenRect.Centre(a);
        var (bx, by) = ScreenRect.Centre(b);
        return ScreenRect.Contains(a, bx, by) && ScreenRect.Contains(b, ax, ay);
    }
}
