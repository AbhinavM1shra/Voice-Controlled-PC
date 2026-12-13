using VoicePc.Routing.Grammar;
using VoicePc.Routing.Text;
using VoicePc.Speech;

namespace VoicePc.Routing;

/// <summary>
/// Layer 4's decision for every final transcript (architecture doc, "Layer 4 · Mode manager and
/// router"): command, text, dictation command, spelling, or a control phrase the mode manager
/// carries out. Single-threaded and deterministic, so every rule is unit-tested.
/// </summary>
/// <remarks>
/// <para>While dictating, a phrase is a command only if it matches a template exactly, stands alone
/// between pauses at least <see cref="RoutingOptions.CommandPause"/> long, and is recognised
/// confidently (Dragon's rule, as adopted in Baton). Pauses come from Layer 2: the pause before and
/// after the segment and, inside it, the gaps between voiced spans, mapped to words through the
/// recogniser's word timings. A released talk key counts as a pause.</para>
/// <para>Escapes: "type …" forces text, "command …" forces a command, Shift with the talk key forces
/// text. In Dictation mode "type" only escapes when what follows would otherwise be a command, so a
/// sentence such as "Type your name." stays text.</para>
/// </remarks>
public sealed class Router
{
    private static readonly TimeSpan Forever = TimeSpan.FromDays(1);

    private readonly PhraseGrammar grammar;
    private readonly ModeManager modes;
    private readonly RoutingOptions options;
    private long lastActivationId = -1;

    public Router(PhraseGrammar grammar, ModeManager modes, RoutingOptions? options = null)
    {
        this.grammar = grammar;
        this.modes = modes;
        this.options = options ?? new RoutingOptions();
    }

    public ModeManager Modes => modes;

    public PhraseGrammar Grammar => grammar;

    /// <summary>Routes one final transcript; returns the routing events (and any mode changes), in order.</summary>
    public IReadOnlyList<SpeechEvent> Route(TranscriptFinal final, TimeSpan now)
    {
        var output = new List<SpeechEvent>();
        var segment = final.Segment;
        var transcript = final.Transcript;
        bool newActivation = segment.ActivationId != lastActivationId;
        lastActivationId = segment.ActivationId;
        var mode = modes.Mode;
        long id = segment.Id;
        TimeSpan speechEnd = segment.SpeechEnd;

        if (segment.EndReason == SegmentEndReason.Cancelled)
        {
            return output;
        }
        var phrase = PhraseNormalizer.Normalize(transcript.Text);
        if (transcript.IsEmpty || phrase.IsEmpty)
        {
            output.Add(new IgnoredRoute(now, id, transcript.Text, mode, RouteReason.Empty, "nothing recognised") { SpeechEnd = speechEnd });
            return output;
        }

        switch (mode)
        {
            case RecognitionMode.Sleep:
                RouteSleep(phrase, transcript.Text, now, id, speechEnd, output);
                return output;
            case RecognitionMode.Spelling:
                RouteSpelling(phrase, transcript.Text, now, id, speechEnd, output);
                return output;
        }

        if (phrase.Tokens.All(t => options.Fillers.Contains(t.Text)))
        {
            output.Add(new IgnoredRoute(now, id, transcript.Text, mode, RouteReason.Filler, "only filler words") { SpeechEnd = speechEnd });
            return output;
        }

        if (segment.ShiftHeld)
        {
            output.Add(new DictationTextRoute(now, id, transcript.Text, mode, RouteReason.ShiftEscape) { SpeechEnd = speechEnd });
            return output;
        }

        var (before, after) = SegmentPauses(segment, newActivation);
        bool segmentAlone = before >= options.CommandPause && after >= options.CommandPause;

        // A phrase that is itself a template ("command mode") is never an escape.
        var whole = grammar.Match(phrase, mode);
        bool escapable = whole is not { Exact: true };

        // "type …": force text.
        if (escapable && phrase.Count > 1 && options.TypeEscapes.Contains(phrase.Tokens[0].Text))
        {
            var rest = phrase.Slice(1, phrase.Count - 1);
            if (mode == RecognitionMode.Command || grammar.Match(rest, mode) is not null)
            {
                output.Add(new DictationTextRoute(now, id, StripLeadingPunctuation(phrase.OriginalFrom(1)), mode, RouteReason.TypeEscape) { SpeechEnd = speechEnd });
                return output;
            }
        }

        // "command …": force a command.
        if (escapable && phrase.Count > 1 && options.CommandEscapes.Contains(phrase.Tokens[0].Text) && (mode == RecognitionMode.Command || segmentAlone))
        {
            var rest = phrase.Slice(1, phrase.Count - 1);
            string restText = StripLeadingPunctuation(phrase.OriginalFrom(1));
            AddCommandOrChain(rest, restText, grammar.Match(rest, RecognitionMode.Command), RouteReason.CommandEscape, transcript.Confidence, now, id, speechEnd, output);
            return output;
        }

        if (mode == RecognitionMode.Command)
        {
            AddCommandOrChain(phrase, transcript.Text, whole, RouteReason.CommandMode, transcript.Confidence, now, id, speechEnd, output);
            return output;
        }

        RouteDictation(final, before, after, now, output);
        return output;
    }

