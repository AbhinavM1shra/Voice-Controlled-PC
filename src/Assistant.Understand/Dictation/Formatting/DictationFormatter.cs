using System.Globalization;
using System.Text;
using Assistant.Contracts;
using Assistant.Understand.Text;

namespace Assistant.Understand.Dictation.Formatting;

/// <summary>What the formatter knows about where the text goes.</summary>
/// <param name="Field">The focused field's kind, if any.</param>
/// <param name="AppProcess">The focused app's process name ("EXCEL", "notepad").</param>
/// <param name="TextBefore">Text just before the caret, when the screen model could read it.</param>
public sealed record FormatContext(FieldKind? Field = null, string? AppProcess = null, string? TextBefore = null)
{
    /// <summary>The names on screen, for words only written a special way when they are there too (20 Dec 2026).</summary>
    public IReadOnlyList<string> OnScreen { get; init; } = [];

    public static readonly FormatContext None = new();

    public static FormatContext Of(ScreenSnapshot? screen) =>
        screen is null ? None : new(screen.FocusedField?.Kind, screen.FocusedApp.Process, screen.FocusedField?.TextBefore)
        {
            OnScreen = [screen.FocusedApp.WindowTitle, screen.FocusedField?.TextBefore ?? "", .. screen.Controls.Select(c => c.Name)],
        };
}

/// <summary>One rewrite the formatter made, for the voice log and for undoing.</summary>
public sealed record FormatEdit(string Rule, string From, string To);

public sealed record FormatResult(string Text, IReadOnlyList<FormatEdit> Edits);

/// <summary>
/// Step 1 of smarter dictation formatting (12 Dec 2026): decides how dictated words are written
/// from the words around them, with rules only, in well under a millisecond. Runs on Block 7's
/// finished text (cleaned, sentence-cased, spoken punctuation applied). In order, per position:
/// <list type="number">
/// <item>Vocabulary: the user's words, matched ignoring case, spaces and "one"/"1" ("think pad x one" -> "ThinkPad X1").</item>
/// <item>Overrides: "numeral five" -> 5, "spelled twelve" -> twelve.</item>
/// <item>Digit runs: four or more single digits ("four two four two") -> a code, 4242.</item>
/// <item>Clock times ("four thirty pm" -> 4:30 PM, "at five thirty" -> at 5:30), dates ("june twenty
/// first twenty twenty six" -> June 21, 2026), years after a cue ("in twenty twenty" -> in 2020).</item>
/// <item>Names and models ("X one" -> X1, "Windows eleven" -> Windows 11, "iPhone fifteen pro" -> iPhone 15 Pro),
/// labels ("page five" -> page 5).</item>
/// <item>Money ("five hundred dollars" -> $500, "two million rupees" -> ₹2 million, "$5.50"), units
/// ("twenty percent" -> 20%, "five kilograms" -> 5 kg), measures and ages (5 miles, 3 years old).</item>
/// <item>Plain counts: idioms keep words ("no one", "one of"); a sentence starts with words; ranges
/// keep one style ("between 5 and 15"); spreadsheets and code always digits; otherwise words below
/// numbers.words_below (10), digits above, with thousands separators.</item>
/// </list>
/// It never drops or reorders words except the override words and the unit words it turns into symbols.
/// </summary>
public sealed class DictationFormatter(FormattingRules rules)
{
    public FormattingRules Rules { get; } = rules;

    /// <summary>Vocabulary keys to entries, and the tech terms: built again only when the user's own words change.</summary>
    private sealed record Index(int Version, Dictionary<string, VocabularyEntry> Vocabulary, TechLexicon Tech);

    private Index _index = BuildIndex(rules);

    private Index Current()
    {
        var index = Volatile.Read(ref _index);
        if (index.Version == Rules.User.Version) return index;
        index = BuildIndex(Rules);
        Volatile.Write(ref _index, index);
        return index;
    }

    /// <summary>Units' spoken forms split into words, built once.</summary>
    private readonly List<(string[] Words, UnitRule Rule)> _units =
        rules.Units.SelectMany(u => u.Said.Select(said => (said.Split(' '), u))).ToList();

    private static Index BuildIndex(FormattingRules rules)
    {
        var version = rules.User.Version; // read first: a change meanwhile only means building it again
        var index = new Dictionary<string, VocabularyEntry>(StringComparer.Ordinal);
        // The user's own words first: they win over the shipped ones.
        foreach (var entry in rules.User.Terms.Select(t => FormattingRules.Entry(t.Term, t.SoundsLike)).Concat(rules.Vocabulary))
            foreach (var key in entry.Keys)
                index.TryAdd(key, entry);
        return new Index(version, index, new TechLexicon(rules.TechTerms, rules.User.Terms.Select(t => t.Term).Concat(rules.Vocabulary.Select(v => v.Written))));
    }

    public FormatResult Format(string text, FormatContext? context = null)
    {
        if (!Rules.Enabled || string.IsNullOrWhiteSpace(text)) return new(text, []);
        return new Pass(this, Rules, context ?? FormatContext.None, Tokenize(text)).Run();
    }

    // ---- tokens -------------------------------------------------------------------------------

    /// <summary>A word with the punctuation around it: "(5," is Lead "(", Core "5", Trail ",".</summary>
    internal sealed class Tok(string lead, string core, string trail, bool locked = false)
    {
        public string Lead { get; set; } = lead;
        public string Core { get; set; } = core;
        public string Trail { get; set; } = trail;
        /// <summary>Written by a rule already (vocabulary, a number): later rules leave it.</summary>
        public bool Locked { get; set; } = locked;
        /// <summary>A word from the user's vocabulary ("ThinkPad X1"): a number after it is a model number.</summary>
        public bool FromVocabulary { get; init; }
        public string Key { get; } = KeyOf(core);

        public override string ToString() => Lead + Core + Trail;
    }

    /// <summary>
    /// The word to match on: lower case, without apostrophes or dots ("p.m." is "pm", "don't" is
    /// "dont"). A dot between digits stays: the recogniser's "2.5" is two and a half, not 25
    /// (15 Dec 2026 live run: "2.5 lakh rupees" was typed as ₹25 lakh).
    /// </summary>
    internal static string KeyOf(string core)
    {
        var sb = new StringBuilder(core.Length);
        var lower = core.ToLowerInvariant();
        for (var k = 0; k < lower.Length; k++)
        {
            var ch = lower[k];
            // A decimal point stays (15 Dec 2026: "$2.5 lakh" was typed "$25 lakh"); "p.m." -> "pm".
            if (ch == '.' && k > 0 && k + 1 < lower.Length && char.IsAsciiDigit(lower[k - 1]) && char.IsAsciiDigit(lower[k + 1]))
            {
                sb.Append(ch);
                continue;
            }
            if (ch is '\'' or '’' or '.') continue;
            sb.Append(ch);
        }
        return sb.ToString();
    }

    internal static List<Tok> Tokenize(string text)
    {
        var list = new List<Tok>();
        foreach (var raw in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var first = -1;
            var last = -1;
            for (var k = 0; k < raw.Length; k++)
            {
                if (!char.IsLetterOrDigit(raw[k])) continue;
                if (first < 0) first = k;
                last = k;
            }
            if (first < 0)
            {
                // Punctuation alone ("-", "&"): its own token with no core.
                list.Add(new Tok(raw, "", ""));
                continue;
            }
            // "-3" keeps its sign in the core.
            if (first == 1 && raw[0] == '-' && char.IsAsciiDigit(raw[1])) first = 0;
            var lead = raw[..first];
            var core = raw[first..(last + 1)];
            var trail = raw[(last + 1)..];
            // "twenty-one", "forty-five": number words split so the reader sees each one.
            var hyphenParts = core.Split('-');
            if (hyphenParts.Length > 1 && hyphenParts.All(p => p.Length > 0 && NumberWords.IsNumberWord(p.ToLowerInvariant())))
            {
                for (var p = 0; p < hyphenParts.Length; p++)
                {
                    list.Add(new Tok(p == 0 ? lead : "", hyphenParts[p], p == hyphenParts.Length - 1 ? trail : ""));
                }
                continue;
            }
            list.Add(new Tok(lead, core, trail));
        }
        return list;
    }

    private static readonly char[] SentenceEnds = ['.', '!', '?'];

    // ---- one pass ---------------------------------------------------------------------------

    private sealed class Pass(DictationFormatter owner, FormattingRules r, FormatContext context, List<Tok> input)
    {
        private readonly List<Tok> _out = [];
        private readonly List<FormatEdit> _edits = [];
        private List<Tok> _in = input;
        private int _forceDigitsAt = -1;
        private bool _digitsEverywhere;
        private bool _preferDigits;

