namespace VoicePc.Speech;

/// <summary>
/// One recognised word with its timing inside the utterance and the recogniser's confidence
/// (architecture doc, Layer 3 "Confidence"). Times are offsets from the first sample of the
/// <see cref="AudioSegment"/> (<see cref="AudioSegment.StartTime"/>), so they line up with
/// <see cref="AudioSegment.VoicedSpans"/>.
/// </summary>
/// <param name="Text">The word as recognised, with any punctuation the model attached ("Monday:").</param>
/// <param name="Start">Offset of the word's first token from the start of the segment audio.</param>
/// <param name="End">Offset just after the word's last token.</param>
/// <param name="Confidence">Geometric mean of the word's token probabilities (0–1), or null when the model reports none.</param>
public readonly record struct TranscriptWord(string Text, TimeSpan Start, TimeSpan End, float? Confidence);

/// <summary>The final text of one utterance and what the recogniser knows about it.</summary>
public sealed record Transcript
{
    /// <summary>The text as recognised (cased and punctuated when the model does that).</summary>
    public required string Text { get; init; }

    /// <summary>Words with timings; empty when the model gives no timestamps.</summary>
    public IReadOnlyList<TranscriptWord> Words { get; init; } = [];

    /// <summary>
    /// Utterance confidence: the lowest word confidence (minimum aggregation, which NVIDIA found
    /// pushes incorrect words down hardest), or null when the model reports no probabilities.
    /// </summary>
    public float? Confidence { get; init; }

    /// <summary>Which recogniser produced the text (for traces and the status bar).</summary>
    public required string Model { get; init; }

    /// <summary>How long decoding took (the "final ASR text" step of the latency budget).</summary>
    public TimeSpan DecodeTime { get; init; }

    /// <summary>The live recogniser's last text for this utterance, when one ran (for comparison in traces).</summary>
    public string? LiveText { get; init; }

    /// <summary>Number of hotwords (on-screen names, app names, vocabulary) the decode was biased towards.</summary>
    public int Hotwords { get; init; }

    /// <summary>Gain applied before decoding, in dB (quiet input is raised; 0 when untouched).</summary>
    public float GainDb { get; init; }

    /// <summary>
    /// True when the text came from the decode Layer 3 started during the end-of-speech pause
    /// (<see cref="UtterancePausing"/>); <see cref="DecodeTime"/> is then only what was left to wait.
    /// </summary>
    public bool EarlyDecode { get; init; }

    /// <summary>
    /// Set when Layer 3's voice gate dropped the utterance as most likely someone else's voice (or
    /// too unclear to act on): why, in a few words. <see cref="Text"/> is then empty, so Part 2
    /// treats it as no speech; <see cref="IgnoredText"/> keeps what was heard, if it was decoded.
    /// </summary>
    public string? Ignored { get; init; }

    /// <summary>The words heard before the gate dropped them (null when dropped before decoding).</summary>
    public string? IgnoredText { get; init; }

    /// <summary>True when the text is empty or only punctuation.</summary>
    public bool IsEmpty => !Text.Any(char.IsLetterOrDigit);
}

/// <summary>
/// Live caption text for an open utterance (Layer 3 → caption bar). Partials never reach the target
/// app (architecture doc, "Commit on endpoint"); Layers 4–8 act only on <see cref="TranscriptFinal"/>.
/// </summary>
/// <param name="Time">When the partial was produced (MonoClock).</param>
/// <param name="UtteranceId">The utterance it belongs to.</param>
/// <param name="Text">Everything recognised so far in the utterance.</param>
/// <param name="AudioDuration">How much of the utterance's audio the text covers.</param>
public sealed record TranscriptPartial(TimeSpan Time, long UtteranceId, string Text, TimeSpan AudioDuration) : SpeechEvent(Time);

/// <summary>
/// The committed transcript of one utterance (Layer 3 → Layer 4). Published once per non-cancelled
/// <see cref="UtteranceEnded"/>, in utterance order, after that event.
/// </summary>
public sealed record TranscriptFinal(TimeSpan Time, AudioSegment Segment, Transcript Transcript) : SpeechEvent(Time);

/// <summary>Recognition failed for an utterance (the model threw); the utterance gets no final transcript.</summary>
public sealed record RecognitionError(TimeSpan Time, long UtteranceId, string Message) : SpeechEvent(Time);
