using System.Globalization;
using Assistant.Contracts;

namespace Assistant.Voice;

/// <summary>What was done, in the words of the page Activity: "Opened Word", "Typed 17 words in Notepad", "Couldn’t open Word".</summary>
public static class ActivityWords
{
    public const string Nothing = "Did nothing";

    /// <summary>More steps than this are counted, not named.</summary>
    private const int Named = 3;

    /// <summary>All steps of one request, as one line.</summary>
    /// <param name="app">The app that was in front when it was said.</param>
    public static string Of(IReadOnlyList<(Intent Intent, ActionResult Result)> steps, string app)
    {
        if (steps.Count == 0) return Nothing;
        var words = steps.Take(Named).Select((s, i) => Of(s.Intent, s.Result, i == 0 ? app : "")).Select((s, i) => i == 0 ? s : Small(s)).ToList();
        if (steps.Count > Named) words.Add($"and {steps.Count - Named} more");
        return string.Join(", ", words);
    }

    /// <summary>With --no-act: what it would have done.</summary>
    public static string Would(IReadOnlyList<Intent> intents) =>
        intents.Count == 0 ? Nothing : $"Would {string.Join(", ", intents.Take(Named).Select(i => Small(Plan(i))))}{(intents.Count > Named ? $", and {intents.Count - Named} more" : "")}";

    private static string Of(Intent intent, ActionResult result, string app) => result.Status switch
    {
        _ when result.Say?.Key == SayKeys.FailedNotCaught => Nothing,
        ActionStatus.Done or ActionStatus.Already => Did(intent, result, app),
        ActionStatus.NeedsConfirm => $"Asked first: {Small(Plan(intent))}",
        ActionStatus.Dropped or ActionStatus.Cancelled => $"Didn’t {Small(Plan(intent))}",
        _ => $"Couldn’t {Small(Plan(intent))}",
    };

    /// <summary>What it asks about: "Click Send", "Close Notepad".</summary>
    internal static string Asked(Intent intent) => Plan(intent);

    // The bar's words for what is about to be done, and better ones where those name the whole title of a window.
    private static string Plan(Intent intent) => intent.Action switch
    {
        _ when IsTyping(intent) => $"Type {Count(intent)}",
        _ when Assistant.Act.Safety.SafetyGate.IsQuitHost(intent) => BarFeed.Title(intent),
        IntentAction.CloseWindow => $"Close {Window(intent, "")}",
        IntentAction.MinimizeWindow => $"Minimize {Window(intent, "")}",
        IntentAction.MaximizeWindow => $"Maximize {Window(intent, "")}",
        IntentAction.Scroll or IntentAction.ScrollPoint => $"Scroll {Arg(intent, "direction")}".TrimEnd(),
        _ => BarFeed.Title(intent),
    };

