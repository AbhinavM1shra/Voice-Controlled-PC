using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Assist;
using Assistant.Understand.Commands;
using Assistant.Understand.Config;
using Assistant.Understand.Dictation;
using Assistant.Understand.Dictation.Formatting;
using Assistant.Understand.Routing;

namespace Assistant.Understand;

/// <summary>Part 2: recognised speech + the screen -> a mode decision and (usually) an intent.</summary>
public interface IUnderstandPipeline
{
    (ModeDecision decision, Intent? intent) Process(SpeechResult speech, ScreenSnapshot screen);

    /// <summary>
    /// Like <see cref="Process"/>, but one utterance may give several results in order: a
    /// command phrase said alone between pauses inside dictation is split out (see
    /// <see cref="UnderstandPipeline.ProcessAll"/>). Without that, one result.
    /// </summary>
    IReadOnlyList<(ModeDecision decision, Intent? intent)> ProcessAll(SpeechResult speech, ScreenSnapshot screen) =>
        [Process(speech, screen)];

    /// <summary>
    /// <see cref="ProcessAll"/>, then block 6b: a command-mode kind none may be replaced by what
    /// the SLM proposed and validation accepted. Waits at most slm.timeout_ms per escalation.
    /// </summary>
    Task<IReadOnlyList<(ModeDecision decision, Intent? intent)>> ProcessAllAsync(SpeechResult speech, ScreenSnapshot screen, CancellationToken ct = default) =>
        Task.FromResult(ProcessAll(speech, screen));

    /// <summary>
    /// A new screen, or speech starting: block 6b may send the menu to the SLM ahead of time so
    /// the answer comes faster. Acts on nothing and never waits.
    /// </summary>
    void Prewarm(ScreenSnapshot screen) { }

    /// <summary>A step of a queued 6b plan did not run (no, dropped, failed): its plan ends there.</summary>
    void Forget(int intentId) { }

    /// <summary>
    /// A step of a queued 6b plan has a result: the next step bound to <paramref name="screen"/>
    /// (captured after that step ran), a repair, or nothing (see <see cref="SlmEscalation.NextAsync"/>).
    /// </summary>
    /// <param name="unchanged">23 Dec 2026: the step was a click, it ran, and nothing on the screen changed.</param>
    Task<PlanNext> NextStepAsync(ActionResult result, ScreenSnapshot screen, bool unchanged = false, CancellationToken ct = default) =>
        Task.FromResult(PlanNext.Nothing);
}

/// <summary>Running intent_id counter.</summary>
public sealed class Sequence(int start = 1)
{
    private readonly Func<int>? _source;
    private int _next = start;

    /// <summary>Ids from another counter: Block 8's (<c>new Sequence(bus.NextId)</c>), so every source shares one.</summary>
    public Sequence(Func<int> source) : this() => _source = source;

    public int Next() => _source?.Invoke() ?? Interlocked.Increment(ref _next) - 1;
}

public sealed class UnderstandPipeline : IUnderstandPipeline
{
    private readonly IClock _clock;
    private readonly Sequence _intentIds;
    private readonly UnderstandConfig _config;
    private readonly ModeRouter _router;
    private readonly CommandEngine _commands;
    private readonly DictationEngine _dictation;
    private readonly FormattingRules _formatting;
    private readonly SpellingEngine _spelling = new();
    private readonly IControlMatcher _matcher;
    private readonly InlineCommands _inline;

    /// <summary>
    /// OCR text pointing (17 Dec 2026): the words OCR last read in the window a snapshot shows, or
    /// null when there is none, so "click the second results" in a text field is judged a command
    /// only when results is on screen. Set by the host; memory only.
    /// </summary>
    public Func<ScreenSnapshot, IReadOnlyList<SlmTextLine>?>? ScreenText
    {
        get => _router.ScreenText;
        set => _router.ScreenText = value;
    }

    /// <summary>The website in the browser window a snapshot shows ("mail.google.com"), for formatting.yaml modes; null: not known. Set by the host.</summary>
    public Func<ScreenSnapshot, string?>? Site
    {
        get => _router.Site;
        set => (_router.Site, _dictation.Site) = (value, value);
    }

    /// <param name="assist">The SLM for block 6b; null means grammar only.</param>
    /// <param name="phrases">Where wordings the user said yes to are kept (<see cref="Learn"/>); null: in memory only.</param>
    public UnderstandPipeline(UnderstandData data, IClock clock, Sequence? intentIds = null, IControlMatcher? matcher = null,
        ILanguageAssist? assist = null, PersonalPhrases? phrases = null)
    {
        _phrases = phrases ?? new PersonalPhrases(null);
        History = new DictationHistory(data.Config.Dictation.History);
        var t0 = data.Config.Thresholds;
        matcher ??= new LevenshteinControlMatcher(t0.PartialNameFactor, t0.PhoneticScore, data.Config.Perception.FactorFor);
        _matcher = matcher;
        Escalation = new SlmEscalation(data, assist ?? NullAssist.Instance, matcher);
        _clock = clock;
        _intentIds = intentIds ?? new Sequence();
        _config = data.Config;
        State.ModeFollowsFocus = data.Config.Routing.ModeFollowsFocus;
        _router = new ModeRouter(data.Config, data.Commands) { Modes = data.Formatting.Modes };
        var t = data.Config.Thresholds;
        _commands = new CommandEngine(
            data.Config,
            matcher ?? new LevenshteinControlMatcher(t.PartialNameFactor, t.PhoneticScore, data.Config.Perception.FactorFor),
            new ListStateMachine(data.Config));
        _inline = new InlineCommands(data.Commands, data.Config);
        _dictation = new DictationEngine(data.Config, data.Formatting, _inline);
        _formatting = data.Formatting;
        if (_router.Tolerant is { } tolerant)
        {
            // Saved phrases obey today's commands.yaml: one that now reads like another command is skipped.
            foreach (var (phrase, commandId) in _phrases.Load()) tolerant.Learn(phrase, commandId);
        }
    }

    private readonly PersonalPhrases _phrases;

    /// <summary>Intent args on a near miss (layer 2): the wording and command a yes teaches (<see cref="Learn"/>).</summary>
    public const string LearnPhraseArg = "learn_phrase";
    public const string LearnCommandArg = "learn_command";

