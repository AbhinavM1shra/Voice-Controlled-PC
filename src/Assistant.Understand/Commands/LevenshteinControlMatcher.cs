using System.Text.RegularExpressions;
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
///
/// 29 Dec 2026: a name that means the contrary, or has another number (<see cref="Contrary"/>), counts half: that is no match.
/// </summary>
public sealed class LevenshteinControlMatcher(double partialNameFactor, double? phoneticScore = null, Func<string?, double>? sourceFactor = null) : IControlMatcher
{
    /// <summary>The first two words or more of one control's name and of no other's ("nitro nation" for "Nitro Nation Drag &amp; Drift. 723 total ratings"): good enough, less than its title.</summary>
    private const double BeginningScore = 0.9;

    public IReadOnlyList<ControlScore> Rank(string spoken, IReadOnlyList<ControlInfo> controls)
    {
        var query = New(Prepare(spoken));
        var saysAnd = query.Words.Contains("and");
        var enabled = controls.Where(c => c.Enabled).Select(c => (Control: c, Name: saysAnd ? NamedWithAnd.Of(c.Name) : Named.Of(c.Name))).ToList();
        var scores = enabled.Select(c => new ControlScore(c.Control, Score(query, c.Name))).ToList();

        if (phoneticScore is double sound && query.Text.Length > 0 && !enabled.Any(c => ContainsExactly(query, c.Name)))
        {
            scores = scores
                .Select((s, i) => s with { Score = Math.Max(s.Score, SoundScore(query, enabled[i].Name, sound)) })
                .ToList();
        }
        scores = ByTitle(query.Text, scores);
        // Week 4: a fuzzy match on OCR text counts for less than one on a UI Automation name (OCR
        // misreads); an exact one counts in full, so "click Blank presentation" still runs.
        if (sourceFactor is not null)
        {
            scores = scores
                .Select(s => s.Control.Source is { } source && s.Score < 1.0 ? s with { Score = Understand.Score.Round(s.Score * sourceFactor(source)) } : s)
                .ToList();
        }
        return scores
            .OrderByDescending(s => s.Score)
            .ThenBy(s => OnlyShows(s.Control)) // 28 Dec 2026: "click new tab" is the button, not the page called New Tab
            .ToList(); // stable: ties keep screen order
    }

