using Assistant.Contracts;
using Assistant.Understand.Config;
using VoicePc.Feedback;

namespace Assistant.Voice;

/// <summary>
/// Block 11: the bar's "what can I say" panel, built from Part 2's grammar (data/commands.yaml), so
/// it lists what Blocks 5 and 6 really match. Command mode lists every command; dictation mode
/// leaves out the one-word short forms, which are typed while dictating, and says how to be heard
/// as a command. Short forms with no v1 action (args.v2_action) are left out: nothing runs yet.
/// </summary>
public static class BarHelp
{
    private static readonly (string Title, IntentAction[] Actions)[] Groups =
    [
        ("Apps and windows", [IntentAction.OpenApp, IntentAction.SwitchApp, IntentAction.CloseWindow, IntentAction.MinimizeWindow,
            IntentAction.MaximizeWindow, IntentAction.RestoreWindow, IntentAction.GoBack]),
        ("On the screen", [IntentAction.Invoke, IntentAction.Toggle, IntentAction.Expand, IntentAction.Collapse, IntentAction.Focus, IntentAction.Scroll]),
        ("Numbers and keys", [IntentAction.ShowNumbers, IntentAction.ClickNumber, IntentAction.PressKeys]),
        ("Sound", [IntentAction.SystemSet]),
        ("Editing", [IntentAction.Select, IntentAction.Cut, IntentAction.Copy, IntentAction.Paste, IntentAction.Undo, IntentAction.Redo,
            IntentAction.Delete, IntentAction.TypeText, IntentAction.NewLine, IntentAction.NewParagraph]),
        ("Formatting", [IntentAction.Format]),
        ("Lists", [IntentAction.ListStart, IntentAction.ListNext, IntentAction.Indent, IntentAction.Outdent, IntentAction.ListEnd]),
        ("Voice control", [IntentAction.Stop, IntentAction.PauseListening, IntentAction.SetMode]),
    ];

    /// <summary>These are understood, and nothing comes of them yet: there is no list of changes and there are no captions to switch, and "restore that" is not built.</summary>
    private static readonly HashSet<IntentAction> NothingBehind = [IntentAction.ShowChanges, IntentAction.CaptionsToggle, IntentAction.Restore];

    /// <summary>The panel for the mode his bar shows.</summary>
    /// <param name="dictation">False: the user has turned dictation off, so what types or is about typed words is left out.</param>
    /// <param name="startsInTextBoxes">Whether a text box begins dictation by itself, as the user has chosen; null: nobody was asked (the console), and the tips are as they always were.</param>
    /// <param name="camera">The camera's words are understood.</param>
    /// <param name="points">The head moves the pointer.</param>
    public static IReadOnlyList<HelpSection> Sections(CommandCatalog catalog, global::VoicePc.RecognitionMode mode, bool dictation = true, bool? startsInTextBoxes = null, bool camera = false, bool points = false) => Sections(catalog, mode switch
    {
        global::VoicePc.RecognitionMode.Dictation => Mode.Dictation,
        global::VoicePc.RecognitionMode.Spelling => Mode.Spelling,
        global::VoicePc.RecognitionMode.Sleep => Mode.Sleep,
        _ => Mode.Command,
    }, dictation, startsInTextBoxes, camera, points);

