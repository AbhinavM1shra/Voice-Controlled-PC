namespace VoicePc.Speech;

/// <summary>What opened the gate for an utterance (architecture doc, Layer 2 "Output").</summary>
public enum ActivationTrigger
{
    /// <summary>The talk key was held (push-to-talk, the default).</summary>
    PushToTalk,

    /// <summary>Hands-free listening ("start listening", or a double tap of the talk key).</summary>
    HandsFree,

    /// <summary>A wake word (stretch goal, off by default; reserved for a later keyword spotter).</summary>
    WakeWord,
}

/// <summary>Why Layer 2 closed an utterance. Layer 4 uses it together with the pauses.</summary>
public enum SegmentEndReason
{
    /// <summary>Silence lasted at least the current mode's endpoint pause.</summary>
    Pause,

    /// <summary>The utterance reached the soft length limit and was cut at a shorter pause.</summary>
    MaxLengthAtPause,

    /// <summary>The utterance reached the hard length limit (20 s) with no pause; the next segment continues it.</summary>
    MaxLengthHardCut,

    /// <summary>The talk key was released (after the release tail).</summary>
    Released,

    /// <summary>Hands-free listening was switched off while the user was speaking.</summary>
    ListeningStopped,

    /// <summary>The assistant started speaking or playing audio (half-duplex echo guard).</summary>
    Muted,

    /// <summary>The capture device changed (or its stream was reopened). Driver glitches on the same stream no longer end an utterance.</summary>
    DeviceChanged,

    /// <summary>A higher layer cancelled the utterance (for example "stop" or Esc), or the user typed while holding the talk key. Discard it.</summary>
    Cancelled,

    /// <summary>The pipeline was flushed (end of a WAV file, or shutdown).</summary>
    Flushed,
}

/// <summary>Microphone capture state, for the status bar.</summary>
public enum MicrophoneState
{
    Starting,
    Capturing,
    Reconnecting,
    NoDevice,
    AccessDenied,
    Stopped,
}

/// <summary>A snapshot of the capture device's state.</summary>
/// <param name="State">What the capture is doing.</param>
/// <param name="DeviceName">Friendly name of the microphone, when known.</param>
/// <param name="Format">The stream format actually delivered (for example "16000 Hz, 1 ch, float").</param>
/// <param name="Detail">Extra detail: stream category, routing, or the error and what to do about it.</param>
/// <param name="DeviceMuted">
/// Windows has the microphone muted (its endpoint mute: the mic-mute key on most laptops, or Sound
/// settings), so the stream delivers silence. A mute done inside the driver may not show here; Layer 2's
/// <see cref="ListeningEnded.Silent"/> catches that case.
/// </param>
public sealed record CaptureStatus(MicrophoneState State, string? DeviceName, string? Format, string? Detail, bool DeviceMuted = false);

/// <summary>A half-open range of samples, relative to the start of a segment's audio.</summary>
public readonly record struct SampleSpan(int Start, int Length)
{
    public int End => Start + Length;
}
