using System.Globalization;
using System.Text;
using Assistant.Contracts;

namespace Assistant.Understand.Feedback;

/// <summary>One line of a tester script (demo/feedback-script-v2.tsv): what to say, and what Block 7 should type.</summary>
public sealed record ScriptLine(string Id, string Say, string Expected);

/// <summary>A typed word of a session, with where it came from (its dictation and the heard words behind it).</summary>
public sealed record ScriptTypedWord(string Text, string Norm, Doubt Doubt, double? Conf, IReadOnlyList<int>? Heard, FeedbackUtterance Utterance);

/// <summary>
/// One difference between a script line and what was typed. Kind: hearing (the heard words were already
/// wrong), formatting (heard right, typed wrong) or unknown (no typed-word map).
/// </summary>
public sealed record ScriptError(string Line, IReadOnlyList<string> Expected, IReadOnlyList<ScriptTypedWord> Typed, string Kind)
{
    public bool Colored => Typed.Any(w => w.Doubt is Doubt.Red or Doubt.Yellow);
}

public sealed record ScriptLineScore(string Id, string Expected, int Matched, int Words, IReadOnlyList<ScriptError> Errors);

public sealed record ScriptTotals(int Lines, int Words, int Errors, int Hearing, int Formatting, int Unknown, int HearingColored)
{
    /// <summary>The sentence tools/feedback-report/score_script.py prints too.</summary>
    public string Line() =>
        $"script lines: {Lines} found, {Words} expected words, {Errors} error(s): {Hearing} hearing, {Formatting} formatting, " +
        $"{Unknown} unknown; misheard words colored: {HearingColored} of {Hearing}";
}

/// <summary>
/// Feedback experiment, round 2, step 1 (15 Dec 2026): a session's dictations scored against a script's known
/// answers, the same way as tools/feedback-report/score_script.py (keep the two in step; both read
/// tools/feedback-report/score-cases.tsv in their tests). Each script line is looked for in all typed words in
/// order, lined up word by word with its expected text (no case or punctuation, but ₹, ":", "%" and the commas
/// and point inside a number kept), and each difference is classified by the heard words behind it. Pure.
/// </summary>
public static class ScriptScore
{
    /// <summary>Share of a line's words that must be found, in order.</summary>
    public const double FoundAt = 0.7;

    /// <summary>Lines a session needs to count as a run of the script (older scripts share some lines).</summary>
    public const int MinLines = 10;

    public static IReadOnlyList<ScriptLine> Load(string path)
    {
        var rows = File.ReadAllLines(path, Encoding.UTF8);
        if (rows.Length == 0) throw new InvalidDataException($"{path} is empty.");
        var header = rows[0].Split('\t');
        int Col(string name) => Array.IndexOf(header, name) is var k and >= 0 ? k : throw new InvalidDataException($"{path} needs columns id, say, expected.");
        var (id, say, expected) = (Col("id"), Col("say"), Col("expected"));
        var need = Math.Max(id, Math.Max(say, expected));
        return rows.Skip(1).Where(r => r.Length > 0).Select(r => r.Split('\t'))
            .Select(c => c.Length > need ? new ScriptLine(c[id], c[say], c[expected]) : throw new InvalidDataException($"{path}: a row has too few columns: {string.Join(' ', c)}"))
            .ToList();
    }

