using Assistant.Contracts;

namespace Assistant.Understand.Text;

/// <param name="WordIndex">Index into speech.final words this token came from.</param>
public sealed record NormToken(string Text, int WordIndex);

/// <param name="DroppedStammer">True when stammer fragments or repeats were merged away.</param>
public sealed record NormalizedUtterance(IReadOnlyList<NormToken> Tokens, bool DroppedStammer)
{
    public string Text => string.Join(' ', Tokens.Select(t => t.Text));
}

/// <summary>
/// Block 5 step 1: lowercase, strip punctuation, merge stammered repeats.
/// Used for routing and command matching only; dictation always works from the verbatim words.
/// </summary>
public sealed class Normalizer(int maxRepeatWordLength, int maxFragmentLength)
{
    private sealed record Part(string Text, int WordIndex, bool HyphenatedToNext);

    public NormalizedUtterance Normalize(SpeechResult speech) => Normalize(TextNorm.SourceWords(speech));

    public NormalizedUtterance Normalize(IReadOnlyList<string> words)
    {
        var parts = new List<Part>();
        for (var i = 0; i < words.Count; i++)
        {
            var pieces = TextNorm.Parts(words[i]);
            for (var j = 0; j < pieces.Count; j++) parts.Add(new Part(pieces[j], i, j < pieces.Count - 1));
        }

        var kept = new List<NormToken>();
        var dropped = false;
        var k = 0;
        while (k < parts.Count)
        {
            var token = parts[k];
            var run = 1;
            while (k + run < parts.Count && parts[k + run].Text == token.Text) run++;
            var next = k + run < parts.Count ? parts[k + run] : null;

            // "c c close", "th-th-the", "c-close": a short fragment that starts the next word,
            // either said more than once or hyphen-joined to it. A single plain "to tomorrow"
            // or "a apple" is left alone.
            var isFragment = next is not null
                && token.Text.Length <= maxFragmentLength
                && next.Text.Length > token.Text.Length
                && next.Text.StartsWith(token.Text, StringComparison.Ordinal)
                && (run >= 2 || token.HyphenatedToNext);
            if (isFragment)
            {
                dropped = true;
                k += run;
                continue;
            }

            // "the the", "i i i": keep one (the last, nearest the words that follow).
            if (run >= 2 && token.Text.Length <= maxRepeatWordLength)
            {
                dropped = true;
                kept.Add(new NormToken(token.Text, parts[k + run - 1].WordIndex));
                k += run;
                continue;
            }

            for (var r = 0; r < run; r++) kept.Add(new NormToken(parts[k + r].Text, parts[k + r].WordIndex));
            k += run;
        }
        return new NormalizedUtterance(kept, dropped);
    }
}
