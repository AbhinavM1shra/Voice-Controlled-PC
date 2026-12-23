namespace Assistant.Understand.Dictation.Formatting;

/// <summary>A tech term (formatting.yaml tech_terms): how it is written, and what may be done with it.</summary>
/// <param name="Recase">Its lower-case form is never an English word, so the word alone is respelled ("api" -> "API").</param>
/// <param name="Plural">"apis" -> "APIs".</param>
public sealed record TechTerm(string Written, bool Recase, bool Plural);

/// <summary>A term written only when it is on screen too ("sequel" -> "SQL").</summary>
public sealed record ScreenTerm(string Written, IReadOnlySet<string> Heard);

/// <summary>
/// Tech terms in dictation (20 Dec 2026; rules and list from Hex, MIT, (c) 2026 Christopher Langton):
/// letters said one at a time join into a listed term or one of the user's ("a p i", "A. P. I." -> API;
/// never a run of only "a" and "I"; the longest listed run wins), and a whole word that is never
/// English takes its usual spelling ("github" -> GitHub). Exact matches only, no guessing.
/// </summary>
internal sealed class TechLexicon
{
    private const int MaxLetters = 5;
    private readonly Dictionary<string, string> _joined = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _recased = new(StringComparer.Ordinal);

    public TechLexicon(IEnumerable<TechTerm> terms, IEnumerable<string> saved)
    {
        var own = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var term in saved.Where(s => s.Length > 0 && s.All(c => char.IsAsciiLetterOrDigit(c) || c == '/'))) own.TryAdd(Letters(term), term);
        foreach (var term in terms)
        {
            var letters = Letters(term.Written);
            var written = own.GetValueOrDefault(letters, term.Written);
            if (Joins(letters))
            {
                _joined[letters] = written;
                if (term.Plural) _joined[letters + "s"] = written + "s";
            }
            if (!term.Recase) continue;
            _recased[letters] = written;
            if (term.Plural) _recased[letters + "s"] = written + "s";
        }
        // A short term of the user's own with capitals ("GPUI", "gRPC") joins from its letters too.
        foreach (var (letters, written) in own.Where(o => Joins(o.Key) && o.Value.Count(char.IsAsciiLetterUpper) >= 2)) _joined.TryAdd(letters, written);
    }

    private static bool Joins(string letters) => letters.Length is >= 2 and <= MaxLetters && letters.All(char.IsAsciiLetterLower);

    private static string Letters(string term) => term.Replace("/", "").ToLowerInvariant();

    private static bool OnlyAAndI(string letters) => letters.All(c => c is 'a' or 'i');

    /// <summary>The longest listed run of single letters from <paramref name="i"/>: how it is written and how many tokens it takes.</summary>
    public (string Written, int Count)? Join(IReadOnlyList<DictationFormatter.Tok> toks, int i)
    {
        var run = "";
        (string, int)? best = null;
        for (var k = i; k < toks.Count && run.Length <= MaxLetters; k++)
        {
            var t = toks[k];
            if (t.Core.Length != 1 || !char.IsAsciiLetter(t.Core[0]) || (k > i && t.Lead.Length > 0)) break;
            run += char.ToLowerInvariant(t.Core[0]);
            if (run.Length > 1 && !OnlyAAndI(run) && _joined.TryGetValue(run, out var written)) best = (written, run.Length);
            if (t.Trail is not ("" or ".")) break;
        }
        return best;
    }

    /// <summary>"a.p.i" (the recogniser's own initials), or a word that is never English; null: leave it.</summary>
    public string? Respell(string core)
    {
        var initials = core.Length >= 3 && core.Length % 2 == 1
            && core.Where((_, k) => k % 2 == 1).All(c => c == '.') && core.Where((_, k) => k % 2 == 0).All(char.IsAsciiLetter);
        if (initials)
        {
            var joined = core.Replace(".", "").ToLowerInvariant();
            return OnlyAAndI(joined) ? null : _joined.GetValueOrDefault(joined);
        }
        var possessive = core.EndsWith("'s", StringComparison.Ordinal) || core.EndsWith("’s", StringComparison.Ordinal);
        var word = possessive ? core[..^2] : core;
        return word.All(c => char.IsAsciiLetter(c) || c == '/') && _recased.TryGetValue(Letters(word), out var written) && written != word
            ? written + core[word.Length..]
            : null;
    }
}