    /// <summary>Every script line found in the dictations, in script order, with its errors.</summary>
    public static IReadOnlyList<ScriptLineScore> Score(IReadOnlyList<ScriptLine> script, IEnumerable<FeedbackUtterance> utterances)
    {
        var typed = Stream(utterances);
        var typedCanon = ScriptWords.Canon(typed.Select(w => w.Norm).ToList());
        var canonTokens = typedCanon.Select(t => t.Token).ToList();
        var found = new List<(double Share, int Hits, ScriptLine Row, int S, int E)>();
        foreach (var row in script)
        {
            var expectedCanon = ScriptWords.Canon(ScriptWords.Words(row.Expected)).Select(t => t.Token).ToList();
            var (hits, start, end) = Fit(expectedCanon, canonTokens);
            if (expectedCanon.Count == 0 || hits < (int)Math.Ceiling(FoundAt * expectedCanon.Count)) continue;
            found.Add(((double)hits / expectedCanon.Count, hits, row, typedCanon[start].Start, typedCanon[end - 1].End));
        }
        // One stretch of typed words belongs to one line: the best fits first; a later one is trimmed at its edges.
        var taken = new List<(int S, int E)>();
        var chosen = new List<(ScriptLine Row, int S, int E, int Hits)>();
        foreach (var (_, hits, row, s0, e0) in found.OrderByDescending(f => f.Share).ThenByDescending(f => f.Hits))
        {
            var (s, e) = (s0, e0);
            foreach (var (ts, te) in taken)
            {
                if (ts <= s && s < te) s = te;
                if (ts < e && e <= te) e = ts;
            }
            if (s >= e || taken.Any(t => s < t.E && t.S < e)) continue;
            taken.Add((s, e));
            chosen.Add((row, s, e, hits));
        }
        var order = script.Select((r, k) => (r.Id, k)).ToDictionary(x => x.Id, x => x.k);
        var lines = new List<ScriptLineScore>();
        foreach (var (row, s, e, hits) in chosen.OrderBy(c => order[c.Row.Id]))
        {
            var raw = row.Expected.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var keep = Enumerable.Range(0, raw.Length).Where(k => ScriptWords.Norm(raw[k]).Length > 0).ToList();
            var exp = keep.Select(k => ScriptWords.Norm(raw[k])).ToList();
            var window = typed.Skip(s).Take(e - s).ToList();
            var windowNorm = window.Select(w => w.Norm).ToList();
            var pairs = Align(exp, windowNorm);
            var errors = new List<ScriptError>();
            foreach (var (ei, ti) in Spans(pairs, exp, windowNorm))
            {
                var ws = ti.Select(t => window[t]).ToList();
                (ScriptTypedWord? Before, ScriptTypedWord? After) context = (null, null);
                if (ti.Count == 0)
                {
                    var (before, after) = Neighbours(pairs, ei);
                    context = (before is int b ? window[b] : null, after is int a ? window[a] : null);
                }
                var expWords = ei.Select(k => exp[k]).ToList();
                errors.Add(new ScriptError(row.Id, ei.Select(k => raw[keep[k]]).ToList(), ws, Classify(expWords, ws, context)));
            }
            lines.Add(new ScriptLineScore(row.Id, row.Expected, hits, exp.Count, errors));
        }
        return lines;
    }

    public static ScriptTotals Totals(IReadOnlyList<ScriptLineScore> lines)
    {
        var errors = lines.SelectMany(l => l.Errors).ToList();
        var hearing = errors.Where(e => e.Kind == "hearing").ToList();
        return new ScriptTotals(lines.Count, lines.Sum(l => l.Words), errors.Count, hearing.Count,
            errors.Count(e => e.Kind == "formatting"), errors.Count(e => e.Kind == "unknown"), hearing.Count(e => e.Colored));
    }