    /// <summary>
    /// The user said yes to a near miss Block 9 asked about, and it ran: its wording (args.learn_phrase)
    /// now runs that command (args.learn_command) directly, and is saved for next time. False when the
    /// intent was no near miss, or the wording would read like another command.
    /// </summary>
    public bool Learn(Intent asked)
    {
        if (_router.Tolerant is not { } tolerant) return false;
        if (asked.Args[LearnPhraseArg]?.GetValue<string>() is not { Length: > 0 } phrase
            || asked.Args[LearnCommandArg]?.GetValue<string>() is not { Length: > 0 } commandId) return false;
        if (!tolerant.Learn(phrase, commandId)) return false;
        _phrases.Save(phrase, commandId);
        return true;
    }

    public PipelineState State { get; } = new();

    /// <summary>The last dictations (20 Dec 2026): what "type that again" types. The host may give one that is kept on disk.</summary>
    public DictationHistory History { get; init; }

    /// <summary>Block 6b. <c>Escalation.Enabled = false</c> is grammar only.</summary>
    public SlmEscalation Escalation { get; }

    public async Task<IReadOnlyList<(ModeDecision decision, Intent? intent)>> ProcessAllAsync(
        SpeechResult speech, ScreenSnapshot screen, CancellationToken ct = default)
    {
        var steps = Steps(speech, screen);
        Remember([.. steps.Select(s => s.Intent)], screen);
        var results = new List<(ModeDecision decision, Intent? intent)>(steps.Count);
        foreach (var (decision, intent, recovered) in steps)
        {
            // A recovered command is judged on the words it came from ("make that a command").
            var words = recovered ?? speech;
            if (intent is null)
            {
                results.Add((decision, intent));
                continue;
            }
            // "Think more" (21 Dec 2026): a yes or no to "Should I think more?" goes to the model's side whatever the grammar made of it.
            if (!Escalation.AnswersThinkOffer(words) && Escalation.WhyNotEscalate(decision, intent, words, screen, State) is { } why)
            {
                Escalation.ReportNotAsked(intent, why);
                results.Add((decision, intent));
                continue;
            }
            // One intent: a plan's first step (the rest are queued), or the menu's pick.
            var better = await Escalation.EscalateAllAsync(intent, decision, words, screen, State, _clock, ct).ConfigureAwait(false);
            foreach (var step in better)
            {
                State.Apply(step, screen);
                results.Add((decision, step));
            }
        }
        State.Said(speech, [.. results.Select(r => r.intent)]);
        return results;
    }

    /// <summary>One utterance's dictation, its parts joined as they were typed, for <see cref="History"/>. Never from a password field.</summary>
    private void Remember(IReadOnlyList<Intent?> intents, ScreenSnapshot screen)
    {
        if (screen.FocusedField?.IsPassword == true) return;
        var text = new System.Text.StringBuilder();
        var typed = false;
        foreach (var intent in intents)
        {
            if (intent is { Kind: IntentKind.Dictation, Action: IntentAction.TypeText } && intent.Args["recovery"]?.GetValue<string>() != RecoveryCommands.TypeAgain
                && IntentArgs.Read<DictationArgs>(intent.Args).Text is { Length: > 0 } part)
            {
                if (text.Length > 0 && text[^1] != '\n') text.Append(' ');
                text.Append(part);
                typed = true;
            }
            else if (typed && intent?.Action is IntentAction.NewLine or IntentAction.NewParagraph)
            {
                text.Append(intent!.Action == IntentAction.NewLine ? "\n" : "\n\n");
            }
        }
        if (typed) History.Add(screen.FocusedApp.Name, text.ToString().TrimEnd('\n'));
    }

    /// <summary>
    /// The last dictation once more, for the shortcut (<paramref name="source"/> key) and "type that
    /// again"; null when there is none.
    /// </summary>
    public Intent? TypeAgain(SpeechResult said, ScreenSnapshot screen, IntentSource source = IntentSource.Speech)
    {
        if (History.Last is not { } last) return null;
        var words = said with
        {
            Text = last.Text,
            Words = [.. last.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(w => new WordInfo(w, null, null, null))],
        };
        var args = IntentArgs.From(new DictationArgs
        {
            Text = last.Text,
            Verbatim = last.Text,
            Removed = [],
            Highlight = [],
            Format = screen.FocusedField?.Kind ?? FieldKind.Other,
        });
        args["recovery"] = RecoveryCommands.TypeAgain;
        var typed = IntentFactory.Make(said, screen, _intentIds.Next(), _clock, IntentKind.Dictation, IntentAction.TypeText,
            Targets.FocusedField(screen), args, said.Confidence, Timing.Span(said, Enumerable.Range(0, said.Words.Count))) with { Source = source };
        State.Retyped(words, typed); // "scratch that" takes it away again
        return typed;
    }

    public void Prewarm(ScreenSnapshot screen) => _ = Escalation.Prewarm(screen, State);

    /// <summary>
    /// Screen perception, Week 2 (16 Dec 2026): the words are a command with a &lt;control&gt; slot
    /// ("click Programmer") whose name fits nothing on <paramref name="screen"/>. The voice session
    /// then reads the window with OCR and tries once more before Block 6b is asked. Reads only: no
    /// state changes, no intent ids used.
    /// </summary>
    public bool MissesControl(SpeechResult speech, ScreenSnapshot screen)
    {
        var route = _router.Route(speech, screen, State, _clock);
        return route.Decision.Mode == Mode.Command && route.Match is { } match && _commands.FindsNoControl(match, screen);
    }

    public void Forget(int intentId) => Escalation.Forget(intentId);