        public FormatResult Run()
        {
            _digitsEverywhere = context.Field is FieldKind.Code or FieldKind.Terminal
                || (context.AppProcess is { } app && r.DigitsApps.Contains(TextNorm.Simplify(app)));
            _preferDigits = PrefersDigits(context.TextBefore);
            _in = ApplyTechTerms(_in);
            _in = ApplyVocabulary(_in);
            _in = ApplyEmail(_in);

            var i = 0;
            while (i < _in.Count)
            {
                var next = Step(i);
                if (next <= i)
                {
                    _out.Add(_in[i]);
                    next = i + 1;
                }
                i = next;
            }
            return new FormatResult(string.Join(' ', _out.Select(t => t.ToString()).Where(s => s.Length > 0)), _edits);
        }

        /// <summary>Tries every rule at <paramref name="i"/>; returns the index after what it wrote, or i to copy the token.</summary>
        private int Step(int i)
        {
            var tok = _in[i];
            if (tok.Locked || tok.Core.Length == 0) return i;

            FixTrailingCurrency(tok);
            if (Title(i) is int ti) return ti;
            if (Override(i) is int o) return o;
            if (DigitRun(i) is int d) return d;
            if (Phone(i) is int ph) return ph;
            if (ClockTime(i) is int t) return t;
            if (Date(i) is int dt) return dt;
            if (Year(i) is int y) return y;
            if (Number(i) is int n) return n;
            return i;
        }

        // ---- tech terms (20 Dec 2026) ----------------------------------------------------

        /// <summary>
        /// "a p i" -> API, "github" -> GitHub, and "sequel" -> SQL when SQL is on screen. Not in code or
        /// a terminal, where "npm" and "ssh" are commands.
        /// </summary>
        private List<Tok> ApplyTechTerms(List<Tok> toks)
        {
            if (r.TechTerms.Count == 0 || context.Field is FieldKind.Code or FieldKind.Terminal) return toks;
            var tech = owner.Current().Tech;
            var result = new List<Tok>(toks.Count);
            var code = false; // inside `backticks`
            for (var i = 0; i < toks.Count; i++)
            {
                var t = toks[i];
                var ticks = t.ToString().Count(c => c == '`');
                if (code || ticks > 0)
                {
                    if (ticks % 2 == 1) code = !code;
                    result.Add(t);
                    continue;
                }
                if (tech.Join(toks, i) is var (written, count))
                {
                    var last = toks[i + count - 1];
                    var said = string.Join(' ', toks.Skip(i).Take(count).Select(k => k.ToString()));
                    // "A. P. I. is": the last dot belongs to the letters, unless the sentence ends there.
                    var dotted = last.Trail == "." && t.Trail == "." && i + count < toks.Count && toks[i + count].Core is { Length: > 0 } next && char.IsLower(next[0]);
                    result.Add(new Tok(t.Lead, written, dotted ? "" : last.Trail));
                    _edits.Add(new("tech_term", said, written));
                    i += count - 1;
                    continue;
                }
                var respelled = t.Core.Length < 2 ? null : tech.Respell(t.Core)
                    ?? r.ScreenTerms.FirstOrDefault(s => s.Heard.Contains(t.Key) && OnScreen(s.Written))?.Written;
                if (respelled is not null) _edits.Add(new("tech_term", t.Core, respelled));
                result.Add(respelled is null ? t : new Tok(t.Lead, respelled, t.Trail));
            }
            return result;
        }

        private bool OnScreen(string term) => context.OnScreen.Any(name =>
        {
            for (var at = name.IndexOf(term, StringComparison.OrdinalIgnoreCase); at >= 0; at = name.IndexOf(term, at + 1, StringComparison.OrdinalIgnoreCase))
            {
                var end = at + term.Length;
                if ((at == 0 || !char.IsLetterOrDigit(name[at - 1])) && (end == name.Length || !char.IsLetterOrDigit(name[end]))) return true;
            }
            return false;
        });

        // ---- vocabulary ----------------------------------------------------------------

        private List<Tok> ApplyVocabulary(List<Tok> toks)
        {
            var index = owner.Current().Vocabulary;
            if (index.Count == 0) return toks;

            var result = new List<Tok>(toks.Count);
            var i = 0;
            while (i < toks.Count)
            {
                var matched = false;
                for (var len = Math.Min(6, toks.Count - i); len >= 1 && !matched; len--)
                {
                    // Only inside one stretch of words: no sentence punctuation in the middle.
                    if (Enumerable.Range(i, len - 1).Any(k => toks[k].Trail.Length > 0) || Enumerable.Range(i + 1, len - 1).Any(k => toks[k].Lead.Length > 0)) continue;
                    var cores = toks.Skip(i).Take(len).Select(t => t.Core).ToList();
                    if (cores.Any(c => c.Length == 0)) continue;
                    var parts = cores.SelectMany(TextNorm.Parts).ToList();
                    var keys = new[] { VocabularyKeys.Build(parts, digits: true), VocabularyKeys.Build(parts, digits: false) };
                    foreach (var key in keys)
                    {
                        if (key.Length < 2 || !index.TryGetValue(key, out var entry)) continue;
                        var said = string.Join(' ', cores);
                        var first = toks[i];
                        var last = toks[i + len - 1];
                        // "Lenovo" already written right: keep the token as it is, but locked.
                        result.Add(new Tok(first.Lead, entry.Written, last.Trail, locked: true) { FromVocabulary = true });
                        if (!string.Equals(said, entry.Written, StringComparison.Ordinal)) _edits.Add(new("vocabulary", said, entry.Written));
                        i += len;
                        matched = true;
                        break;
                    }
                }
                if (!matched)
                {
                    result.Add(toks[i]);
                    i++;
                }
            }
            return result;
        }

        // ---- titles ----------------------------------------------------------------------

        private static readonly HashSet<string> Determiners =
            ["the", "a", "an", "my", "your", "his", "her", "our", "their", "this", "that", "its", "whose", "which", "any", "every", "no"];

        /// <summary>
        /// "Doctor Sandeep" -> "Dr. Sandeep" (15 Dec 2026 live run; formatting.yaml titles): a title right before a
        /// capitalised word. Not after a determiner ("the doctor Priya saw") or across punctuation.
        /// </summary>
        private int? Title(int i)
        {
            var tok = _in[i];
            if (!r.Titles.TryGetValue(tok.Key, out var written) || tok.Trail.Length > 0 || i + 1 >= _in.Count) return null;
            var next = _in[i + 1];
            if (next.Lead.Length > 0 || next.Core.Length == 0 || next.Core == "I" || !char.IsUpper(next.Core[0]) || !next.Core.All(c => char.IsLetter(c) || c is '-' or '\'' or '’')) return null;
            if (_out.Count > 0 && _out[^1].Trail.Length == 0 && Determiners.Contains(LastWordKey(_out[^1]).ToLowerInvariant())) return null;
            return Emit(i, i + 1, written, "title");
        }

        // ---- overrides -----------------------------------------------------------------

        /// <summary>"numeral five" -> 5; "spelled twelve" -> twelve. The override words are dropped.</summary>
        private int? Override(int i)
        {
            foreach (var (prefixes, digits) in new[] { (r.DigitsPrefixes, true), (r.WordsPrefixes, false) })
            {
                foreach (var prefix in prefixes)
                {
                    if (!Matches(i, prefix)) continue;
                    var at = i + prefix.Count;
                    if (ParseAt(at) is not { } number) continue;
                    string written;
                    if (digits)
                    {
                        written = number.IsOrdinal ? NumberWords.OrdinalDigits((long)number.Value)
                            : number.Scale is not null ? $"{number.ScaleBase} {number.Scale}"
                            : number.IsDecimal || number.IsVersion ? number.Digits
                            : number.Digits;
                    }
                    else
                    {
                        if (number.Value != decimal.Truncate(number.Value) || number.Value > 999_999_999 || number.IsVersion) continue;
                        written = number.IsOrdinal ? NumberWords.ToOrdinalWords((long)number.Value) : NumberWords.ToWords((long)number.Value);
                    }
                    return Emit(i, number.End, written, digits ? "numeral" : "spelled", leadFrom: at);
                }
            }
            return null;
        }

        // ---- digit runs ----------------------------------------------------------------

