using Assistant.Contracts;
using Assistant.Understand.Config;
using Assistant.Understand.Text;

namespace Assistant.Understand.Routing;

/// <param name="Body">Tokens after the escape word (all tokens if there was none).</param>
/// <param name="Match">The best phrase match, when the decision is command.</param>
public sealed record RouteResult(
    ModeDecision Decision,
    NormalizedUtterance Normalized,
    IReadOnlyList<NormToken> Body,
    bool Escaped,
    PhraseMatch? Match);

/// <summary>Block 5: is this a command or dictated text? Normalise, run four checks, route.</summary>
public sealed class ModeRouter
{
    private readonly UnderstandConfig _config;
    private readonly CommandCatalog _commands;
    private readonly Normalizer _normalizer;

    public ModeRouter(UnderstandConfig config, CommandCatalog commands)
    {
        _config = config;
        _commands = commands;
        _normalizer = new Normalizer(config.MaxRepeatWordLength, config.MaxFragmentLength);
    }

    public RouteResult Route(SpeechResult speech, ScreenSnapshot screen, PipelineState state, IClock clock)
    {
        var normalized = _normalizer.Normalize(speech);
        var tokens = normalized.Tokens;
        var escaped = state.Mode == RouterMode.Normal && tokens.Count > 0 && tokens[0].Text == _config.EscapeWord;
        var body = escaped ? tokens.Skip(1).ToList() : tokens;

        var maxNameWords = screen.Controls.Where(c => c.Enabled).Select(c => TextNorm.Parts(c.Name).Count).DefaultIfEmpty(0).Max();
        var matches = PhraseMatcher.FindAll(body, _commands.LiveIn(state.Mode), _config.DeicticWords)
            .Select(m => m.IsFull && !SlotFits(m, maxNameWords) ? m with { IsFull = false } : m)
            .ToList();
        var best = PhraseMatcher.Best(matches, screen.ListState);

        var checks = new ModeChecks(
            KnownPhrase: matches.Count > 0,
            // Nothing matched means nothing to be invalid (example B reports true).
            ValidInState: best is null || best.Command.IsValidIn(screen.ListState),
            // v1 simplification: the whole utterance is the phrase, or it is not said alone.
            SaidAlone: best is { IsFull: true },
            Confident: Score.AtLeast(RoutingConfidence(speech, normalized), _config.Thresholds.Confident));
        var allPass = checks is { KnownPhrase: true, ValidInState: true, SaidAlone: true, Confident: true };

        Mode mode;
        if (body.Count == 0) mode = Mode.Ignore;
        else if (state.Mode == RouterMode.Sleep) mode = allPass ? Mode.Command : Mode.Sleep;
        else if (state.Mode == RouterMode.Spelling) mode = allPass ? Mode.Command : Mode.Spelling;
        else if (escaped) mode = Mode.Dictation;
        else mode = allPass ? Mode.Command : Mode.Dictation;

        var decision = new ModeDecision
        {
            TMs = clock.NowMs,
            UtteranceId = speech.UtteranceId,
            SnapshotId = screen.SnapshotId,
            Mode = mode,
            NormalizedText = normalized.Text,
            Checks = checks,
            DictationStyle = ResolveStyle(screen, state),
        };
        return new RouteResult(decision, normalized, body, escaped, mode == Mode.Command ? best : null);
    }

    /// <summary>
    /// A &lt;control&gt; slot would otherwise swallow every trailing word ("click send when you
    /// are ready"). "Nothing left over" therefore means the slot is no longer than the longest
    /// control name on screen; anything beyond that is left over.
    /// </summary>
    private static bool SlotFits(PhraseMatch match, int maxNameWords) =>
        match.Pattern.Slot != SlotKind.Control || match.SlotTokens.Count <= maxNameWords;

    /// <summary>
    /// Speech confidence, except when stammer fragments were merged away and Part 1 gave word
    /// confidences: then the mean confidence of the words that remain. The fragments are what
    /// pulled the utterance score down, and they are no longer part of the command (example C).
    /// </summary>
    public static double RoutingConfidence(SpeechResult speech, NormalizedUtterance normalized)
    {
        if (!normalized.DroppedStammer || speech.Words.Count == 0) return speech.Confidence;
        var confs = normalized.Tokens
            .Select(t => t.WordIndex).Distinct()
            .Select(i => i < speech.Words.Count ? speech.Words[i].Conf : null)
            .ToList();
        if (confs.Count == 0 || confs.Any(c => c is null)) return speech.Confidence;
        return Score.Round(confs.Average(c => c!.Value));
    }

    /// <summary>Clean or verbatim: a voice override for this app, else the per-app rules.</summary>
    public DictationStyle ResolveStyle(ScreenSnapshot screen, PipelineState state)
    {
        if (state.StyleOverrides.TryGetValue(screen.FocusedApp.Process, out var chosen)) return chosen;
        var rules = _config.DictationStyle;
        if (rules.Verbatim.Contains(screen)) return DictationStyle.Verbatim;
        if (rules.Clean.Contains(screen)) return DictationStyle.Clean;
        return rules.Default;
    }
}
