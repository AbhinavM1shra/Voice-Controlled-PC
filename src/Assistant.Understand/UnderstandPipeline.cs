using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Assist;
using Assistant.Understand.Commands;
using Assistant.Understand.Config;
using Assistant.Understand.Dictation;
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
}

/// <summary>Running intent_id counter.</summary>
public sealed class Sequence(int start = 1)
{
    private int _next = start;

    public int Next() => Interlocked.Increment(ref _next) - 1;
}

public sealed class UnderstandPipeline : IUnderstandPipeline
{
    private readonly IClock _clock;
    private readonly Sequence _intentIds;
    private readonly UnderstandConfig _config;
    private readonly ModeRouter _router;
    private readonly CommandEngine _commands;
    private readonly DictationEngine _dictation;
    private readonly SpellingEngine _spelling = new();

    /// <param name="assist">The SLM for block 6b; null means grammar only.</param>
    public UnderstandPipeline(UnderstandData data, IClock clock, Sequence? intentIds = null, IControlMatcher? matcher = null,
        ILanguageAssist? assist = null)
    {
        Escalation = new SlmEscalation(data, assist ?? NullAssist.Instance);
        _clock = clock;
        _intentIds = intentIds ?? new Sequence();
        _config = data.Config;
        _router = new ModeRouter(data.Config, data.Commands);
        var t = data.Config.Thresholds;
        _commands = new CommandEngine(
            data.Config,
            matcher ?? new LevenshteinControlMatcher(t.PartialNameFactor, t.PhoneticScore),
            new ListStateMachine(data.Config));
        _dictation = new DictationEngine(data.Config);
    }

    public PipelineState State { get; } = new();

    /// <summary>Block 6b. <c>Escalation.Enabled = false</c> is grammar only.</summary>
    public SlmEscalation Escalation { get; }

    public async Task<IReadOnlyList<(ModeDecision decision, Intent? intent)>> ProcessAllAsync(
        SpeechResult speech, ScreenSnapshot screen, CancellationToken ct = default)
    {
        var results = ProcessAll(speech, screen).ToList();
        for (var i = 0; i < results.Count; i++)
        {
            var (decision, intent) = results[i];
            if (intent is null || !Escalation.ShouldEscalate(decision, intent, speech, screen, State)) continue;
            var better = await Escalation.EscalateAsync(intent, decision, speech, screen, State, _clock, ct).ConfigureAwait(false);
            State.Apply(better, screen);
            results[i] = (decision, better);
        }
        return results;
    }

    public void Prewarm(ScreenSnapshot screen) => _ = Escalation.Prewarm(screen, State);

    public (ModeDecision decision, Intent? intent) Process(SpeechResult speech, ScreenSnapshot screen)
    {
        State.Observe(screen);
        var route = Route(speech, screen, _clock);
        var intent = route.Decision.Mode switch
        {
            Mode.Command => _commands.Build(route, speech, screen, State, _intentIds.Next(), _clock),
            Mode.Dictation => _dictation.Build(route, speech, screen, _intentIds.Next(), _clock),
            Mode.Spelling => _spelling.Build(speech, screen, _intentIds.Next(), _clock),
            _ => null, // sleep, ignore
        };
        if (intent is not null) State.Apply(intent, screen);
        return (route.Decision, intent);
    }

    /// <summary>
    /// Block 5, plus one rule that needs the screen's controls: while dictating into a text
    /// field, a "click &lt;control&gt;" phrase that fits no control on screen is typed, not
    /// dropped ("click here" in an email). In command mode it stays kind none.
    /// </summary>
    private RouteResult Route(SpeechResult speech, ScreenSnapshot screen, IClock clock)
    {
        var route = _router.Route(speech, screen, State, clock);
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
    public IReadOnlyList<(ModeDecision decision, Intent? intent)> ProcessAll(SpeechResult speech, ScreenSnapshot screen)
    {
        State.Observe(screen);
        var parts = Split(speech, screen) ?? Chain(speech, screen);
        if (parts is null) return [Process(speech, screen)];

        var results = new List<(ModeDecision, Intent?)>();
        var current = screen;
        foreach (var (part, offset) in parts)
        {
            var (decision, intent) = Process(part, current);
            if (intent is not null) ShiftWordIndices(intent, offset);
            results.Add((decision, intent));
            if (intent?.Args["new_list_state"]?.GetValue<string>() is { } list && ContractEnum.TryParse<ListState>(list, out var state))
            {
                current = current with { ListState = state };
            }
        }
        return results;
    }

    /// <summary>The parts to run, with each part's first word index, or null to run the utterance whole.</summary>
    private List<(SpeechResult Part, int Offset)>? Split(SpeechResult speech, ScreenSnapshot screen)
    {
        var words = speech.Words;
        if (State.Mode != RouterMode.Normal || State.ListeningMode(screen) != Mode.Dictation) return null;
        if (words.Count < 2 || words.Any(w => w.StartMs is null || w.EndMs is null)) return null;

        var whole = Route(speech, screen, ZeroClock.Instance);
        if (whole.Decision.Mode != Mode.Dictation || whole.Escaped) return null;

        var stretches = new List<(int From, int To)>(); // word ranges, To exclusive
        var from = 0;
        for (var i = 1; i < words.Count; i++)
        {
            if (words[i].StartMs!.Value - words[i - 1].EndMs!.Value >= _config.CommandPauseMs)
            {
                stretches.Add((from, i));
                from = i;
            }
        }
        stretches.Add((from, words.Count));
        if (stretches.Count < 2) return null;

        // Which stretches are commands on their own, following list_state through the list commands.
        var probeScreen = screen;
        var groups = new List<(int From, int To, bool Command)>();
        foreach (var (start, end) in stretches)
        {
            var route = Route(Part(speech, start, end), probeScreen, ZeroClock.Instance);
            var isCommand = route.Decision.Mode == Mode.Command;
            if (isCommand && route.Match is { } match) probeScreen = After(match, probeScreen);
            if (!isCommand && groups.Count > 0 && !groups[^1].Command) groups[^1] = (groups[^1].From, end, false);
            else groups.Add((start, end, isCommand));
        }
        if (!groups.Any(g => g.Command)) return null;
        return groups.Select(g => (Part(speech, g.From, g.To), g.From)).ToList();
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
    private List<(SpeechResult Part, int Offset)>? Chain(SpeechResult speech, ScreenSnapshot screen)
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

        var parts = new List<(SpeechResult Part, int Offset)>();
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
            parts.Add((part, timed ? start : 0));
        }
        return parts;
    }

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
