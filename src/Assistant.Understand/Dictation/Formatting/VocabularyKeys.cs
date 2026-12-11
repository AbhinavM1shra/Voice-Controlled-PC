using System.Text;
using Assistant.Understand.Text;

namespace Assistant.Understand.Dictation.Formatting;

/// <summary>
/// Matching keys for the user's vocabulary (formatting.yaml vocabulary): lowercase, spaces and
/// punctuation dropped, letters and digits split apart, so "Think pad X one", "thinkpad x1" and
/// "ThinkPad X1" all meet. A key comes in two forms, number words kept ("onedrive") and number
/// words as digits ("thinkpadx1"); an entry matches when either form does.
/// </summary>
public static class VocabularyKeys
{
    /// <summary>The key with number words as digits ("think pad x one" -> "thinkpadx1").</summary>
    public static string Key(string phrase) => Build(TextNorm.Parts(phrase), digits: true);

    /// <summary>The key with words as they are ("one drive" -> "onedrive").</summary>
    public static string PlainKey(string phrase) => Build(TextNorm.Parts(phrase), digits: false);

    public static string Build(IEnumerable<string> parts, bool digits)
    {
        var sb = new StringBuilder();
        int? pendingTens = null;
        foreach (var part in parts.SelectMany(SplitLetterDigit))
        {
            if (digits && NumberWords.SmallValue(part) is int v && !NumberWords.IsOrdinalWord(part))
            {
                if (pendingTens is int tens && v is > 0 and < 10)
                {
                    sb.Append(tens + v);
                    pendingTens = null;
                    continue;
                }
                Flush();
                if (v >= 20 && v % 10 == 0) { pendingTens = v; continue; }
                sb.Append(v);
                continue;
            }
            Flush();
            sb.Append(part);
        }
        Flush();
        return sb.ToString();

        void Flush()
        {
            if (pendingTens is int t) sb.Append(t);
            pendingTens = null;
        }
    }

    /// <summary>"x1" -> "x", "1"; "rtx4090" -> "rtx", "4090".</summary>
    private static IEnumerable<string> SplitLetterDigit(string part)
    {
        var start = 0;
        for (var i = 1; i < part.Length; i++)
        {
            if (char.IsDigit(part[i]) != char.IsDigit(part[i - 1]))
            {
                yield return part[start..i];
                start = i;
            }
        }
        yield return part[start..];
    }
}
