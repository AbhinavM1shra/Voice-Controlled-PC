using Assistant.Understand.Dictation;
using Assistant.Understand.Dictation.Formatting;
using Assistant.Understand.Text;

namespace Assistant.Voice;

/// <summary>
/// What a typed word could have been instead (stage 6 of the new UI): the user's own words, and what they have changed it to before. Only what sounds alike:
/// no suggestion is better than a silly one. Pure.
/// </summary>
public static class WordSuggestions
{
    public const int Most = 3;

    /// <param name="word">The word as it was typed, without punctuation.</param>
    public static IReadOnlyList<string> For(string word, IReadOnlyList<UserTerm> words, IReadOnlyList<CorrectionPairs.Seen> fixes)
    {
        if (word.Length == 0) return [];
        List<string> found =
        [
            // What they have changed this very word to, the most often first. These have passed the check for sounding alike when they were noted.
            .. fixes.Where(f => UserVocabulary.Same(f.Heard, word)).OrderByDescending(f => f.Count).ThenByDescending(f => f.Order).Select(f => f.Term),
            .. words.Where(t => t.SoundsLike.Any(s => UserVocabulary.Same(s, word))).Select(t => t.Term),
        ];
        // An everyday word is most likely what it is.
        if (!CorrectionPairs.IsEveryday(word))
            found.AddRange(words.Select(t => t.Term).Concat(fixes.Select(f => f.Term)).Select(t => (Term: t, Apart: Apart(word, t))).Where(t => t.Apart is not null).OrderBy(t => t.Apart).Select(t => t.Term));
        return [.. found.Where(t => !string.Equals(t, word, StringComparison.Ordinal)).Distinct(StringComparer.OrdinalIgnoreCase).Take(Most)];
    }

    /// <summary>How many letters are different in two words that sound alike; null: they don't.</summary>
    internal static int? Apart(string one, string other)
    {
        var (a, b) = (TextNorm.Simplify(one), TextNorm.Simplify(other));
        if (a.Length < 3 || b.Length < 3 || a.Any(char.IsAsciiDigit) || b.Any(char.IsAsciiDigit) || a.Contains(' ') != b.Contains(' ')) return null;
        var apart = Distance(a, b);
        var longer = Math.Max(a.Length, b.Length);
        // The same sounds and nearly the same length ("Ramon", "Raman"), or a slip of a letter in a longer word ("Preyavi", "Preyasi").
        var alike = PhoneticKey.Of(a) is { Length: >= 2 } key && key == PhoneticKey.Of(b) && apart * 2 <= longer;
        return alike || longer >= 5 && apart * 5 <= longer && a[0] == b[0] ? apart : null;
    }

    private static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var corner = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
                (corner, row[j]) = (row[j], Math.Min(Math.Min(row[j], row[j - 1]) + 1, corner + (a[i - 1] == b[j - 1] ? 0 : 1)));
        }
        return row[b.Length];
    }
}
