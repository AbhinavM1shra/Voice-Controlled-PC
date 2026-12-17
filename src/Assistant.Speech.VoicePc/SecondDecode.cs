using System.Diagnostics;
using VoicePc.Recognition;
using VoicePc.Speech;

namespace Assistant.Speech.VoicePc;

/// <summary>A dictation decoded again without hotwords (feedback experiment 1).</summary>
/// <param name="BoostedText">The decode with hotwords: speech.final's text.</param>
/// <param name="Text">The same audio decoded without hotwords.</param>
/// <param name="Words">Its words, split as speech.final's are.</param>
/// <param name="DecodeMs">What the second decode cost.</param>
public sealed record UnboostedText(int UtteranceId, string BoostedText, string Text, IReadOnlyList<string> Words, int DecodeMs)
{
    /// <summary>The second decode that belongs to this final.</summary>
    public static UnboostedText Of(TranscriptFinal final, RecognitionResult plain, TimeSpan cost) =>
        new(checked((int)final.Segment.Id), final.Transcript.Text, plain.Text.Trim(), SecondDecode.Words(plain), (int)Math.Round(cost.TotalMilliseconds));
}

/// <summary>
/// Feedback experiment 1 (15 Dec 2026, Assistant.Voice --feedback only): while <see cref="Enabled"/>
/// (dictation mode), every utterance decoded with hotwords is decoded a second time without them,
/// so the feedback layer can colour a word the two decodes disagree on. The first decode is what
/// Part 2 gets, unchanged; the second is kept here until <see cref="Take"/> asks for it by the
/// first's text. It costs a second decode on Block 3's thread (his recogniser is called from one
/// thread at a time). Wraps the partner's recogniser; his code is not changed.
/// </summary>
public sealed class SecondDecode(ISegmentRecognizer inner) : ISegmentRecognizer
{
    /// <summary>Decodes waiting to be taken; older ones are dropped.</summary>
    public const int Keep = 8;

    private readonly Lock _gate = new();
    private readonly List<(string Boosted, RecognitionResult Plain, TimeSpan Cost)> _waiting = [];
    private volatile bool _enabled;

    public string Name => inner.Name;

    public bool SupportsHotwords => inner.SupportsHotwords;

    /// <summary>Decode twice: on in dictation mode only.</summary>
    public bool Enabled
    {
        get => _enabled;
        set => _enabled = value;
    }

    public RecognitionResult Recognize(float[] samples, IReadOnlyList<string>? hotwords = null)
    {
        var boosted = inner.Recognize(samples, hotwords);
        if (!_enabled || hotwords is not { Count: > 0 } || !boosted.Text.Any(char.IsLetterOrDigit)) return boosted;
        var watch = Stopwatch.StartNew();
        RecognitionResult plain;
        try
        {
            plain = inner.Recognize(samples, null);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return boosted; // the second decode is extra: it never costs the first
        }
        lock (_gate)
        {
            _waiting.Add((boosted.Text, plain, watch.Elapsed));
            if (_waiting.Count > Keep) _waiting.RemoveAt(0);
        }
        return boosted;
    }

    /// <summary>The decode without hotwords made for this text (speech.final's), once; null when none was made.</summary>
    public (RecognitionResult Plain, TimeSpan Cost)? Take(string boostedText)
    {
        lock (_gate)
        {
            var index = _waiting.FindLastIndex(w => w.Boosted == boostedText);
            if (index < 0) return null;
            var found = _waiting[index];
            _waiting.RemoveAt(index);
            return (found.Plain, found.Cost);
        }
    }

    /// <summary>The words of a decode, as speech.final splits them.</summary>
    public static IReadOnlyList<string> Words(RecognitionResult result) =>
        TranscriptBuilder.Words(result).Select(w => w.Text.Trim()).Where(w => w.Length > 0).ToList();

    public void Dispose() => inner.Dispose();
}