    /// <summary>
    /// A later command of a chained utterance ("switch to notepad and close it"), after an earlier
    /// one changed the window: its target is read again on <paramref name="screen"/>, the window now
    /// in front. The third field run of 10 Dec asked "close ... Google Chrome?": close was bound to
    /// the window the words were heard on. Window targets become the new window, field actions the
    /// new focused field, a control the control with the same name there (unchanged if none).
    /// </summary>
    public Intent Rebind(Intent intent, ScreenSnapshot screen)
    {
        if (intent.Kind != IntentKind.Command || intent.Target is not { } target) return intent with { SnapshotId = screen.SnapshotId };
        IntentTarget? fresh;
        if (target.ControlType == "Window" || FieldActions.Contains(intent.Action) && target.ControlId is null)
            fresh = target.ControlType == "Window" ? Targets.FocusedWindow(screen) : Targets.FocusedField(screen) ?? Targets.FocusedWindow(screen);
        else if (FieldActions.Contains(intent.Action))
            fresh = Targets.FocusedField(screen) ?? Targets.FocusedWindow(screen);
        else
        {
            var ranked = _matcher.Rank(target.Name, screen.Controls);
            fresh = ranked.Count > 0 && Score.AtLeast(ranked[0].Score, _config.Thresholds.ControlAccept) ? Targets.Of(ranked[0].Control, screen) : target;
        }
        return intent with { SnapshotId = screen.SnapshotId, Target = fresh };
    }

    /// <summary>Actions on the focused field: after a window change, the new window's field.</summary>
    private static readonly HashSet<IntentAction> FieldActions =
    [
        IntentAction.TypeText, IntentAction.Select, IntentAction.Delete, IntentAction.Undo, IntentAction.Copy, IntentAction.Paste,
        IntentAction.Format, IntentAction.NewLine, IntentAction.NewParagraph, IntentAction.Indent, IntentAction.Outdent, IntentAction.Restore,
    ];

    /// <summary>Actions after which the window in front is another one: a later command of the same utterance is read again on it.</summary>
    public static bool ChangesWindow(IntentAction action) =>
        action is IntentAction.OpenApp or IntentAction.SwitchApp or IntentAction.CloseWindow or IntentAction.MinimizeWindow;

    public async Task<PlanNext> NextStepAsync(ActionResult result, ScreenSnapshot screen, bool unchanged = false, CancellationToken ct = default)
    {
        State.Observe(screen);
        var next = await Escalation.NextAsync(result, screen, State, _clock, _intentIds.Next, unchanged, ct).ConfigureAwait(false);
        foreach (var intent in next.Intents) State.Apply(intent, screen);
        if (next.Intents.Count == 0 && next.Notice is not null) State.SaidFailed(result.UtteranceId);
        return next;
    }

    /// <summary>
    /// act.pause_plans (23 Dec 2026): "continue": the paused plan goes on from where it was held, on the screen as it is
    /// now (see <see cref="SlmEscalation.ResumeAsync"/>).
    /// </summary>
    public async Task<PlanNext> ResumePlanAsync(ScreenSnapshot screen, CancellationToken ct = default)
    {
        State.Observe(screen);
        var utteranceId = Escalation.Paused?.UtteranceId;
        var next = await Escalation.ResumeAsync(screen, State, _clock, _intentIds.Next, ct).ConfigureAwait(false);
        foreach (var intent in next.Intents) State.Apply(intent, screen);
        if (next.Intents.Count == 0 && next.Notice is not null && utteranceId is { } id) State.SaidFailed(id);
        return next;
    }

    /// <summary>
    /// A setting that was not said: Block 11's bar buttons today, keys and switches later
    /// (intent.source). Part 2's own state follows it as if it had been heard ("command mode",
    /// "wake up"). Settings only (set_mode, pause_listening, captions_toggle, show_changes);
    /// anything else is ignored and false is returned. Call it where <see cref="Process"/> runs.
    /// </summary>
    public bool Accept(Intent setting, ScreenSnapshot screen)
    {
        if (setting.Kind != IntentKind.Command || !PipelineState.IsSetting(setting.Action)) return false;
        State.Apply(setting, screen);
        return true;
    }

    /// <summary>
    /// One result. "make that a command" gives two (the delete, then the command): this returns
    /// the delete only, so use <see cref="ProcessAll"/> for live speech.
    /// </summary>
    public (ModeDecision decision, Intent? intent) Process(SpeechResult speech, ScreenSnapshot screen)
    {
        State.Observe(screen);
        var first = Step(speech, State.WithTrackedList(screen))[0];
        return (first.Decision, first.Intent);
    }

    /// <param name="Recovered">The earlier words a recovery command acted on, with this utterance's
    /// id; null for an ordinary result.</param>
    private sealed record StepResult(ModeDecision Decision, Intent? Intent, SpeechResult? Recovered);

    /// <summary>Blocks 5, 6 and 7 on one utterance or part of one: one result, or two for "make that a command".</summary>
    /// <remarks>"scratch that" gives one: the delete of the last dictation.</remarks>
    /// <param name="force">Dictation for the text between inline commands: those words are typed, never run.</param>
    /// <param name="part">Where a dictated part stands among the parts of its utterance (capital, full stop).</param>
    private List<StepResult> Step(SpeechResult speech, ScreenSnapshot screen, Mode? force = null, DictationPart? part = null)
    {
        State.Observe(screen);
        var listening = State.Mode == RouterMode.Normal;
        var route = Route(speech, screen, _clock, force);
        var recovery = route.Match?.Command.Recovery;
        if (recovery is not null && route is { AllPass: true, Decision.Mode: Mode.Command }) return Recover(recovery, route, speech, screen);

        var intent = route.Decision.Mode switch
        {
            Mode.Command => _commands.Build(route, speech, screen, State, _intentIds.Next(), _clock),
            Mode.Dictation => _dictation.Build(route, speech, screen, _intentIds.Next(), _clock, part),
            Mode.Spelling => _spelling.Build(speech, screen, _intentIds.Next(), _clock),
            _ => null, // sleep, ignore
        };
        // Phase 4: unsure whether words in a text field were text or a command: Block 9 asks "Do that, or type it?" first.
        if (intent is not null && route.AskTypeOrDo) intent.Args[TypeOrDoArg] = true;
        // Layer 2: a yes to this question teaches the wording (VoiceSession calls Learn).
        if (intent is not null && route is { NearMiss: true, Match: { } near } && _router.Tolerant is { } tolerant)
        {
            intent.Args[LearnPhraseArg] = tolerant.Canonical(route.Body.Select(t => t.Text));
            intent.Args[LearnCommandArg] = near.Command.Id;
        }
        if (intent is not null) State.Apply(intent, screen);
        if (listening && recovery is null && route.Decision.Mode is Mode.Command or Mode.Dictation) State.Heard(speech, intent);
        return [new(route.Decision, intent, null)];
    }