    /// <summary>Esc or the status bar's stop button: announce a stop (the host also cancels Layer 2's utterance in progress).</summary>
    public IReadOnlyList<SpeechEvent> Stop(TimeSpan now, string source = "(Esc)") =>
        [new ControlRoute(now, 0, source, modes.Mode, RouteReason.CommandMode, ControlAction.Stop, null)];

    private void RouteDictation(TranscriptFinal final, TimeSpan before, TimeSpan after, TimeSpan now, List<SpeechEvent> output)
    {
        var segment = final.Segment;
        var pieces = SplitAtPauses(final, before, after);
        var text = new List<string>();
        var textReason = RouteReason.Dictation;
        TimeSpan textEnd = segment.SpeechEnd;
        long id = segment.Id;

        void FlushText()
        {
            if (text.Count > 0)
            {
                output.Add(new DictationTextRoute(now, id, string.Join(' ', text), RecognitionMode.Dictation, textReason) { SpeechEnd = textEnd });
                text.Clear();
                textReason = RouteReason.Dictation;
            }
        }

        foreach (var piece in pieces)
        {
            var mode = modes.Mode;
            var phrase = PhraseNormalizer.Normalize(piece.Text);
            if (phrase.IsEmpty)
            {
                continue;
            }
            TimeSpan pieceEnd = segment.StartTime + piece.End;
            if (mode != RecognitionMode.Dictation)
            {
                // A control phrase earlier in this utterance changed the mode: the rest follows the new mode.
                FlushText();
                switch (mode)
                {
                    case RecognitionMode.Command:
                        AddCommand(phrase, piece.Text, grammar.Match(phrase, mode), RouteReason.CommandMode, piece.Confidence, now, id, pieceEnd, output);
                        break;
                    case RecognitionMode.Spelling:
                        RouteSpelling(phrase, piece.Text, now, id, pieceEnd, output);
                        break;
                    default:
                        RouteSleep(phrase, piece.Text, now, id, pieceEnd, output);
                        break;
                }
                continue;
            }

            var match = grammar.Match(phrase, mode);
            bool alone = piece.PauseBefore >= options.CommandPause && piece.PauseAfter >= options.CommandPause;
            bool confident = piece.Confidence is not float c || c >= options.MinConfidence;
            if (match is { Exact: true } && alone && confident)
            {
                FlushText();
                AddCommand(phrase, piece.Text, match, RouteReason.IsolatedExactPhrase, piece.Confidence, now, id, pieceEnd, output);
                continue;
            }
            var reason = match is { Exact: true } ? (alone ? RouteReason.LowConfidence : RouteReason.NotIsolated) : RouteReason.Dictation;
            if (text.Count == 0 || reason == RouteReason.Dictation)
            {
                textReason = reason;
            }
            text.Add(piece.Text);
            textEnd = pieceEnd;
        }
        FlushText();
    }

    /// <summary>
    /// Routes a command phrase, or each command of a chain ("Open Chrome, close Edge.") when the whole
    /// phrase is not one exact command but splits into several.
    /// </summary>
    private void AddCommandOrChain(NormalizedPhrase phrase, string text, GrammarMatch? whole, RouteReason reason, float? confidence,
        TimeSpan now, long id, TimeSpan speechEnd, List<SpeechEvent> output)
    {
        if (whole is not { Exact: true } && FindChain(phrase, RecognitionMode.Command) is { } chain)
        {
            foreach (var (part, match) in chain)
            {
                AddCommand(part, PartText(part), match, RouteReason.CommandChain, confidence, now, id, speechEnd, output);
            }
            return;
        }
        AddCommand(phrase, text, whole, reason, confidence, now, id, speechEnd, output);
    }

