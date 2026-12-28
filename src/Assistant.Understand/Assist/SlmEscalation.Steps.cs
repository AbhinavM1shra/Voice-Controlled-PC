using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Config;

namespace Assistant.Understand.Assist;

/// <summary>
/// 23 Dec 2026, an idea from OpenSkyDrive for the steps of a plan, made when a step is sent, so what the model
/// writes, the read-back and the plan's own list of steps stay as they were. act.check_field: type_text carries the field
/// the plan clicked before it.
/// </summary>
public sealed partial class SlmEscalation
{
    private readonly ActConfig _act;

    /// <summary>On type_text: the field the plan clicked before, {name, control_type, rect, alone} (Block 10's TypingField.Arg).</summary>
    public const string IntoArg = "into";

    // ---- act.check_field ---------------------------------------------------------------------

    /// <summary>
    /// Keys after which the cursor is still in the field that was clicked. Not Enter or Tab: a list may open, the page
    /// may go, and what comes next is typed wherever the cursor went, as before.
    /// </summary>
    private static readonly HashSet<string> KeepsCursor = new(StringComparer.Ordinal)
    {
        "ctrl+a", "home", "end", "ctrl+home", "ctrl+end", "shift+home", "shift+end", "ctrl+shift+home", "ctrl+shift+end", "delete", "backspace", "ctrl+backspace", "ctrl+delete",
    };

    /// <summary>The step as it is sent, and what it does to the field the plan has its cursor in: a click on one sets it, typing carries it, most others end it.</summary>
    private BoundStep IntoField(PlanRun run, BoundStep bound, ScreenSnapshot screen)
    {
        if (!_act.CheckField) return bound;
        var step = run.Steps[run.Current];
        if (bound.Action == IntentAction.TypeText)
        {
            if (run.Field is not { } field) return bound;
            var args = (JsonObject)bound.Args.DeepClone();
            args[IntoArg] = field.DeepClone();
            if (RawText(step)?.Contains('\n') == true) run.Field = null; // an Enter in it may have sent it
            return bound with { Args = args };
        }
        else if (bound.Action is IntentAction.Invoke or IntentAction.Focus or IntentAction.ClickNumber) run.Field = FieldOf(bound.Target, screen);
        else if (!(bound.Action is IntentAction.Select or IntentAction.Format
            || bound.Action == IntentAction.PressKeys && KeepsCursor.Contains(NormalKeys(step.Text("keys"))))) run.Field = null;
        return bound;
    }

    /// <summary>
    /// The clicked control as args.into, when it is a text box UI Automation lists. Not a Document: a web page is one, and
    /// a click on it can put the cursor in any field deep inside it. Not a name OCR read: there is no control to look for.
    /// </summary>
    private static JsonObject? FieldOf(IntentTarget? target, ScreenSnapshot screen)
    {
        if (target?.ControlId is not { } id || screen.Controls.FirstOrDefault(c => c.Id == id) is not { Source: null, ControlType: "Edit" or "ComboBox" } control) return null;
        var into = new JsonObject
        {
            ["name"] = control.Name,
            ["control_type"] = control.ControlType,
            ["alone"] = screen.Controls.Count(c => c.ControlType == control.ControlType && string.Equals(c.Name, control.Name, StringComparison.OrdinalIgnoreCase)) == 1,
        };
        if (control.Rect is { Count: 4 } rect) into["rect"] = new JsonArray([.. rect.Select(v => (JsonNode?)JsonValue.Create(v))]);
        return into;
    }

    /// <summary>type_text's words with the spaces and Enters at their ends (<see cref="PlannedStep.Text"/> trims them).</summary>
    private static string? RawText(PlannedStep step) => step.Args["text"] is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;
}
