using Assistant.Contracts;
using Assistant.Understand.Text;

namespace Assistant.Understand.Commands;

/// <summary>
/// Normalised Levenshtein similarity, 1 - distance / max length, on lowercased names without
/// punctuation and with number words as digits ("page two" = "Page 2"). When the control's
/// name has more words than were spoken, the spoken words are also compared with each
/// same-length run of the name's words, and that partial match is scaled by
/// partial_name_factor. So "sent" scores 0.72 against "Sent Items" (example E), below a
/// whole-name match.
///
/// Sound-alikes: when a phonetic score is given and no control contains the spoken words
/// exactly (whole name or a run of its words), a control whose name SOUNDS the same
/// (<see cref="PhoneticKey"/>) scores at least that much, or that times partial_name_factor
/// for a run of its words. "click sand" then finds Send. The exact-words rule keeps
/// example E a question: "sent" is literally in "Sent Items", so Send gets no sound bonus.
///
/// Titles (28 Dec 2026, live run in the Microsoft Store): a tile is called "Racing Smashy. 179 total
/// ratings. Average rating of 4.4 out of five stars. Free", and what the user sees and says is "Racing
/// Smashy". What stands before a full stop, comma, colon, bar, dash or bracket is a name of the control
/// too. See <see cref="ByTitle"/>.
/// </summary>
public sealed class LevenshteinControlMatcher(double partialNameFactor, double? phoneticScore = null, Func<string?, double>? sourceFactor = null) : IControlMatcher
{
    /// <summary>The first two words or more of one control's name and of no other's ("nitro nation" for "Nitro Nation Drag &amp; Drift. 723 total ratings"): good enough, less than its title.</summary>
    private const double BeginningScore = 0.9;

    public IReadOnlyList<ControlScore> Rank(string spoken, IReadOnlyList<ControlInfo> controls)
    {
        var query = Prepare(spoken);
        var enabled = controls.Where(c => c.Enabled).Select(c => (Control: c, Name: Prepare(c.Name))).ToList();
        var scores = enabled.Select(c => new ControlScore(c.Control, Score(query, c.Name))).ToList();

        if (phoneticScore is double sound && query.Length > 0 && !enabled.Any(c => ContainsExactly(query, c.Name)))
        {
            scores = scores
                .Select((s, i) => s with { Score = Math.Max(s.Score, SoundScore(query, enabled[i].Name, sound)) })
                .ToList();
        }
        scores = ByTitle(query, scores);
        // Week 4: a fuzzy match on OCR text counts for less than one on a UI Automation name (OCR
        // misreads); an exact one counts in full, so "click Blank presentation" still runs.
        if (sourceFactor is not null)
        {
            scores = scores
                .Select(s => s.Control.Source is { } source && s.Score < 1.0 ? s with { Score = Understand.Score.Round(s.Score * sourceFactor(source)) } : s)
                .ToList();
        }
        return scores
            .OrderByDescending(s => s.Score) // stable: ties keep screen order
            .ToList();
    }

    /// <summary>
    /// The titles of long names count as names, unless something to click is called exactly what was said. Then a
    /// heading or a text read off the screen with the same words is not what was meant: "click hill climb racing" is the
    /// game's tile, and not the heading of the search for it.
    /// </summary>
    private List<ControlScore> ByTitle(string query, List<ControlScore> scores)
    {
        if (query.Length == 0 || scores.Any(s => s.Score >= 1.0 && CanBeUsed(s.Control))) return scores;
        var usable = scores.Select(s => CanBeUsed(s.Control)).ToList();
        var titled = scores.Select((s, i) => usable[i] ? s with { Score = Math.Max(s.Score, TitleScore(query, s.Control.Name)) } : s).ToList();
        if (titled.Where((s, i) => usable[i] && s.Score >= 1.0).Any())
            return [.. titled.Select((s, i) => usable[i] ? s : s with { Score = Math.Min(s.Score, partialNameFactor) })];

        if (!query.Contains(' ')) return titled; // one word may be the start of anything: "save" of "Save as environment"
        var begins = titled.Where((s, i) => usable[i] && Prepare(s.Control.Name).StartsWith(query + " ", StringComparison.Ordinal)).ToList();
        if (begins.Select(s => s.Control.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != 1) return titled;
        return [.. titled.Select(s => begins.Any(b => b.Control.Id == s.Control.Id) ? s with { Score = Math.Max(s.Score, BeginningScore) } : s)];
    }

    /// <summary>Something to press, choose or fill in. A page, a pane or a window has a long name too ("Amazon.com. Spend less."), and a click on it hits its middle.</summary>
    private static bool CanBeUsed(ControlInfo c) => c.ControlType is not ("Document" or "Window" or "Pane" or "Text")
        && c.Patterns.Any(p => p is ControlPattern.Invoke or ControlPattern.Toggle or ControlPattern.SelectionItem or ControlPattern.ExpandCollapse or ControlPattern.Value);

    private double TitleScore(string query, string name)
    {
        var best = 0.0;
        foreach (var title in ControlNames.Titles(name).Select(Prepare).Where(t => t.Length > 0))
        {
            best = Math.Max(best, Similarity(query, title));
            if (phoneticScore is double sound && PhoneticKey.Of(query) is var key && key.Replace(" ", "").Length >= 2 && PhoneticKey.Of(title) == key) best = Math.Max(best, sound);
        }
        return Understand.Score.Round(best);
    }

    /// <summary>Lowercase, punctuation stripped, number words as digits.</summary>
    public static string Prepare(string raw) => NumberWords.ToDigits(TextNorm.Simplify(raw));

    /// <summary>Spelling similarity. Both arguments already prepared (see <see cref="Prepare"/>).</summary>
    public double Score(string query, string name)
    {
        if (query.Length == 0 || name.Length == 0) return 0;
        var whole = Similarity(query, name);
        var partial = Windows(query, name).Select(w => Similarity(query, w)).DefaultIfEmpty(0).Max();
        return Understand.Score.Round(Math.Max(whole, partial * partialNameFactor));
    }

    private double SoundScore(string query, string name, double sound)
    {
        if (name.Length == 0) return 0;
        var key = PhoneticKey.Of(query);
        if (key.Replace(" ", "").Length < 2) return 0; // one consonant is too little to go on
        if (PhoneticKey.Of(name) == key) return sound;
        return Windows(query, name).Any(w => PhoneticKey.Of(w) == key)
            ? Understand.Score.Round(sound * partialNameFactor)
            : 0;
    }

    private static bool ContainsExactly(string query, string name) =>
        name == query || Windows(query, name).Contains(query);

    /// <summary>Each run of the name's words as long as the query, when the name is longer.</summary>
    private static IEnumerable<string> Windows(string query, string name)
    {
        var queryWords = query.Split(' ');
        var nameWords = name.Split(' ');
        for (var i = 0; nameWords.Length > queryWords.Length && i + queryWords.Length <= nameWords.Length; i++)
        {
            yield return string.Join(' ', nameWords, i, queryWords.Length);
        }
    }

    public static double Similarity(string a, string b)
    {
        var longest = Math.Max(a.Length, b.Length);
        return longest == 0 ? 1 : 1 - (double)Distance(a, b) / longest;
    }

    public static int Distance(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) previous[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var substitution = previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1);
                current[j] = Math.Min(substitution, Math.Min(previous[j] + 1, current[j - 1] + 1));
            }
            (previous, current) = (current, previous);
        }
        return previous[b.Length];
    }
}
