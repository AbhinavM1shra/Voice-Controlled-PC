using Assistant.Contracts;
using Assistant.Understand.Config;
using Assistant.Understand.Dictation.Formatting;
using Assistant.Understand.Routing;
using Assistant.Understand.Text;

namespace Assistant.Understand.Dictation;

/// <param name="Text">What to type.</param>
/// <param name="Removed">One entry per deletion, in word order.</param>
/// <param name="Highlight">Deleted text that contained a protected word (number, proper noun, negation).</param>
/// <param name="Kept">Indices of the words that remain, in order.</param>
public sealed record CleanResult(string Text, IReadOnlyList<RemovedSpan> Removed, IReadOnlyList<string> Highlight, IReadOnlyList<int> Kept);

/// <summary>
/// Where a dictated part stands among the parts of one utterance (13 Dec 2026: inline commands
/// cut an utterance into parts). The defaults are a whole utterance.
/// </summary>
/// <param name="StartsSentence">Capitalise the first word. False after "bold on" mid-sentence.</param>
/// <param name="FinalStop">Add the automatic full stop. Only the utterance's last part, outside lists and headings.</param>
/// <param name="NoStop">A list item or heading: the recogniser's full stop at the end is dropped too (a spoken "full stop" stays).</param>
public sealed record DictationPart(bool StartsSentence = true, bool FinalStop = true, bool NoStop = false)
{
    public static DictationPart Whole { get; } = new();
}

/// <summary>
/// Block 7: dictated text -> a type_text intent.
/// Clean style runs, in order: filler removal, repeat removal, narrow self-correction, all
/// under the meaning guard; then sentence case and a final full stop. Verbatim style types
/// the words as spoken. It only ever DELETES words: the result is always a subsequence of
/// the verbatim words.
/// </summary>
/// <param name="inline">The inline command phrases: "type new line" drops "type" and types the phrase.</param>
public sealed class DictationEngine(UnderstandConfig config, FormattingRules? formatting = null, InlineCommands? inline = null)
{
    private readonly DictationFormatter _formatter = new(formatting ?? FormattingRules.Off);

    /// <summary>The website in front, for formatting.yaml modes (see <see cref="DictationMode.For"/>).</summary>
    public Func<ScreenSnapshot, string?>? Site { get; set; }

    /// <summary>
    /// Marks a word that an escape word protected ("type comma"): spoken punctuation leaves it as a
    /// word. Never typed: removed before the text leaves Block 7.
    /// </summary>
    internal const char Literal = '\uE000';

    private static readonly HashSet<string> FirstPerson = ["i", "im", "ill", "ive", "id"];

