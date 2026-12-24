using Assistant.Understand.Config;

namespace Assistant.Understand.Feedback;

/// <summary>
/// Feedback round 3 (17 Dec 2026 live run): a word clicked on the panel and said again. Block 7 writes what was said as
/// a sentence of its own ("Rahul."), which put a full stop in the middle of the tester's. <see cref="Fit"/> makes it fit
/// where the old word stood. <see cref="OnlyPunctuation"/> tells an edit that changed no word. Pure.
/// </summary>
public static class SaidWord
{
    private const string Opening = "\"'([{“‘";
    private const string Closing = ".,;:!?…\"')]}”’";

    /// <summary>
    /// What to type over the old word: the words said, with the punctuation the old word had. Inside a sentence the
    /// capital goes too when the old word had none; a name in hotwords.extra is written as it is there, and a weekday
    /// or month, "I", and anything with a digit or a second capital stay as they were typed.
    /// </summary>
    /// <param name="said">What Block 7 made of the dictation.</param>
    /// <param name="old">The word as it stands in the field, its punctuation included.</param>
    /// <param name="startsSentence">The old word is the first of its sentence.</param>
    public static string Fit(string said, string old, bool startsSentence, UnderstandConfig config)
    {
        var core = Core(said);
        var was = Core(old);
        if (core.Length == 0 || was.Length == 0) return said;
        var at = old.IndexOf(was, StringComparison.Ordinal);
        return old[..at] + Cased(core, was, startsSentence, config) + old[(at + was.Length)..];
    }

    /// <summary>The two differ only in punctuation around the word ("Rahul." and "Rahul"): no word was corrected.</summary>
    public static bool OnlyPunctuation(string? before, string? after) =>
        before is not null && after is not null && before != after && Core(before) is { Length: > 0 } word && word == Core(after);

    /// <summary>A typed word and the punctuation around it: "(Rahul)." is "(", "Rahul" and ").". Of punctuation alone, all is the word.</summary>
    public static (string Before, string Word, string After) Parts(string typed)
    {
        var word = Core(typed);
        if (word.Length == 0) return ("", typed, "");
        var at = typed.IndexOf(word, StringComparison.Ordinal);
        return (typed[..at], word, typed[(at + word.Length)..]);
    }

    private static string Core(string text) => text.Trim().TrimStart(Opening.ToCharArray()).TrimEnd(Closing.ToCharArray());

    private static string Cased(string core, string was, bool startsSentence, UnderstandConfig config)
    {
        var end = core.IndexOf(' ') is > 0 and var space ? space : core.Length;
        var (first, rest) = (core[..end], core[end..]);
        if (startsSentence) return char.ToUpperInvariant(first[0]) + first[1..] + rest;
        var known = config.ExtraHotwords.SelectMany(h => h.Split(' ')).FirstOrDefault(w => w.Equals(first, StringComparison.OrdinalIgnoreCase));
        if (known is not null) return known + rest;
        var key = first.ToLowerInvariant();
        var keeps = char.IsUpper(was[0]) || first.Skip(1).Any(c => char.IsUpper(c) || char.IsDigit(c)) || key is "i" || key.StartsWith("i'", StringComparison.Ordinal)
            || key.StartsWith("i’", StringComparison.Ordinal) || config.CapitalizeClasses.Any(c => config.ClosedClasses[c].Contains(key));
        return keeps ? core : char.ToLowerInvariant(first[0]) + first[1..] + rest;
    }
}
