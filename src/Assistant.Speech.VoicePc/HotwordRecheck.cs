using VoicePc.Recognition;
using VoicePc.Speech;

namespace Assistant.Speech.VoicePc;

/// <summary>
/// Block 4's check on its own hotwords. Biasing the decode towards a phrase ("close app", "start
/// bullet list", a control's name) can make Parakeet spell a word with tokens it finds unlikely
/// ("▁a" 0.01 "pp" 0.15 instead of "▁app" 0.67), so a word heard right comes back with a
/// confidence near zero and Part 2 types the command instead of running it. When a boosted decode
/// of a short utterance comes back unsure, this decodes the same audio again without hotwords. If
/// the words are the same (ignoring case and punctuation), the boost only cost confidence: each
/// word keeps the better of its two confidences. If they differ, the boosted result stands as it
/// is. It never changes the words, so it cannot make a command out of something not heard.
/// Wraps the partner's recogniser; his code is not changed.
/// </summary>
public sealed class HotwordRecheck(ISegmentRecognizer inner, double recheckBelow, int maxWords = HotwordRecheck.DefaultMaxWords) : ISegmentRecognizer
{
    /// <summary>Commands are short; longer dictation is not decoded twice.</summary>
    public const int DefaultMaxWords = 6;

    public string Name => inner.Name;

    public bool SupportsHotwords => inner.SupportsHotwords;

    /// <summary>After each second decode: whether the words were the same, and what it cost.</summary>
    public event Action<bool, TimeSpan>? Rechecked;

    public RecognitionResult Recognize(float[] samples, IReadOnlyList<string>? hotwords = null)
    {
        var boosted = inner.Recognize(samples, hotwords);
        if (hotwords is not { Count: > 0 }) return boosted;
        var words = TranscriptBuilder.Words(boosted);
        if (words.Count is 0 || words.Count > maxWords || !(TranscriptBuilder.Confidence(words) < recheckBelow)) return boosted;

        var plain = inner.Recognize(samples, null);
        var plainWords = TranscriptBuilder.Words(plain);
        var same = SameWords(words, plainWords);
        Rechecked?.Invoke(same, plain.DecodeTime);
        var merged = same ? Raise(boosted, words.Zip(plainWords, (b, p) => Better(b.Confidence, p.Confidence)).ToList()) : boosted;
        return merged with { DecodeTime = boosted.DecodeTime + plain.DecodeTime };
    }

    /// <summary>The same words in the same order, ignoring case and punctuation.</summary>
    public static bool SameWords(IReadOnlyList<TranscriptWord> a, IReadOnlyList<TranscriptWord> b) =>
        a.Count == b.Count && a.Zip(b).All(p => Key(p.First.Text) == Key(p.Second.Text));

    /// <summary>
    /// The boosted result with each word's tokens set so that the partner's transcript builder (the
    /// geometric mean of a word's tokens) gives that word <paramref name="confidences"/>[i]. Words are
    /// found by his rules: a token starting with "▁" starts a word, punctuation tokens do not count.
    /// </summary>
    public static RecognitionResult Raise(RecognitionResult result, IReadOnlyList<float?> confidences)
    {
        var tokens = result.Tokens.ToArray();
        var wordOf = new int[tokens.Length];
        var word = -1;
        var inWord = false;
        for (var i = 0; i < tokens.Length; i++)
        {
            wordOf[i] = -1;
            var piece = tokens[i].Text.Replace('▁', ' ');
            if (piece.Length == 0) continue;
            if (piece.Trim().Length == 0)
            {
                inWord = false; // a bare word boundary
                continue;
            }
            if (!piece.Any(char.IsLetterOrDigit)) continue; // punctuation: no confidence
            if (piece[0] == ' ' || !inWord)
            {
                word++;
                inWord = true;
            }
            wordOf[i] = word;
        }
        // Anything his builder would group otherwise (a word of punctuation alone): leave it be.
        if (word + 1 != TranscriptBuilder.Words(result).Count) return result;
        for (var i = 0; i < tokens.Length; i++)
        {
            if (wordOf[i] >= 0 && wordOf[i] < confidences.Count && confidences[wordOf[i]] is { } c && tokens[i].LogProb is not null)
            {
                tokens[i] = tokens[i] with { LogProb = MathF.Log(Math.Max(c, 1e-6f)) };
            }
        }
        return result with { Tokens = tokens };
    }

    private static float? Better(float? a, float? b) => a is { } x && b is { } y ? Math.Max(x, y) : a ?? b;

    private static string Key(string word) => new(word.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    public void Dispose() => inner.Dispose();
}
