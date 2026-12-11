namespace VoicePc.Routing.Grammar;

/// <summary>
/// The phrases Layer 4 needs to know before Layer 5a's YAML registry exists: its own control
/// phrases, the dictation engine's commands (Layer 8) and the architecture doc's first command set
/// (Layer 5a, "about 40"). Wording follows Windows Voice Access, Dragon and macOS Voice Control,
/// whose commands users already know (see docs/layers-3-4-decisions.md). Layer 5a will load the same
/// entries from YAML and add its own; ids are stable so it can take them over.
/// </summary>
public static class BuiltInPhrases
{
    private static readonly IReadOnlySet<RecognitionMode> SpellingOnly = new HashSet<RecognitionMode> { RecognitionMode.Spelling };
    private static readonly IReadOnlySet<RecognitionMode> SleepOnly = new HashSet<RecognitionMode> { RecognitionMode.Sleep };
    private static readonly IReadOnlySet<RecognitionMode> Awake = new HashSet<RecognitionMode>
        { RecognitionMode.Command, RecognitionMode.Dictation, RecognitionMode.Spelling };

    /// <summary>Phrases the mode manager handles itself.</summary>
    public static IReadOnlyList<PhraseEntry> Control { get; } =
    [
        Ctl("listening.start", ControlAction.StartListening, Awake, "start listening", "voice access wake up"),
        Ctl("listening.stop", ControlAction.StopListening, Awake, "stop listening", "turn off (microphone|mic)", "(microphone|mic) off"),
        Ctl("sleep", ControlAction.Sleep, Awake, "go to sleep", "voice access sleep", "sleep mode"),
        Ctl("wake", ControlAction.Wake, SleepOnly, "wake up", "voice access wake up", "start listening"),
        Ctl("mode.command", ControlAction.CommandMode, Awake, "command mode", "commands mode", "switch to (command|commands) mode"),
        Ctl("mode.dictation", ControlAction.DictationMode, Awake, "dictation mode", "switch to dictation mode"),
        Ctl("mode.spelling", ControlAction.SpellingMode, new HashSet<RecognitionMode> { RecognitionMode.Command, RecognitionMode.Dictation },
            "spelling mode", "spell mode", "start spelling", "spell out", "spell that"),
        Ctl("mode.auto", ControlAction.AutoMode, Awake, "default mode", "auto mode", "automatic mode", "switch to (default|auto) mode"),
        Ctl("stop", ControlAction.Stop, new HashSet<RecognitionMode> { RecognitionMode.Command, RecognitionMode.Dictation }, "stop", "cancel", "stop that"),
    ];

    /// <summary>Spelling-mode words that end or edit spelling (characters are parsed by <see cref="Routing.SpellingParser"/>).</summary>
    public static IReadOnlyList<PhraseEntry> Spelling { get; } =
    [
        new() { Id = "spelling.done", Target = PhraseTarget.Dictation, Modes = SpellingOnly, Phrases = ["done", "ok", "okay", "insert", "finish spelling", "stop spelling"] },
        new() { Id = "spelling.cancel", Target = PhraseTarget.Dictation, Modes = SpellingOnly, Phrases = ["cancel", "cancel spelling", "close spelling"] },
        new() { Id = "spelling.backspace", Target = PhraseTarget.Dictation, Modes = SpellingOnly, Phrases = ["backspace [{count}]", "delete [{count}]", "scratch that"] },
    ];

    /// <summary>
    /// Dictation engine commands (architecture doc, Layer 8 "Inline commands": structure, style and
    /// editing). Punctuation words ("comma", "period") are not here: they belong inside text and Layer 8
    /// converts them, as Dragon does without requiring a pause.
    /// </summary>
    public static IReadOnlyList<PhraseEntry> Dictation { get; } =
    [
        Dict("dictation.new_line", "new line", "next line"),
        Dict("dictation.new_paragraph", "new paragraph", "next paragraph"),
        Dict("dictation.heading", "(heading|header) {number} [{text}]"),
        Dict("dictation.list_bulleted", "start (bulleted|bullet|bullets) list", "start list", "bulleted list"),
        Dict("dictation.list_numbered", "start numbered list", "numbered list"),
        Dict("dictation.list_next", "next item", "next bullet", "next point"),
        Dict("dictation.list_exit", "(exit|end|stop|finish) list"),
        Dict("dictation.bold_that", "bold that", "make that bold"),
        Dict("dictation.italic_that", "(italicise|italicize|italic) that", "make that italic"),
        Dict("dictation.underline_that", "underline that", "make that underlined"),
        Dict("dictation.style_on", "(bold|italic|italics|underline) on", "start (bold|italic|italics|underline)"),
        Dict("dictation.style_off", "(bold|italic|italics|underline) off", "stop (bold|italic|italics|underline)"),
        Dict("dictation.style_words", "(bold|italicise|italicize|underline) {words}"),
        Dict("dictation.scratch", "scratch that", "delete that", "undo that"),
        Dict("dictation.delete_last", "delete last (word|sentence|paragraph)", "delete [the] last {count} words"),
        Dict("dictation.select", "select {words}", "select that", "select (last|previous) (word|sentence|paragraph)"),
        Dict("dictation.correct", "correct {words}", "correct that"),
        Dict("dictation.pick", "pick {number}", "choose {number}"),
        Dict("dictation.cap", "(cap|caps|capitalise|capitalize) {words}", "(capitalise|capitalize) that", "all caps that", "no caps that"),
        Dict("dictation.clean_up_undo", "undo clean up"),
    ];

