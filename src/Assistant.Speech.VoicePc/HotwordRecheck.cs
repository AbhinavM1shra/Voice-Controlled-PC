using System.Diagnostics;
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
/// With <paramref name="sideBySideUpTo"/> (understand.yaml speech.recheck_side_by_side) both decodes of a
/// short clip start together, so an unsure one does not wait for a second decode after the first. A sure
/// one is given back at once; its second decode is left to finish and is not used.
/// <para>
/// 28 Dec 2026: with one exception. In a silence of 0.8 s or more inside an utterance the boost can make the decoder say
/// a hotword over and over ("click", a pause, "file" came as "Click click click click click. Click File."); without it
/// that did not happen once in 356 recordings. So when the boosted words repeat themselves and the same audio gives fewer
/// words without hotwords, those are what was said. "Scroll down, scroll down" is the same both ways and stays.
/// </para>
/// </summary>
/// <param name="inner">The partner's recogniser. With <paramref name="sideBySideUpTo"/> it is called from two threads at once.</param>
/// <param name="recheckBelow">A boosted decode below this confidence is checked.</param>
/// <param name="maxWords">Longer utterances are not checked.</param>
/// <param name="sideBySideUpTo">Audio up to this long is decoded both ways at the same time; null: never.</param>
public sealed class HotwordRecheck(ISegmentRecognizer inner, double recheckBelow, int maxWords = HotwordRecheck.DefaultMaxWords, TimeSpan? sideBySideUpTo = null)
    : ISegmentRecognizer
{
    /// <summary>
    /// Longer dictation is not decoded twice. Was 6 until 28 Dec 2026: 18 of the 127 commands dropped for one
    /// unsure word since 13 Dec had more words than that ("open a new tab and search for ...").
    /// </summary>
    public const int DefaultMaxWords = 12;

    /// <summary>
    /// The audio kept around the speech counts too (about half a second). In the voice log of 17-23 Dec 2026
    /// about two in three clips up to this long needed the second decode; of longer ones, one in four.
    /// </summary>
    public static readonly TimeSpan DefaultSideBySideUpTo = TimeSpan.FromSeconds(3);

    private readonly int _sideBySideSamples = sideBySideUpTo is { } upTo ? (int)(upTo.TotalSeconds * 16000) : 0;
    private Task<RecognitionResult>? _beside;

    public string Name => inner.Name;

    public bool SupportsHotwords => inner.SupportsHotwords;

    /// <summary>After each second decode that was needed: whether the words were the same, and how much longer the text took for it.</summary>
    public event Action<bool, TimeSpan>? Rechecked;

    public RecognitionResult Recognize(float[] samples, IReadOnlyList<string>? hotwords = null)
    {
        if (hotwords is not { Count: > 0 }) return inner.Recognize(samples, hotwords);
        var beside = StartBeside(samples);
        var boosted = inner.Recognize(samples, hotwords);
        var words = TranscriptBuilder.Words(boosted);
        var repeats = RepeatsItself(words);
        if (words.Count is 0 || !repeats && (words.Count > maxWords || !(TranscriptBuilder.Confidence(words) < recheckBelow))) return boosted;

        var wait = Stopwatch.StartNew();
        var plain = beside is null ? inner.Recognize(samples, null) : beside.GetAwaiter().GetResult();
        var cost = beside is null ? plain.DecodeTime : wait.Elapsed;
        var plainWords = TranscriptBuilder.Words(plain);
        if (repeats && plainWords.Count > 0 && plainWords.Count < words.Count)
        {
            Rechecked?.Invoke(false, plain.DecodeTime);
            return plain with { DecodeTime = boosted.DecodeTime + plain.DecodeTime };
        }
        var same = SameWords(words, plainWords);
        Rechecked?.Invoke(same, cost);
        var merged = same ? Raise(boosted, words.Zip(plainWords, (b, p) => Better(b.Confidence, p.Confidence)).ToList()) : boosted;
        return merged with { DecodeTime = boosted.DecodeTime + cost };
    }

    /// <summary>
    /// Starts the decode without hotwords on a thread of its own, for a short clip. Null when it is off, the
    /// clip is long, or the last clip's is still running (then this clip is decoded one way after the other,
    /// so there are never more than two decodes at once).
    /// </summary>
    private Task<RecognitionResult>? StartBeside(float[] samples)
    {
        if (samples.Length > _sideBySideSamples || _beside is { IsCompleted: false }) return null;
        _beside = Task.Factory.StartNew(() => inner.Recognize(samples, null), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        // Nobody may ask for it: a failure then counts as seen.
        _beside.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return _beside;
    }

    /// <summary>A word, or up to <see cref="LongestRepeat"/> words, said twice in a row.</summary>
    public static bool RepeatsItself(IReadOnlyList<TranscriptWord> words)
    {
        var keys = words.Select(w => Key(w.Text)).ToList();
        for (var length = 1; length <= LongestRepeat; length++)
        {
            for (var start = 0; start + 2 * length <= keys.Count; start++)
            {
                if (Enumerable.Range(start, length).All(i => keys[i] == keys[i + length])) return true;
            }
        }
        return false;
    }

    private const int LongestRepeat = 4;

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

    public void Dispose()
    {
        if (_beside is { } beside) Task.WhenAny(beside).GetAwaiter().GetResult(); // it uses the recogniser
        inner.Dispose();
    }
}