    /// <summary>
    /// The recovery commands (Block 6). "type that": the last words heard, routed as dictation on
    /// this screen so Block 7 cleans them for the focused field; one type_text. "make that a
    /// command": a delete of the last dictation (args.scope last_dictation, args.intent_id naming
    /// its type_text; Block 10 presses Backspace for the length it logged), then the same words
    /// routed as a command through Blocks 5 and 6 (6b may still help with a kind none). "scratch
    /// that": the same delete, and nothing after it. All carry this utterance's id and span, plus
    /// args.recovery and args.from_utterance_id. With nothing to act on: kind none, reason
    /// nothing_heard or no_dictation.
    /// </summary>
    private List<StepResult> Recover(string recovery, RouteResult route, SpeechResult speech, ScreenSnapshot screen)
    {
        var match = route.Match!;
        var span = Timing.Span(speech, route.Body.Skip(match.Start).Take(match.End - match.Start).Select(t => t.WordIndex));
        if (recovery == RecoveryCommands.TypeAgain)
        {
            return [new(route.Decision, TypeAgain(speech, screen) ?? Nothing(route, speech, screen, ReasonNothingHeard, span), null)];
        }
        if (recovery == RecoveryCommands.TypeThat)
        {
            if (State.LastHeard is not { } heard) return [new(route.Decision, Nothing(route, speech, screen, ReasonNothingHeard, span), null)];
            var words = Vouched(heard, speech);
            var typing = _router.Route(words, screen, State, _clock, force: Mode.Dictation);
            if (typing.Decision.Mode != Mode.Dictation) return [new(route.Decision, Nothing(route, speech, screen, ReasonNothingHeard, span), null)];
            var typed = Mark(_dictation.Build(typing, words, screen, _intentIds.Next(), _clock), recovery, heard, span);
            if (typed.Kind == IntentKind.Dictation) State.Retyped(heard, typed);
            return [new(typing.Decision, typed, words)];
        }

        if (State.LastDictation is not { } last) return [new(route.Decision, Nothing(route, speech, screen, ReasonNoDictation, span), null)];
        var delete = IntentFactory.Make(speech, screen, _intentIds.Next(), _clock, IntentKind.Command, IntentAction.Delete,
            Targets.FocusedField(screen),
            new JsonObject
            {
                ["matched_phrase"] = match.Pattern.Text,
                ["scope"] = ScopeLastDictation,
                ["intent_id"] = last.IntentId,
                ["recovery"] = recovery,
                ["from_utterance_id"] = last.Words.UtteranceId,
            },
            speech.Confidence, span);
        State.Apply(delete, screen);
        State.Unmade();
        if (recovery == RecoveryCommands.ScratchThat) return [new(route.Decision, delete, null)];

        var said = Vouched(last.Words, speech);
        var asCommand = _router.Route(said, screen, State, _clock, force: Mode.Command);
        Intent? command = null;
        if (asCommand.Decision.Mode == Mode.Command)
        {
            command = Mark(_commands.Build(asCommand, said, screen, State, _intentIds.Next(), _clock), recovery, last.Words, span);
            State.Apply(command, screen);
        }
        return [new(route.Decision, delete, null), new(asCommand.Decision, command, said)];
    }

    /// <summary>
    /// The earlier words, as part of this utterance: its id, and its confidence, since the user has
    /// seen or heard them back ("Heard '...'", the typed text) and now says what they meant.
    /// </summary>
    private static SpeechResult Vouched(SpeechResult words, SpeechResult now) =>
        words with { UtteranceId = now.UtteranceId, Confidence = now.Confidence };

    /// <summary>A recovered intent: this utterance's span, and where its words came from.</summary>
    private static Intent Mark(Intent intent, string recovery, SpeechResult from, (long Start, long End) span)
    {
        var args = (JsonObject)intent.Args.DeepClone();
        args["recovery"] = recovery;
        args["from_utterance_id"] = from.UtteranceId;
        return intent with { Args = args, TStartMs = span.Start, TEndMs = span.End };
    }

    /// <summary>A recovery command with nothing to act on: kind none, the same args shape as Block 6's.</summary>
    private Intent Nothing(RouteResult route, SpeechResult speech, ScreenSnapshot screen, string reason, (long Start, long End) span) =>
        IntentFactory.Make(speech, screen, _intentIds.Next(), _clock, IntentKind.None, IntentAction.None, null,
            new JsonObject
            {
                ["heard"] = string.Join(' ', route.Body.Select(t => t.Text)),
                ["matched_phrase"] = route.Match?.Pattern.Text,
                ["reason"] = reason,
            },
            speech.Confidence, span);

    /// <summary>Phase 4: the intent arg for words in a text field that may be text or a command (Block 9 asks first).</summary>
    public const string TypeOrDoArg = "type_or_do";

    /// <summary>kind none: "type that", but nothing has been heard yet.</summary>
    public const string ReasonNothingHeard = "nothing_heard";

    /// <summary>kind none: "make that a command" or "scratch that", but no dictation was sent since the last command.</summary>
    public const string ReasonNoDictation = "no_dictation";

    /// <summary>The delete's args.scope: only what Block 10 typed for args.intent_id.</summary>
    public const string ScopeLastDictation = "last_dictation";

    /// <summary>
    /// Block 5, plus one rule that needs the screen's controls: while dictating into a text
    /// field, a "click &lt;control&gt;" phrase that fits no control on screen is typed, not
    /// dropped ("click here" in an email). In command mode it stays kind none.
    /// </summary>
    private RouteResult Route(SpeechResult speech, ScreenSnapshot screen, IClock clock, Mode? force = null)
    {
        var route = _router.Route(speech, screen, State, clock, force);
        var typeInstead = route.Decision.Mode == Mode.Command
            && !route.CommandListening
            && State.Mode == RouterMode.Normal
            && screen.FocusedField is not null
            && route.Match is { } match
            && _commands.FindsNoControl(match, screen);
        return typeInstead
            ? route with { Decision = route.Decision with { Mode = Mode.Dictation }, Match = null }
            : route;
    }