    /// <summary>The architecture doc's first command set (Layer 5a): apps, windows, clicking, scrolling, keys, editing, system.</summary>
    public static IReadOnlyList<PhraseEntry> Commands { get; } =
    [
        Cmd("app.open", "open {app}", "launch {app}", "start {app}"),
        Cmd("app.close", "close {app}", "quit {app}", "exit {app}"),
        Cmd("app.switch", "switch to {app}", "go to {app}"),
        Cmd("window.minimize", "(minimize|minimise) {app}", "(minimize|minimise) [the] window"),
        Cmd("window.maximize", "(maximize|maximise) {app}", "(maximize|maximise) [the] window"),
        Cmd("window.restore", "restore {app}", "restore [the] window"),
        Cmd("window.close", "close [the] window", "close that"),
        Cmd("window.snap", "snap {app} [to [the]] {direction}", "snap [the] window [to [the]] {direction}", "snap {direction}"),
        Cmd("desktop.show", "show desktop", "go to desktop", "go home", "(minimize|minimise) all windows"),
        Cmd("task.switcher", "show task switcher", "show all windows"),
        Cmd("element.click", "click {element}", "press {element}", "tap {element}"),
        Cmd("element.click_number", "click {number}", "tap {number}"),
        CmdOnly("element.number", "{number}"),
        Cmd("element.double_click", "double click {element}", "double click {number}", "double click"),
        Cmd("element.right_click", "right click {element}", "right click {number}", "right click"),
        CmdOnly("element.click_here", "click", "click that", "click here"),
        Cmd("overlay.numbers_show", "show numbers", "show (number|numbers) on {app}"),
        Cmd("overlay.numbers_hide", "hide numbers", "clear numbers"),
        Cmd("overlay.grid_show", "show grid", "mouse grid"),
        Cmd("overlay.grid_hide", "hide grid", "cancel grid"),
        Cmd("scroll", "scroll {direction} [{count}] [times]", "scroll {direction} [by] {count}"),
        Cmd("scroll.edge", "scroll to [the] (top|bottom)"),
        Cmd("nav.back", "go back"),
        CmdOnly("nav.back_short", "back"),
        Cmd("nav.forward", "go forward"),
        CmdOnly("nav.forward_short", "forward"),
        Cmd("keys.press", "press {keys}", "hit {keys}", "{keys} key"),
        Cmd("edit.select_all", "select all"),
        Cmd("edit.copy", "copy", "copy that"),
        Cmd("edit.cut", "cut", "cut that"),
        Cmd("edit.paste", "paste", "paste that"),
        Cmd("edit.undo", "undo"),
        Cmd("edit.redo", "redo"),
        Cmd("edit.save", "save", "save that", "save file", "save the file"),
        Cmd("search.web", "search for {query}", "search [the] web for {query}", "search {app} for {query}"),
        Cmd("volume.up", "volume up", "turn [the] volume up"),
        CmdOnly("volume.up_short", "louder"),
        Cmd("volume.down", "volume down", "turn [the] volume down"),
        CmdOnly("volume.down_short", "quieter"),
        Cmd("volume.mute", "mute", "mute [the] (volume|sound)", "unmute"),
        Cmd("volume.set", "set [the] volume to {number} [percent]", "volume {number} [percent]"),
        Cmd("dark_mode.on", "dark mode on", "turn on dark mode", "(enable|switch to) dark mode"),
        Cmd("dark_mode.off", "dark mode off", "turn off dark mode", "(disable|switch to) light mode", "light mode on", "turn on light mode"),
        Cmd("settings.open", "open {setting} settings", "show {setting} settings", "open settings"),
        Cmd("help.what_can_i_say", "what can I say", "show (commands|command list)", "show all commands"),
    ];

    /// <summary>Everything, ready to match.</summary>
    /// <param name="spelling">
    /// Spelling mode is shelved (7 Dec 2026): unless this is true, the grammar leaves out the phrases
    /// that enter Spelling mode ("spelling mode", "spell that", …) and the words used inside it
    /// ("done", "backspace", …), so they are never recognised, never biased towards and never listed
    /// in "what can I say". The entries stay in <see cref="Control"/> and <see cref="Spelling"/>, ready
    /// to switch back on together with <see cref="RoutingOptions.Spelling"/>.
    /// </param>
    public static PhraseGrammar CreateGrammar(Grammar.SlotTypes? slots = null, bool spelling = false) =>
        new([.. Control.Where(e => spelling || e.Action != ControlAction.SpellingMode), .. (spelling ? Spelling : []), .. Dictation, .. Commands], slots);

    private static PhraseEntry Ctl(string id, ControlAction action, IReadOnlySet<RecognitionMode> modes, params string[] phrases) =>
        new() { Id = id, Target = PhraseTarget.Control, Action = action, Modes = modes, Phrases = phrases };

    private static PhraseEntry Dict(string id, params string[] phrases) =>
        new() { Id = id, Target = PhraseTarget.Dictation, Phrases = phrases, Modes = new HashSet<RecognitionMode> { RecognitionMode.Command, RecognitionMode.Dictation } };

    /// <summary>
    /// Single generic words ("back", "click", a bare number) that people also dictate on their own:
    /// commands only in Command mode, so dictating them never triggers anything.
    /// </summary>
    private static PhraseEntry CmdOnly(string id, params string[] phrases) =>
        new() { Id = id, Target = PhraseTarget.Command, Phrases = phrases, Modes = new HashSet<RecognitionMode> { RecognitionMode.Command } };

    private static PhraseEntry Cmd(string id, params string[] phrases) =>
        new() { Id = id, Target = PhraseTarget.Command, Phrases = phrases, Modes = new HashSet<RecognitionMode> { RecognitionMode.Command, RecognitionMode.Dictation } };
}