        /// <summary>
        /// Digits read one at a time: "four two four two" -> 4242, "nine eight oh one" -> 9801, "double
        /// seven" -> 77. 15 Dec 2026: "room 2 zero four" -> "room 204". A run of two or more joins when it
        /// says zero, oh, double or triple, mixes figures with words, follows an identifier word ("room",
        /// "flat", "extension"), or is numbers.digit_run_min long. "or", "and" and "to" end a run ("2 or 3").
        /// </summary>
        private int? DigitRun(int i)
        {
            var sb = new StringBuilder();
            var k = i;
            var end = i;
            var endLen = 0;
            var strong = false;
            var figure = false;
            var word = false;
            while (k < _in.Count)
            {
                var t = _in[k];
                if (k > i && (t.Locked || t.Lead.Length > 0)) break;
                var key = t.Key;
                // "double seven", "triple zero".
                if (key is "double" or "triple" && t.Trail.Length == 0 && k + 1 < _in.Count && !_in[k + 1].Locked && _in[k + 1].Lead.Length == 0
                    && SingleDigit(_in[k + 1].Key, true) is int rep)
                {
                    sb.Append((char)('0' + rep), key == "double" ? 2 : 3);
                    strong = true;
                    word = true;
                    k += 2;
                    end = k;
                    endLen = sb.Length;
                    if (_in[k - 1].Trail.Length > 0) break;
                    continue;
                }
                if (SingleDigit(key, sb.Length > 0) is not int digit) break;
                if (key.Length == 1 && char.IsAsciiDigit(key[0])) figure = true;
                else word = true;
                if (key is "zero" or "oh" or "o") strong = true;
                sb.Append((char)('0' + digit));
                k++;
                // A run never ends on "oh": "two oh my" is not 20.
                if (key is not ("oh" or "o")) { end = k; endLen = sb.Length; }
                if (t.Trail.Length > 0) break;
            }
            var digits = sb.ToString(0, endLen);
            if (digits.Length < 2) return null;
            // "seven oh five am", "at seven oh five": a clock time, not a code.
            if (digits.Length is 3 or 4 && !IdentifierBefore() && (Meridiem(end) is not null
                || _out.Count > 0 && _out[^1].Trail.Length == 0 && r.TimeCues.Contains(LastWordKey(_out[^1])))) return null;
            var join =digits.Length >= r.DigitRunMin || strong || (figure && word) || IdentifierBefore();
            if (!join) return null;
            // "B four zero two" -> B402 (a flat, a room; feedback round 2, 15 Dec 2026): one capital letter right before joins the digits.
            if (_out.Count > 0 && _out[^1] is { Trail.Length: 0, Core: [var letter] } before && !before.Locked && char.IsAsciiLetterUpper(letter)
                && letter is not ('I' or 'A') && _in[i].Lead.Length == 0)
            {
                _out.RemoveAt(_out.Count - 1);
                var said = before.Core + " " + Said(i, end);
                var tok = new Tok(before.Lead, before.Core + digits, _in[end - 1].Trail, locked: true);
                _out.Add(tok);
                _edits.Add(new("digit_run", said, tok.Core));
                return end;
            }
            return Emit(i, end, digits, "digit_run");
        }

        private static int? SingleDigit(string key, bool inRun)
        {
            if (key.Length == 1 && char.IsAsciiDigit(key[0])) return key[0] - '0';
            if (key is "oh" or "o") return inRun ? 0 : null;
            return NumberWords.IsUnit(key) && NumberWords.TryDigit(key, out var d) ? d : null;
        }

        /// <summary>The word just written is an identifier word ("room", "flat", "PIN"): its number is never grouped.</summary>
        private bool IdentifierBefore() =>
            _out.Count > 0 && _out[^1].Trail.Length == 0 && r.IdentifierWords.Contains(LastWordKey(_out[^1]));

        // ---- phone numbers ----------------------------------------------------------------

        /// <summary>
        /// 15 Dec 2026: "my number is 9,876,543,210" -> 9876543210, "call me on 98765 43210" -> 9876543210.
        /// One or more figure groups, joined without separators, when a phone cue is in the words before
        /// (numbers.phone.cues) and there are at least phone.min_digits digits, or when the digits look like
        /// a phone number on their own (ten starting 6 to 9; 11 to 13 starting 0, 91 or +) and no counted
        /// word follows ("9,876,543,210 people" stays).
        /// </summary>
        private int? Phone(int i)
        {
            var sb = new StringBuilder();
            var k = i;
            while (k < _in.Count)
            {
                var t = _in[k];
                if (k > i && (t.Locked || t.Lead.Length > 0)) break;
                if (!IsFigureGroup(t.Core)) break;
                sb.Append(t.Core.Replace(",", ""));
                k++;
                if (t.Trail.Length > 0) break;
            }
            if (k == i) return null;
            var digits = sb.ToString();
            // "plus 91 98765 43210": the spoken plus is the sign.
            var plusWord = _out.Count > 0 && !_out[^1].Locked && _out[^1].Key == "plus" && _out[^1].Trail.Length == 0 && _in[i].Lead.Length == 0;
            var plus = plusWord || _in[i].Lead.EndsWith('+');
            var shape = digits.Length == 10 && digits[0] is >= '6' and <= '9'
                || digits.Length is >= 11 and <= 13 && (digits[0] == '0' || digits.StartsWith("91", StringComparison.Ordinal) || plus);
            var cue = digits.Length >= r.PhoneMinDigits && digits.Length <= 15 && PhoneCueBefore();
            if (!cue && !(shape && !CountedWordAt(k))) return null;
            var written = r.PhoneSpaced && digits.Length == 10 ? digits[..5] + " " + digits[5..] : digits;
            if (!plusWord) return Emit(i, k, written, "phone");
            var sign = _out[^1];
            _out.RemoveAt(_out.Count - 1);
            var next = Emit(i, k, "+" + written, "phone");
            _out[^1].Lead = sign.Lead + _out[^1].Lead;
            return next;
        }

        /// <summary>"98765", "9,876,543,210": figures only, maybe with the recogniser's commas, no decimal point.</summary>
        private static bool IsFigureGroup(string core) =>
            core.Length > 0 && char.IsAsciiDigit(core[0]) && char.IsAsciiDigit(core[^1]) && core.All(c => char.IsAsciiDigit(c) || c == ',');

        /// <summary>A phone cue in the few words before, in this sentence: "my number is", "call me on", "WhatsApp".</summary>
        private bool PhoneCueBefore()
        {
            for (var k = _out.Count - 1; k >= 0 && k >= _out.Count - 5; k--)
            {
                var t = _out[k];
                if (k < _out.Count - 1 && t.Trail.IndexOfAny(SentenceEnds) >= 0) return false;
                var key = LastWordKey(t);
                if (!r.PhoneCues.Contains(key)) continue;
                // "the number of people is 1,000,000" is a count.
                if (key == "number" && k + 1 < _out.Count && LastWordKey(_out[k + 1]) == "of") continue;
                return true;
            }
            return false;
        }

        /// <summary>A lowercase word right after the number that it counts: "9,876,543,210 people".</summary>
        private bool CountedWordAt(int k)
        {
            if (k >= _in.Count || _in[k - 1].Trail.Length > 0) return false;
            var core = _in[k].Core;
            if (core.Length == 0 || !char.IsLower(core[0])) return false;
            return _in[k].Key is not ("and" or "or" or "is" or "was" or "to" or "for" or "if" or "on" or "at" or "please" or "but" or "so" or "then" or "anytime" or "any");
        }


        // ---- email addresses ----------------------------------------------------------------

        /// <summary>
        /// 15 Dec 2026: "amit.test at example.com" -> "amit.test@example.com", "amit dot test at example dot
        /// com" -> the same. The right of "at" must be a domain (a dotted name, or words joined by "dot"
        /// ending in a top-level domain, email.tlds); the left a name, with "dot", "underscore" or "dash"
        /// between its parts. A plain name ("amit at example.com") needs an email cue just before it.
        /// </summary>
        private List<Tok> ApplyEmail(List<Tok> toks)
        {
            if (r.EmailTlds.Count == 0) return toks;
            for (var at = 1; at < toks.Count - 1; at++)
            {
                var t = toks[at];
                if (t.Key != "at" || t.Lead.Length > 0 || t.Trail.Length > 0 || toks[at - 1].Trail.Length > 0) continue;
                if (Domain(toks, at + 1) is not { } domain) continue;
                if (Local(toks, at - 1) is not { } local) continue;
                var cue = false;
                for (var k = local.Start - 1; k >= 0 && k >= local.Start - 4 && !cue; k--) cue = r.EmailCues.Contains(toks[k].Key);
                if (!local.Marked && !cue) continue;
                var address = (local.Text + "@" + domain.Text).ToLowerInvariant();
                var said = string.Join(' ', toks.Skip(local.Start).Take(domain.End - local.Start).Select(x => x.Core));
                var tok = new Tok(toks[local.Start].Lead, address, toks[domain.End - 1].Trail, locked: true);
                toks = [.. toks.Take(local.Start), tok, .. toks.Skip(domain.End)];
                _edits.Add(new("email", said, address));
                at = local.Start;
            }
            return toks;
        }

        private static bool IsAddressPart(string core) =>
            core.Length > 0 && char.IsLetterOrDigit(core[0]) && char.IsLetterOrDigit(core[^1]) && core.All(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '-' or '+');

        private static string? Joiner(string key) => key switch { "dot" or "period" => ".", "underscore" => "_", "dash" or "hyphen" => "-", _ => null };