    public Intent Build(RouteResult route, SpeechResult speech, ScreenSnapshot screen, int intentId, IClock clock, DictationPart? part = null)
    {
        var words = TextNorm.SourceWords(speech);
        int? escape = route.Escaped ? route.Normalized.Tokens[0].WordIndex : null;
        var result = new Pass(config, words) { DigitsOnlyMonths = _formatter.Rules.Enabled }.Run(route.Decision.DictationStyle, escape, part ?? DictationPart.Whole, escape is null ? EscapedPhraseAt : null);
        var said = result.Text;
        // 20 Dec 2026, formatting.yaml modes: no full stop or capital of our own in a terminal. Before
        // spoken punctuation, so a spoken "full stop" stays.
        if (escape is null && DictationMode.For(_formatter.Rules.Modes, screen, Site) is { } mode)
        {
            if (!mode.FullStop && said.EndsWith('.') && !said.EndsWith("..", StringComparison.Ordinal)) said = said[..^1];
            if (!mode.Capital) said = DictationMode.Uncapitalise(said);
        }
        // Before spoken punctuation as well: "type bbc dot com" and a spoken "full stop" keep theirs.
        if (ShortField.Of(screen.FocusedField) is { } brief) said = brief.Fit(said);
        // "comma" -> ",": after cleaning, so cleaning still only deletes; "type comma" types the word.
        var text = escape is null ? SpokenPunctuation.Apply(said) : said;
        text = text.Replace(Literal.ToString(), "", StringComparison.Ordinal);
        // 12 Dec 2026: numbers, money, units, times, dates, names and the user's vocabulary written
        // from context (formatting.yaml). Not for "literal ..." or the verbatim style.
        IReadOnlyList<FormatEdit> edits = [];
        if (escape is null && route.Decision.DictationStyle == DictationStyle.Clean && text.Length > 0)
        {
            if (screen.ListState != ListState.None) text = DropItemLabel(text, _formatter.Rules.ListItemLabels);
            var formatted = _formatter.Format(text, FormatContext.Of(screen));
            text = formatted.Text;
            edits = formatted.Edits;
            if (screen.ListState != ListState.None) text = JoinFragments(text, _formatter.Rules.ListFragmentWords);
            if (screen.ListState != ListState.None && !_formatter.Rules.ListItemFullStop) text = ListItem(text);
        }

        var args = new DictationArgs
        {
            Text = text,
            Verbatim = speech.Text,
            Removed = result.Removed,
            Highlight = result.Highlight,
            Format = screen.FocusedField?.Kind ?? FieldKind.Other,
            Formatted = edits.Count == 0 ? null : edits.Select(e => new FormattedSpan { Rule = e.Rule, From = e.From, To = e.To }).ToList(),
        };
        // Only fillers ("um uh"): nothing to type.
        var empty = text.Length == 0;
        var noise = !empty && IsNoise(speech, words.Count, escape);
        var unsure = !empty && !noise && IsUnsure(speech, words.Count, escape);
        // Feedback mode: typed all the same, tagged with what the normal rules would have done.
        var wouldDrop = !config.Thresholds.TypeWouldDrop ? null : noise ? ReasonNoise : unsure ? ReasonUnsure : null;
        if (wouldDrop is not null) noise = unsure = false;
        if (noise || unsure) empty = true;
        var json = noise ? Noise(args) : unsure ? Held(args, TextNorm.Simplify(speech.Text)) : IntentArgs.From(args);
        if (wouldDrop is not null) json[ArgWouldDrop] = wouldDrop;
        return IntentFactory.Make(speech, screen, intentId, clock,
            empty ? IntentKind.None : IntentKind.Dictation,
            empty ? IntentAction.None : IntentAction.TypeText,
            Targets.FocusedField(screen), json, speech.Confidence,
            Timing.Span(speech, Enumerable.Range(0, words.Count).Where(i => i != escape)));
    }

    /// <summary>
    /// 15 Dec 2026: inside a list, a spoken label at the start of the item is dropped: "First item
    /// welcome." -> "Welcome.", "Item 1: agenda" -> "Agenda" (formatting.yaml lists.item_labels).
    /// The label alone ("First item.") leaves nothing to type.
    /// </summary>
    internal static string DropItemLabel(string text, IReadOnlyList<IReadOnlyList<string>> labels)
    {
        if (labels.Count == 0 || text.Length == 0) return text;
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        static string Key(string w)
        {
            var k = new string(w.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
            return k == "1" ? "one" : k;
        }
        foreach (var label in labels)
        {
            if (words.Length < label.Count) continue;
            var match = true;
            for (var q = 0; q < label.Count && match; q++)
            {
                match = Key(words[q]) == label[q];
                // No sentence punctuation inside the label: "First. Item" is two sentences.
                if (match && q < label.Count - 1 && words[q].Length > 0 && ".!?".Contains(words[q][^1])) match = false;
            }
            if (!match) continue;
            var rest = string.Join(' ', words.Skip(label.Count)).TrimStart(',', ':', ';', '-', '.', ' ');
            if (rest.Length == 0 || rest.All(c => !char.IsLetterOrDigit(c))) return "";
            return char.ToUpperInvariant(rest[0]) + rest[1..];
        }
        return text;
    }

    /// <summary>
    /// 15 Dec 2026: a list item the recogniser cut into short fragments with full stops ("Product.
    /// Demo.") is one phrase: "Product demo." Every fragment must be <paramref name="maxWords"/> words or
    /// fewer; an item with a longer sentence keeps its stops. A later fragment's capital is dropped
    /// unless it is "I" or an all-capital word.
    /// </summary>
    internal static string JoinFragments(string text, int maxWords)
    {
        if (maxWords <= 0) return text;
        var end = text.EndsWith('.') && !text.EndsWith("..", StringComparison.Ordinal) ? "." : "";
        var body = end.Length > 0 ? text[..^1] : text;
        var parts = body.Split(". ", StringSplitOptions.None);
        if (parts.Length < 2) return text;
        foreach (var p in parts)
        {
            var words = p.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0 || words.Length > maxWords || p.IndexOfAny(['.', '!', '?', ',', ';', ':']) >= 0) return text;
        }
        var sb = new System.Text.StringBuilder(parts[0]);
        for (var k = 1; k < parts.Length; k++)
        {
            var p = parts[k];
            var firstWord = p.Split(' ')[0];
            var keep = firstWord == "I" || firstWord.StartsWith("I'", StringComparison.Ordinal) || (firstWord.Length > 1 && firstWord.All(c => !char.IsLetter(c) || char.IsUpper(c)));
            sb.Append(' ').Append(keep ? p : char.ToLowerInvariant(p[0]) + p[1..]);
        }
        return sb.Append(end).ToString();
    }

