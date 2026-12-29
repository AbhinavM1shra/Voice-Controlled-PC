namespace Assistant.Understand.Text;

/// <summary>
/// 21 Dec 2026: web addresses as the person said them. "go to amazon dot in" was sent to the planner as
/// those words, and the model wrote amazon.com: the ending the person said was lost. Now the spoken dots
/// become real ones before the model reads the words: "amazon dot in" -> "amazon.in", "bbc dot co dot uk"
/// -> "bbc.co.uk", "www dot amazon dot in" -> "www.amazon.in". The recogniser's own dots ("amazon.in")
/// stay as they are (<see cref="Restore"/>). The last part must be an ending the settings know (formatting.yaml email.tlds, the
/// list dictation uses for email addresses); nothing is ever added or guessed.
/// </summary>
public static class SpokenAddress
{
    /// <summary>Words that are never a site's name: "the dot in the corner" stays as it is.</summary>
    private static readonly HashSet<string> NotAName = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "a", "an", "this", "that", "these", "those", "my", "your", "his", "her", "its", "our", "their",
        "to", "on", "in", "at", "of", "for", "and", "or", "with", "go", "open", "visit", "website", "site", "dot",
    };

    /// <summary>After an ending, these start a noun ("a red dot in the chart"): the words are not an address.</summary>
    private static readonly HashSet<string> NounStart = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "a", "an", "this", "that", "these", "those", "my", "your", "his", "her", "its", "our", "their",
    };

    /// <summary>
    /// The words with each spoken address joined ("open amazon dot in" -> "open amazon.in"). Unchanged when
    /// <paramref name="endings"/> is empty or no address was said.
    /// </summary>
    public static string Join(string heard, IReadOnlySet<string> endings)
    {
        if (endings.Count == 0 || !heard.Contains("dot", StringComparison.OrdinalIgnoreCase)) return heard;
        var toks = heard.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var output = new List<string>(toks.Length);
        for (var i = 0; i < toks.Length; i++)
        {
            if (Address(toks, i, endings) is { } found)
            {
                output.Add(found.Text);
                i = found.Last;
            }
            else
            {
                output.Add(toks[i]);
            }
        }
        return string.Join(' ', output);
    }

    /// <summary>
    /// The address, when it is all that was said (28 Dec 2026): "Amazon.in.", "amazon dot in", "www.bbc.co.uk". Null: anything else. "Amazon in" is
    /// none, as "sign in" and "come in" are not.
    /// </summary>
    public static string? Alone(string heard, IReadOnlySet<string> endings)
    {
        return Join(heard, endings).Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var token] ? Written(token, endings) : null;
    }

    /// <summary>
    /// <paramref name="heard"/>, the words without punctuation ("go to amazon in"), with the addresses back that the recogniser wrote with their dots
    /// ("Go to amazon.in."): "go to amazon.in", and the signs of its numbers. Without them the ending seemed not to be said, and "amazon" was opened (28 Dec 2026).
    /// </summary>
    public static string Restore(string heard, string said, IReadOnlySet<string> endings)
    {
        foreach (var token in said.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if ((Written(token, endings) ?? Figure(token)) is not { } address) continue;
            var words = $" {heard} ";
            var plain = $" {TextNorm.Simplify(address)} ";
            var at = words.IndexOf(plain, StringComparison.OrdinalIgnoreCase);
            if (at >= 0) heard = $"{words[..at]} {address} {words[(at + plain.Length)..]}".Trim();
        }
        return heard;
    }

    /// <summary>
    /// A number with its signs: "18%", "2.5", "3:30", "₹1,500"; null: there are none in it. "Work out 18% of 2450" came to the model as "18 of 2450", and
    /// Calculator showed 18 ÷ 2450 (29 Dec 2026).
    /// </summary>
    private static string? Figure(string token)
    {
        var core = token.TrimEnd('.', ',', ':', ';', '?', '!');
        return core.Any(char.IsAsciiDigit) && core.All(c => char.IsAsciiDigit(c) || c is '.' or ',' or ':' or '/' or '%' or '₹' or '$' or '€' or '£') && !core.All(char.IsAsciiDigit) ? core : null;
    }

    /// <summary>A token that is an address with its dots: "Amazon.in." is amazon.in; null: it is none.</summary>
    private static string? Written(string token, IReadOnlySet<string> endings)
    {
        var labels = Split(token).Core.Split('.');
        return labels.Length >= 2 && labels.All(IsName) && !NotAName.Contains(labels[0]) && labels[0].Any(char.IsLetter) && endings.Contains(labels[^1].ToLowerInvariant())
            ? string.Join('.', labels).ToLowerInvariant() : null;
    }

    /// <summary>The address starting at token <paramref name="i"/> ("amazon", "dot", "in"), and its last token; null for none.</summary>
    private static (string Text, int Last)? Address(string[] toks, int i, IReadOnlySet<string> endings)
    {
        var (name, nameTrail) = Split(toks[i]);
        if (nameTrail.Length > 0 || !IsName(name) || NotAName.Contains(name)) return null;
        var labels = new List<string> { name };
        var last = i;
        var trail = "";
        for (var j = i + 1; j + 1 < toks.Length; j += 2)
        {
            var (dot, dotTrail) = Split(toks[j]);
            var (label, labelTrail) = Split(toks[j + 1]);
            if (!dot.Equals("dot", StringComparison.OrdinalIgnoreCase) || dotTrail.Length > 0 || !IsName(label)) break;
            labels.Add(label);
            last = j + 1;
            trail = labelTrail;
            if (labelTrail.Length > 0) break; // "amazon dot in, then ..." ends the address
        }
        if (labels.Count < 2 || !endings.Contains(labels[^1].ToLowerInvariant())) return null;
        if (trail.Length == 0 && last + 1 < toks.Length && NounStart.Contains(Split(toks[last + 1]).Core)) return null;
        return (string.Join('.', labels).ToLowerInvariant() + trail, last);
    }

    /// <summary>A label of an address: letters, digits and hyphens, with a letter or digit at each end.</summary>
    private static bool IsName(string word) =>
        word.Length > 0 && word.All(c => char.IsLetterOrDigit(c) || c == '-') && char.IsLetterOrDigit(word[0]) && char.IsLetterOrDigit(word[^1]);

    /// <summary>A token without the punctuation after it ("in." -> "in", ".").</summary>
    private static (string Core, string Trail) Split(string token)
    {
        var end = token.Length;
        while (end > 0 && char.IsPunctuation(token[end - 1]) && token[end - 1] != '-') end--;
        return (token[..end], token[end..]);
    }
}
