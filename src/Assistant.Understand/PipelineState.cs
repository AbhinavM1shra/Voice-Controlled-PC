using Assistant.Contracts;
using Assistant.Understand.Config;

namespace Assistant.Understand;

/// <summary>
/// The little state Part 2 owns between utterances: sleep/spelling mode, command or dictation
/// mode chosen by voice, per-app dictation style overrides ("verbatim mode"), and the
/// numbered-list item counter. Part 2 applies a command's change as soon as it emits the command
/// (later parts of the same utterance see it), and <see cref="UnderstandPipeline.Settle"/> undoes
/// it when Block 9 asks first and redoes it only when the command runs (14 Dec 2026).
/// </summary>
public sealed class PipelineState
{
    private string? _chosenFor;

    public RouterMode Mode { get; set; } = RouterMode.Normal;

    /// <summary>
    /// <see cref="Contracts.Mode.Command"/> or <see cref="Contracts.Mode.Dictation"/> when the
    /// user said "command mode" / "dictation mode" while focused where they still are; null
    /// when focus decides.
    /// </summary>
    public Mode? ChosenMode { get; private set; }

    /// <summary>
    /// routing.mode_follows_focus. False: command mode until "dictation mode" is said, whatever has focus, and a
    /// spoken choice stays when focus moves. True: the spoken choice holds only where it was said; otherwise a
    /// focused text field means dictation mode.
    /// </summary>
    public bool ModeFollowsFocus { get; set; } = true;

