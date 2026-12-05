using Assistant.Contracts;
using Assistant.Understand.Commands;
using Assistant.Understand.Dictation;
using Assistant.Understand.Routing;

namespace Assistant.Understand;

/// <summary>Part 2: recognised speech + the screen -> a mode decision and (usually) an intent.</summary>
public interface IUnderstandPipeline
{
    (ModeDecision decision, Intent? intent) Process(SpeechResult speech, ScreenSnapshot screen);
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
    private readonly ModeRouter _router;
    private readonly CommandEngine _commands;
    private readonly DictationEngine _dictation;
    private readonly SpellingEngine _spelling = new();

    public UnderstandPipeline(UnderstandData data, IClock clock, Sequence? intentIds = null, IControlMatcher? matcher = null)
    {
        _clock = clock;
        _intentIds = intentIds ?? new Sequence();
        _router = new ModeRouter(data.Config, data.Commands);
        _commands = new CommandEngine(
            data.Config,
            matcher ?? new LevenshteinControlMatcher(data.Config.Thresholds.PartialNameFactor),
            new ListStateMachine(data.Config));
        _dictation = new DictationEngine(data.Config);
    }

    public PipelineState State { get; } = new();

    public (ModeDecision decision, Intent? intent) Process(SpeechResult speech, ScreenSnapshot screen)
    {
        var route = _router.Route(speech, screen, State, _clock);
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
}

/// <summary>
/// Wires a speech source and a screen model to the pipeline. Partials are never acted on;
/// speech.no_speech is ignored.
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
    }

    public event Action<ModeDecision, Intent?> OnResult = delegate { };

    /// <summary>Feeds any Part 1 message in; returns the result for speech.final, otherwise null.</summary>
    public (ModeDecision decision, Intent? intent)? Handle(IContractMessage message) =>
        message is SpeechResult speech ? Run(speech) : null;

    private void HandleFinal(SpeechResult speech) => Run(speech);

    private (ModeDecision decision, Intent? intent) Run(SpeechResult speech)
    {
        var result = _pipeline.Process(speech, _screen.Current);
        OnResult(result.decision, result.intent);
        return result;
    }

    public void Dispose() => _speech.OnFinal -= HandleFinal;
}