    /// <summary>The panel for one listening mode.</summary>
    public static IReadOnlyList<HelpSection> Sections(CommandCatalog catalog, Mode mode, bool dictation = true, bool? startsInTextBoxes = null, bool camera = false, bool points = false)
    {
        var router = mode switch
        {
            Mode.Sleep => RouterMode.Sleep,
            Mode.Spelling => RouterMode.Spelling,
            _ => RouterMode.Normal,
        };
        var live = catalog.LiveIn(router)
            .Where(c => c.Action != IntentAction.None && !c.Hidden && !NothingBehind.Contains(c.Action) && (mode != Mode.Dictation || !c.CommandModeOnly) && (dictation || !IsAboutTyping(c)))
            .ToList();
        var sections = new List<HelpSection>();
        foreach (var (title, actions) in Groups)
        {
            var items = live.Where(c => actions.Contains(c.Action)).Select(Item).ToList();
            if (items.Count > 0) sections.Add(new HelpSection(title, items));
        }
        // The words of data/gestures.yaml. Until 27 Dec 2026 they were in no list, and nobody could find "recenter".
        if (camera && mode is (Mode.Command or Mode.Dictation))
        {
            sections.Add(new HelpSection("Camera and pointer",
            [
                .. points ? (HelpItem[])[new("recenter", "The pointer is not where you look: look at the middle of the screen, and say it."), new("start pointing  ·  stop pointing", "Your head moves the pointer, or not.")] : [],
                new("camera on  ·  camera off"),
                new("gestures on  ·  gestures off"),
            ]));
        }
        var rest = live.Where(c => !Groups.Any(g => g.Actions.Contains(c.Action))).Select(Item).ToList();
        if (rest.Count > 0) sections.Add(new HelpSection("More", rest));
        sections.Add(new HelpSection("Tips", [.. Tips(mode, startsInTextBoxes).Where(t => dictation || t.Phrase is not (DictationTip or TextBoxTip))]));
        return sections;
    }

    private const string DictationTip = "dictation mode", TextBoxTip = "Talk in a text box";

    private static bool IsAboutTyping(CommandDef command) => command.Action == IntentAction.TypeText || command.Args["recovery"] is not null
        || command.Action == IntentAction.SetMode && command.Args["mode"]?.GetValue<string>() is "dictation";

    private static HelpItem Item(CommandDef command) => new(string.Join("  ·  ", command.Patterns.Select(p => p.Text)));

    private static List<HelpItem> Tips(Mode mode, bool? startsInTextBoxes) => mode switch
    {
        Mode.Dictation =>
        [
            new("Anything else is typed", startsInTextBoxes == false ? "Dictation mode: until you say “command mode”." : "Dictation mode: you are in a text field."),
            new("A command on its own", "Pause before and after it, and say it clearly: a command that was not heard clearly is typed instead."),
            new("type that  ·  scratch that  ·  make that a command", "Fix the last words: type them, remove them, or run them as a command."),
            new("command mode", startsInTextBoxes == false ? "Every phrase is a command again." : "Every phrase is a command until focus moves."),
        ],
        Mode.Sleep => [new("wake up", "Asleep: only this is listened for.")],
        _ =>
        [
            new("Each phrase is a command", "Command mode: nothing is typed."),
            new("stop", "Stops what is running, at once."),
            .. startsInTextBoxes == true ? (HelpItem[])[new(TextBoxTip, "What you say is typed. You don’t have to say “dictation mode”.")] : [],
            new(DictationTip, startsInTextBoxes == false ? "Types what you say, until you say “command mode”." : "Type what you say, even outside a text field."),
            new("show numbers  ·  click 5  ·  5", "Numbers on everything you can click, text read off the screen included. Say a number to click it."),
            new("show grid  ·  5  ·  click 5", "A 3 by 3 grid on the window. Say a number to zoom into that square; say click and a number to click the middle of a square."),
            new("hide numbers  ·  hide grid", "Takes the numbers or the grid away."),
            new("google the weather  ·  search YouTube for songs  ·  go to github.com", "Opens the browser, a new tab and the page, at once and without the model."),
            new("open a new tab  ·  next tab  ·  close this tab  ·  go to tab 3", "Tabs of the browser."),
            new("open the first video  ·  skip the ad  ·  find budget on this page  ·  delete the last word", "Say it as you would to a person: common commands work in many wordings, at once and without the model."),
            new("select everything and copy it  ·  save this and close it", "Up to four orders in one sentence, one after the other."),
            new("what time is it  ·  how much battery is left  ·  open downloads  ·  take a note", "What the PC knows, your folders, and a new page to write on."),
            new("tell Asha I will be late  ·  reply saying thank you", "A WhatsApp message, or an answer to the email that is open. Sending is asked about first."),
        ],
    };
}