    /// <summary>
    /// A list item reads as a fragment: the full stop Block 7 adds is dropped when the item is one
    /// short phrase ("Milk", "Review the budget"); an item of full sentences keeps its stops.
    /// </summary>
    internal static string ListItem(string text)
    {
        if (!text.EndsWith('.') || text.EndsWith("..", StringComparison.Ordinal)) return text;
        var body = text[..^1];
        if (body.IndexOfAny(['.', '!', '?']) >= 0) return text;
        return body.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 12 ? body : text;
    }

    /// <summary>The kind none reason for a dictation dropped as noise.</summary>
    public const string ReasonNoise = "noise";

    /// <summary>
    /// Feedback round 2, step 2: the type_text arg naming the rule (noise or unsure) that would have kept a
    /// dictation from being typed, set only with thresholds TypeWouldDrop (--feedback).
    /// </summary>
    public const string ArgWouldDrop = "would_drop";

    /// <summary>
    /// Practice-run gap 4 (10 Dec 2026): one or two words (thresholds.noise_dictation_max_words) heard
    /// below thresholds.noise_dictation_below (0.30) are dropped, not typed: in the practice run such
    /// dictations were breaths and room noise. Dropped rather than asked about, because a question for
    /// every cough is worse than retyping a short word; the voice log keeps the drop (reason noise).
    /// "literal ..." is always typed.
    /// </summary>
    public bool IsNoise(SpeechResult speech, int wordCount, int? escapeIndex = null) =>
        escapeIndex is null && wordCount > 0 && wordCount <= config.Thresholds.NoiseMaxWords && speech.Confidence < config.Thresholds.NoiseBelow;

    /// <summary>The kind none reason for a longer dictation heard too unsure to type.</summary>
    public const string ReasonUnsure = "unsure";

    /// <summary>
    /// 14 Dec 2026 live run: with Notepad focused, four-word commands heard at 0.09-0.29 were typed
    /// into the document. <see cref="UnsureMinWords"/> words or more, heard below
    /// thresholds.unsure_dictation_below: held, not typed. "type that" types them (the words stay
    /// in memory as the last heard, never in the log). "literal ..." is always typed.
    /// </summary>
    public bool IsUnsure(SpeechResult speech, int wordCount, int? escapeIndex = null) =>
        escapeIndex is null && wordCount >= UnsureMinWords && speech.Confidence < config.Thresholds.UnsureDictationBelow;

    /// <summary>Shorter dictations are judged by the noise rule only.</summary>
    public const int UnsureMinWords = 3;

    private static System.Text.Json.Nodes.JsonObject Held(DictationArgs args, string heard)
    {
        var json = IntentArgs.From(args);
        json["reason"] = ReasonUnsure;
        json["heard"] = heard; // for Block 11's "Heard '...'. Say 'type that' to type it."
        return json;
    }

    private static System.Text.Json.Nodes.JsonObject Noise(DictationArgs args)
    {
        var json = IntentArgs.From(args);
        json["reason"] = ReasonNoise;
        return json;
    }