    /// <summary>
    /// Several commands said in one breath, as Dragonfly's continuous command recognition and Talon
    /// allow. First the recogniser's own clause breaks (punctuation, "and", "then"), where every part
    /// must match a template; failing that, the fewest exact matches that cover the whole phrase
    /// ("open chrome close edge"). Null when neither gives two or more commands.
    /// </summary>
    private List<(NormalizedPhrase Part, GrammarMatch Match)>? FindChain(NormalizedPhrase phrase, RecognitionMode mode)
    {
        if (options.MaxChainedCommands < 2 || phrase.Count < 2)
        {
            return null;
        }
        var atBreaks = SplitAtBreaks(phrase);
        if (atBreaks.Count is >= 2 && atBreaks.Count <= options.MaxChainedCommands)
        {
            var parts = new List<(NormalizedPhrase, GrammarMatch)>(atBreaks.Count);
            foreach (var part in atBreaks)
            {
                if (grammar.Match(part, mode) is not { } match)
                {
                    parts = null;
                    break;
                }
                parts.Add((part, match));
            }
            if (parts is not null)
            {
                return parts;
            }
        }
        return CoverExactly(phrase, mode);
    }

    /// <summary>The phrase cut after words ending in , ; : . ? ! and at "and"/"then" (which are dropped).</summary>
    private List<NormalizedPhrase> SplitAtBreaks(NormalizedPhrase phrase)
    {
        var parts = new List<NormalizedPhrase>();
        int start = 0;
        for (int i = 0; i < phrase.Count; i++)
        {
            var token = phrase.Tokens[i];
            if (options.ChainConnectors.Contains(token.Text))
            {
                if (i > start)
                {
                    parts.Add(phrase.Slice(start, i - start));
                }
                start = i + 1;
                continue;
            }
            bool lastTokenOfWord = i + 1 == phrase.Count || phrase.Tokens[i + 1].FirstWord > token.LastWord;
            if (lastTokenOfWord && i + 1 < phrase.Count && EndsClause(phrase.OriginalWords[token.LastWord]))
            {
                parts.Add(phrase.Slice(start, i + 1 - start));
                start = i + 1;
            }
        }
        if (start < phrase.Count)
        {
            parts.Add(phrase.Slice(start, phrase.Count - start));
        }
        return parts;
    }

    /// <summary>The fewest exact template matches covering the phrase (connectors between them dropped), or null.</summary>
    private List<(NormalizedPhrase Part, GrammarMatch Match)>? CoverExactly(NormalizedPhrase phrase, RecognitionMode mode)
    {
        int n = phrase.Count;
        if (n > 24)
        {
            return null; // a long sentence is a request for Layer 5, not a run of short commands
        }
        var fewest = new int[n + 1];
        Array.Fill(fewest, int.MaxValue);
        fewest[0] = 0;
        var back = new (int From, int Start, GrammarMatch? Match)[n + 1];
        for (int i = 0; i < n; i++)
        {
            if (fewest[i] == int.MaxValue || fewest[i] >= options.MaxChainedCommands)
            {
                continue;
            }
            int start = i;
            while (i > 0 && start < n && options.ChainConnectors.Contains(phrase.Tokens[start].Text))
            {
                start++;
            }
            for (int end = start + 1; end <= n; end++)
            {
                if (fewest[i] + 1 >= fewest[end])
                {
                    continue;
                }
                if (grammar.Match(phrase.Slice(start, end - start), mode) is { Exact: true } match)
                {
                    fewest[end] = fewest[i] + 1;
                    back[end] = (i, start, match);
                }
            }
        }
        if (fewest[n] == int.MaxValue || fewest[n] < 2)
        {
            return null;
        }
        var parts = new List<(NormalizedPhrase, GrammarMatch)>();
        for (int at = n; at > 0; at = back[at].From)
        {
            parts.Add((phrase.Slice(back[at].Start, at - back[at].Start), back[at].Match!));
        }
        parts.Reverse();
        return parts;
    }

    private static bool EndsClause(string word)
    {
        string trimmed = word.TrimEnd('"', '\'', ')', '”', '’');
        return trimmed.Length > 0 && trimmed[^1] is ',' or ';' or ':' or '.' or '?' or '!';
    }