    /// <summary>Dictation style chosen by voice, keyed by focused process.</summary>
    public Dictionary<string, DictationStyle> StyleOverrides { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Item number of the current numbered list (0 when not in one).</summary>
    public int ListItem { get; set; }

    /// <summary>
    /// The list Part 2 started in the focused field, kept across utterances (2026-12-09, review
    /// issue 4): the live screen model cannot read list_state (it always says none), so "next item"
    /// said after "start bullet list" used to be typed as text. Cleared by "exit list" and when
    /// focus moves to another app or field. See <see cref="WithTrackedList"/>.
    /// </summary>
    public ListState TrackedList { get; private set; }

    /// <summary>Nesting level in the tracked list: indent adds one, outdent takes one off (0: top level).</summary>
    public int ListLevel { get; set; }

    /// <summary>Words were dictated into the current list item since it was started.</summary>
    public bool ListItemHasText { get; set; }

    /// <summary>What was typed to start the current item in plain text (indent and marker): "exit list" right after "next item" removes it.</summary>
    public string ListItemTyped { get; set; } = "";

    private string? _listFor;

    /// <summary>
    /// 12 Dec 2026: the tracked list was started from a spoken list ("one milk two eggs"), not "start
    /// numbered list". The next dictation that is not its next item ends it on its own.
    /// </summary>
    public bool ImplicitList { get; internal set; }

    /// <summary>The list Part 2 started here, while the screen model reports none for the same field.</summary>
    public ScreenSnapshot WithTrackedList(ScreenSnapshot screen) =>
        screen.ListState == ListState.None && TrackedList != ListState.None && _listFor == FocusKey(screen)
            ? screen with { ListState = TrackedList }
            : screen;

    /// <summary>A list command changed the list in the focused field (args.new_list_state).</summary>
    internal void TrackList(ScreenSnapshot screen, ListState list)
    {
        TrackedList = list;
        _listFor = list == ListState.None ? null : FocusKey(screen);
        if (list == ListState.None)
        {
            ImplicitList = false;
            ListLevel = 0;
            ListItemHasText = false;
            ListItemTyped = "";
        }
    }

    /// <summary>
    /// Command mode (every utterance is a command) or dictation mode (only exact, isolated,
    /// confident phrases are). The spoken choice wins; otherwise command mode, or, with
    /// <see cref="ModeFollowsFocus"/>, no focused field means command mode and a focused field
    /// means dictation mode.
    /// </summary>
    public Mode ListeningMode(ScreenSnapshot screen) =>
        !ModeFollowsFocus ? ChosenMode ?? Contracts.Mode.Command
        : ChosenMode is { } chosen && _chosenFor == FocusKey(screen)
            ? chosen
            : screen.FocusedField is null ? Contracts.Mode.Command : Contracts.Mode.Dictation;

    /// <summary>Focus moved to another app or field: the spoken mode choice no longer applies (only when the mode follows focus).</summary>
    internal void Observe(ScreenSnapshot screen)
    {
        if (ModeFollowsFocus && ChosenMode is not null && _chosenFor != FocusKey(screen))
        {
            ChosenMode = null;
            _chosenFor = null;
        }
        // Another app or field: the list Part 2 was tracking is not there.
        if (TrackedList != ListState.None && _listFor != FocusKey(screen))
        {
            TrackList(screen, ListState.None);
            ListItem = 0;
        }
    }

    private readonly Queue<string> _recent = new();

    private readonly List<(int UtteranceId, string Heard, string Done)> _said = [];

    /// <summary>
    /// slm.recent_said (21 Dec 2026): the last sentences heard and what came of them, oldest first, as the planner reads
    /// them: "open notepad" - open notepad; "who wrote hamlet" - answered. In memory only, never logged.
    /// </summary>
    public IReadOnlyList<string> RecentSaid
    {
        get
        {
            lock (_said) return [.. _said.Where(s => s.UtteranceId != Underway.Value).Select(s => $"\"{Assist.SlmPlanner.Clip(s.Heard, 60)}\" - {Assist.SlmPlanner.Clip(s.Done, 60)}")];
        }
    }

    /// <summary>
    /// 29 Dec 2026: the sentence whose next order the model is asked for by itself. Shown as "said just before, never do
    /// these again", it told the model to leave out the very order it was asked for.
    /// </summary>
    internal AsyncLocal<int?> Underway { get; } = new();

    /// <summary>An utterance and what Part 2 made of it, for <see cref="RecentSaid"/>. Settings ("command mode") are left out.</summary>
    internal void Said(SpeechResult words, IReadOnlyList<Intent?> intents)
    {
        var done = intents.OfType<Intent>().Where(i => !(i.Kind == IntentKind.Command && IsSetting(i.Action))).Select(Outcome).Distinct().ToList();
        if (done.Count == 0 || words.Text.Trim().Length == 0) return;
        lock (_said)
        {
            _said.RemoveAll(s => s.UtteranceId == words.UtteranceId);
            _said.Add((words.UtteranceId, words.Text.Trim(), string.Join("; ", done)));
            while (_said.Count > 10) _said.RemoveAt(0);
        }
    }

    /// <summary>A plan from that utterance stopped before its end.</summary>
    internal void SaidFailed(int utteranceId)
    {
        lock (_said)
        {
            var at = _said.FindLastIndex(s => s.UtteranceId == utteranceId);
            if (at >= 0 && !_said[at].Done.EndsWith("(failed)", StringComparison.Ordinal)) _said[at] = _said[at] with { Done = _said[at].Done + " (failed)" };
        }
    }

    private static string Outcome(Intent intent)
    {
        string? Arg(string name) => intent.Args[name] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        if (intent.Kind == IntentKind.Dictation) return intent.Action == IntentAction.TypeText ? "typed what was said" : ContractEnum.ToWire(intent.Action);
        if (intent.Kind == IntentKind.None)
        {
            if (intent.Args["chat_think_more"] is not null) return "thinking it over";
            return Arg("reason") switch
            {
                Assist.SlmEscalation.ReasonAnswers or Assist.SlmEscalation.ReasonSays => "answered",
                Assist.SlmEscalation.ReasonAsks => "asked them which they meant",
                _ => "nothing done",
            };
        }
        if (intent.Args[Assist.SlmEscalation.ComposedArg] is not null) return "wrote text for them";
        if (Arg(Assist.SlmEscalation.ReadBackArg) is { Length: > 0 } readBack) return readBack;
        var what = ContractEnum.ToWire(intent.Action).Replace('_', ' ');
        return intent.Target is { Name.Length: > 0 } t ? $"{what} {t.Name}" : Arg("app") is { Length: > 0 } app ? $"{what} {app}" : what;
    }

    /// <summary>The last three commands Part 2 sent, oldest first ("invoke Send"), for the SLM prompt.</summary>
    public IReadOnlyList<string> RecentCommands => _recent.ToList();

    /// <summary>
    /// The words of the last utterance (or part of one) Part 2 routed, other than a recovery
    /// command: what "type that" types. In memory only, never logged.
    /// </summary>
    public SpeechResult? LastHeard { get; private set; }

    /// <summary>
    /// The last type_text Part 2 sent, with the words it came from, while nothing that acts has
    /// been sent since (only settings such as "command mode"): what "make that a command" removes
    /// and runs, and what "scratch that" removes. In memory only, never logged.
    /// </summary>
    public LastDictation? LastDictation { get; private set; }

    /// <summary>A routed utterance (not a recovery command, not a setting) and what Part 2 made of it.</summary>
    internal void Heard(SpeechResult words, Intent? intent)
    {
        if (intent is { Kind: IntentKind.Command } && IsSetting(intent.Action)) return; // "command mode" is not what to type
        LastHeard = words;
        if (intent is { Kind: IntentKind.Dictation, Action: IntentAction.TypeText })
        {
            LastDictation = new(words, intent.IntentId);
            if (TrackedList != ListState.None) ListItemHasText = true;
        }
    }

    /// <summary>"type that" typed the last words heard: that is now the last dictation.</summary>
    internal void Retyped(SpeechResult words, Intent intent) => LastDictation = new(words, intent.IntentId);

    /// <summary>"make that a command" or "scratch that" used the last dictation up.</summary>
    internal void Unmade() => LastDictation = null;

    /// <summary>Settings: they neither type nor act on the screen, so the last dictation stays the last.</summary>
    internal static bool IsSetting(IntentAction action) =>
        action is IntentAction.SetMode or IntentAction.PauseListening or IntentAction.CaptionsToggle or IntentAction.ShowChanges;

    internal void Apply(Intent intent, ScreenSnapshot screen)
    {
        if (intent.Kind != IntentKind.Command) return;
        if (!IsSetting(intent.Action)) LastDictation = null;
        // Chat (21 Dec 2026): text the model wrote and typed counts as the last dictation, so "scratch that" takes it out.
        if (intent.Action == IntentAction.TypeText && intent.Args[Assist.SlmEscalation.ComposedArg] is System.Text.Json.Nodes.JsonValue composed
            && composed.TryGetValue<bool>(out var c) && c && LastHeard is { } heard) LastDictation = new(heard, intent.IntentId);
        _recent.Enqueue(intent.Target is { } t ? $"{ContractEnum.ToWire(intent.Action)} {t.Name}" : ContractEnum.ToWire(intent.Action));
        while (_recent.Count > 3) _recent.Dequeue();
        switch (intent.Action)
        {
            case IntentAction.PauseListening:
                Mode = RouterMode.Sleep;
                break;
            case IntentAction.SetMode:
                switch (intent.Args["mode"]?.GetValue<string>())
                {
                    // Dormant since 9 Dec (issue 7): commands.yaml has no spelling phrase, so nothing sets this mode.
                    case "spelling":
                        Mode = RouterMode.Spelling;
                        break;
                    case "command" or "dictation" when ContractEnum.TryParse<Mode>(intent.Args["mode"]!.GetValue<string>(), out var chosen):
                        Mode = RouterMode.Normal;
                        ChosenMode = chosen;
                        _chosenFor = FocusKey(screen);
                        break;
                    case "default":
                        // "default mode": drop the spoken choice, so focus decides again (command mode when the mode does not follow focus).
                        Mode = RouterMode.Normal;
                        ChosenMode = null;
                        _chosenFor = null;
                        break;
                    case not null:
                        Mode = RouterMode.Normal; // "listening": wake up, stop spelling
                        break;
                }
                if (intent.Args["dictation_style"]?.GetValue<string>() is { } style)
                {
                    StyleOverrides[screen.FocusedApp.Process] = ContractEnum.Parse<DictationStyle>(style);
                }
                break;
        }
    }

    private static string FocusKey(ScreenSnapshot screen) =>
        $"{screen.FocusedApp.Process}\n{screen.FocusedField?.Name}\n{screen.FocusedField?.ControlType}";

    // ---- what a command changed, so it can be undone and redone (14 Dec 2026) ----------------

    /// <summary>The state a command can change, in parts that move together: listening, the spoken mode choice, styles, the list, the last dictation.</summary>
    internal sealed record Saved(RouterMode Mode, ChosenPart Chosen, string Styles, ListPart List, LastDictation? Dictation);

    internal sealed record ChosenPart(Mode? Mode, string? For);

    internal sealed record ListPart(int Item, ListState Tracked, string? For, int Level, bool HasText, string Typed, bool Implicit);

    internal Saved Save() => new(
        Mode,
        new(ChosenMode, _chosenFor),
        string.Join("\n", StyleOverrides.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Select(p => $"{p.Key}\t{ContractEnum.ToWire(p.Value)}")),
        new(ListItem, TrackedList, _listFor, ListLevel, ListItemHasText, ListItemTyped, ImplicitList),
        LastDictation);

    /// <summary>
    /// Each part of the state still as <paramref name="from"/> becomes as <paramref name="to"/>; a
    /// part something else changed since (another utterance, a focus move) stays as it is now.
    /// </summary>
    internal void Move(Saved from, Saved to)
    {
        var now = Save();
        Mode = Pick(now.Mode, from.Mode, to.Mode);
        var chosen = Pick(now.Chosen, from.Chosen, to.Chosen);
        ChosenMode = chosen.Mode;
        _chosenFor = chosen.For;
        var styles = Pick(now.Styles, from.Styles, to.Styles);
        if (styles != now.Styles)
        {
            StyleOverrides.Clear();
            foreach (var line in styles.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var tab = line.IndexOf('\t');
                StyleOverrides[line[..tab]] = ContractEnum.Parse<DictationStyle>(line[(tab + 1)..]);
            }
        }
        var list = Pick(now.List, from.List, to.List);
        (ListItem, TrackedList, _listFor, ListLevel, ListItemHasText, ListItemTyped, ImplicitList) =
            (list.Item, list.Tracked, list.For, list.Level, list.HasText, list.Typed, list.Implicit);
        LastDictation = Pick(now.Dictation, from.Dictation, to.Dictation);
    }

    private static T Pick<T>(T now, T from, T to) => EqualityComparer<T>.Default.Equals(now, from) ? to : now;
}

/// <param name="Words">The utterance (or part) it was dictated from.</param>
/// <param name="IntentId">Its type_text intent: the delete names it, and Block 10 checks it typed it last.</param>
public sealed record LastDictation(SpeechResult Words, int IntentId);