    /// <summary>
    /// Dragon's pause rule inside one utterance. In dictation mode, when word timings show gaps
    /// of at least pauses.command_pause_ms, each stretch between gaps is checked on its own; a
    /// stretch that passes all four checks ("start numbered list", said alone) runs as a
    /// command, and the stretches around it are typed. Each part gets its own mode.decision
    /// and intent, in order, with the same utterance_id; removed[].word_index still points
    /// into the whole utterance's words. A list command changes list_state for the parts after
    /// it. Without timings, gaps or a command stretch, this is <see cref="Process"/>.
    /// </summary>
    public IReadOnlyList<(ModeDecision decision, Intent? intent)> ProcessAll(SpeechResult speech, ScreenSnapshot screen) =>
        Steps(speech, screen).Select(s => (s.Decision, s.Intent)).ToList();

    private List<StepResult> Steps(SpeechResult speech, ScreenSnapshot screen)
    {
        State.Observe(screen);
        // The list Part 2 started in this field, when the screen model cannot see it (2026-12-09).
        screen = State.WithTrackedList(screen);
        if (SpokenList(speech, screen) is { } listed) return listed;
        var parts = Inline(speech, screen) ?? Split(speech, screen) ?? Chain(speech, screen);
        if (parts is null) return EndImplicitList(speech, screen) ?? Step(speech, screen);

        var results = new List<StepResult>();
        var current = screen;
        Intent? before = null;       // the intent of the part before, within this utterance
        var typedEnd = "";           // the end of the text typed last, within this utterance
        for (var p = 0; p < parts.Count; p++)
        {
            var (part, offset, kind) = parts[p];
            var next = p + 1 < parts.Count ? parts[p + 1].Kind : (PartKind?)null;
            var context = Context(before, typedEnd, next, current);
            foreach (var step in Step(part, current, kind == PartKind.Text ? Mode.Dictation : null, context))
            {
                if (step.Intent is { } done)
                {
                    before = done;
                    if (done.Action == IntentAction.TypeText && IntentArgs.Read<DictationArgs>(done.Args).Text is { Length: > 0 } t) typedEnd = t;
                }
                // A recovered intent's removed[] points into its own earlier words, not this utterance's.
                if (step is { Intent: { } intent, Recovered: null }) ShiftWordIndices(intent, offset);
                results.Add(step);
                if (step.Intent?.Args["new_list_state"]?.GetValue<string>() is { } list && ContractEnum.TryParse<ListState>(list, out var state))
                {
                    current = current with { ListState = state };
                }
            }
        }
        return results;
    }

    // ---- implicit lists (12 Dec 2026, formatting.yaml lists) ------------------------------------

    /// <summary>
    /// A list said without list commands: "I need three things one milk two eggs three bread"
    /// (see <see cref="Dictation.Formatting.ImplicitLists"/> for the scoring). Runs as the same
    /// steps the spoken commands give: the lead-in typed (ending in a colon), list_start, each item
    /// typed, list_next between them, all marked args.implicit_list. In an open numbered list, an
    /// utterance that starts with the next number ("three bread") is that item. When the first item
    /// was typed alone in the last utterance ("one milk", then "two eggs"), that text is removed
    /// first (delete of the last dictation) and both utterances become the list.
    /// </summary>
    private List<StepResult>? SpokenList(SpeechResult speech, ScreenSnapshot screen)
    {
        var rules = _formatting;
        if (!rules.Enabled || !rules.ListsEnabled || speech.Words.Count < 2) return null;
        if (State.Mode != RouterMode.Normal || State.ListeningMode(screen) != Mode.Dictation) return null;
        if (!ImplicitLists.FieldTakesLists(screen, rules)) return null;
        var whole = Route(speech, screen, ZeroClock.Instance);
        if (whole.Decision.Mode != Mode.Dictation || whole.Escaped || whole.Decision.DictationStyle != DictationStyle.Clean) return null;
        var before = screen.FocusedField?.TextBefore;

        if (screen.ListState == ListState.Numbered)
        {
            var next = State.ListItemHasText ? Math.Max(State.ListItem, 1) + 1 : Math.Max(State.ListItem, 1);
            if (ImplicitLists.Detect(speech.Words, rules, next, before, continuing: true) is not { LeadEnd: 0 } more) return null;
            return RunList(speech, screen, more, fillsCurrentItem: !State.ListItemHasText);
        }
        if (screen.ListState != ListState.None) return null;

        if (ImplicitLists.Detect(speech.Words, rules, 1, before) is { } list) return RunList(speech, screen, list, fillsCurrentItem: false);

        // "one milk" typed as text last time, "two eggs" now: the two make the list.
        if (ImplicitLists.StartsWithNumber(speech.Words) == 2 && State.LastDictation is { } last && last.Words.Words.Count > 0)
        {
            var prev = last.Words.Words;
            var gap = (prev[^1].EndMs ?? 0) + rules.ListPauseMs + 500;
            var shifted = speech.Words.Select(w => w with { StartMs = w.StartMs is int s ? s + gap : null, EndMs = w.EndMs is int e ? e + gap : null });
            var joined = speech with { Words = [.. prev, .. shifted], Text = last.Words.Text + " " + speech.Text };
            if (ImplicitLists.Detect(joined.Words, rules, 1, before, utteranceStarts: new HashSet<int> { prev.Count }) is { } spanning && spanning.Items[0].EnumFrom < prev.Count && spanning.Items[^1].EnumFrom >= prev.Count)
            {
                var delete = IntentFactory.Make(speech, screen, _intentIds.Next(), _clock, IntentKind.Command, IntentAction.Delete,
                    Targets.FocusedField(screen),
                    new JsonObject
                    {
                        ["scope"] = ScopeLastDictation,
                        ["intent_id"] = last.IntentId,
                        ["recovery"] = "implicit_list",
                        ["from_utterance_id"] = last.Words.UtteranceId,
                        ["implicit_list"] = true,
                    },
                    speech.Confidence, Timing.Span(speech, [0]));
                State.Apply(delete, screen);
                State.Unmade();
                var results = new List<StepResult> { new(whole.Decision, delete, null) };
                results.AddRange(RunList(joined with { UtteranceId = speech.UtteranceId }, screen, spanning, fillsCurrentItem: false, shift: false)!);
                return results;
            }
        }
        return null;
    }