    private static List<ScriptTypedWord> Stream(IEnumerable<FeedbackUtterance> utterances)
    {
        var words = new List<ScriptTypedWord>();
        foreach (var u in utterances)
        {
            if (u.Typed is { } typed)
            {
                foreach (var t in typed)
                {
                    var n = ScriptWords.Norm(t.Text);
                    if (n.Length > 0) words.Add(new ScriptTypedWord(t.Text, n, t.Doubt, t.Conf, t.Heard, u));
                }
            }
            else
            {
                foreach (var t in u.TypedText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                {
                    var n = ScriptWords.Norm(t);
                    if (n.Length > 0) words.Add(new ScriptTypedWord(t, n, Doubt.None, null, null, u));
                }
            }
        }
        return words;
    }

    /// <summary>
    /// Fitting alignment: every expected token against some stretch of typed tokens. Ties go to the longer
    /// stretch, so a misheard word at the edge of a line ("Rahu" for Rahul) is taken as that word.
    /// </summary>
    internal static (int Hits, int Start, int End) Fit(IReadOnlyList<string> expected, IReadOnlyList<string> typed)
    {
        int m = expected.Count, n = typed.Count;
        if (m == 0 || n == 0) return (0, 0, 0);
        const int Match = 2, Miss = -1, Gap = -1;
        var score = new int[m + 1, n + 1];
        var start = new int[m + 1, n + 1];
        var hits = new int[m + 1, n + 1];
        for (var j = 0; j <= n; j++) start[0, j] = j;
        for (var i = 1; i <= m; i++)
        {
            score[i, 0] = i * Gap;
            start[i, 0] = 0;
            for (var j = 1; j <= n; j++)
            {
                var same = expected[i - 1] == typed[j - 1] ? 1 : 0;
                var best = (S: score[i - 1, j - 1] + (same == 1 ? Match : Miss), St: start[i - 1, j - 1], H: hits[i - 1, j - 1] + same);
                foreach (var o in new[] { (S: score[i - 1, j] + Gap, St: start[i - 1, j], H: hits[i - 1, j]), (S: score[i, j - 1] + Gap, St: start[i, j - 1], H: hits[i, j - 1]) })
                {
                    if ((o.S, o.H, -o.St).CompareTo((best.S, best.H, -best.St)) > 0) best = o;
                }
                (score[i, j], start[i, j], hits[i, j]) = best;
            }
        }
        var bestJ = 1;
        for (var j = 2; j <= n; j++)
        {
            if ((score[m, j], hits[m, j], j - start[m, j], -j).CompareTo((score[m, bestJ], hits[m, bestJ], bestJ - start[m, bestJ], -bestJ)) > 0) bestJ = j;
        }
        return (hits[m, bestJ], start[m, bestJ], bestJ);
    }

    /// <summary>Word-level alignment: (expected index or null, typed index or null) pairs.</summary>
    internal static List<(int? I, int? J)> Align(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        int m = a.Count, n = b.Count;
        var cost = new int[m + 1, n + 1];
        for (var i = 0; i <= m; i++) cost[i, 0] = i;
        for (var j = 0; j <= n; j++) cost[0, j] = j;
        for (var i = 1; i <= m; i++)
            for (var j = 1; j <= n; j++)
                cost[i, j] = Math.Min(cost[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1), Math.Min(cost[i - 1, j] + 1, cost[i, j - 1] + 1));
        var pairs = new List<(int? I, int? J)>();
        int x = m, y = n;
        while (x > 0 || y > 0)
        {
            if (x > 0 && y > 0 && cost[x, y] == cost[x - 1, y - 1] + (a[x - 1] == b[y - 1] ? 0 : 1)) { pairs.Add((x - 1, y - 1)); x--; y--; }
            else if (x > 0 && cost[x, y] == cost[x - 1, y] + 1) { pairs.Add((x - 1, null)); x--; }
            else { pairs.Add((null, y - 1)); y--; }
        }
        pairs.Reverse();
        return pairs;
    }

    /// <summary>The differences, grouped; a word-for-word swap at either end of a group stands alone.</summary>
    internal static List<(List<int> E, List<int> T)> Spans(List<(int? I, int? J)> pairs, IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        var groups = new List<(List<int> E, List<int> T)>();
        var current = (E: new List<int>(), T: new List<int>());
        foreach (var (i, j) in pairs)
        {
            if (i is int ii && j is int jj && a[ii] == b[jj])
            {
                if (current.E.Count > 0 || current.T.Count > 0) groups.Add(current);
                current = (new List<int>(), new List<int>());
                continue;
            }
            if (i is int ei) current.E.Add(ei);
            if (j is int tj) current.T.Add(tj);
        }
        if (current.E.Count > 0 || current.T.Count > 0) groups.Add(current);
        bool Word(string w) => w.All(char.IsLetter) && w.Length > 0 && !ScriptWords.IsNumberWord(w);
        var output = new List<(List<int> E, List<int> T)>();
        foreach (var g in groups)
        {
            var (e, t) = (g.E, g.T);
            while (e.Count > 1 && t.Count > 1 && Word(a[e[0]]) && Word(b[t[0]]))
            {
                output.Add(([e[0]], [t[0]]));
                (e, t) = (e.Skip(1).ToList(), t.Skip(1).ToList());
            }
            var tail = new List<(List<int> E, List<int> T)>();
            while (e.Count > 1 && t.Count > 1 && Word(a[e[^1]]) && Word(b[t[^1]]))
            {
                tail.Insert(0, ([e[^1]], [t[^1]]));
                (e, t) = (e.Take(e.Count - 1).ToList(), t.Take(t.Count - 1).ToList());
            }
            output.Add((e, t));
            output.AddRange(tail);
        }
        return output;
    }

    private static (int? Before, int? After) Neighbours(List<(int? I, int? J)> pairs, List<int> ei)
    {
        var first = pairs.FindIndex(p => p.I == ei[0]);
        var last = pairs.FindIndex(p => p.I == ei[^1]);
        int? before = null, after = null;
        for (var k = first - 1; k >= 0; k--) if (pairs[k].J is int j) { before = j; break; }
        for (var k = last + 1; k < pairs.Count; k++) if (pairs[k].J is int j) { after = j; break; }
        return (before, after);
    }

    /// <summary>The heard words behind typed words; for a missing word, those heard but not typed around it.</summary>
    private static List<string>? HeardWords(IReadOnlyList<ScriptTypedWord> typed, (ScriptTypedWord? Before, ScriptTypedWord? After) context)
    {
        if (typed.Count > 0)
        {
            if (typed.Any(w => w.Heard is null)) return null;
            var u = typed[0].Utterance;
            if (typed.Any(w => !ReferenceEquals(w.Utterance, u))) return null;
            return typed.SelectMany(w => w.Heard!).Distinct().Order().Where(h => h < u.Heard.Count).Select(h => u.Heard[h].W).ToList();
        }
        var (before, after) = context;
        if (before is null || after is null || !ReferenceEquals(before.Utterance, after.Utterance) || before.Heard is null || after.Heard is null) return null;
        var lo = before.Heard.Count > 0 ? before.Heard.Max() + 1 : 0;
        var hi = after.Heard.Count > 0 ? after.Heard.Min() : lo;
        return Enumerable.Range(lo, Math.Max(0, hi - lo)).Select(h => before.Utterance.Heard[h].W).ToList();
    }

    private static string Classify(IReadOnlyList<string> expectedWords, IReadOnlyList<ScriptTypedWord> typed, (ScriptTypedWord?, ScriptTypedWord?) context)
    {
        if (HeardWords(typed, context) is not { } heard) return "unknown";
        return ScriptWords.Said(ScriptWords.Words(string.Join(' ', heard))) == ScriptWords.Said(expectedWords) ? "formatting" : "hearing";
    }
}

/// <summary>
/// Words as the script scorer compares them, and what they say: numbers as their value ("1 crore 20 lakh",
/// "₹1,20,00,000" and "one crore twenty lakh" are all 12000000), times as H:MM ("half past ten" is 10:30),
/// ordinals as 5th, "doctor" as dr. The same rules as score_script.py's norm() and canon().
/// </summary>
public static class ScriptWords
{
    private static readonly Dictionary<string, int> Units = new()
    {
        ["zero"] = 0, ["one"] = 1, ["two"] = 2, ["three"] = 3, ["four"] = 4, ["five"] = 5, ["six"] = 6, ["seven"] = 7, ["eight"] = 8, ["nine"] = 9,
    };
    private static readonly Dictionary<string, int> Teens = new()
    {
        ["ten"] = 10, ["eleven"] = 11, ["twelve"] = 12, ["thirteen"] = 13, ["fourteen"] = 14, ["fifteen"] = 15, ["sixteen"] = 16,
        ["seventeen"] = 17, ["eighteen"] = 18, ["nineteen"] = 19,
    };
    private static readonly Dictionary<string, int> Tens = new()
    {
        ["twenty"] = 20, ["thirty"] = 30, ["forty"] = 40, ["fifty"] = 50, ["sixty"] = 60, ["seventy"] = 70, ["eighty"] = 80, ["ninety"] = 90,
    };
    private static readonly Dictionary<string, long> Scales = new()
    {
        ["hundred"] = 100, ["thousand"] = 1000, ["lakh"] = 100000, ["lakhs"] = 100000, ["crore"] = 10000000, ["crores"] = 10000000,
        ["million"] = 1000000, ["billion"] = 1000000000,
    };
    private static readonly Dictionary<string, int> Ordinals = new()
    {
        ["first"] = 1, ["second"] = 2, ["third"] = 3, ["fourth"] = 4, ["fifth"] = 5, ["sixth"] = 6, ["seventh"] = 7, ["eighth"] = 8, ["ninth"] = 9,
        ["tenth"] = 10, ["eleventh"] = 11, ["twelfth"] = 12, ["thirteenth"] = 13, ["fourteenth"] = 14, ["fifteenth"] = 15, ["sixteenth"] = 16,
        ["seventeenth"] = 17, ["eighteenth"] = 18, ["nineteenth"] = 19, ["twentieth"] = 20, ["thirtieth"] = 30,
    };
    private static readonly Dictionary<string, string> Aliases = new() { ["doctor"] = "dr" };
    private static readonly HashSet<string> Currency = ["rupees", "rupee", "rs"];