    /// <summary>A chained part's words as recognised, without the punctuation that separated it ("Open Chrome," → "Open Chrome").</summary>
    private static string PartText(NormalizedPhrase part) =>
        StripLeadingPunctuation(string.Join(' ', part.OriginalWords)).TrimEnd(',', ';', ':', ' ');

    /// <summary>Routes a phrase that is a command, by where its match belongs.</summary>
    private void AddCommand(NormalizedPhrase phrase, string text, GrammarMatch? match, RouteReason reason, float? confidence,
        TimeSpan now, long id, TimeSpan speechEnd, List<SpeechEvent> output)
    {
        var mode = modes.Mode;
        switch (match?.Match.Target)
        {
            case PhraseTarget.Control when match.Entry.Action is { } action:
                output.Add(new ControlRoute(now, id, text, mode, reason, action, match.Match) { SpeechEnd = speechEnd });
                output.AddRange(modes.Apply(action, now));
                break;
            case PhraseTarget.Dictation:
                output.Add(new DictationCommandRoute(now, id, text, mode, reason, match.Match) { SpeechEnd = speechEnd });
                break;
            default:
                output.Add(new CommandRoute(now, id, text, mode, reason, phrase.Text, match?.Match, confidence) { SpeechEnd = speechEnd });
                break;
        }
    }

    private void RouteSleep(NormalizedPhrase phrase, string text, TimeSpan now, long id, TimeSpan speechEnd, List<SpeechEvent> output)
    {
        var match = grammar.Match(phrase, RecognitionMode.Sleep);
        if (match is { Match.Target: PhraseTarget.Control, Entry.Action: { } action })
        {
            output.Add(new ControlRoute(now, id, text, RecognitionMode.Sleep, RouteReason.Sleeping, action, match.Match) { SpeechEnd = speechEnd });
            output.AddRange(modes.Apply(action, now));
            return;
        }
        output.Add(new IgnoredRoute(now, id, text, RecognitionMode.Sleep, RouteReason.Sleeping, "asleep: say \"wake up\"") { SpeechEnd = speechEnd });
    }

    private void RouteSpelling(NormalizedPhrase phrase, string text, TimeSpan now, long id, TimeSpan speechEnd, List<SpeechEvent> output)
    {
        const RecognitionMode mode = RecognitionMode.Spelling;
        var match = grammar.Match(phrase, mode);
        switch (match?.Match.Id)
        {
            case "spelling.done" or "stop_spelling": // stop_spelling: commands.yaml's id
                output.Add(new SpellingRoute(now, id, text, mode, RouteReason.Spelling, SpellingAction.Done, "") { SpeechEnd = speechEnd });
                output.AddRange(modes.EndSpelling(now, "done"));
                return;
            case "spelling.cancel":
                output.Add(new SpellingRoute(now, id, text, mode, RouteReason.Spelling, SpellingAction.Cancel, "") { SpeechEnd = speechEnd });
                output.AddRange(modes.EndSpelling(now, "spelling cancelled"));
                return;
            case "spelling.backspace":
                string count = match.Match.Slot("count") ?? match.Match.Slot("number") ?? "1";
                output.Add(new SpellingRoute(now, id, text, mode, RouteReason.Spelling, SpellingAction.Backspace, count) { SpeechEnd = speechEnd });
                return;
        }
        if (match is { Match.Target: PhraseTarget.Control, Entry.Action: { } action })
        {
            output.Add(new ControlRoute(now, id, text, mode, RouteReason.Spelling, action, match.Match) { SpeechEnd = speechEnd });
            output.AddRange(modes.Apply(action, now));
            return;
        }

        // "<letters> done" in one breath: spell, then finish.
        bool done = false;
        if (phrase.Count > 1 && phrase.Tokens[^1].Text is "done")
        {
            phrase = phrase.Slice(0, phrase.Count - 1);
            done = true;
        }
        string? chars = SpellingParser.Parse(phrase, out string? unknown);
        if (chars is null)
        {
            output.Add(new IgnoredRoute(now, id, text, mode, RouteReason.Spelling, $"not a letter, digit or symbol: \"{unknown}\"") { SpeechEnd = speechEnd });
            return;
        }
        output.Add(new SpellingRoute(now, id, text, mode, RouteReason.Spelling, SpellingAction.Characters, chars) { SpeechEnd = speechEnd });
        if (done)
        {
            output.Add(new SpellingRoute(now, id, "done", mode, RouteReason.Spelling, SpellingAction.Done, "") { SpeechEnd = speechEnd });
            output.AddRange(modes.EndSpelling(now, "done"));
        }
    }