    private static string Did(Intent intent, ActionResult result, string app)
    {
        var name = BarFeed.ShownName(intent) is { Length: > 0 } target ? target : null;
        if (IsTyping(intent)) return $"Typed {Count(intent)}{(app.Length > 0 ? $" in {app}" : "")}";
        return intent.Action switch
        {
            IntentAction.Open when Arg(intent, "web") is { Length: > 0 } web => BarFeed.IsAddress(web) ? $"Went to {web}" : "Searched the web",
            IntentAction.OpenApp or IntentAction.SwitchApp when result.Say?.Key == SayKeys.AppOpening => $"Opening {App(intent)}",
            IntentAction.SwitchApp when result.Say?.Key == SayKeys.AppOpened => $"Opened {App(intent)}",
            IntentAction.OpenApp or IntentAction.Open => $"Opened {App(intent) ?? "Settings"}",
            IntentAction.SwitchApp => $"Switched to {App(intent)}",
            _ when Assistant.Act.Safety.SafetyGate.IsQuitHost(intent) => BarFeed.Title(intent),
            IntentAction.CloseWindow => $"Closed {Window(intent, app)}",
            IntentAction.MinimizeWindow => $"Minimized {Window(intent, app)}",
            IntentAction.MaximizeWindow => $"Maximized {Window(intent, app)}",
            IntentAction.RestoreWindow => $"Made {Window(intent, app)} smaller again",
            IntentAction.Invoke or IntentAction.ClickPoint => $"Clicked {name ?? "there"}",
            IntentAction.ClickNumber => $"Clicked {name ?? $"number {Arg(intent, "number")}"}",
            IntentAction.Toggle => result.StateAfter is "on" or "off" ? $"Turned {name} {result.StateAfter}" : $"Changed {name}",
            IntentAction.Expand => $"Opened {name}",
            IntentAction.Collapse => $"Closed {name}",
            IntentAction.Focus => $"Went to {name}",
            IntentAction.SetValue => $"Filled in {name}",
            IntentAction.ScrollTo => $"Scrolled to {name}",
            IntentAction.Scroll or IntentAction.ScrollPoint => $"Scrolled {Arg(intent, "direction")}".TrimEnd(),
            IntentAction.GoBack => "Went back",
            IntentAction.Select => "Selected text",
            IntentAction.Copy => "Copied",
            IntentAction.Cut => "Cut",
            IntentAction.Paste => "Pasted",
            IntentAction.Delete => "Deleted",
            IntentAction.Undo => "Undid the last change",
            IntentAction.Redo => "Did it again",
            IntentAction.Restore => "Brought it back",
            IntentAction.PressKeys => "Pressed" + BarFeed.Title(intent)["Press".Length..],
            IntentAction.Stop => "Stopped",
            IntentAction.PauseListening => "Paused",
            IntentAction.SetMode when Assistant.Act.Safety.SafetyGate.HostSwitch(intent) is { } turned => CameraWords.Did(turned),
            IntentAction.SetMode => Arg(intent, "mode") switch
            {
                "sleep" => "Paused",
                "listening" => "Listened again",
                { Length: > 0 } mode => $"Changed to {mode} mode",
                _ => "Changed how it types",
            },
            IntentAction.ShowNumbers => BarFeed.Title(intent) switch { "Hide numbers" => "Took the numbers away", "Show grid" => "Showed the grid", _ => "Showed the numbers" },
            IntentAction.ShowChanges => "Showed the changes",
            IntentAction.CaptionsToggle => "Changed the captions",
            IntentAction.ListStart => Arg(intent, "list_type") == "numbered" ? "Started a numbered list" : "Started a list",
            IntentAction.ListNext => "Started the next item",
            IntentAction.ListEnd => "Ended the list",
            IntentAction.Indent => "Moved it in",
            IntentAction.Outdent => "Moved it out",
            IntentAction.NewLine => "Started a new line",
            IntentAction.NewParagraph => "Started a new paragraph",
            IntentAction.Format => Formatted(Arg(intent, "style"), Arg(intent, "scope")),
            IntentAction.SystemSet => $"Changed the {Setting(intent)}",
            IntentAction.SystemGet => $"Looked up the {Setting(intent)}",
            IntentAction.PointerDown or IntentAction.PointerMove or IntentAction.PointerUp => "Moved the mouse",
            IntentAction.Describe => $"Said what it is: {name}",
            IntentAction.AskUser => "Asked which one",
            _ => BarFeed.Title(intent),
        };
    }

    internal static bool IsTyping(Intent intent) => intent.Kind == IntentKind.Dictation || intent.Action == IntentAction.TypeText;

    internal static string? TextOf(Intent intent) => IsTyping(intent) ? Arg(intent, "text") : null;

    private static string Count(Intent intent) =>
        (TextOf(intent) ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Count(w => w.Any(char.IsLetterOrDigit)) is var words && words == 1 ? "1 word" : string.Create(CultureInfo.InvariantCulture, $"{words} words");

    // The spoken name is in small letters, the target's is as the app writes it.
    private static string? App(Intent intent) => intent.Target?.Name is { Length: > 0 } name ? name : Arg(intent, "app") is { Length: > 0 } app ? char.ToUpperInvariant(app[0]) + app[1..] : null;

    private static string Window(Intent intent, string app) => intent.Target?.App is { Length: > 0 } own ? own : app.Length > 0 ? app : "the window";

    private static string Setting(Intent intent) => Arg(intent, "property")?.Replace('_', ' ') ?? "setting";

    private static string Formatted(string? style, string? scope) => (style, scope) switch
    {
        (_, "on" or "off") => $"Turned {style} {scope}",
        ("underline", _) => "Underlined it",
        ("normal", _) => "Made it normal text",
        ({ } heading, _) when heading.StartsWith("heading_", StringComparison.Ordinal) => $"Made it a heading {heading[^1]}",
        _ => $"Made it {style}",
    };

    private static string? Arg(Intent intent, string name) => intent.Args[name] switch
    {
        System.Text.Json.Nodes.JsonValue v when v.TryGetValue<string>(out var s) => s,
        System.Text.Json.Nodes.JsonValue v => v.ToJsonString(),
        _ => null,
    };

    private static string Small(string words) => words.Length > 0 ? char.ToLowerInvariant(words[0]) + words[1..] : words;
}