    /// <param name="words">The verbatim words (speech.final words).</param>
    /// <param name="escapeIndex">Index of the escape word ("literal") to drop, if any.</param>
    public CleanResult Clean(IReadOnlyList<string> words, DictationStyle style, int? escapeIndex = null) =>
        new Pass(config, words).Run(style, escapeIndex, DictationPart.Whole, null);

    /// <summary>
    /// Mid-utterance escape (13 Dec 2026): the words an escape word ("type", "literal") protects when it
    /// stands right before them: an inline command phrase ("type new line") or a spoken punctuation
    /// mark ("type comma"). 0 when it protects nothing, and then it is an ordinary word ("I type fast").
    /// </summary>
    private int EscapedPhraseAt(IReadOnlyList<string> keys, int i) =>
        i > 0 && config.EscapeWords.Contains(keys[i - 1])
            ? Math.Max(inline?.PhraseAt(keys, i) ?? 0, SpokenPunctuation.MarkLengthAt(keys, i))
            : 0;

    /// <summary>One cleaning pass over one utterance.</summary>
    private sealed class Pass
    {
        private readonly UnderstandConfig config;
        private readonly IReadOnlyList<string> words;
        private readonly bool[] _keep;
        private readonly string[] _norm;
        private readonly List<RemovedSpan> _removed = [];
        private readonly List<string> _highlight = [];

        public Pass(UnderstandConfig config, IReadOnlyList<string> words)
        {
            this.config = config;
            this.words = words;
            _keep = Enumerable.Repeat(true, words.Count).ToArray();
            _norm = words.Select(TextNorm.Simplify).ToArray();
        }

        private readonly HashSet<int> _literal = [];

        /// <summary>The formatter is on: "may" / "march" get a capital only next to digits.</summary>
        public bool DigitsOnlyMonths { get; init; }

        /// <param name="escapedAt">Words protected by the escape word before them (see EscapedPhraseAt), or null for none.</param>
        public CleanResult Run(DictationStyle style, int? escapeIndex, DictationPart part, Func<IReadOnlyList<string>, int, int>? escapedAt)
        {
            if (escapeIndex is int e) Delete([e], RemovalKind.EscapeWord, null);
            if (escapedAt is not null) RemoveMidEscapes(escapedAt);
            if (style == DictationStyle.Clean)
            {
                RemoveFillers();
                RemoveRepeats();
                RemoveSelfCorrections();
            }

            var kept = KeptIndices();
            var shown = kept.Select(i => _literal.Contains(i) ? Literal + words[i] : words[i]).ToList();
            var text = style == DictationStyle.Clean
                ? Punctuate(shown, part)
                : string.Join(' ', shown);
            return new CleanResult(text, _removed.OrderBy(r => r.WordIndex[0]).ToList(), _highlight, kept);
        }

        // ---- Step 0: an escape word inside the utterance ("press type new line to go on") --

        private void RemoveMidEscapes(Func<IReadOnlyList<string>, int, int> escapedAt)
        {
            for (var i = 1; i < words.Count; i++)
            {
                if (!_keep[i - 1]) continue;
                var n = escapedAt(_norm, i);
                if (n == 0) continue;
                Delete([i - 1], RemovalKind.EscapeWord, null);
                for (var k = i; k < i + n; k++) _literal.Add(k);
                i += n - 1;
            }
        }

        // ---- Step 1: fillers ------------------------------------------------------------

        private void RemoveFillers()
        {
            foreach (var i in KeptIndices())
            {
                // Right after a number, a filler-shaped word is a unit: "5 mm" (millimetres).
                var afterNumber = config.ProtectNumbers && i > 0 && IsNumber(words[i - 1]);
                if (config.IsFiller(_norm[i]) && !afterNumber) TryDelete([i], RemovalKind.Filler, null);
            }
        }

        // ---- Step 2: repeats (after fillers, so "we should uh we should" is a repeat) -----

        private void RemoveRepeats()
        {
            var seq = KeptIndices();
            for (var p = 0; p < seq.Count; p++)
            {
                // Same two-word phrase immediately repeated: drop the second.
                while (p + 3 < seq.Count
                       && Same(seq[p], seq[p + 2]) && Same(seq[p + 1], seq[p + 3]) && !Same(seq[p], seq[p + 1])
                       && TryDelete([seq[p + 2], seq[p + 3]], RemovalKind.Repeat, null))
                {
                    seq.RemoveRange(p + 2, 2);
                }
                // Same word immediately repeated: drop the second.
                while (p + 1 < seq.Count && Same(seq[p], seq[p + 1]) && TryDelete([seq[p + 1]], RemovalKind.Repeat, null))
                {
                    seq.RemoveAt(p + 1);
                }
            }
        }

