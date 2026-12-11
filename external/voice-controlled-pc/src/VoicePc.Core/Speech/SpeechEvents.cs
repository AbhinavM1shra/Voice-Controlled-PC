namespace VoicePc.Speech;

/// <summary>
/// Events Layer 2 publishes on its channel, in order. A streaming recogniser (Layer 3) consumes
/// <see cref="UtteranceStarted"/> → <see cref="UtteranceAudio"/>* → <see cref="UtteranceEnded"/>;
/// the status bar uses the rest. <see cref="Time"/> is when the event was produced (MonoClock).
/// </summary>
public abstract record SpeechEvent(TimeSpan Time);

/// <summary>Speech was confirmed (at least the minimum speech duration) and an utterance opened.</summary>
public sealed record UtteranceStarted(
    TimeSpan Time,
    long UtteranceId,
    long ActivationId,
    TimeSpan StartTime,
    TimeSpan SpeechStart,
    TimeSpan PauseBefore,
    ActivationTrigger Trigger,
    bool ShiftHeld,
    RecognitionMode Mode,
    bool ContinuesPrevious) : SpeechEvent(Time);

/// <summary>
/// Live audio of an open utterance, in order and without gaps. The first chunk carries the pre-roll
/// (the audio before speech was confirmed). Feed these to a streaming recogniser for partial captions;
/// the final <see cref="AudioSegment"/> in <see cref="UtteranceEnded"/> is authoritative and may end
/// a little earlier than the streamed audio (trailing silence is trimmed).
/// </summary>
public sealed record UtteranceAudio(TimeSpan Time, long UtteranceId, long StartSample, float[] Samples) : SpeechEvent(Time);

/// <summary>An utterance closed. Discard it when <see cref="AudioSegment.EndReason"/> is <see cref="SegmentEndReason.Cancelled"/>.</summary>
public sealed record UtteranceEnded(TimeSpan Time, AudioSegment Segment) : SpeechEvent(Time);

/// <summary>The gate inputs changed (talk key, hands-free, half-duplex mute, mode).</summary>
public sealed record ActivationChanged(
    TimeSpan Time,
    bool TalkKeyHeld,
    bool HandsFree,
    bool Muted,
    RecognitionMode Mode,
    bool GateOpen) : SpeechEvent(Time);

/// <summary>Microphone level for the status bar, about ten times a second.</summary>
public sealed record InputLevel(TimeSpan Time, float RmsDbfs, float NoiseFloorDbfs, bool GateOpen, bool Speech) : SpeechEvent(Time);

/// <summary>The capture device changed state (started, switched device, lost access, ...).</summary>
public sealed record CaptureStatusChanged(TimeSpan Time, CaptureStatus Status) : SpeechEvent(Time);

/// <summary>Audio was lost (the pipeline fell behind or the device glitched).</summary>
public sealed record AudioDropped(TimeSpan Time, int Packets, string Reason) : SpeechEvent(Time);