    /// <summary>"rupees", "Rs", "₹20".</summary>
    internal static bool IsCurrency(string norm) => Currency.Contains(norm) || norm.StartsWith('₹');

    /// <summary>Lower case, no punctuation, but ₹, % and the , . : inside a number kept.</summary>
    public static string Norm(string word)
    {
        var w = word.ToLowerInvariant().Replace("’", "").Replace("'", "");
        var sb = new StringBuilder(w.Length);
        for (var i = 0; i < w.Length; i++)
        {
            var c = w[i];
            if (char.IsLetterOrDigit(c) || c is '₹' or '%') sb.Append(c);
            else if (c is '.' or ',' or ':' && i > 0 && i < w.Length - 1 && char.IsDigit(w[i - 1]) && char.IsDigit(w[i + 1])) sb.Append(c);
        }
        return sb.ToString();
    }

    public static List<string> Words(string text) =>
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Norm).Where(n => n.Length > 0).ToList();

    /// <summary>What the words say, as one string.</summary>
    public static string Said(IReadOnlyList<string> words) => string.Join(' ', Canon(words).Select(t => t.Token));

    public static bool IsNumberWord(string w) =>
        Units.ContainsKey(w) || Teens.ContainsKey(w) || Tens.ContainsKey(w) || Scales.ContainsKey(w) || Ordinals.ContainsKey(w)
        || w is "point" or "double" or "triple" or "half" or "quarter" or "past";