        /// <summary>The domain from k: "example.com", or "example dot co dot in". Returns the address text and the index after it.</summary>
        private (string Text, int End)? Domain(List<Tok> toks, int k)
        {
            var first = toks[k];
            if (first.Lead.Length > 0 || !IsAddressPart(first.Core)) return null;
            var text = first.Core;
            var end = k + 1;
            // Spoken dots: "example dot com".
            while (end + 1 < toks.Count && toks[end - 1].Trail.Length == 0 && toks[end].Key is "dot" && toks[end].Trail.Length == 0
                && toks[end + 1].Lead.Length == 0 && IsAddressPart(toks[end + 1].Core))
            {
                text += "." + toks[end + 1].Core;
                end += 2;
            }
            var dot = text.LastIndexOf('.');
            if (dot <= 0 || dot == text.Length - 1) return null;
            var tld = text[(dot + 1)..].ToLowerInvariant();
            // A written domain needs a letters-only ending ("example.com"); a spoken one a known ending.
            if (!tld.All(char.IsAsciiLetter) || tld.Length < 2) return null;
            if (end > k + 1 && !r.EmailTlds.Contains(tld)) return null;
            return (text, end);
        }

        /// <summary>The name before "at" ending at k: "amit.test", or "amit dot test", "first underscore last".</summary>
        private static (string Text, int Start, bool Marked)? Local(List<Tok> toks, int k)
        {
            if (!IsAddressPart(toks[k].Core)) return null;
            var text = toks[k].Core;
            var start = k;
            var marked = text.Any(c => c is '.' or '_' or '+' || char.IsAsciiDigit(c));
            while (start >= 2 && Joiner(toks[start - 1].Key) is { } j && toks[start - 1].Lead.Length == 0 && toks[start - 1].Trail.Length == 0
                && toks[start].Lead.Length == 0 && toks[start - 2].Trail.Length == 0 && IsAddressPart(toks[start - 2].Core))
            {
                text = toks[start - 2].Core + j + text;
                start -= 2;
                marked = true;
            }
            return (text, start, marked);
        }

        // ---- times, dates, years ------------------------------------------------------

        /// <summary>"four thirty pm" -> 4:30 PM, "ten am" -> 10 AM, "at five thirty" -> at 5:30, "7 30 p m" -> 7:30 PM.</summary>
        private int? ClockTime(int i)
        {
            if (PastOrTo(i) is int quarter) return quarter;
            if (TimeWithAmPm(_in[i]) is { } joined) return EmitTime(i, i + 1, joined);
            // The recogniser's "3:30" followed by "p.m." (13 Dec 2026): "3:30 PM".
            if (ClockDigits(_in[i]) is { } clock && _in[i].Trail.Length == 0)
            {
                if (Meridiem(i + 1) is { } said) return EmitTime(i, said.End, $"{clock.H}:{clock.M:00} {said.Written}");
                // 15 Dec 2026 live run: "at 3.30 in the afternoon" (a dot for the colon), and "330" with
                // none. A dot is also a decimal and "330" a count, so without am / pm it is a time only
                // between a time cue and a time of day; "by" and "about" are left out ("went up by 2.50
                // in the morning" is money).
                if (clock.Dotted && _out.Count > 0 && r.TimeCues.Contains(_out[^1].Key) && _out[^1].Key is not ("by" or "about")
                    && _out[^1].Trail.Length == 0 && TimeOfDayAt(i + 1))
                    return EmitTime(i, i + 1, $"{clock.H}:{clock.M:00}");
            }
            if (!Hour(i, out var hour)) return null;
            var k = i + 1;
            int? minute = null;
            // 15 Dec 2026 live run: Parakeet wrote "at three: thirty" (the colon on the hour), typed
            // "3: 30". A colon after the hour joins it to the minutes; the other rules stay.
            if ((_in[i].Trail.Length == 0 || _in[i].Trail == ":") && Minute(k, out var m, out var afterMinute))
            {
                minute = m;
                k = afterMinute;
            }
            var (end, meridiem) = MeridiemAfter(k);
            if (meridiem is null)
            {
                // No am / pm: a clock time only with minutes and a cue before ("at five thirty").
                if (minute is null || _out.Count == 0 || !r.TimeCues.Contains(_out[^1].Key) || _out[^1].Trail.Length > 0) return null;
                // "at five thirty dollars" is not a time.
                if (IsUnitOrCurrencyAt(end)) return null;
            }
            var written = minute is int mm ? $"{hour}:{mm:00}" : hour.ToString(CultureInfo.InvariantCulture);
            if (meridiem is not null) written += " " + meridiem;
            return EmitTime(i, end, written);
        }

        /// <summary>
        /// "half past ten" -> 10:30, "quarter past six" -> 6:15, "(a) quarter to eight" -> 7:45 (15 Dec 2026 live run:
        /// they were typed "half past 10" and "quarter to eight"). The hour may be the recogniser's digits.
        /// </summary>
        private int? PastOrTo(int i)
        {
            var at = _in[i].Key == "a" && _in[i].Trail.Length == 0 && i + 1 < _in.Count && _in[i + 1].Key == "quarter" ? i + 1 : i;
            if (at + 2 >= _in.Count || _in[at].Key is not ("half" or "quarter")) return null;
            if (Enumerable.Range(i, at + 3 - i).Any(k => _in[k].Locked) || Enumerable.Range(i, at + 2 - i).Any(k => _in[k].Trail.Length > 0)
                || Enumerable.Range(i + 1, at + 2 - i).Any(k => _in[k].Lead.Length > 0)) return null;
            var past = _in[at + 1].Key == "past";
            if (!past && (_in[at + 1].Key != "to" || _in[at].Key == "half")) return null;
            if (!Hour(at + 2, out var hour)) return null;
            var (h, m) = past ? (hour, _in[at].Key == "half" ? 30 : 15) : (hour == 1 ? 12 : hour - 1, 45);
            var (end, meridiem) = MeridiemAfter(at + 3);
            if (meridiem is null && IsUnitOrCurrencyAt(end)) return null;
            return EmitTime(i, end, $"{h}:{m:00}" + (meridiem is null ? "" : " " + meridiem));
        }

        /// <summary>"am", "pm" or "a m" / "p m" right after the word before <paramref name="end"/>: the end after it, and how it is written.</summary>
        private (int End, string? Written) MeridiemAfter(int end)
        {
            if (_in[end - 1].Trail.Length > 0) return (end, null);
            if (end < _in.Count && _in[end].Key is "am" or "pm" && !_in[end].Locked) return (end + 1, _in[end].Key == "am" ? r.Am : r.Pm);
            if (end + 1 < _in.Count && _in[end].Key is "a" or "p" && _in[end].Trail.Length == 0 && _in[end + 1].Key == "m")
                return (end + 2, _in[end].Key == "a" ? r.Am : r.Pm);
            return (end, null);
        }

        /// <summary>
        /// The recogniser's time with am / pm joined to it (17 Dec 2026, from the spoken script: "The train leaves at 9.30pm"
        /// was typed so): "9.30pm" -> 9:30 PM, "9pm" -> 9 PM. Null for anything that is not a clock time ("13pm").
        /// </summary>
        private string? TimeWithAmPm(Tok tok)
        {
            var key = tok.Key;
            if (key.Length < 3 || key[^1] != 'm' || key[^2] is not ('a' or 'p') || !char.IsAsciiDigit(key[0])) return null;
            var digits = key[..^2];
            string time;
            if (digits.Length <= 2 && int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var hour) && hour is >= 1 and <= 12)
                time = hour.ToString(CultureInfo.InvariantCulture);
            else if (ClockDigits(new Tok("", digits, "")) is { } clock) time = $"{clock.H}:{clock.M:00}";
            else return null;
            return time + " " + (key[^2] == 'a' ? r.Am : r.Pm);
        }

        /// <summary>"p.m." ends in its own dot, not a sentence's: "3 PM tomorrow", unless it is the last word.</summary>
        private int EmitTime(int i, int end, string written)
        {
            var last = _in[end - 1];
            var dotted = last.Core.EndsWith(".m", StringComparison.OrdinalIgnoreCase) && last.Trail.StartsWith('.') && end < _in.Count;
            if (dotted) last.Trail = last.Trail[1..];
            return Emit(i, end, written, "time");
        }

        private (int End, string Written)? Meridiem(int k)
        {
            if (k >= _in.Count || _in[k].Locked) return null;
            if (_in[k].Key is "am" or "pm") return (k + 1, _in[k].Key == "am" ? r.Am : r.Pm);
            return null;
        }