    /// <summary>
    /// Silence before and after the segment for the isolation test. A key press or release, the end of
    /// hands-free listening and similar breaks count as pauses; a split for length does not.
    /// </summary>
    internal static (TimeSpan Before, TimeSpan After) SegmentPauses(AudioSegment segment, bool newActivation)
    {
        TimeSpan before = segment.ContinuesPrevious ? TimeSpan.Zero
            : newActivation && segment.Trigger == ActivationTrigger.PushToTalk ? Forever
            : segment.PauseBefore;
        TimeSpan after = segment.EndReason switch
        {
            SegmentEndReason.Released or SegmentEndReason.ListeningStopped or SegmentEndReason.Flushed
                or SegmentEndReason.Muted or SegmentEndReason.DeviceChanged => Forever,
            SegmentEndReason.MaxLengthHardCut => TimeSpan.Zero,
            _ => segment.PauseAfter,
        };
        return (before, after);
    }

    /// <summary>A stretch of an utterance between pauses, with the words in it.</summary>
    internal sealed record Piece(string Text, TimeSpan Start, TimeSpan End, TimeSpan PauseBefore, TimeSpan PauseAfter, float? Confidence);

    /// <summary>
    /// Splits a dictated utterance at internal pauses of at least the command pause. Without word
    /// timings (or with splitting off) the whole utterance is one piece.
    /// </summary>
    internal List<Piece> SplitAtPauses(TranscriptFinal final, TimeSpan before, TimeSpan after)
    {
        var segment = final.Segment;
        var words = final.Transcript.Words;
        TimeSpan speechStart = segment.SpeechStart - segment.StartTime;
        TimeSpan speechEnd = segment.SpeechEnd - segment.StartTime;
        var whole = new Piece(final.Transcript.Text, speechStart, speechEnd, before, after, final.Transcript.Confidence);
        bool timed = words.Count > 1 && words.Any(w => w.End > w.Start);
        if (!options.SplitAtPauses || !timed || segment.VoicedSpans.Count < 2)
        {
            return [whole];
        }

        // Internal pauses from the VAD, in segment-relative time.
        var gaps = new List<(TimeSpan Start, TimeSpan End)>();
        var spans = segment.VoicedSpans;
        for (int i = 1; i < spans.Count; i++)
        {
            var gapStart = TimeSpan.FromSeconds(spans[i - 1].End / (double)AudioSegment.SampleRate);
            var gapEnd = TimeSpan.FromSeconds(spans[i].Start / (double)AudioSegment.SampleRate);
            if (gapEnd - gapStart >= options.CommandPause)
            {
                gaps.Add((gapStart, gapEnd));
            }
        }
        if (gaps.Count == 0)
        {
            return [whole];
        }

        var pieces = new List<Piece>();
        var current = new List<TranscriptWord>();
        TimeSpan pauseBefore = before;
        int gapIndex = 0;
        foreach (var word in words)
        {
            TimeSpan middle = word.Start + (word.End - word.Start) / 2;
            while (gapIndex < gaps.Count && middle > gaps[gapIndex].Start + (gaps[gapIndex].End - gaps[gapIndex].Start) / 2)
            {
                var gap = gaps[gapIndex];
                if (current.Count > 0)
                {
                    pieces.Add(MakePiece(current, pauseBefore, gap.End - gap.Start));
                    current = [];
                    pauseBefore = gap.End - gap.Start;
                }
                else
                {
                    pauseBefore = pieces.Count == 0 ? before : gap.End - gap.Start;
                }
                gapIndex++;
            }
            current.Add(word);
        }
        if (current.Count > 0)
        {
            pieces.Add(MakePiece(current, pauseBefore, after));
        }
        return pieces;
    }

    private static Piece MakePiece(List<TranscriptWord> words, TimeSpan pauseBefore, TimeSpan pauseAfter) =>
        new(string.Join(' ', words.Select(w => w.Text)), words[0].Start, words[^1].End, pauseBefore, pauseAfter, TranscriptBuilderConfidence(words));

    private static float? TranscriptBuilderConfidence(List<TranscriptWord> words)
    {
        float? min = null;
        foreach (var w in words)
        {
            if (w.Confidence is float c)
            {
                min = min is float m ? Math.Min(m, c) : c;
            }
        }
        return min;
    }

    private static string StripLeadingPunctuation(string s) => s.TrimStart(',', '.', ':', ';', '-', ' ');
}
