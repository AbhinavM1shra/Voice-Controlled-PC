using Assistant.Contracts;
using Assistant.Understand.Config;
using Assistant.Understand.Text;

namespace Assistant.Understand.Routing;

/// <param name="Body">Tokens after a leading escape or force-command word (all tokens if there was none).</param>
/// <param name="Escaped">Started with an escape word ("literal", "type"): always dictation. Also set when a
/// recovery forces the words to dictation and they start with an escape or "command" word: that
/// first word is not typed.</param>
/// <param name="Match">The best phrase match, when the decision is command (null if nothing matched).</param>
/// <param name="AllPass">All four checks passed, so a command decision can run. False in
/// command mode for an utterance that is not a usable command: Block 6 reports kind none.</param>
/// <param name="CommandListening">Command mode (no focused field, "command mode") or a leading
/// "command": the user cannot be dictating, so nothing is ever typed.</param>
public sealed record RouteResult(
    ModeDecision Decision,
    NormalizedUtterance Normalized,
    IReadOnlyList<NormToken> Body,
    bool Escaped,
    PhraseMatch? Match,
    bool AllPass = true,
    bool CommandListening = false);

/// <summary>
/// Block 5: is this a command or dictated text? Normalise, run four checks, route.
/// In dictation mode (focus in a text field, or "dictation mode") only an utterance that
/// passes all four checks is a command. In command mode (no focused field, "command mode", or
/// a leading "command") every utterance is a command, and one that fails a check becomes
/// kind none rather than typed text. A leading "literal" / "type" always means dictation.
/// </summary>
public sealed class ModeRouter
{
    private enum Lead { None, Escape, ForceCommand }

    private readonly UnderstandConfig _config;
    private readonly CommandCatalog _commands;
    private readonly Normalizer _normalizer;
    private readonly IReadOnlySet<string> _appNames;

    public ModeRouter(UnderstandConfig config, CommandCatalog commands)
    {
        _config = config;
        _commands = commands;
        _normalizer = new Normalizer(config.MaxRepeatWordLength, config.MaxFragmentLength);
        // The <app> slot: known_apps plus any installed apps a host added (UnderstandData.WithApps).
        _appNames = config.InstalledApps.Count == 0 ? config.KnownApps : config.KnownApps.Union(config.InstalledApps).ToHashSet(StringComparer.Ordinal);
    }

    /// <param name="force">
    /// For the recovery commands (Part 2's Block 6): route these words as dictation ("type that") or
    /// as a command ("make that a command") whatever the listening mode, as a leading escape or
    /// "command" word would. A leading escape or "command" word already in the words is dropped.
    /// </param>
    public RouteResult Route(SpeechResult speech, ScreenSnapshot screen, PipelineState state, IClock clock, Mode? force = null)
    {
        var normalized = _normalizer.Normalize(speech);
        var tokens = normalized.Tokens;
        var live = _commands.LiveIn(state.Mode).ToList();
        var maxNameWords = screen.Controls.Where(c => c.Enabled).Select(c => TextNorm.Parts(c.Name).Count).DefaultIfEmpty(0).Max();

        var always = live.Where(c => !c.CommandModeOnly).ToList();
        var lead = state.Mode == RouterMode.Normal ? LeadOf(tokens, always, maxNameWords) : Lead.None;
        var escaped = force switch
        {
            Mode.Dictation => lead != Lead.None,
            Mode.Command => false,
            _ => lead == Lead.Escape,
        };
        var body = lead == Lead.None ? tokens : tokens.Skip(1).ToList();
        var commandMode = state.Mode == RouterMode.Normal && (force is null
            ? lead == Lead.ForceCommand || (lead == Lead.None && state.ListeningMode(screen) == Mode.Command)
            : force == Mode.Command);
        // "back", "click", "louder", a bare number: commands only in command mode; while dictating they are words.
        if (!commandMode) live = always;

        var matches = Matches(body, live, maxNameWords);
        // A whole phrase whose only free part is a <control> or <app> slot may have swallowed
        // the extra words ("click bold in word": control "bold in word"), so try without them.
        if (!escaped && !matches.Any(m => m.IsFull && m.Pattern.Slot is not (SlotKind.Control or SlotKind.App)))
        {
            // "umm, click send", "please click send", "click send on outlook": judge the
            // command without the extra words, but only if that leaves a whole phrase.
            var core = Core(body, screen);
            if (core.Count > 0 && core.Count < body.Count)
            {
                var coreMatches = Matches(core, live, maxNameWords);
                if (coreMatches.Any(m => m.IsFull)) (body, matches) = (core, coreMatches);
            }
        }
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
        else if (escaped || force == Mode.Dictation) mode = Mode.Dictation;
        else if (commandMode) mode = Mode.Command;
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
        return new RouteResult(decision, normalized, body, escaped, mode == Mode.Command ? best : null, allPass, commandMode);
    }

    private IReadOnlyList<PhraseMatch> Matches(IReadOnlyList<NormToken> tokens, IReadOnlyList<CommandDef> live, int maxNameWords) =>
        PhraseMatcher.FindAll(tokens, live, _config.DeicticWords, _appNames)
            // A generic one-word command counts only said on its own: "back" inside "go back to the start" is text.
            .Where(m => m.IsFull || !m.Command.CommandModeOnly)
            .Select(m => m.IsFull && !SlotFits(m, maxNameWords) ? m with { IsFull = false } : m)
            .ToList();

    /// <summary>
    /// A leading escape ("literal", "type") or force-command word ("command"), unless the
    /// whole utterance is itself a command phrase ("command mode").
    /// </summary>
    private Lead LeadOf(IReadOnlyList<NormToken> tokens, IReadOnlyList<CommandDef> live, int maxNameWords)
    {
        if (tokens.Count == 0) return Lead.None;
        var lead = _config.EscapeWords.Contains(tokens[0].Text) ? Lead.Escape
            : _config.ForceCommandWords.Contains(tokens[0].Text) ? Lead.ForceCommand
            : Lead.None;
        return lead != Lead.None && Matches(tokens, live, maxNameWords).Any(m => m.IsFull) ? Lead.None : lead;
    }

    /// <summary>
    /// The tokens without leading fillers and polite words ("umm", "please"), trailing polite
    /// words ("click send please"), and a
    /// trailing "on / in [the] &lt;focused app&gt;" ("on outlook" while Outlook has focus).
    /// </summary>
    private List<NormToken> Core(IReadOnlyList<NormToken> tokens, ScreenSnapshot screen)
    {
        var start = 0;
        while (start < tokens.Count && (_config.IsFiller(tokens[start].Text) || _config.PoliteWords.Contains(tokens[start].Text))) start++;

        var end = tokens.Count;
        while (end > start && _config.PoliteWords.Contains(tokens[end - 1].Text)) end--;
        var app = TextNorm.Parts(screen.FocusedApp.Name);
        if (app.Count > 0 && end - start > app.Count
            && tokens.Skip(end - app.Count).Take(app.Count).Select(t => t.Text).SequenceEqual(app, StringComparer.Ordinal))
        {
            var cut = end - app.Count;
            if (cut - 1 > start && _config.AppSuffixArticles.Contains(tokens[cut - 1].Text)) cut--;
            if (cut - 1 > start && _config.AppSuffixPrepositions.Contains(tokens[cut - 1].Text)) end = cut - 1;
        }
        return tokens.Skip(start).Take(end - start).ToList();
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