    private List<StepResult>? RunList(SpeechResult speech, ScreenSnapshot screen, SpokenList list, bool fillsCurrentItem, bool shift = true)
    {
        var results = new List<StepResult>();
        var current = screen;
        void Run(SpeechResult part, int offset, Action<Intent>? mark)
        {
            foreach (var step in Step(part, current))
            {
                if (step is { Intent: { } intent, Recovered: null })
                {
                    if (shift) ShiftWordIndices(intent, offset);
                    mark?.Invoke(intent);
                }
                results.Add(step);
                if (step.Intent?.Args["new_list_state"]?.GetValue<string>() is { } state && ContractEnum.TryParse<ListState>(state, out var listState))
                    current = current with { ListState = listState };
            }
        }

        var startedByLead = false;
        if (list.LeadEnd > 0)
        {
            var was = current.ListState;
            Run(Part(speech, 0, list.LeadEnd), 0, LeadIn);
            // 15 Dec 2026: "Start a numbered list. First item. Welcome.": the lead-in started the list, so
            // the first item fills its empty first line.
            if (was == ListState.None && current.ListState != ListState.None) fillsCurrentItem = startedByLead = true;
        }
        for (var n = 0; n < list.Items.Count; n++)
        {
            var item = list.Items[n];
            string? command = current.ListState == ListState.None ? "start numbered list"
                : n == 0 && fillsCurrentItem ? null
                : "next item";
            if (command is not null) Run(Said(speech, command, item.EnumFrom), item.EnumFrom, MarkImplicit);
            var text = Part(speech, item.From, item.To);
            // A command sentence inside an item ("Questions. End list.") runs; the rest is typed.
            if (Split(text, current) is { } pieces)
                foreach (var piece in pieces) Run(piece.Part, item.From + piece.Offset, null);
            else Run(text, item.From, null);
        }
        if (current.ListState == ListState.Numbered && !startedByLead) State.ImplicitList = State.ImplicitList || screen.ListState == ListState.None;
        LastSpokenList = list;
        return results;
    }

    /// <summary>The last spoken list found (for tests and the voice log).</summary>
    internal SpokenList? LastSpokenList { get; private set; }

    /// <summary>
    /// The open list was a spoken one, and this dictation is not its next item: the list ends first
    /// (as "exit list" would), then the words are typed. "and ..." or "also ..." continue the item.
    /// </summary>
    private List<StepResult>? EndImplicitList(SpeechResult speech, ScreenSnapshot screen)
    {
        if (!State.ImplicitList || screen.ListState != ListState.Numbered || speech.Words.Count == 0) return null;
        if (State.Mode != RouterMode.Normal || State.ListeningMode(screen) != Mode.Dictation) return null;
        var whole = Route(speech, screen, ZeroClock.Instance);
        if (whole.Decision.Mode != Mode.Dictation || whole.Escaped) return null;
        if (_formatting.ContinuationWords.Contains(Text.TextNorm.Simplify(speech.Words[0].W))) return null;
        var results = new List<StepResult>();
        var current = screen;
        foreach (var step in Step(Said(speech, "exit list", 0), current))
        {
            if (step.Intent is { } intent) MarkImplicit(intent);
            results.Add(step);
            if (step.Intent?.Args["new_list_state"]?.GetValue<string>() is { } state && ContractEnum.TryParse<ListState>(state, out var listState))
                current = current with { ListState = listState };
        }
        if (current.ListState != ListState.None) return null; // the list command did not run: type as usual
        results.AddRange(Step(speech, current));
        return results;
    }

    /// <summary>Words the user did not say but whose command the list stands for, timed at word <paramref name="at"/>.</summary>
    private static SpeechResult Said(SpeechResult speech, string phrase, int at)
    {
        var anchor = at < speech.Words.Count ? speech.Words[at] : speech.Words[^1];
        var words = phrase.Split(' ').Select(w => new WordInfo(w, anchor.StartMs, anchor.EndMs, anchor.Conf)).ToList();
        return speech with { Text = phrase, Words = words };
    }

    private static void MarkImplicit(Intent intent) => intent.Args["implicit_list"] = true;

    /// <summary>The words before a spoken list end in a colon: "I need three things:".</summary>
    private static void LeadIn(Intent intent)
    {
        if (intent.Kind != IntentKind.Dictation || intent.Args["text"]?.GetValue<string>() is not { Length: > 0 } text) return;
        var trimmed = text.TrimEnd();
        if (trimmed.EndsWith(':')) return;
        intent.Args["text"] = (trimmed.EndsWith('.') || trimmed.EndsWith(',') || trimmed.EndsWith(';') ? trimmed[..^1] : trimmed) + ":";
    }

