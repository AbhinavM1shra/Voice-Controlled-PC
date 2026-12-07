namespace VoicePc.Speech;

/// <summary>
/// One utterance as cut by Layer 2 and handed to Layer 3 (architecture doc, Layer 2 "Output": the
/// samples, start and end times, the pause before and after, and the trigger). Audio is 16 kHz mono
/// float32 and only ever lives in memory.
/// </summary>
public sealed record AudioSegment
{
    /// <summary>Sample rate of <see cref="Samples"/>.</summary>
    public const int SampleRate = 16000;

    /// <summary>Utterance id, shared with the <see cref="UtteranceStarted"/> and <see cref="UtteranceAudio"/> events.</summary>
    public required long Id { get; init; }

    /// <summary>Id of the listening session (one talk-key hold, or one hands-free period).</summary>
    public required long ActivationId { get; init; }

    /// <summary>16 kHz mono audio, including the leading pre-roll and a short trailing pad.</summary>
    public required float[] Samples { get; init; }

    /// <summary>Index of <c>Samples[0]</c> in the pipeline's 16 kHz sample stream.</summary>
    public required long StartSample { get; init; }

    /// <summary>Time of <c>Samples[0]</c> on the <see cref="MonoClock"/> timeline.</summary>
    public required TimeSpan StartTime { get; init; }

    /// <summary>Estimated start of speech (first voiced frame, corrected for the VAD's onset lag).</summary>
    public required TimeSpan SpeechStart { get; init; }

    /// <summary>Estimated end of speech (end of the last voiced frame, corrected for the VAD's hangover).</summary>
    public required TimeSpan SpeechEnd { get; init; }

    /// <summary>Silence before <see cref="SpeechStart"/>: since the previous utterance's speech ended, or since capture began.</summary>
    public required TimeSpan PauseBefore { get; init; }

    /// <summary>Silence observed after <see cref="SpeechEnd"/> before Layer 2 closed the utterance.</summary>
    public required TimeSpan PauseAfter { get; init; }

    /// <summary>What opened the gate.</summary>
    public required ActivationTrigger Trigger { get; init; }

    /// <summary>Shift was held when the talk key went down (the other Shift when the talk key is one); Layer 4 treats the utterance as text ("Shift with the talk key forces typing").</summary>
    public required bool ShiftHeld { get; init; }

    /// <summary>The recognition mode when the utterance started (it chose the endpoint pause).</summary>
    public required RecognitionMode Mode { get; init; }

    /// <summary>Why the utterance ended.</summary>
    public required SegmentEndReason EndReason { get; init; }

    /// <summary>True when this segment continues a previous one that was cut at the hard length limit.</summary>
    public required bool ContinuesPrevious { get; init; }

    /// <summary>Voiced stretches inside <see cref="Samples"/>; the gaps between them are the internal pauses.</summary>
    public required IReadOnlyList<SampleSpan> VoicedSpans { get; init; }

    /// <summary>RMS level of the voiced frames, in dBFS.</summary>
    public required float SpeechLevelDbfs { get; init; }

    /// <summary>Peak absolute sample, in dBFS (near 0 means the microphone clipped).</summary>
    public required float PeakDbfs { get; init; }

    /// <summary>Background noise floor estimated just before the utterance, in dBFS.</summary>
    public required float NoiseFloorDbfs { get; init; }

    /// <summary>When Layer 2 emitted the segment, on the <see cref="MonoClock"/> timeline (for latency traces).</summary>
    public required TimeSpan EmittedAt { get; init; }

    /// <summary>Length of <see cref="Samples"/>.</summary>
    public TimeSpan Duration => TimeSpan.FromSeconds(Samples.Length / (double)SampleRate);

    /// <summary>Time just after the last sample.</summary>
    public TimeSpan EndTime => StartTime + Duration;

    /// <summary>Estimated speech duration.</summary>
    public TimeSpan SpeechDuration => SpeechEnd - SpeechStart;
}
