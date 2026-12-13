using System.Text;
using Assistant.Understand.Text;

namespace Assistant.Understand.Dictation;

/// <summary>
/// Spoken punctuation (2026-12-09, review issue 4): "comma" types ",", "full stop" types ".",
/// "question mark" types "?", and so on, as in Voice Access. Runs on Block 7's finished text,
/// after cleaning, so the cleaning pass still only ever deletes words. A symbol joins the word
/// before it (open quote and open bracket the word after it, hyphen both), whatever punctuation
/// the recogniser put on the spoken word or right before it is dropped, a word after ". ? !" gets
/// a capital, and punctuation said last stays last: "dear john comma" types "Dear john," with
/// no full stop added. Not used for an escaped utterance ("type comma" types the word).
/// </summary>
public static class SpokenPunctuation
{
    private enum Joins { Before, After, Both }

    /// <param name="LastOnly">Only as the utterance's last word: "period" is also an ordinary word ("a period of time").</param>
    private sealed record Mark(string[] Words, string Symbol, Joins Joins, bool LastOnly = false);

    private static readonly Mark[] Marks =
    [
        new(["comma"], ",", Joins.Before),
        new(["full", "stop"], ".", Joins.Before),
        new(["fullstop"], ".", Joins.Before),
        new(["period"], ".", Joins.Before, LastOnly: true),
        new(["question", "mark"], "?", Joins.Before),
        new(["exclamation", "mark"], "!", Joins.Before),
        new(["exclamation", "point"], "!", Joins.Before),
        new(["colon"], ":", Joins.Before),
        new(["semicolon"], ";", Joins.Before),
        new(["semi", "colon"], ";", Joins.Before),
        new(["open", "quote"], "\"", Joins.After),
        new(["open", "quotes"], "\"", Joins.After),
        new(["close", "quote"], "\"", Joins.Before),
        new(["close", "quotes"], "\"", Joins.Before),
        new(["end", "quote"], "\"", Joins.Before),
        new(["unquote"], "\"", Joins.Before),
        new(["open", "bracket"], "(", Joins.After),
        new(["open", "paren"], "(", Joins.After),
        new(["open", "parenthesis"], "(", Joins.After),
        new(["close", "bracket"], ")", Joins.Before),
        new(["close", "paren"], ")", Joins.Before),
        new(["close", "parenthesis"], ")", Joins.Before),
        new(["hyphen"], "-", Joins.Both),
    ];

    private static readonly char[] SentencePunctuation = ['.', ',', ';', ':', '!', '?'];

    /// <summary>The text with every spoken punctuation mark replaced by its symbol.</summary>
    public static string Apply(string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var keys = words.Select(TextNorm.Simplify).ToArray();
        var literal = words.Select(w => w.Length > 0 && w[0] == DictationEngine.Literal).ToArray();
        if (!keys.Any(k => Marks.Any(m => m.Words[0] == k))) return text;

        var output = new List<string>();
        var prefix = new StringBuilder();
        var glueNext = false;
        // Block 7 capitalised the first word; if that is a mark, the capital belongs to the word after it.
        var capitalNext = MarkAt(keys, 0, literal) is not null && words[0].Length > 0 && char.IsUpper(words[0][0]);
        for (var i = 0; i < words.Length;)
        {
            if (MarkAt(keys, i, literal) is { } mark)
            {
                switch (mark.Joins)
                {
                    case Joins.After:
                        prefix.Append(mark.Symbol);
                        break;
                    case Joins.Before when output.Count > 0:
                        output[^1] = Trim(output[^1]) + mark.Symbol;
                        break;
                    case Joins.Before:
                        output.Add(mark.Symbol); // said first: Block 10 puts no space before it
                        break;
                    case Joins.Both when output.Count > 0:
                        output[^1] = Trim(output[^1]) + mark.Symbol;
                        glueNext = true;
                        break;
                    case Joins.Both:
                        prefix.Append(mark.Symbol);
                        break;
                }
                capitalNext = capitalNext && mark.Joins == Joins.After || mark.Symbol is "." or "?" or "!";
                i += mark.Words.Length;
                continue;
            }

            var word = words[i];
            if (capitalNext) word = Capital(word);
            if (prefix.Length > 0)
            {
                word = prefix + word;
                prefix.Clear();
            }
            if (glueNext && output.Count > 0) output[^1] += word;
            else output.Add(word);
            glueNext = false;
            capitalNext = false;
            i++;
        }
        if (prefix.Length > 0) output.Add(prefix.ToString());

        // Block 7 ends every cleaned utterance with a full stop; a mark said last replaces it,
        // because the spoken word's own punctuation is never kept.
        return string.Join(' ', output);
    }

    /// <summary>The number of words a spoken mark takes at word i of <paramref name="keys"/> (simplified words), or 0.</summary>
    public static int MarkLengthAt(IReadOnlyList<string> keys, int i) => MarkAt([.. keys], i, null)?.Words.Length ?? 0;

    /// <param name="literal">Words an escape word protected ("type comma"): never a mark.</param>
    private static Mark? MarkAt(string[] keys, int i, bool[]? literal) =>
        literal is not null && i < literal.Length && literal[i] ? null :
        Marks.Where(m => i + m.Words.Length <= keys.Length
                && (!m.LastOnly || i + m.Words.Length == keys.Length)
                && m.Words.Select((w, k) => keys[i + k] == w).All(x => x))
            .OrderByDescending(m => m.Words.Length)
            .FirstOrDefault();

    /// <summary>"Hello," + "." -> "Hello.": the recogniser's own mark gives way to the spoken one.</summary>
    private static string Trim(string word) => word.TrimEnd(SentencePunctuation);

    private static string Capital(string word)
    {
        for (var i = 0; i < word.Length; i++)
        {
            if (char.IsLetter(word[i])) return char.IsUpper(word[i]) ? word : word[..i] + char.ToUpperInvariant(word[i]) + word[(i + 1)..];
        }
        return word;
    }
}