    /// <summary>The parts to run, with each part's first word index, or null to run the utterance whole.</summary>
    private List<Piece>? Split(SpeechResult speech, ScreenSnapshot screen)
    {
        var words = speech.Words;
        if (State.Mode != RouterMode.Normal || State.ListeningMode(screen) != Mode.Dictation) return null;
        if (words.Count < 2) return null;
        var timed = words.All(w => w.StartMs is not null && w.EndMs is not null);
        // 15 Dec 2026: a sentence of its own ("Groceries. Begin a numbered list. Milk.") counts like a
        // stretch between pauses, for commands on the text field only (lists, formatting).
        var sentences = _router.Tolerant is not null;
        if (!timed && !sentences) return null;

        var stretches = new List<(int From, int To, bool PausedBefore, bool PausedAfter)>(); // word ranges, To exclusive
        var from = 0;
        var pausedBefore = true; // the utterance's start
        for (var i = 1; i < words.Count; i++)
        {
            var paused = timed && words[i].StartMs!.Value - words[i - 1].EndMs!.Value >= _config.CommandPauseMs;
            if (paused || (sentences && EndsSentence(words[i - 1].W)))
            {
                stretches.Add((from, i, pausedBefore, paused));
                from = i;
                pausedBefore = paused;
            }
        }
        stretches.Add((from, words.Count, pausedBefore, true));
        if (stretches.Count < 2) return null;
        // Between pauses every stretch is checked, as before; a sentence only when it may start a
        // command at all (most dictated sentences do not: no routing, no cost).
        bool Worth((int From, int To, bool Before, bool After) s) =>
            (s.Before && s.After) || _router.Tolerant!.MayStartCommand(words.Skip(s.From).Take(s.To - s.From).Select(w => w.W));
        if (!stretches.Any(Worth)) return null;

        var whole = Route(speech, screen, ZeroClock.Instance);
        if (whole.Decision.Mode != Mode.Dictation || whole.Escaped) return null;

        // Which stretches are commands on their own, following list_state through the list commands.
        var probeScreen = screen;
        var groups = new List<(int From, int To, bool Command)>();
        foreach (var (start, end, before, after) in stretches)
        {
            if (!Worth((start, end, before, after)))
            {
                if (groups.Count > 0 && !groups[^1].Command) groups[^1] = (groups[^1].From, end, false);
                else groups.Add((start, end, false));
                continue;
            }
            var route = Route(Part(speech, start, end), probeScreen, ZeroClock.Instance);
            // A near miss asks only when said as a whole utterance; between sentences, a window or
            // app command needs real pauses ("Thanks. Close notepad. Bye." is typed).
            var isCommand = route.Decision.Mode == Mode.Command && !route.NearMiss
                && ((before && after) || route.Match?.Command.Target == CommandTarget.FocusedField);
            if (isCommand && route.Match is { } match) probeScreen = After(match, probeScreen);
            if (!isCommand && groups.Count > 0 && !groups[^1].Command) groups[^1] = (groups[^1].From, end, false);
            else groups.Add((start, end, isCommand));
        }
        if (!groups.Any(g => g.Command)) return null;
        return groups.Select(g => new Piece(Part(speech, g.From, g.To), g.From, g.Command ? PartKind.Command : PartKind.Any)).ToList();
    }

    /// <summary>The recogniser ended a sentence after this word ("list.", "done?", "now!").</summary>
    private static bool EndsSentence(string word)
    {
        var w = word.TrimEnd('"', '\'', ')', '”', '’');
        return w.Length > 1 && w[^1] is '.' or '?' or '!' && !(w[^1] == '.' && w.Count(c => c == '.') > 1); // not "e.g." or "p.m."
    }

    /// <summary>The screen a later part will see: list_state follows the list commands.</summary>
    private static ScreenSnapshot After(PhraseMatch match, ScreenSnapshot screen) => match.Command.Action switch
    {
        IntentAction.ListStart when match.Command.Args["list_type"]?.GetValue<string>() is { } type
            && ContractEnum.TryParse<ListState>(type, out var started) => screen with { ListState = started },
        IntentAction.ListEnd => screen with { ListState = ListState.None },
        _ => screen,
    };

    /// <summary>
    /// Several commands in one breath, ported from the partner's Block 5: in command mode, an
    /// utterance that is not one command but splits at "and" / "then" (chain.connectors, dropped)
    /// into 2 to chain.max_commands parts, each a whole command on its own that would run ("open
    /// notepad and switch to word"). Each part becomes its own mode.decision and intent, in order,
    /// with the same utterance_id. Anything else runs whole, as before (kind none, then 6b). Not
    /// chained: a part that acts on a control after one that opens, switches, closes or
    /// minimises a window, since that control is on a screen Part 2 has not seen.
    /// </summary>
    private List<Piece>? Chain(SpeechResult speech, ScreenSnapshot screen)
    {
        if (_config.MaxChainedCommands < 2 || _config.ChainConnectors.Count == 0) return null;
        if (State.Mode != RouterMode.Normal || State.ListeningMode(screen) != Mode.Command) return null;

        // Typed speech may have no word list: then the words are the text's, with no timings.
        var timed = speech.Words.Count > 0;
        var words = timed
            ? speech.Words
            : speech.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => new WordInfo(w, null, null, null)).ToList();
        if (words.Count < 3 || !words.Any(w => _config.ChainConnectors.Contains(Text.TextNorm.Simplify(w.W)))) return null;
        if (Route(speech, screen, ZeroClock.Instance).AllPass) return null; // already one command

        var ranges = new List<(int From, int To)>();
        var from = 0;
        for (var i = 0; i < words.Count; i++)
        {
            if (!_config.ChainConnectors.Contains(Text.TextNorm.Simplify(words[i].W))) continue;
            if (i > from) ranges.Add((from, i));
            from = i + 1;
        }
        if (from < words.Count) ranges.Add((from, words.Count));
        if (ranges.Count < 2 || ranges.Count > _config.MaxChainedCommands) return null;

