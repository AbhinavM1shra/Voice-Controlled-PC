using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Act.Platform;
using Assistant.Contracts;

namespace Assistant.Act.Handlers;

/// <summary>The field a plan clicked just before it types (intent arg <c>into</c>), as the screen listed it then.</summary>
/// <param name="Rect">Where it was, in screen pixels; null when not known.</param>
/// <param name="Alone">No other control of its type had its name.</param>
public sealed record ClickedField(string Name, string ControlType, IReadOnlyList<int>? Rect, bool Alone);

/// <summary>
/// 23 Dec 2026 (understand.yaml act.check_field, an idea from OpenSkyDrive): a plan that clicks a field and then
/// types used to type wherever the cursor was, so a click that missed put the words in another box. Now the field has
/// to have the cursor: waited for, then given it once, else nothing is typed. When UI Automation cannot say what has
/// the cursor, the words are typed as before. Dictation never comes here: only a plan's type_text carries the arg.
/// </summary>
public sealed class TypingField(ActPlatform platform, ClickedField field)
{
    /// <summary>The intent arg: {name, control_type, rect?, alone}.</summary>
    public const string Arg = "into";

    private static readonly HashSet<string> TakesText = new(StringComparer.OrdinalIgnoreCase) { "Edit", "ComboBox", "Document" };

    /// <summary>A control of this type can be typed into.</summary>
    public static bool IsTextField(string controlType) => TakesText.Contains(controlType);

    /// <summary>The field the intent names, or null: type wherever the cursor is.</summary>
    public static ClickedField? Of(ActContext context)
    {
        if (context.Intent.Action != IntentAction.TypeText || context.Intent.Args[Arg] is not JsonObject into) return null;
        static string Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
        var rect = into["rect"] is JsonArray { Count: 4 } r && r.All(n => n is JsonValue v && v.TryGetValue<int>(out _)) ? r.Select(n => n!.GetValue<int>()).ToArray() : null;
        return new ClickedField(Text(into["name"]), Text(into["control_type"]), rect, into["alone"] is JsonValue a && a.TryGetValue<bool>(out var alone) && alone);
    }

    /// <summary>Null: type now. Else nothing was typed, and why.</summary>
    public async Task<ActOutcome?> ReachAsync(ActContext context, CancellationToken cancel)
    {
        bool? inside;
        using (context.Verifying()) inside = await WaitAsync(platform.Timings.FieldWait, cancel).ConfigureAwait(false);
        if (inside == false && Find() is { } element)
        {
            context.Note("the clicked field did not have the cursor: given it");
            try
            {
                element.SetFocus();
            }
            catch (Exception e) when (e is ActException or InvalidOperationException)
            {
                context.Note($"it did not take it ({e.GetType().Name})");
            }
            using (context.Verifying()) inside = await WaitAsync(platform.Timings.ChangeWait, cancel).ConfigureAwait(false);
        }
        if (inside == true) return null;
        if (inside is null)
        {
            context.Note("cannot tell what has the cursor: typed anyway");
            return null;
        }
        // In quotation marks, as every name: the app keeps those out of its log ("Message Rahul Sharma").
        var why = $"the cursor is not in {(field.Name.Length > 0 ? $"“{field.Name}”" : "that field")}";
        context.Note(why);
        return ActOutcome.Failed(ActionErrors.FieldNotFocused, OsHandler.CheckFailed(context, why));
    }

    /// <summary>True as soon as the field has the cursor; else, when the time is up, false (something else has it) or null (not known).</summary>
    private async Task<bool?> WaitAsync(TimeSpan wait, CancellationToken cancel)
    {
        bool? last = null;
        await Waits.UntilAsync(() => (last = HasCursor()) == true, wait, platform.Timings.Poll, cancel).ConfigureAwait(false);
        return last;
    }

    private bool? HasCursor()
    {
        try
        {
            if (platform.Tree.FocusedElement() is not { } focused) return null;
            // The part of the field that takes the text can be inside the control that was listed.
            var current = focused;
            for (var up = 0; current is not null && up < 4; up++, current = current.Parent)
            {
                if (IsField(current, isFocused: up == 0)) return true;
            }
            return false;
        }
        catch (ActException)
        {
            return null;
        }
    }

    private bool IsField(IUiElement element, bool isFocused)
    {
        var type = element.ControlType;
        var rect = element.Rect;
        var placed = ScreenRect.IsUsable(rect) && ScreenRect.IsUsable(field.Rect);
        var there = placed && SameName.IsThere(rect!, field.Rect!);
        // Its name can go once it has the cursor (a hint such as "Search"), so its place is enough.
        if (there && (isFocused ? IsTextField(type) : string.Equals(type, field.ControlType, StringComparison.OrdinalIgnoreCase))) return true;
        return (field.Alone || !placed) && string.Equals(type, field.ControlType, StringComparison.OrdinalIgnoreCase)
            && field.Name.Length > 0 && string.Equals(UiText.Clean(element.Name), UiText.Clean(field.Name), StringComparison.OrdinalIgnoreCase);
    }

    private IUiElement? Find()
    {
        if (field.Name.Length == 0) return null;
        try
        {
            if (platform.ForegroundWindow() is not { } root) return null;
            var query = new ElementQuery(null, field.Name, field.ControlType);
            // Of several with its name the one at its place, or none (SameName, 25 Dec 2026).
            if (field.Rect is [var x, var y, > 0 and var width, > 0 and var height]) return platform.Tree.FindFirst(root, query with { At = (x, y, width, height) });
            return field.Alone ? platform.Tree.FindFirst(root, query) : null;
        }
        catch (ActException)
        {
            return null;
        }
    }
}
