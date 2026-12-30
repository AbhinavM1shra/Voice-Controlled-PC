using System.Text;
using Assistant.Contracts;

namespace Assistant.Understand.Text;

/// <summary>Lowercasing and punctuation stripping shared by routing, matching and data loading.</summary>
public static class TextNorm
{
    /// <summary>
    /// Lowercase; apostrophes dropped ("don't" -> "dont"); every other non-letter/digit is a
    /// word break ("th-th-the" -> [th, th, the], "Report.docx" -> [report, docx]).
    /// </summary>
    public static IReadOnlyList<string> Parts(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw.ToLowerInvariant())
        {
            if (ch is '\'' or '’') continue;
            sb.Append(char.IsLetterOrDigit(ch) ? ch : ' ');
        }
        return sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    public static string Simplify(string raw) => string.Join(' ', Parts(raw));

    /// <summary><see cref="Parts"/> of a name on the screen, which is remembered: every sentence is compared with all of them.</summary>
    public static IReadOnlyList<string> NameParts(string name) => Names.Of(name);
    private static readonly Kept<IReadOnlyList<string>> Names = new(Parts);

    /// <summary>For closed-class lookup: lowercase, outer punctuation trimmed, inner kept ("3:30pm," -> "3:30pm").</summary>
    public static string ClassToken(string raw) =>
        raw.ToLowerInvariant().Trim().Trim(raw.Where(c => !char.IsLetterOrDigit(c)).Distinct().ToArray());

    /// <summary>
    /// The utterance's words. Uses speech.final words when present, because word_index values
    /// point into that array; otherwise splits the text on whitespace.
    /// </summary>
    public static IReadOnlyList<string> SourceWords(SpeechResult speech) =>
        speech.Words.Count > 0
            ? speech.Words.Select(w => w.W).ToList()
            : speech.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
}