        var parts = new List<Piece>();
        var probe = screen;
        var windowChanged = false;
        foreach (var (start, end) in ranges)
        {
            var part = timed
                ? Part(speech, start, end)
                : speech with { Text = string.Join(' ', words.Skip(start).Take(end - start).Select(w => w.W)), Words = [] };
            var route = Route(part, probe, ZeroClock.Instance);
            if (route is not { AllPass: true, Decision.Mode: Mode.Command, Match: { IsFull: true } match } || match.Command.V2Action is not null) return null;
            if (windowChanged && match.Pattern.Slot == SlotKind.Control) return null;
            windowChanged |= match.Command.Action is IntentAction.OpenApp or IntentAction.SwitchApp
                or IntentAction.CloseWindow or IntentAction.MinimizeWindow;
            probe = After(match, probe);
            parts.Add(new Piece(part, timed ? start : 0, PartKind.Command));
        }
        return parts;
    }

    /// <summary>
    /// Formatting commands said inside a dictation, with no pause (13 Dec 2026; see
    /// <see cref="InlineCommands"/>): the utterance is cut at each inline command into text parts
    /// and command parts, in order. Text parts are always typed; inside one, the pause rule
    /// (<see cref="Split"/>) still finds other commands said alone between pauses. Works with or
    /// without word timings. Null when there is no inline command, or the utterance is a command
    /// or escaped as a whole ("type new line").
    /// </summary>
    private List<Piece>? Inline(SpeechResult speech, ScreenSnapshot screen)
    {
        if (!_inline.Any) return null;
        if (State.Mode != RouterMode.Normal || State.ListeningMode(screen) != Mode.Dictation) return null;
        var words = Text.TextNorm.SourceWords(speech);
        if (words.Count < 2) return null;
        var whole = Route(speech, screen, ZeroClock.Instance);
        if (whole.Decision.Mode != Mode.Dictation || whole.Escaped) return null;
        // A phrase heard unsure is typed, as the pause rule's confident check would ("new:0.5 paragraph:0.6").
        var matches = _inline.Find(words, screen.ListState)
            .Where(m => Score.AtLeast(Slice(speech, words, m.From, m.To).Confidence, _config.Thresholds.Confident))
            .ToList();
        if (matches.Count == 0) return null;

        var pieces = new List<Piece>();
        var from = 0;
        void AddText(int start, int end)
        {
            if (end <= start) return;
            var text = Slice(speech, words, start, end);
            var split = speech.Words.Count > 0 ? Split(text, screen) : null;
            if (split is null) pieces.Add(new Piece(text, start, PartKind.Text));
            else pieces.AddRange(split.Select(s => s with { Offset = s.Offset + start }));
        }
        foreach (var m in matches)
        {
            AddText(from, m.From);
            pieces.Add(new Piece(Slice(speech, words, m.From, m.To), m.From, PartKind.Command));
            from = m.To;
        }
        AddText(from, words.Count);
        return pieces;
    }

    /// <summary>Words [from, to): <see cref="Part"/> with word timings, otherwise the text's words.</summary>
    private static SpeechResult Slice(SpeechResult speech, IReadOnlyList<string> words, int from, int to) =>
        speech.Words.Count > 0
            ? Part(speech, from, to)
            : speech with { Text = string.Join(' ', words.Skip(from).Take(to - from)), Words = [] };

    /// <summary>
    /// How a dictated part fits its neighbours in the same utterance (13 Dec 2026). It starts a sentence
    /// unless it continues one across "bold on" and the like; it gets the automatic full stop only when
    /// it ends the utterance; a list item or a heading gets none, and loses the recogniser's.
    /// </summary>
    private static DictationPart Context(Intent? before, string typedEnd, PartKind? next, ScreenSnapshot screen)
    {
        var format = before?.Action == IntentAction.Format ? before.Args : null;
        var scope = format?["scope"]?.GetValue<string>();
        var ended = typedEnd.TrimEnd() is var t && (t.Length == 0 || t.EndsWith('.') || t.EndsWith('?') || t.EndsWith('!') || t.EndsWith(':'));
        var continues = scope is "on" or "off" && !ended;
        var heading = format?["style"]?.GetValue<string>() is { } style && style.StartsWith("heading", StringComparison.Ordinal);
        var inList = screen.ListState != ListState.None;
        return new DictationPart(
            StartsSentence: !continues,
            FinalStop: next is null && !inList && !heading,
            NoStop: inList || heading);
    }

    /// <summary>A part of an utterance: words, first word index, and what it may be.</summary>
    private sealed record Piece(SpeechResult Part, int Offset, PartKind Kind);

    /// <summary>Text: always typed. Command: a command phrase found on its own. Any: routed as usual.</summary>
    private enum PartKind { Any, Text, Command }

    /// <summary>Words [from, to) as their own speech.final. Timing fields stay the utterance's, so spans line up.</summary>
    private static SpeechResult Part(SpeechResult speech, int from, int to)
    {
        var words = speech.Words.Skip(from).Take(to - from).ToList();
        var confidence = words.All(w => w.Conf is not null) ? Score.Round(words.Average(w => w.Conf!.Value)) : speech.Confidence;
        return speech with { Text = string.Join(' ', words.Select(w => w.W)), Words = words, Confidence = confidence };
    }

    private static void ShiftWordIndices(Intent intent, int offset)
    {
        if (offset == 0 || intent.Args["removed"] is not JsonArray removed) return;
        foreach (var span in removed.OfType<JsonObject>())
        {
            if (span["word_index"] is not JsonArray index) continue;
            for (var i = 0; i < index.Count; i++) index[i] = index[i]!.GetValue<int>() + offset;
        }
    }

    /// <summary>For trial routes whose decision is thrown away: reads no real clock time.</summary>
    private sealed class ZeroClock : IClock
    {
        public static readonly ZeroClock Instance = new();

        public long NowMs => 0;
    }
}

/// <summary>
/// Wires a speech source and a screen model to the pipeline. Partials are never acted on;
/// speech.no_speech is ignored. One speech.final can give several results (see
/// <see cref="IUnderstandPipeline.ProcessAll"/>); each is raised in order.
/// </summary>
public sealed class UnderstandService : IDisposable
{
    private readonly ISpeechSource _speech;
    private readonly IScreenModel _screen;
    private readonly IUnderstandPipeline _pipeline;

    public UnderstandService(ISpeechSource speech, IScreenModel screen, IUnderstandPipeline pipeline)
    {
        _speech = speech;
        _screen = screen;
        _pipeline = pipeline;
        _speech.OnFinal += HandleFinal;
        _speech.OnPartial += HandlePartial;
    }

    public event Action<ModeDecision, Intent?> OnResult = delegate { };

    /// <summary>Feeds any Part 1 message in; returns the results for speech.final, otherwise null.</summary>
    public IReadOnlyList<(ModeDecision decision, Intent? intent)>? Handle(IContractMessage message)
    {
        switch (message)
        {
            case SpeechResult speech:
                return Run(speech);
            case ScreenSnapshot snapshot:
                _pipeline.Prewarm(snapshot);
                return null;
            case SpeechPartial:
                _pipeline.Prewarm(_screen.Current);
                return null;
            default:
                return null;
        }
    }

    // Speech has started: a partial is never acted on, but block 6b can get the menu read meanwhile.
    private void HandlePartial(SpeechPartial partial) => _pipeline.Prewarm(_screen.Current);

    private void HandleFinal(SpeechResult speech) => Run(speech);

    /// <summary>
    /// Waits for block 6b, which is bounded by slm.timeout_ms, so results stay in utterance order.
    /// </summary>
    private IReadOnlyList<(ModeDecision decision, Intent? intent)> Run(SpeechResult speech)
    {
        var results = _pipeline.ProcessAllAsync(speech, _screen.Current).GetAwaiter().GetResult();
        foreach (var (decision, intent) in results) OnResult(decision, intent);
        return results;
    }

    public void Dispose()
    {
        _speech.OnFinal -= HandleFinal;
        _speech.OnPartial -= HandlePartial;
    }
}
