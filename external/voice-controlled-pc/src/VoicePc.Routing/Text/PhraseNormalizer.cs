using System.Globalization;
using System.Text;

namespace VoicePc.Routing.Text;

/// <summary>A normalised token and the original words it came from.</summary>
/// <param name="Text">Lower-case token without punctuation; numbers as digits ("twenty five" → "25").</param>
/// <param name="FirstWord">Index of the first original word it covers.</param>
/// <param name="LastWord">Index of the last original word it covers.</param>
public readonly record struct PhraseToken(string Text, int FirstWord, int LastWord);

/// <summary>A phrase ready for exact matching, with a way back to the words as recognised.</summary>
public sealed class NormalizedPhrase
{
    public NormalizedPhrase(IReadOnlyList<string> originalWords, IReadOnlyList<PhraseToken> tokens)
    {
        OriginalWords = originalWords;
        Tokens = tokens;
        Text = string.Join(' ', tokens.Select(t => t.Text));
    }

    /// <summary>The recognised words, split on white space, with their casing and punctuation.</summary>
    public IReadOnlyList<string> OriginalWords { get; }

    public IReadOnlyList<PhraseToken> Tokens { get; }

    /// <summary>Tokens joined by single spaces ("scroll down 3").</summary>
    public string Text { get; }

    public int Count => Tokens.Count;

    public bool IsEmpty => Tokens.Count == 0;

    /// <summary>The original words covered by tokens [<paramref name="fromToken"/>, end), joined as recognised.</summary>
    public string OriginalFrom(int fromToken)
    {
        if (fromToken >= Tokens.Count)
        {
            return "";
        }
        return string.Join(' ', OriginalWords.Skip(Tokens[fromToken].FirstWord));
    }

    /// <summary>The tokens [<paramref name="from"/>, <paramref name="from"/> + <paramref name="count"/>) as a new phrase.</summary>
    public NormalizedPhrase Slice(int from, int count)
    {
        if (count <= 0 || from >= Tokens.Count)
        {
            return new NormalizedPhrase([], []);
        }
        int firstWord = Tokens[from].FirstWord;
        int lastWord = Tokens[from + count - 1].LastWord;
        var words = OriginalWords.Skip(firstWord).Take(lastWord - firstWord + 1).ToArray();
        var tokens = Tokens.Skip(from).Take(count).Select(t => t with { FirstWord = t.FirstWord - firstWord, LastWord = t.LastWord - firstWord }).ToArray();
        return new NormalizedPhrase(words, tokens);
    }

    public override string ToString() => Text;
}

/// <summary>
/// Normalises recognised text for exact matching (architecture doc, Layer 5a "Matching: normalise
/// (lower-case, strip punctuation, number words to digits)"). Shared by the router's exact-match rule
/// and, later, the grammar fast path, so both read phrases the same way.
/// </summary>
public static class PhraseNormalizer
{
    public static NormalizedPhrase Normalize(string text)
    {
        var originalWords = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var raw = new List<PhraseToken>();
        for (int w = 0; w < originalWords.Length; w++)
        {
            foreach (string part in Clean(originalWords[w]))
            {
                raw.Add(new PhraseToken(part, w, w));
            }
        }
        return new NormalizedPhrase(originalWords, NumberWords.Collapse(raw));
    }

    /// <summary>Lower-cases one recognised word and splits it into tokens ("Double-click" → double, click; "30%" → 30, percent).</summary>
    internal static IEnumerable<string> Clean(string word)
    {
        string lower = word.Normalize(NormalizationForm.FormKC).ToLower(CultureInfo.InvariantCulture);
        var sb = new StringBuilder(lower.Length);
        var parts = new List<string>();
        void Cut()
        {
            if (sb.Length > 0)
            {
                parts.Add(sb.ToString());
                sb.Clear();
            }
        }
        for (int i = 0; i < lower.Length; i++)
        {
            char c = lower[i];
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(c);
            }
            else if (c is '\'' or '’')
            {
                // what's → whats, don't → dont: apostrophes vanish inside words.
            }
            else if (c == '%')
            {
                Cut();
                parts.Add("percent");
            }
            else if (c == '+' && sb.Length > 0 && (i + 1 == lower.Length || !char.IsLetterOrDigit(lower[i + 1])))
            {
                // "Notepad++" / "C++": keep the pluses, they are part of the name.
                sb.Append(c);
            }
            else if (c == '.' && sb.Length > 0 && char.IsDigit(sb[^1]) && i + 1 < lower.Length && char.IsDigit(lower[i + 1]))
            {
                sb.Append(c); // 1.5
            }
            else
            {
                Cut(); // hyphens, slashes, punctuation split words
            }
        }
        Cut();
        return parts;
    }
}