        /// <summary>
        /// The recogniser's "3:30", or "3.30" or "330" (Dotted: they need more to be a time): hour 1-12,
        /// two-digit minutes.
        /// </summary>
        private static (int H, int M, bool Dotted)? ClockDigits(Tok tok)
        {
            var core = tok.Core;
            if (core.Length is 3 or 4 && core.All(char.IsAsciiDigit) && tok.Lead.Length == 0)
            {
                var hh = int.Parse(core[..^2], CultureInfo.InvariantCulture);
                var mm = int.Parse(core[^2..], CultureInfo.InvariantCulture);
                return hh is >= 1 and <= 12 && mm <= 59 ? (hh, mm, true) : null;
            }
            var dotted = core.IndexOf(':') < 0 && core.Count(c => c == '.') == 1;
            var colon = core.IndexOf(dotted ? '.' : ':');
            if (colon is < 1 or > 2 || core.Length != colon + 3) return null;
            if (!int.TryParse(core[..colon], NumberStyles.None, CultureInfo.InvariantCulture, out var h) || h is < 1 or > 12) return null;
            if (!int.TryParse(core[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var m) || m > 59) return null;
            return (h, m, dotted);
        }

        /// <summary>A time of day starts at <paramref name="k"/>: "in the afternoon", "this evening", "tonight", "tomorrow".</summary>
        private bool TimeOfDayAt(int k)
        {
            string? Key(int at) => at < _in.Count && !_in[at].Locked ? _in[at].Key : null;
            if (Key(k) is "tonight" or "today" or "tomorrow") return true;
            var part = Key(k) == "in" && Key(k + 1) == "the" ? Key(k + 2) : Key(k) == "this" ? Key(k + 1) : null;
            return part is "morning" or "afternoon" or "evening" or "night";
        }

        private bool Hour(int i, out int hour)
        {
            hour = 0;
            var key = _in[i].Key;
            if (NumberWords.SmallValue(key) is int v && !NumberWords.IsOrdinalWord(key) && v is >= 1 and <= 12) { hour = v; return true; }
            if (key.Length is 1 or 2 && key.All(char.IsAsciiDigit) && int.Parse(key, CultureInfo.InvariantCulture) is >= 1 and <= 12 and var h) { hour = h; return true; }
            return false;
        }

        /// <summary>"thirty", "forty five", "oh five", "fifteen", "30", "05".</summary>
        private bool Minute(int k, out int minute, out int after)
        {
            minute = 0;
            after = k;
            if (k >= _in.Count || _in[k].Locked || _in[k].Lead.Length > 0) return false;
            var key = _in[k].Key;
            if (key.Length == 2 && key.All(char.IsAsciiDigit)) { minute = int.Parse(key, CultureInfo.InvariantCulture); after = k + 1; return minute < 60; }
            if (key is "oh" or "o" && k + 1 < _in.Count && _in[k].Trail.Length == 0 && NumberWords.SmallValue(_in[k + 1].Key) is int u && u is >= 1 and <= 9 && NumberWords.IsUnit(_in[k + 1].Key))
            {
                minute = u;
                after = k + 2;
                return true;
            }
            var value = NumberWords.SmallValue(key);
            if (value is null || NumberWords.IsOrdinalWord(key) || value < 10) return false;
            minute = value.Value;
            after = k + 1;
            if (minute >= 20 && minute % 10 == 0 && _in[k].Trail.Length == 0 && k + 1 < _in.Count && NumberWords.IsUnit(_in[k + 1].Key) && NumberWords.SmallValue(_in[k + 1].Key) is int unit and > 0)
            {
                minute += unit;
                after = k + 2;
            }
            return minute < 60;
        }

        /// <summary>"june twenty first" -> June 21; "march fifth twenty twenty six" -> March 5, 2026; "the twenty first of june" -> the 21st of June.</summary>
        private int? Date(int i)
        {
            var tok = _in[i];
            if (r.Months.TryGetValue(tok.Key, out var month) && tok.Trail.Length == 0)
            {
                // "march", "may" are also ordinary words: a date only when the recogniser gave them a capital.
                if (r.AmbiguousMonths.Contains(tok.Key) && !char.IsUpper(tok.Core[0])) return null;
                // "March twenty twenty six" -> March 2026 (13 Dec 2026: was "March 20 26").
                if (i + 1 < _in.Count && _in[i + 1].Key is "nineteen" or "twenty" && NumberWords.ParseYearPairs(Keys(i + 1), 0) is { } pairs)
                    return Emit(i, i + 1 + pairs.End, $"{month} {pairs.Year}", "date");
                if (Day(i + 1) is not { } day) return null;
                var end = day.End;
                var written = $"{month} {day.Value}";
                if ((_in[end - 1].Trail.Length == 0 || _in[end - 1].Trail == ",") && YearAt(end) is { } year)
                {
                    written += ", " + year.Year.ToString(CultureInfo.InvariantCulture);
                    end = year.End;
                }
                return Emit(i, end, written, "date");
            }
            // Day then "of"? then month: "the twenty first of june", "21st June". A spelled cardinal
            // needs "of" ("three June meetings" is not a date).
            if (Day(i) is not { } d || d.End >= _in.Count || _in[d.End - 1].Trail.Length > 0) return null;
            var k = d.End;
            var of = _in[k].Key == "of" && _in[k].Trail.Length == 0;
            if (of) k++;
            if (k >= _in.Count || !r.Months.TryGetValue(_in[k].Key, out var m2)) return null;
            if (!of && !d.Ordinal && !d.Digits) return null;
            if (!of && r.AmbiguousMonths.Contains(_in[k].Key) && !char.IsUpper(_in[k].Core[0])) return null;
            var dayText = of || d.Ordinal ? NumberWords.OrdinalDigits(d.Value) : d.Value.ToString(CultureInfo.InvariantCulture);
            var text = of ? $"{dayText} of {m2}" : $"{dayText} {m2}";
            var stop = k + 1;
            if (_in[k].Trail.Length == 0 && YearAt(stop) is { } y)
            {
                text += " " + y.Year.ToString(CultureInfo.InvariantCulture);
                stop = y.End;
            }
            return Emit(i, stop, text, "date");
        }

        private (int End, int Value, bool Ordinal, bool Digits)? Day(int k)
        {
            if (k >= _in.Count || _in[k].Locked) return null;
            var key = _in[k].Key;
            if (NumberWords.TryOrdinalDigits(key, out var od) && od is >= 1 and <= 31) return (k + 1, (int)od, true, true);
            if (key.Length is 1 or 2 && key.All(char.IsAsciiDigit) && int.Parse(key, CultureInfo.InvariantCulture) is >= 1 and <= 31 and var dd) return (k + 1, dd, false, true);
            if (NumberWords.SmallValue(key) is not int v) return null;
            var ordinal = NumberWords.IsOrdinalWord(key);
            var end = k + 1;
            // "twenty first", "thirty one"
            if (!ordinal && v is 20 or 30 && _in[k].Trail.Length == 0 && end < _in.Count && NumberWords.SmallValue(_in[end].Key) is int u and >= 1 and <= 9)
            {
                ordinal = NumberWords.IsOrdinalWord(_in[end].Key);
                v += u;
                end++;
            }
            return v is >= 1 and <= 31 ? (end, v, ordinal, false) : null;
        }

        /// <summary>A year at k: "twenty twenty six", "nineteen ninety", "two thousand twenty six", "2026".</summary>
        private (int End, int Year)? YearAt(int k)
        {
            if (k >= _in.Count || _in[k].Locked || _in[k].Lead.Length > 0) return null;
            var key = _in[k].Key;
            if (key.Length == 4 && key.All(char.IsAsciiDigit)) return (k + 1, int.Parse(key, CultureInfo.InvariantCulture));
            var keys = Keys(k);
            if (NumberWords.ParseYearPairs(keys, 0) is { } pairs) return (k + pairs.End, pairs.Year);
            if (NumberWords.Parse(keys, 0) is { IsOrdinal: false, IsDecimal: false, Scale: null } n && n.Value is >= 1000 and <= 2199 && !n.FromDigits)
                return (k + n.End, (int)n.Value);
            return null;
        }

        /// <summary>"in twenty twenty six" -> in 2026, "since two thousand nineteen" -> since 2019.</summary>
        private int? Year(int i)
        {
            if (_out.Count == 0 || !r.YearCues.Contains(_out[^1].Key) || _out[^1].Trail.Length > 0) return null;
            if (YearAt(i) is not { } year) return null;
            if (_in[i].Key.All(char.IsAsciiDigit)) return null; // already digits
            // "in twenty twenty minutes": the year must not be followed by a unit or measure.
            if (IsUnitOrCurrencyAt(year.End) || IsMeasureAt(year.End)) return null;
            return Emit(i, year.End, year.Year.ToString(CultureInfo.InvariantCulture), "year");
        }

        // ---- numbers in context ---------------------------------------------------------

        private int? Number(int i)
        {
            if (_in[i].Key is "a" or "an") return Indefinite(i);
            if ((AmountAt(i) ?? ParseAt(i)) is not { } n) return null;
            var end = n.End;
            var first = _in[i];
            var prev = _out.Count > 0 ? _out[^1] : null;
            var prevKey = prev is null ? "" : LastWordKey(prev);
            var atStart = AtSentenceStart();
            var forced = _forceDigitsAt == i;
            _forceDigitsAt = -1;

            // 1. Idioms keep their words: "no one", "one of", "the first".
            if (!n.FromDigits && InIdiom(i, end)) return CopyWords(i, end);

            // 1b. Lakh and crore are rupees (15 Dec 2026): the recogniser's "$2.5 lakh" -> "₹2.5 lakh".
            // A "dollars" said after it still makes dollars (rule 2); "rupees" does not.
            if (first.Lead.EndsWith('$') && RupeeScaleIn(i, end) && (CurrencyAt(end) is not { } after || after.Symbol == r.Rupee))
            {
                first.Lead = first.Lead[..^1] + r.Rupee;
                _edits.Add(new("currency", "$", r.Rupee));
            }

            // 1c. Model codes said in groups (15 Dec 2026): "SR 6 50" -> SR650, "SR six fifty" -> SR650.
            if (!n.IsOrdinal && ModelCode(i) is int code) return code;

            // 1d. Identifiers are never grouped (15 Dec 2026): "order 1,234,567" -> "order 1234567".
            if (!n.IsOrdinal && !n.IsDecimal && !n.IsVersion && n.Scale is null && IdentifierBefore() && (n.FromDigits || n.Value >= r.WordsBelow))
                return Emit(i, end, n.Digits.Replace(",", ""), "identifier");

            // 2. Money: "five hundred dollars", "$" from a following currency word, cents.
            if (!n.IsOrdinal && !n.IsVersion && CurrencyAt(end) is { } cur)
            {
                var k = cur.End;
                var amount = n.Scale is not null ? $"{n.ScaleBase} {n.Scale}" : MoneyDigits(n.Digits, cur.Symbol);
                // "and fifty cents"
                if (n.Scale is null && !n.IsDecimal && k + 1 < _in.Count && _in[k - 1].Trail.Length == 0 && _in[k].Key == "and"
                    && ParseAt(k + 1) is { IsOrdinal: false, IsDecimal: false, Scale: null } cents && cents.Value is >= 1 and <= 99
                    && cents.End < _in.Count && r.MinorUnits.Contains(_in[cents.End].Key))
                {
                    amount = $"{MoneyDigits(n.Digits, cur.Symbol)}.{(int)cents.Value:00}";
                    k = cents.End + 1;
                }
                else if (n.Scale is null && n.IsDecimal && n.Digits.Split('.')[1].Length == 1)
                {
                    amount = MoneyDigits(n.Digits, cur.Symbol) + "0";
                }
                return Emit(i, k, cur.Symbol + amount, "currency");
            }

            // 2b. "it cost two pounds" -> £2: pounds are money only near a cost word (else a weight).
            if (!n.IsOrdinal && !n.IsVersion && end < _in.Count && _in[end - 1].Trail.Length == 0 && _in[end].Key is "pounds" or "pound" && !_in[end].Locked && CostBefore())
            {
                var k = end + 1;
                var amount = n.Scale is not null ? $"{n.ScaleBase} {n.Scale}" : MoneyDigits(n.Digits, "£");
                var at = k < _in.Count && _in[k].Key == "and" ? k + 1 : k;
                if (n.Scale is null && !n.IsDecimal && _in[k - 1].Trail.Length == 0 && ParseAt(at) is { IsOrdinal: false, IsDecimal: false, Scale: null } pence
                    && pence.Value is >= 1 and <= 99 && pence.End < _in.Count && _in[pence.End].Key is "pence" or "p")
                {
                    amount = $"{MoneyDigits(n.Digits, "£")}.{(int)pence.Value:00}";
                    k = pence.End + 1;
                }
                return Emit(i, k, "£" + amount, "currency");
            }

            // 2c. The recogniser's "1 crore 20 lakh" that is not an amount stays as written.
            if (n.Mixed) return CopyWords(i, end);

            // 3. Units: "twenty percent" -> 20%, "five kilograms" -> 5 kg.
            if (!n.IsOrdinal && !n.IsVersion && UnitAt(end) is { } unit)
            {
                var figure = n.Scale is not null ? $"{n.ScaleBase} {n.Scale}" : Grouped(n);
                return Emit(i, unit.End, figure + (unit.Rule.Joined ? "" : " ") + unit.Rule.Written, "unit");
            }

            // 4. Names and models: "X one" -> X1, "Windows eleven" -> Windows 11, "iPhone fifteen pro max", "RTX forty ninety".
            if (!n.IsOrdinal && prev is not null && (prev.FromVocabulary ? VocabularyName(prev, end) : !prev.Locked && NameBefore(prev, prevKey, end) is not null))
            {
                var glue = !prev.FromVocabulary && NameBefore(prev, prevKey, end) is { Glue: true };
                var digits = n.Digits;
                var stop = end;
                if (!n.FromDigits && !n.IsDecimal && PairsAt(i) is { } pairs && pairs.End > stop)
                {
                    digits = pairs.Digits;
                    stop = pairs.End;
                }
                var said = Said(i, stop);
                Tok tok;
                if (glue)
                {
                    _out.RemoveAt(_out.Count - 1);
                    tok = new Tok(prev.Lead, prev.Core + digits, _in[stop - 1].Trail, locked: true);
                    said = prev.Core + " " + said;
                }
                else tok = new Tok(first.Lead, digits, _in[stop - 1].Trail, locked: true);
                _out.Add(tok);
                if (said != tok.Core) _edits.Add(new("name", said, tok.Core));
                return Suffixes(stop, tok);
            }

            // 5. Labels: "page five", "step two", "version three", "chapter twelve".
            if (!n.IsOrdinal && prev is not null && prev.Trail.Length == 0 && r.LabelNouns.Contains(prevKey))
            {
                return Emit(i, end, n.IsVersion || n.IsDecimal ? n.Digits : n.Digits, "label");
            }

            // 6. Versions and decimals are always digits.
            if (n.IsVersion || n.IsDecimal) return Emit(i, end, n.Scale is not null ? $"{n.ScaleBase} {n.Scale}" : Grouped(n), "decimal");

            // 7. Ages and measures: "three years old" -> 3 years old, "five miles" -> 5 miles, "fifty cents" -> 50 cents.
            if (!n.IsOrdinal && (IsAgeAt(end) || IsMeasureAt(end) || end < _in.Count && r.MinorUnits.Contains(_in[end].Key) && _in[end].Key != "p"))
            {
                return Emit(i, end, Grouped(n), "measure");
            }

            // 8. Ranges and lists of numbers keep one style: "between five and fifteen" -> between 5 and 15.
            var partner = RangePartner(end);
            var bigPartner = partner is { } p && p.Value >= r.WordsBelow;

            // 9. Ordinals: words for small ones ("first", "third"), digits above ("21st").
            if (n.IsOrdinal)
            {
                var v = (long)n.Value;
                var digits = _digitsEverywhere || v >= r.WordsBelow || forced;
                if (digits && !atStart) return Emit(i, end, NumberWords.OrdinalDigits(v), "ordinal");
                // The recogniser's "1st" stays as written (15 Dec 2026: digits it wrote come out unchanged).
                return CopyWords(i, end);
            }

            // 10. Plain counts. The recogniser's own "2,000" stays as written (13 Dec 2026: the comma was dropped).
            if (n.FromDigits && end == i + 1 && first.Core.Contains(',')) return CopyWords(i, end);
            var value = n.Value;
            var wantDigits = _digitsEverywhere || forced || bigPartner || value >= r.WordsBelow || n.Scale is not null || (_preferDigits && value > 0);
            if (atStart && !_digitsEverywhere && value <= 99 && value == decimal.Truncate(value) && value >= 0) wantDigits = false;
            if (wantDigits)
            {
                if (partner is not null && (bigPartner || value >= r.WordsBelow)) _forceDigitsAt = partner.Value.Start;
                var figure = n.Scale is not null ? $"{n.ScaleBase} {n.Scale}" : Grouped(n);
                return Emit(i, end, figure, "number");
            }
            // The words as said. The recogniser's digits stay digits (15 Dec 2026 live run: "5%" was typed
            // "five%", and "Yoga Slim 7" "Yoga Slim seven").
            return CopyWords(i, end);
        }

        /// <summary>A cost word in the few words before: "cost", "paid", "price" (formatting.yaml cost_words).</summary>
        private bool CostBefore()
        {
            for (var k = _out.Count - 1; k >= 0 && k >= _out.Count - 5; k--)
            {
                if (r.CostWords.Contains(LastWordKey(_out[k]))) return true;
            }
            return false;
        }

        /// <summary>
        /// "a hundred percent" -> 100%, "a million dollars" -> $1 million, "a hundred kilometres per hour" -> 100 km/h
        /// (13 Dec 2026). Only before a currency or unit: "a hundred people" keeps its words.
        /// </summary>
        private int? Indefinite(int i)
        {
            if (i + 1 >= _in.Count || _in[i].Trail.Length > 0 || _in[i + 1].Key is not ("hundred" or "thousand" or "million" or "billion" or "lakh" or "crore")) return null;
            var keys = Keys(i);
            keys[0] = "one";
            var amount = NumberWords.Parse(keys, 0, amount: true);
            if ((amount is not null && CurrencyAt(i + amount.End) is not null ? amount : NumberWords.Parse(keys, 0)) is not { } n || n.End < 2) return null;
            var end = i + n.End;
            if (CurrencyAt(end) is { } cur)
                return Emit(i, cur.End, cur.Symbol + (n.Scale is not null ? $"{n.ScaleBase} {n.Scale}" : MoneyDigits(n.Digits, cur.Symbol)), "currency");
            if (UnitAt(end) is { } unit)
                return Emit(i, unit.End, (n.Scale is not null ? $"{n.ScaleBase} {n.Scale}" : Grouped(n)) + (unit.Rule.Joined ? "" : " ") + unit.Rule.Written, "unit");
            return null;
        }

        /// <summary>The number of a range or a short series right after this one: "to fifteen", "and 15", "or twenty".</summary>
        private (int Start, decimal Value)? RangePartner(int end)
        {
            if (end >= _in.Count - 1) return null;
            var connector = _in[end];
            if (connector.Key is not ("to" or "and" or "or" or "through" or "thru" or "by" or "x") || connector.Locked) return null;
            if (_in[end - 1].Trail.Length > 0 && _in[end - 1].Trail != ",") return null;
            if (ParseAt(end + 1) is not { IsOrdinal: false } other) return null;
            // "one to one meeting" and "one by one" are idioms, not ranges.
            if (InIdiom(end + 1, other.End)) return null;
            return (end + 1, other.Value);
        }

        // ---- context checks -------------------------------------------------------------

        private sealed record NameMatch(bool Glue);

        /// <summary>
        /// Whether the word before a number makes it a model number: a single capital letter ("X") is
        /// joined ("X1"); a brand ("Windows", "iPhone") or a capitalised name at a clause end gets a space.
        /// </summary>
        private NameMatch? NameBefore(Tok prev, string prevKey, int end)
        {
            if (prev.Trail.Length > 0 || prev.Core.Length == 0) return null;
            var core = prev.Core;
            var prevStart = _out.Count < 2 || _out[^2].Trail.IndexOfAny(SentenceEnds) >= 0;
            // "X one", "A four": a single capital letter, not "I", not a sentence-initial "A".
            if (core.Length == 1 && char.IsUpper(core[0]) && core != "I" && !(core == "A" && prevStart)) return new(true);
            // "RTX 4090", "GPT 5": short all-capital names.
            if (core.Length is >= 2 and <= 4 && core.All(char.IsUpper)) return new(false);
            var capital = core.Any(char.IsUpper);
            if (!capital || prevStart) return null;
            if (r.Brands.Contains(prevKey)) return new(false);
            // "Pixel eight.", "Galaxy S twenty four Ultra": a capitalised word, then the number at a clause end or before a suffix.
            var clauseEnd = end >= _in.Count || _in[end - 1].Trail.Length > 0 || r.ModelSuffixes.Contains(_in[end].Key)
                || (_in[end].Core.Length > 0 && char.IsUpper(_in[end].Core[0]));
            // 15 Dec 2026: inside a run of capitalised words ("the Yoga Slim seven on ...") the number is part of the name.
            var run = _out.Count >= 2 && _out[^2].Trail.Length == 0 && _out[^2].Core.Length > 0 && char.IsUpper(_out[^2].Core[0]) && _out[^2].Core != "I"
                && !(_out.Count < 3 || _out[^3].Trail.IndexOfAny(SentenceEnds) >= 0);
            return char.IsUpper(core[0]) && core != "I" && (clauseEnd || run) ? new(false) : null;
        }

        /// <summary>Whether a rupee scale word ("lakh", "crore") is in the number or right after it.</summary>
        private bool RupeeScaleIn(int i, int end)
        {
            for (var k = i; k < end; k++) if (r.RupeeScales.Contains(_in[k].Key)) return true;
            return end < _in.Count && _in[end - 1].Trail.Length == 0 && r.RupeeScales.Contains(_in[end].Key);
        }

        /// <summary>
        /// "SR 6 50" -> SR650, "SR six fifty" -> SR650 (15 Dec 2026): a short all-capital name
        /// (numbers.model_code_letters, not a brand like "RTX" that keeps its space) and two or more
        /// digit groups after it, with no punctuation between, are one model code.
        /// </summary>
        private int? ModelCode(int i)
        {
            if (_out.Count == 0) return null;
            var prev = _out[^1];
            var core = prev.Core;
            if (prev.Locked || prev.Trail.Length > 0 || core.Length < 1 || core.Length > r.ModelCodeLetters || !core.All(char.IsAsciiLetter) || !core.All(char.IsUpper)) return null;
            if (core is "I" or "A" || r.Brands.Contains(KeyOf(core))) return null;
            if (_out.Count < 2 || _out[^2].Trail.IndexOfAny(SentenceEnds) >= 0) return null;
            var digits = new StringBuilder();
            var groups = 0;
            var k = i;
            while (k < _in.Count && !_in[k].Locked && (k == i || (_in[k].Lead.Length == 0 && _in[k - 1].Trail.Length == 0)))
            {
                if (IsFigureGroup(_in[k].Core) && !_in[k].Core.Contains(','))
                {
                    digits.Append(_in[k].Core);
                    k++;
                }
                else if (ParseAt(k) is { IsOrdinal: false, IsDecimal: false, IsVersion: false, Scale: null, FromDigits: false } w && w.Value is >= 0 and < 100 && w.End == NumberEnd(k))
                {
                    digits.Append(w.Digits);
                    k = w.End;
                }
                else break;
                groups++;
            }
            if (groups < 2) return null;
            var said = prev.Core + " " + Said(i, k);
            _out.RemoveAt(_out.Count - 1);
            var tok = new Tok(prev.Lead, core + digits, _in[k - 1].Trail, locked: true);
            _out.Add(tok);
            _edits.Add(new("name", said, tok.Core));
            return Suffixes(k, tok);
        }

        /// <summary>Where one spoken group under 100 ends: "fifty" or "fifty six" but not "six fifty".</summary>
        private int NumberEnd(int k)
        {
            var key = _in[k].Key;
            if (NumberWords.SmallValue(key) is int v && v >= 20 && v % 10 == 0 && _in[k].Trail.Length == 0 && k + 1 < _in.Count
                && NumberWords.IsUnit(_in[k + 1].Key) && NumberWords.SmallValue(_in[k + 1].Key) is > 0) return k + 2;
            return k + 1;
        }

        /// <summary>Model suffixes after a model number get capitals: "pro max" -> "Pro Max", "xl" -> "XL". Returns the index after them.</summary>
        private int Suffixes(int k, Tok numberTok)
        {
            var end = k;
            var last = numberTok;
            while (end < _in.Count && last.Trail.Length == 0 && !_in[end].Locked && _in[end].Lead.Length == 0 && r.ModelSuffixes.Contains(_in[end].Key))
            {
                var s = _in[end];
                var written = s.Core.Length <= 2 ? s.Core.ToUpperInvariant() : char.ToUpperInvariant(s.Core[0]) + s.Core[1..];
                last = new Tok("", written, s.Trail, locked: true);
                _out.Add(last);
                end++;
            }
            return end;
        }

        /// <summary>A number right after a vocabulary name is a model number at a clause end or before a suffix: "Core Ultra seven".</summary>
        private bool VocabularyName(Tok prev, int end) =>
            prev.Trail.Length == 0 && prev.Core.Any(char.IsUpper)
            && (end >= _in.Count || _in[end - 1].Trail.Length > 0 || r.ModelSuffixes.Contains(_in[end].Key)
                || (_in[end].Core.Length > 0 && char.IsUpper(_in[end].Core[0])));

        /// <summary>Model numbers said in pairs: "forty ninety" -> 4090, "thirty eighty" -> 3080.</summary>
        private (int End, string Digits)? PairsAt(int k)
        {
            var keys = Keys(k);
            if (keys.Count < 2) return null;
            int? Two(string w) => NumberWords.IsOrdinalWord(w) ? null : NumberWords.SmallValue(w) is int v && v >= 10 ? v : null;
            if (Two(keys[0]) is not int a) return null;
            var q = 1;
            if (Two(keys[q]) is not int b) return null;
            q++;
            if (b >= 20 && b % 10 == 0 && q < keys.Count && NumberWords.IsUnit(keys[q]) && NumberWords.SmallValue(keys[q]) is int u && u > 0) { b += u; q++; }
            return (k + q, $"{a}{b:00}");
        }

        private bool InIdiom(int start, int end)
        {
            foreach (var idiom in r.Idioms)
            {
                // Any alignment of the idiom that covers [start, end).
                for (var offset = 0; offset < idiom.Count; offset++)
                {
                    var from = start - offset;
                    if (from < 0 || from + idiom.Count < end) continue;
                    if (from + idiom.Count > _in.Count) continue;
                    var ok = true;
                    for (var q = 0; q < idiom.Count && ok; q++) ok = KeyAt(from + q) == idiom[q];
                    if (ok) return true;
                }
            }
            return false;
        }

        /// <summary>The key of word k: from the output for words already written (so idioms see what was said), else the input.</summary>
        private string KeyAt(int k) => k >= 0 && k < _in.Count ? _in[k].Key : "";

        private (int End, string Symbol)? CurrencyAt(int k)
        {
            if (k >= _in.Count || _in[k].Locked) return null;
            if (_in[k - 1].Trail.Length > 0) return null;
            foreach (var (said, symbol) in r.Currencies)
            {
                if (Matches(k, said)) return (k + said.Count, symbol);
            }
            return null;
        }

        private (int End, UnitRule Rule)? UnitAt(int k)
        {
            if (k >= _in.Count || _in[k].Locked || _in[k - 1].Trail.Length > 0) return null;
            (int End, UnitRule Rule)? best = null;
            foreach (var (words, unit) in owner._units)
            {
                if (Matches(k, words) && (best is null || k + words.Length > best.Value.End)) best = (k + words.Length, unit);
            }
            // A one-letter or two-letter unit word must not be an ordinary word: "5 g" yes, "five m" no.
            if (best is { } b && b.End == k + 1 && _in[k].Key.Length <= 2 && !_in[k].Core.Any(char.IsUpper) && !IsCommonUnitAbbreviation(_in[k].Key)) return null;
            return best;
        }

        private static bool IsCommonUnitAbbreviation(string key) => key is "kg" or "km" or "cm" or "mm" or "mg" or "ml" or "gb" or "mb" or "tb" or "kb" or "kw" or "pc";

        private bool IsUnitOrCurrencyAt(int k) => k < _in.Count && (UnitAt(k) is not null || CurrencyAt(k) is not null);

        private bool IsMeasureAt(int k) => k < _in.Count && k > 0 && _in[k - 1].Trail.Length == 0 && !_in[k].Locked && r.MeasureNouns.Contains(_in[k].Key);

        private bool IsAgeAt(int k) => k < _in.Count && k > 0 && _in[k - 1].Trail.Length == 0 && r.AgePhrases.Any(a => Matches(k, a));

        private bool Matches(int k, IReadOnlyList<string> words)
        {
            if (k + words.Count > _in.Count) return false;
            for (var q = 0; q < words.Count; q++)
            {
                var t = _in[k + q];
                if (t.Locked || t.Key != words[q]) return false;
                if (q < words.Count - 1 && t.Trail.Length > 0) return false;
                if (q > 0 && t.Lead.Length > 0) return false;
            }
            return true;
        }

        private bool AtSentenceStart()
        {
            for (var k = _out.Count - 1; k >= 0; k--)
            {
                var t = _out[k];
                var mark = (t.Core.Length > 0 ? t.Trail : t.Lead + t.Trail).TrimEnd('"', '\'', ')', '”', '’', ']');
                if (t.Core.Length == 0 && mark.Length == 0) continue;
                return mark.Length > 0 && SentenceEnds.Contains(mark[^1]);
            }
            return true;
        }

        /// <summary>The words from k up to the first sentence punctuation or locked word, as keys, for parsing.</summary>
        private List<string> Keys(int k)
        {
            var keys = new List<string>();
            for (var q = k; q < _in.Count; q++)
            {
                if (_in[q].Locked || (q > k && _in[q].Lead.Length > 0) || _in[q].Core.Length == 0) break;
                keys.Add(_in[q].Key);
                if (_in[q].Trail.Length > 0) break;
            }
            return keys;
        }

        private SpokenNumber? ParseAt(int k)
        {
            if (k >= _in.Count) return null;
            var keys = Keys(k);
            if (keys.Count == 0) return null;
            var n = NumberWords.Parse(keys, 0);
            return n is null ? null : n with { End = n.End + k };
        }

        /// <summary>
        /// The whole amount when a currency word comes after it and the recogniser wrote its end in digits:
        /// "1 lakh 29,990 rupees" (17 Dec 2026, typed "1 lakh ₹29,990"). Null when the number is read without this.
        /// </summary>
        private SpokenNumber? AmountAt(int k)
        {
            if (NumberWords.Parse(Keys(k), 0, amount: true) is not { Mixed: true } n) return null;
            return CurrencyAt(k + n.End) is null ? null : n with { End = n.End + k };
        }

        /// <summary>Whether the text before the caret writes small counts in digits ("3 days") and never in words.</summary>
        private bool PrefersDigits(string? before)
        {
            if (string.IsNullOrWhiteSpace(before)) return false;
            var words = before.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(KeyOf).Select(w => w.Trim(',', ';', ':', '!', '?', ')', '(')).ToList();
            var digits = 0;
            var spelled = 0;
            for (var k = 0; k + 1 < words.Count; k++)
            {
                var w = words[k];
                var nextIsWord = words[k + 1].Length > 0 && char.IsLetter(words[k + 1][0]) && !r.Units.Any(u => u.Said.Contains(words[k + 1]));
                if (!nextIsWord) continue;
                if (w.Length == 1 && char.IsAsciiDigit(w[0]) && w != "0") digits++;
                else if (NumberWords.SmallValue(w) is int v && v is >= 2 and < 10 && !NumberWords.IsOrdinalWord(w)) spelled++;
            }
            return digits >= 1 && spelled == 0;
        }

        // ---- writing ---------------------------------------------------------------------

        private string Grouped(SpokenNumber n)
        {
            if (n.IsVersion) return n.Digits;
            // Digits the recogniser wrote stay as written: grouped or not (15 Dec 2026 live run: the
            // phone number "9845007136" was typed "9,845,007,136"). Money is grouped by MoneyDigits.
            if (n.FromDigits) return n.Digits;
            return Math.Abs(n.Value) >= 1000 ? NumberWords.Group(n.Digits, r.IndianGrouping) : n.Digits;
        }

        /// <summary>
        /// An amount's figure: grouped (numbers.grouping) unless the recogniser grouped it already. Rupees
        /// (currency.indian_grouping) are always grouped the Indian way, regrouping "129,990" as "1,29,990".
        /// </summary>
        private string MoneyDigits(string digits, string symbol)
        {
            if (r.IndianGroupingSymbols.Contains(symbol)) return NumberWords.Group(digits.Replace(",", "", StringComparison.Ordinal), indian: true);
            return digits.Length > 3 && !digits.Contains(',') ? NumberWords.Group(digits, r.IndianGrouping) : digits;
        }

        private static string Cap(string text, bool cap) => cap && text.Length > 0 ? char.ToUpperInvariant(text[0]) + text[1..] : text;

        private string Said(int from, int to) => string.Join(' ', _in.Skip(from).Take(to - from).Select(t => t.Core));

        private static string LastWordKey(Tok t)
        {
            var parts = TextNorm.Parts(t.Core);
            return parts.Count == 0 ? "" : parts[^1];
        }

        /// <summary>Replaces input words [from, to) with one written token; the first word's lead and the last word's trail stay.</summary>
        private int Emit(int from, int to, string written, string rule, int? leadFrom = null)
        {
            var lead = _in[from].Lead + (leadFrom is int lf && lf != from ? _in[lf].Lead : "");
            var trail = _in[to - 1].Trail;
            // "$" already in the lead and the rule writes its own symbol: keep one.
            if (written.Length > 0 && lead.EndsWith(written[0]) && "$₹€£¥".Contains(written[0])) lead = lead[..^1];
            var said = Said(from, to);
            var tok = new Tok(lead, written, trail, locked: true);
            if (AtSentenceStart() && tok.Core.Length > 0 && char.IsLetter(tok.Core[0])) tok.Core = char.ToUpperInvariant(tok.Core[0]) + tok.Core[1..];
            _out.Add(tok);
            if (!string.Equals(said, tok.Core, StringComparison.Ordinal)) _edits.Add(new(rule, said, tok.Core));
            return to;
        }

        private int CopyWords(int from, int to)
        {
            for (var k = from; k < to; k++)
            {
                _in[k].Locked = true;
                _out.Add(_in[k]);
            }
            return to;
        }

        /// <summary>The recogniser's "500$": the symbol belongs before the figure.</summary>
        private static void FixTrailingCurrency(Tok tok)
        {
            if (tok.Trail.Length == 0 || !"$₹€£¥".Contains(tok.Trail[0]) || !tok.Core.All(c => char.IsAsciiDigit(c) || c is '.' or ',')) return;
            tok.Lead += tok.Trail[0];
            tok.Trail = tok.Trail[1..];
        }
    }
}