        private bool Same(int a, int b) => _norm[a].Length > 0 && _norm[a] == _norm[b];

        // ---- Step 3: narrow self-correction -----------------------------------------------

        /// <summary>
        /// "X marker Y" where X and Y are in the same closed class (weekdays, months, numbers,
        /// times): delete X and the marker. Deliberately narrow: "I have no idea" is untouched.
        /// </summary>
        private void RemoveSelfCorrections()
        {
            var seq = KeptIndices();
            var markers = config.CorrectionMarkers.OrderByDescending(m => m.Tokens.Count).ToList();
            var p = 1;
            while (p < seq.Count)
            {
                var corrected = false;
                foreach (var marker in markers)
                {
                    var len = marker.Tokens.Count;
                    if (p + len >= seq.Count) continue;
                    if (!Enumerable.Range(0, len).All(k => _norm[seq[p + k]] == marker.Tokens[k])) continue;
                    var before = seq[p - 1];
                    var after = seq[p + len];
                    if (!SameClass(before, after)) continue;

                    int[] span = [before, .. seq.Skip(p).Take(len)];
                    if (TryDelete(span, RemovalKind.SelfCorrection, marker.Conf))
                    {
                        seq.RemoveRange(p - 1, len + 1);
                        corrected = true;
                    }
                    break;
                }
                // After a correction the replacement now sits at p - 1, so look at p again
                // ("Tuesday no Wednesday no Thursday").
                if (!corrected) p++;
            }
        }

        private bool SameClass(int a, int b) =>
            ClassesOf(a).Intersect(ClassesOf(b)).Any();

        private IEnumerable<string> ClassesOf(int i)
        {
            var token = TextNorm.ClassToken(words[i]);
            foreach (var (name, members) in config.ClosedClasses)
            {
                if (members.Contains(token)) yield return name;
            }
            foreach (var (name, pattern) in config.ClosedClassPatterns)
            {
                if (pattern.IsMatch(token)) yield return name;
            }
        }

        // ---- Step 4: meaning guard --------------------------------------------------------

        /// <summary>
        /// Deletes the words unless one is protected. A protected word may only go in a
        /// self-correction at or above self_correction_min_conf, and is then highlighted.
        /// </summary>
        private bool TryDelete(int[] span, RemovalKind kind, double? conf)
        {
            if (span.Any(IsProtected))
            {
                var sure = kind == RemovalKind.SelfCorrection && Score.AtLeast(conf ?? 0, config.Thresholds.SelfCorrectionMinConf);
                if (!sure) return false;
                _highlight.Add(Text(span));
            }
            Delete(span, kind, conf);
            return true;
        }

        private void Delete(int[] span, RemovalKind kind, double? conf)
        {
            foreach (var i in span) _keep[i] = false;
            _removed.Add(new RemovedSpan { Text = Text(span), Kind = kind, WordIndex = [span.Min(), span.Max()], Conf = conf });
        }

        private bool IsProtected(int i)
        {
            var word = words[i];
            var norm = _norm[i];
            if (config.Negations.Contains(norm)) return true;
            if (config.ProtectNumbers
                && (word.Any(char.IsDigit) || (config.ClosedClasses.TryGetValue("numbers", out var numbers) && numbers.Contains(norm))))
            {
                return true;
            }
            if (config.ProtectProperNouns && !FirstPerson.Contains(norm) && !IsSentenceStart(i))
            {
                var first = word.FirstOrDefault(char.IsLetter);
                if (first != default && char.IsUpper(first)) return true;
            }
            return false;
        }

        private bool IsSentenceStart(int i) => i == 0 || words[i - 1].TrimEnd().EndsWith('.') || words[i - 1].TrimEnd().EndsWith('!') || words[i - 1].TrimEnd().EndsWith('?');