    /// <summary>Whether an enabled control has exactly this name, as they are compared.</summary>
    public static bool AnyCalled(string spoken, IReadOnlyList<ControlInfo> controls)
    {
        var query = New(Prepare(spoken));
        if (query.Text.Length == 0) return false;
        var names = query.Words.Contains("and") ? NamedWithAnd : Named;
        foreach (var control in controls)
        {
            if (control.Enabled && names.Of(control.Name).Text == query.Text) return true;
        }
        return false;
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

    /// <summary>Words, a page or a window: there to look at, with nothing to press. A text box can be clicked, so it is not one.</summary>
    public static bool OnlyShows(ControlInfo control) =>
        control.ControlType is "Text" or "Document" or "Window" or "Pane" or "Group" or "Image" or "TitleBar"
        && !control.Patterns.Any(p => p is ControlPattern.Invoke or ControlPattern.Toggle or ControlPattern.ExpandCollapse or ControlPattern.SelectionItem);

    /// <summary>28 Dec 2026: "Privacy &amp; security", said as "privacy and security"; the sign was dropped, and the name was not found.</summary>
    private static readonly Regex And = new(@"(?<=\w)\s*&\s*(?=\w)", RegexOptions.CultureInvariant);

    /// <summary>Lowercase, punctuation stripped, number words as digits.</summary>
    public static string Prepare(string raw) => NumberWords.ToDigits(TextNorm.Simplify(raw));

    /// <summary>The same for a name on the screen, which is remembered. What was said is not.</summary>
    public static string PrepareName(string name) => Named.Of(name).Text;

    /// <summary>A name as it is compared, with its words, where each begins, and how they sound.</summary>
    private sealed record Name(string Text, string[] Words, int[] Starts, string[] Sounds)
    {
        private Spelling? _spelling;
        public Spelling Spelling => _spelling ??= new Spelling(Text);
    }

    private static readonly Kept<Name> Named = new(raw => New(Prepare(raw))), NamedWithAnd = new(raw => New(Prepare(And.Replace(raw, " and "))));

    private static Name New(string text)
    {
        var words = text.Split(' ');
        var starts = new int[words.Length];
        for (var i = 1; i < words.Length; i++) starts[i] = starts[i - 1] + words[i - 1].Length + 1;
        return new Name(text, words, starts, [.. words.Select(w => PhoneticKey.Word(w))]);
    }

    /// <summary>Spelling similarity. Both arguments already prepared (see <see cref="Prepare"/>).</summary>
    public double Score(string query, string name) => Score(New(query), New(name));

    private double Score(Name query, Name name)
    {
        if (query.Text.Length == 0 || name.Text.Length == 0) return 0;
        var best = Alike(query, name, 0, name.Words.Length);
        for (var i = 0; name.Words.Length > query.Words.Length && i + query.Words.Length <= name.Words.Length; i++) best = Math.Max(best, Alike(query, name, i, query.Words.Length) * partialNameFactor);
        return Understand.Score.Round(best);
    }

    /// <summary>How alike the query is to the words of the name from the one at <paramref name="from"/>.</summary>
    private static double Alike(Name query, Name name, int from, int count)
    {
        var end = name.Starts[from + count - 1] + name.Words[from + count - 1].Length;
        var alike = query.Spelling.Similarity(name.Text.AsSpan(name.Starts[from]..end));
        return alike > 0 && Contrary.Are(query.Words, name.Words.AsSpan(from, count)) ? alike * 0.5 : alike;
    }

    private double SoundScore(Name query, Name name, double sound)
    {
        if (name.Text.Length == 0 || query.Sounds.Sum(s => s.Length) < 2) return 0; // one consonant is too little to go on
        if (Sounds(0, name.Words.Length)) return sound;
        for (var i = 0; name.Words.Length > query.Words.Length && i + query.Words.Length <= name.Words.Length; i++)
        {
            if (Sounds(i, query.Words.Length)) return Understand.Score.Round(sound * partialNameFactor);
        }
        return 0;

        bool Sounds(int from, int count) => name.Sounds.AsSpan(from, count).SequenceEqual(query.Sounds) && !Contrary.Are(query.Words, name.Words.AsSpan(from, count));
    }

    /// <summary>The whole name, or a run of its words.</summary>
    private static bool ContainsExactly(Name query, Name name)
    {
        for (var i = 0; i + query.Words.Length <= name.Words.Length; i++)
        {
            if (name.Words.AsSpan(i, query.Words.Length).SequenceEqual(query.Words)) return true;
        }
        return false;
    }

    public static double Similarity(string a, string b)
    {
        var longest = Math.Max(a.Length, b.Length);
        return longest == 0 ? 1 : 1 - (double)Distance(a, b) / longest;
    }

    public static int Distance(string a, string b) => Spelling.ByLetters(a, b);
}

/// <summary>
/// Letters to change, add or leave out between one word or name and others. One of up to 64 plain letters is compared a whole
/// column at a time (Myers 1999, Hyyrö 2003), as a sentence is compared with every name on the page many times over.
/// </summary>
public sealed class Spelling
{
    private readonly string _own;
    private readonly ulong[]? _where;

    public Spelling(string own)
    {
        _own = own;
        if (own.Length is 0 or > 64 || !System.Text.Ascii.IsValid(own)) return;
        _where = new ulong[128];
        for (var i = 0; i < own.Length; i++) _where[own[i]] |= 1UL << i;
    }

    /// <summary>1 - distance / the longer length.</summary>
    public double Similarity(ReadOnlySpan<char> other)
    {
        var longest = Math.Max(_own.Length, other.Length);
        return longest == 0 ? 1 : 1 - (double)Distance(other) / longest;
    }

    public int Distance(ReadOnlySpan<char> other)
    {
        if (_where is null) return ByLetters(_own, other);
        var (up, down, distance, last) = (ulong.MaxValue, 0UL, _own.Length, 1UL << (_own.Length - 1));
        foreach (var letter in other)
        {
            var same = letter < 128 ? _where[letter] : 0;
            var x = same | down;
            var across = (((same & up) + up) ^ up) | same;
            var more = down | ~(across | up);
            var less = up & across;
            if ((more & last) != 0) distance++;
            if ((less & last) != 0) distance--;
            more = (more << 1) | 1;
            less <<= 1;
            up = less | ~(x | more);
            down = more & x;
        }
        return distance;
    }

    /// <summary>The same, one letter at a time.</summary>
    public static int ByLetters(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        Span<int> previous = b.Length < 256 ? stackalloc int[b.Length + 1] : new int[b.Length + 1];
        Span<int> current = b.Length < 256 ? stackalloc int[b.Length + 1] : new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) previous[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var substitution = previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1);
                current[j] = Math.Min(substitution, Math.Min(previous[j] + 1, current[j - 1] + 1));
            }
            var last = previous;
            previous = current;
            current = last;
        }
        return previous[b.Length];
    }
}
