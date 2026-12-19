using System.Text;
using VoicePc.Speech;

namespace VoicePc.Recognition;

/// <summary>
/// Turns a recogniser's tokens into words with timings and confidences (architecture doc, Layer 3
/// "Confidence: keep per-token log-probabilities where the decoder exposes them").
/// </summary>
/// <remarks>
/// <para>A word's confidence is the geometric mean of its tokens' probabilities; the utterance's is
/// its least confident word (minimum aggregation, which NVIDIA found lowers the confidence of
/// incorrect words more than mean or product aggregation).</para>
/// <para>Why not the least likely token within a word: Parakeet's vocabulary is cased, so the first
/// piece of a capitalised word splits its probability between "O" and "o". On this build's test set
/// those pieces scored 0.48–0.67 on correctly recognised words, as low as genuine errors.
/// Space-only and punctuation-only pieces (formatting choices) are left out.</para>
/// <para>These are the model's own maximum-probability scores, not the hotword-biased search scores,
/// so a word that a hotword pushed through can score low even when right ("Show numbers." scored
/// 0.16–0.19 in Command mode); transducers also tend to overstate them. They gate the command/text
/// decision together with the pause and exact-match rules, never on their own.</para>
/// </remarks>
public static class TranscriptBuilder
{
    /// <summary>
    /// Builds the words of <paramref name="result"/>. Token times are relative to the decoded audio;
    /// <paramref name="audioOffset"/> shifts them to segment-relative offsets.
    /// </summary>
    public static IReadOnlyList<TranscriptWord> Words(RecognitionResult result, TimeSpan audioOffset = default)
    {
        var words = new List<TranscriptWord>();
        var text = new StringBuilder();
        float start = float.NaN;
        float end = float.NaN;
        double logProbSum = 0;
        int logProbCount = 0;

        void Flush()
        {
            if (text.Length > 0)
            {
                float? confidence = logProbCount > 0 ? (float)Math.Exp(logProbSum / logProbCount) : null;
                words.Add(new TranscriptWord(text.ToString(), Offset(start), Offset(end), confidence));
            }
            text.Clear();
            start = end = float.NaN;
            logProbSum = 0;
            logProbCount = 0;
        }

        TimeSpan Offset(float seconds) => float.IsNaN(seconds) ? audioOffset : audioOffset + TimeSpan.FromSeconds(seconds);

        var tokens = result.Tokens;
        for (int i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            string piece = token.Text.Replace('▁', ' ');
            if (piece.Length == 0)
            {
                continue;
            }
            bool wordStart = piece[0] == ' ';
            bool punctuationOnly = !piece.Any(char.IsLetterOrDigit);
            string trimmed = piece.Trim();
            if (trimmed.Length == 0)
            {
                // A bare word boundary (Parakeet writes "Click 7." as " C" "lick" " " "7" ".").
                Flush();
                continue;
            }
            if (wordStart && !punctuationOnly)
            {
                Flush();
            }
            if (text.Length == 0 && punctuationOnly && words.Count > 0 && !wordStart)
            {
                // Punctuation after a finished word ("Monday" ":") belongs to that word.
                var last = words[^1];
                words[^1] = last with { Text = last.Text + trimmed };
                continue;
            }
            text.Append(trimmed);
            if (!float.IsNaN(token.Start) && !punctuationOnly)
            {
                if (float.IsNaN(start))
                {
                    start = token.Start;
                }
                float tokenEnd = token.Duration is float d && d > 0 ? token.Start + d : NextStart(tokens, i, token.Start);
                end = float.IsNaN(end) ? tokenEnd : Math.Max(end, tokenEnd);
            }
            if (token.LogProb is float lp && !punctuationOnly && !float.IsNaN(lp))
            {
                logProbSum += lp;
                logProbCount++;
            }
        }
        Flush();
        return words;
    }

    /// <summary>One result from decodes of consecutive stretches of an utterance, each with the sample it starts at.</summary>
    public static RecognitionResult Join(IReadOnlyList<(int Start, RecognitionResult Result)> parts)
    {
        var tokens = new List<RecognizedToken>();
        string joined = "";
        foreach (var (start, result) in parts)
        {
            bool first = true;
            string next = result.Text.Trim();
            // "... into the water." + "while my brother ...": the sentence went on, so that full stop was only the pause.
            if (next.Length > 0 && char.IsLower(next[0]) && joined.EndsWith('.') && !joined.EndsWith("..", StringComparison.Ordinal)
                && tokens.Count > 0 && tokens[^1].Text.Trim() == ".")
            {
                joined = joined[..^1];
                tokens.RemoveAt(tokens.Count - 1);
            }
            joined = joined.Length == 0 ? next : joined + " " + next;
            foreach (var t in result.Tokens)
            {
                // A part starts a word, also when its first token does not say so.
                string text = first && tokens.Count > 0 && t.Text.Length > 0 && t.Text[0] is not (' ' or '▁') ? " " + t.Text : t.Text;
                tokens.Add(t with { Text = text, Start = t.Start + start / 16000f });
                first = false;
            }
        }
        return new RecognitionResult(joined, tokens,
            parts.Aggregate(TimeSpan.Zero, (sum, p) => sum + p.Result.DecodeTime));
    }

    /// <summary>Lowest word confidence, or null when no word has one.</summary>
    public static float? Confidence(IReadOnlyList<TranscriptWord> words)
    {
        float? min = null;
        foreach (var w in words)
        {
            if (w.Confidence is float c)
            {
                min = min is float m ? Math.Min(m, c) : c;
            }
        }
        return min;
    }

    /// <summary>Without TDT durations a token lasts until the next one starts (or 80 ms, one encoder frame, at the end).</summary>
    private static float NextStart(IReadOnlyList<RecognizedToken> tokens, int i, float start)
    {
        for (int j = i + 1; j < tokens.Count; j++)
        {
            if (!float.IsNaN(tokens[j].Start) && tokens[j].Start > start)
            {
                return tokens[j].Start;
            }
        }
        return start + 0.08f;
    }
}