        // ---- Step 5: sentence case and final full stop ------------------------------------

        private string Punctuate(List<string> kept, DictationPart part)
        {
            if (kept.Count == 0) return "";
            var sentenceStart = part.StartsSentence;
            for (var k = 0; k < kept.Count; k++)
            {
                if (sentenceStart || TakesCapital(kept, k) || IsPronounI(kept[k])) kept[k] = CapitaliseFirstLetter(kept[k]);
                // "p.m." / "a.m." end in their own dot, not a sentence's ("at 3 p.m. tomorrow").
                sentenceStart = (kept[k].EndsWith('.') && TextNorm.Simplify(kept[k]) is not ("p m" or "a m")) || kept[k].EndsWith('!') || kept[k].EndsWith('?');
            }
            if (!part.FinalStop)
            {
                // Text goes on after the command that follows ("Dear John," new line): its punctuation stays.
                var open = string.Join(' ', kept).TrimEnd();
                return part.NoStop ? open.TrimEnd('.') : open;
            }
            var text = string.Join(' ', kept).TrimEnd(' ', ',', ';', ':');
            return text.EndsWith('.') || text.EndsWith('!') || text.EndsWith('?') ? text : text + ".";
        }

        /// <summary>"i", "i'm", "i'll": the pronoun is always a capital (not "ill" or "id" without the apostrophe).</summary>
        private static bool IsPronounI(string word) =>
            word.Trim(',', '.', ';', ':', '!', '?', '"', '(', ')').Replace('’', '\'').ToLowerInvariant() is "i" or "i'm" or "i'll" or "i've" or "i'd";

        /// <summary>
        /// A weekday or month (capitalize.classes): "wednesday" -> "Wednesday". One that is also
        /// an ordinary word ("may", "march") only next to a number: "may 5" -> "May 5".
        /// </summary>
        private bool TakesCapital(List<string> kept, int k)
        {
            var token = TextNorm.Simplify(kept[k]);
            if (!config.CapitalizeClasses.Any(c => config.ClosedClasses[c].Contains(token))) return false;
            if (!config.CapitalizeOnlyNextToNumber.Contains(token)) return true;
            // With the formatter on, a number word next to "may" is not enough ("you may one day"): the
            // formatter would read the capital as a date. Digits are ("may 5").
            Func<string, bool> number = DigitsOnlyMonths ? w => w.Any(char.IsDigit) : IsNumber;
            return (k > 0 && number(kept[k - 1])) || (k + 1 < kept.Count && number(kept[k + 1]));
        }

        /// <summary>Has a digit ("5", "3rd"), or is a number word ("five").</summary>
        private bool IsNumber(string word) =>
            word.Any(char.IsDigit)
            || (config.ClosedClasses.TryGetValue("numbers", out var numbers) && numbers.Contains(TextNorm.Simplify(word)));

        private static string CapitaliseFirstLetter(string word)
        {
            for (var i = 0; i < word.Length; i++)
            {
                if (char.IsLetter(word[i])) return word[..i] + char.ToUpperInvariant(word[i]) + word[(i + 1)..];
            }
            return word;
        }

        private string Text(int[] span) => string.Join(' ', span.Order().Select(i => words[i]));

        private List<int> KeptIndices() => Enumerable.Range(0, words.Count).Where(i => _keep[i]).ToList();
    }
}

/// <summary>Spelling mode. STUB: joins the spoken letters ("k r i s" -> "kris").</summary>
public sealed class SpellingEngine
{
    public Intent Build(SpeechResult speech, ScreenSnapshot screen, int intentId, IClock clock)
    {
        var words = TextNorm.SourceWords(speech);
        var args = new DictationArgs
        {
            Text = string.Concat(words.SelectMany(TextNorm.Parts)),
            Verbatim = speech.Text,
            Removed = [],
            Highlight = [],
            Format = screen.FocusedField?.Kind ?? FieldKind.Other,
        };
        return IntentFactory.Make(speech, screen, intentId, clock, IntentKind.Dictation, IntentAction.TypeText,
            Targets.FocusedField(screen), IntentArgs.From(args), speech.Confidence,
            Timing.Span(speech, Enumerable.Range(0, words.Count)));
    }
}