    private static int? Small(string w) =>
        Units.TryGetValue(w, out var u) ? u : Teens.TryGetValue(w, out var t) ? t : Tens.TryGetValue(w, out var d) ? d : null;

    private static bool AllDigits(string w) => w.Length > 0 && w.All(char.IsAsciiDigit);

    private static (decimal Value, bool Percent)? Written(string w)
    {
        var s = w.TrimStart('₹');
        var percent = s.EndsWith('%');
        s = s.TrimEnd('%').Replace(",", "", StringComparison.Ordinal);
        if (s.Length == 0 || !char.IsAsciiDigit(s[0])) return null;
        return decimal.TryParse(s, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v) ? (v, percent) : null;
    }

    private static string Show(decimal v) =>
        v == decimal.Truncate(v) ? ((long)v).ToString(CultureInfo.InvariantCulture) : v.ToString("0.######", CultureInfo.InvariantCulture);

    private static string Ordinal(int n)
    {
        var suffix = n % 100 is >= 10 and <= 13 ? "th" : (n % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" };
        return $"{n}{suffix}";
    }

    private static int? Hour(string w)
    {
        int v;
        if (Units.TryGetValue(w, out var u)) v = u;
        else if (w is "ten" or "eleven" or "twelve") v = Teens[w];
        else if (AllDigits(w) && w.Length <= 9) v = int.Parse(w, CultureInfo.InvariantCulture);
        else return null;
        return v is >= 1 and <= 12 ? v : null;
    }

    private static (int Minutes, int Next)? MinuteAt(IReadOnlyList<string> ws, int i)
    {
        if (i >= ws.Count) return null;
        var w = ws[i];
        if (w is "oh" or "o" && i + 1 < ws.Count && Units.TryGetValue(ws[i + 1], out var u0) && u0 > 0) return (u0, i + 2);
        if (Teens.TryGetValue(w, out var t)) return (t, i + 1);
        if (Tens.TryGetValue(w, out var d) && d <= 50)
        {
            if (i + 1 < ws.Count && Units.TryGetValue(ws[i + 1], out var u) && u > 0) return (d + u, i + 2);
            return (d, i + 1);
        }
        if (w.Length == 2 && AllDigits(w) && int.Parse(w, CultureInfo.InvariantCulture) is >= 10 and <= 59 and var m) return (m, i + 1);
        return null;
    }

    /// <summary>"9.30pm" -> 9:30 and pm, "9.30" before "pm" -> 9:30, "9pm" -> 9 and pm; null for anything else.</summary>
    private static (string Time, string? Joined)? TimeWithAmPm(string w, string next)
    {
        var joined = w.Length > 2 && w[^2..] is "am" or "pm" ? w[^2..] : null;
        if (joined is null && next is not ("am" or "pm")) return null;
        var time = joined is null ? w : w[..^2];
        var parts = time.Split('.', ':');
        if (parts.Length > 2 || parts[0].Length > 2 || !AllDigits(parts[0]) || int.Parse(parts[0], CultureInfo.InvariantCulture) is not (>= 1 and <= 12 and var h)) return null;
        if (parts.Length == 1) return joined is null ? null : (h.ToString(CultureInfo.InvariantCulture), joined);
        return parts[1].Length == 2 && AllDigits(parts[1]) && parts[1][0] < '6' ? ($"{h}:{parts[1]}", joined) : null;
    }

    /// <summary>What normalized words say: (token, first word, after the last word).</summary>
    public static List<(string Token, int Start, int End)> Canon(IReadOnlyList<string> ws)
    {
        var output = new List<(string Token, int Start, int End)>();
        var n = ws.Count;
        var i = 0;
        while (i < n)
        {
            var w = ws[i];
            // "half past ten", "quarter past ten", "quarter to eight"
            if (w is "half" or "quarter" && i + 2 < n && ws[i + 1] is "past" or "to" && Hour(ws[i + 2]) is int h0)
            {
                if (ws[i + 1] == "past")
                {
                    output.Add(($"{h0}:{(w == "half" ? 30 : 15):00}", i, i + 3));
                    i += 3;
                    continue;
                }
                if (w == "quarter")
                {
                    output.Add(($"{(h0 == 1 ? 12 : h0 - 1)}:45", i, i + 3));
                    i += 3;
                    continue;
                }
                output.Add((w, i, i + 1));
                i++;
                continue;
            }
            // the recogniser's "9.30pm", "9.30 pm", "9pm": the time, then am or pm
            if (TimeWithAmPm(w, i + 1 < n ? ws[i + 1] : "") is { } clock)
            {
                output.Add((clock.Time, i, i + 1));
                if (clock.Joined is { } half) output.Add((half, i, i + 1));
                i++;
                continue;
            }
            // "three thirty", "nine thirty", "four fifteen": an hour, then minutes
            if (Hour(w) is int h && !AllDigits(w) && MinuteAt(ws, i + 1) is { } minute)
            {
                output.Add(($"{h}:{minute.Minutes:00}", i, minute.Next));
                i = minute.Next;
                continue;
            }
            // digits said one by one: "two zero four", "nine eight four five double zero seven one three six"
            var j = i;
            var seq = new StringBuilder();
            while (j < n)
            {
                if (Units.TryGetValue(ws[j], out var u)) { seq.Append(u); j++; }
                else if (ws[j].Length == 1 && char.IsAsciiDigit(ws[j][0])) { seq.Append(ws[j]); j++; }
                else if (ws[j] is "double" or "triple" && j + 1 < n && Units.TryGetValue(ws[j + 1], out var r))
                {
                    seq.Append(r.ToString(CultureInfo.InvariantCulture)[0], ws[j] == "double" ? 2 : 3);
                    j += 2;
                }
                else break;
            }
            if (seq.Length >= 2 && j - i >= 2 && !(j < n && (Scales.ContainsKey(ws[j]) || Tens.ContainsKey(ws[j]) || ws[j] == "point")))
            {
                output.Add((seq.ToString(), i, j));
                i = j;
                continue;
            }
            // ordinals: "fifth", "twenty first"
            if (Ordinals.TryGetValue(w, out var o))
            {
                output.Add((Ordinal(o), i, i + 1));
                i++;
                continue;
            }
            if (Tens.TryGetValue(w, out var tens) && i + 1 < n && Ordinals.TryGetValue(ws[i + 1], out var o2) && o2 < 10)
            {
                output.Add((Ordinal(tens + o2), i, i + 2));
                i += 2;
                continue;
            }
            // a year said in pairs: "twenty twenty six", "nineteen ninety five"
            if ((Tens.ContainsKey(w) || Teens.ContainsKey(w)) && i + 1 < n && (Tens.ContainsKey(ws[i + 1]) || Teens.ContainsKey(ws[i + 1])))
            {
                var first = Small(w)!.Value;
                var second = Small(ws[i + 1])!.Value;
                var after = i + 2;
                if (Tens.ContainsKey(ws[i + 1]) && after < n && Units.TryGetValue(ws[after], out var u2) && u2 > 0)
                {
                    second += u2;
                    after++;
                }
                output.Add(((first * 100 + second).ToString(CultureInfo.InvariantCulture), i, after));
                i = after;
                continue;
            }
            // a number: written ("1,290", "₹2.5", "5%"), said ("one lakh twenty nine thousand"), or both
            if (ReadNumber(ws, i) is { } number)
            {
                var text = Show(number.Value) + (number.Percent ? "%" : "");
                var after = number.Next;
                if (after < n && ws[after] is "percent" or "%")
                {
                    text = Show(number.Value) + "%";
                    after++;
                }
                if (after < n && Currency.Contains(ws[after])) after++;
                output.Add((text, i, after));
                i = after;
                continue;
            }
            // a letter and the digits after it: "b four zero two" is "b402" ("a" and "i" are words)
            if (w.Length == 1 && char.IsLetter(w[0]) && w is not ("a" or "i") && i + 1 < n)
            {
                var rest = Canon(ws.Skip(i + 1).Take(5).ToList());
                if (rest.Count > 0 && AllDigits(rest[0].Token) && rest[0].Start == 0)
                {
                    output.Add((w + rest[0].Token, i, i + 1 + rest[0].End));
                    i += 1 + rest[0].End;
                    continue;
                }
            }
            if (Currency.Contains(w))
            {
                i++;
                continue;
            }
            output.Add((Aliases.TryGetValue(w, out var alias) ? alias : w, i, i + 1));
            i++;
        }
        return output;
    }

    private static (decimal Value, bool Percent, int Next)? ReadNumber(IReadOnlyList<string> ws, int i)
    {
        decimal total = 0, current = 0;
        var j = i;
        var percent = false;
        string? last = null; // digits, unit, teen, tens, hundred, scale
        while (j < ws.Count)
        {
            var w = ws[j];
            if (w.EndsWith('%') && w.Length > 1 && Small(w[..^1]) is int spelled && last is null) // Block 7's "five%"
            {
                (current, percent, last, j) = (spelled, true, "digits", j + 1);
                break;
            }
            if (Written(w) is { } written && last is null or "scale")
            {
                current += written.Value;
                percent = written.Percent;
                (last, j) = ("digits", j + 1);
                if (percent) break;
                continue;
            }
            if (Units.TryGetValue(w, out var u) && last is null or "tens" or "hundred" or "scale") { current += u; (last, j) = ("unit", j + 1); continue; }
            if (Teens.TryGetValue(w, out var t) && last is null or "hundred" or "scale") { current += t; (last, j) = ("teen", j + 1); continue; }
            if (Tens.TryGetValue(w, out var d) && last is null or "hundred" or "scale") { current += d; (last, j) = ("tens", j + 1); continue; }
            if (Scales.TryGetValue(w, out var scale) && last is "digits" or "unit" or "teen" or "tens" or "hundred")
            {
                if (scale == 100 && last != "hundred")
                {
                    (current, last, j) = (current * 100, "hundred", j + 1);
                    continue;
                }
                if (scale > 100)
                {
                    total += current * scale;
                    (current, last, j) = (0, "scale", j + 1);
                    continue;
                }
            }
            if (w == "point" && last is "digits" or "unit" or "teen" or "tens" && j + 1 < ws.Count && Units.ContainsKey(ws[j + 1]))
            {
                var k = j + 1;
                var frac = new StringBuilder();
                while (k < ws.Count && Units.TryGetValue(ws[k], out var f)) { frac.Append(f); k++; }
                current += decimal.Parse("0." + frac, CultureInfo.InvariantCulture);
                (last, j) = ("digits", k);
                continue;
            }
            break;
        }
        return last is null ? null : (total + current, percent, j);
    }
}
