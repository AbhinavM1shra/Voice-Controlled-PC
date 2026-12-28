using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Config;
using Assistant.Understand.Text;

namespace Assistant.Understand.Assist;

/// <summary>
/// 23 Dec 2026, two ideas from OpenSkyDrive for the steps of a plan, both made when a step is sent, so what the model
/// writes, the read-back and the plan's own list of steps stay as they were. act.check_field: type_text carries the field
/// the plan clicked before it. act.one_step_search: the steps of a web search are sent as one.
/// </summary>
public sealed partial class SlmEscalation
{
    private readonly ActConfig _act;

    /// <summary>On type_text: the field the plan clicked before, {name, control_type, rect, alone} (Block 10's TypingField.Arg).</summary>
    public const string IntoArg = "into";

    /// <summary>On open: what to type into a browser's address bar (Block 10's WebSearch.Arg).</summary>
    public const string WebArg = "web";

    /// <summary>On open with <see cref="WebArg"/>: in a new tab (Block 10's WebSearch.NewTabArg).</summary>
    public const string NewTabArg = "new_tab";

    /// <summary>How many of the plan's steps the intent does, when more than one.</summary>
    public const string TogetherArg = "plan_together";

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
        if (run.Together > 1) run.Field = null;
        else if (bound.Action == IntentAction.TypeText)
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

    // ---- act.one_step_search -----------------------------------------------------------------

    private static readonly HashSet<string> BrowserNames = new(StringComparer.Ordinal)
    {
        "chrome", "google chrome", "edge", "microsoft edge", "firefox", "mozilla firefox", "brave", "brave browser", "opera", "vivaldi",
    };

    private static bool InBrowser(ScreenSnapshot screen) =>
        Dictation.Formatting.DictationMode.Browsers.Contains(DictationYaml.Process(screen.FocusedApp.Process));

    /// <summary>
    /// The steps from the current one on are a web search as the model writes it (open a browser, unless one is in front;
    /// Ctrl+T or Ctrl+L; the words; Enter): one intent that does them all, and how many it does. Null: not one.
    /// </summary>
    private (BoundStep Step, int Count)? WebSearchFrom(PlanRun run, BoundStep first, ScreenSnapshot screen)
    {
        if (!_act.OneStepSearch || run.OneByOne || run.GoingBack is not null) return null;
        var at = run.Current;
        string? app = null;
        if (first.Action is IntentAction.OpenApp or IntentAction.SwitchApp)
        {
            app = first.Args["app"]?.GetValue<string>();
            if (app is null || !BrowserNames.Contains(TextNorm.Simplify(app))) return null;
            at++;
        }
        else if (!InBrowser(screen)) return null;
        if (run.Steps.Count < at + 3) return null;
        var (keys, words, enter) = (run.Steps[at], run.Steps[at + 1], run.Steps[at + 2]);
        if (KeysOnce(keys) is not ("ctrl+t" or "ctrl+l") || KeysOnce(enter) != "enter" || words.Tool != SlmPlanner.TypeText
            || RawText(words)?.Trim() is not { Length: > 0 } text || text.Contains('\n') || text.Contains('\r')) return null;
        var args = new JsonObject { [WebArg] = text, [NewTabArg] = KeysOnce(keys) == "ctrl+t" };
        if (app is not null) args["app"] = app;
        return (new BoundStep(IntentAction.Open, null, args), at + 3 - run.Current);
    }

    private static string? KeysOnce(PlannedStep step) => step.Tool == SlmPlanner.PressKeys && SlmPlanner.Times(step) is null or 1 ? NormalKeys(step.Text("keys")) : null;
}
