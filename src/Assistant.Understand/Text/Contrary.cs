namespace Assistant.Understand.Text;

/// <summary>
/// 29 Dec 2026: names spelled nearly the same that mean the contrary, or the next one. "Click decrease font size" pressed "Increase Font
/// Size" when only that was there, being alike to 0.89; so would "unsubscribe" press "Subscribe", and "budget 2025" open the file of
/// 2026. Names like that are never taken for one another, however alike they are.
/// </summary>
public static class Contrary
{
    /// <summary>Whether one of the names has a word that is the opposite of one in the other, or another number. Both prepared (LevenshteinControlMatcher.Prepare).</summary>
    public static bool Are(string a, string b) => a != b && Are(a.Split(' '), b.Split(' '));

    /// <summary>The same for the words of two names.</summary>
    public static bool Are(ReadOnlySpan<string> a, ReadOnlySpan<string> b)
    {
        foreach (var l in a)
        {
            foreach (var r in b)
            {
                if (Opposed(l, r) && !b.Contains(l) && !a.Contains(r)) return true;
            }
        }
        return OtherNumber(a, b);
    }

    private static bool OtherNumber(ReadOnlySpan<string> a, ReadOnlySpan<string> b)
    {
        Span<char> x = stackalloc char[MostDigits], y = stackalloc char[MostDigits];
        var (m, n) = (Digits(a, x), Digits(b, y));
        return m > 0 && n > 0 && !x[..m].SequenceEqual(y[..n]);
    }

    private const int MostDigits = 64;

    private static int Digits(ReadOnlySpan<string> words, Span<char> into)
    {
        var n = 0;
        foreach (var word in words)
        {
            foreach (var c in word)
            {
                if (char.IsAsciiDigit(c) && n < into.Length) into[n++] = c;
            }
        }
        return n;
    }

    /// <summary>One has a word of the other with "un", "de" or "dis" before it. The rest of the opposites may have been misheard: "we start the computer" is "restart the computer".</summary>
    public static bool Negated(string a, string b)
    {
        if (a == b) return false;
        var (left, right) = (a.Split(' '), b.Split(' '));
        return left.Any(l => right.Any(r => (Negates(l, r) || Negates(r, l)) && !right.Contains(l) && !left.Contains(r)));
    }

    /// <summary>Both have a number, and not the same: "page 2" and "page 3". "20 26" is 2026.</summary>
    public static bool OtherNumber(string a, string b)
    {
        var (x, y) = (Digits(a), Digits(b));
        return x.Length > 0 && y.Length > 0 && x != y;
    }

    private static string Digits(string name) => string.Concat(name.Where(char.IsAsciiDigit));

    private static bool Opposed(string a, string b) => Opposites.TryGetValue(a, out var of) && of.Contains(b) || Negates(a, b) || Negates(b, a);

    /// <summary>"unsubscribe" and "subscribe", "deselect" and "select", "disconnect" and "connect".</summary>
    private static bool Negates(string word, string other) =>
        word.Length > 2 && other.Length - word.Length is 2 or 3 && other.EndsWith(word, StringComparison.Ordinal)
        && (other.Length - word.Length == 2 ? other[..2] is "un" or "de" or "in" or "im" : other[..3] is "dis" or "non" or "mis");

    private static readonly (string A, string B)[] Pairs =
    [
        ("increase", "decrease"), ("on", "off"), ("in", "out"), ("in", "up"), ("up", "down"), ("left", "right"), ("next", "previous"), ("first", "last"), ("top", "bottom"), ("before", "after"),
        ("open", "close"), ("show", "hide"), ("start", "stop"), ("start", "restart"), ("start", "end"), ("name", "rename"), ("import", "export"), ("enable", "disable"), ("expand", "collapse"), ("minimize", "maximize"),
        ("bigger", "smaller"), ("larger", "smaller"), ("more", "less"), ("add", "remove"), ("accept", "reject"), ("accept", "decline"), ("upload", "download"), ("inbox", "outbox"), ("front", "back"),
        ("forward", "back"), ("sent", "unsent"), ("male", "female"), ("man", "woman"), ("light", "dark"), ("public", "private"), ("internal", "external"), ("input", "output"), ("older", "newer"), ("old", "new"),
        ("oldest", "newest"), ("ascending", "descending"), ("yes", "no"), ("allow", "block"), ("allow", "deny"), ("buy", "sell"), ("before", "behind"), ("lock", "unlock"), ("encode", "decode"), ("encrypt", "decrypt"),
    ];

    private static readonly Dictionary<string, HashSet<string>> Opposites = Pairs.Concat(Pairs.Select(p => (A: p.B, B: p.A))).GroupBy(p => p.A).ToDictionary(g => g.Key, g => g.Select(p => p.B).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
}
