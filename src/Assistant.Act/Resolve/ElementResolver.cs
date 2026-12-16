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
        if (context.Snapshot?.FocusedField is { } field && field.Name == target.Name && field.ControlType == target.ControlType)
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
/// <see cref="ActTimings.FindTimeout"/>.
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

        return await Waits.UntilAsync(() =>
        {
            if (platform.ForegroundWindow() is not { } root) return null;
            foreach (var query in queries)
            {
                if (platform.Tree.FindFirst(root, query) is { } found) return found;
            }
            return null;
        }, platform.Timings.FindTimeout, platform.Timings.Poll, cancel).ConfigureAwait(false);
    }
}
