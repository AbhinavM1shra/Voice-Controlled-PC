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

/// <summary>
/// The open utterance has gone quiet: <see cref="Preview"/> is the segment <see cref="UtteranceEnded"/>
/// will carry if the pause runs out with no more speech. Layer 3 may decode it early and keep the
/// text only if the real segment has the same audio. Not an end: the utterance may still go on, and
/// several of these can come for one utterance (one per pause). Layer 3 does not pass it on.
/// </summary>
public sealed record UtterancePausing(TimeSpan Time, AudioSegment Preview) : SpeechEvent(Time);

/// <summary>
/// 20 Dec 2026 (decode while speaking; idea from Hex, MIT): the user paused in a long utterance that goes
/// on. <see cref="Preview"/> is the utterance up to this pause; its samples from <paramref name="Start"/>
/// are new since the last of these. Layer 3 decodes them now, so that at the end only the rest is
/// left. Layer 3 does not pass it on.
/// </summary>
public sealed record UtteranceChunk(TimeSpan Time, AudioSegment Preview, int Start) : SpeechEvent(Time);

/// <summary>The gate inputs changed (talk key, hands-free, half-duplex mute, mode).</summary>
public sealed record ActivationChanged(
    TimeSpan Time,
    bool TalkKeyHeld,
    bool HandsFree,
    bool Muted,
    RecognitionMode Mode,
    bool GateOpen) : SpeechEvent(Time);

/// <summary>
/// A listening session closed: one talk-key hold (with its lookback and release tail) or one hands-free
/// period. It says what the microphone delivered while the gate was open, so a hold that produced no
/// utterance can be explained: digital silence (a muted microphone), or sound that was never speech.
/// </summary>
/// <param name="ActivationId">The session, as numbered in <see cref="AudioSegment.ActivationId"/>.</param>
/// <param name="Trigger">How the session was opened.</param>
/// <param name="Start">Start of the audio examined (a talk-key press includes its lookback).</param>
/// <param name="End">Where the session closed.</param>
/// <param name="Reason">Why it closed.</param>
/// <param name="Utterances">Utterances that started in the session.</param>
/// <param name="Frames">32 ms frames examined.</param>
/// <param name="SpeechFrames">Frames the VAD classified as speech.</param>
/// <param name="SilentFrames">Frames quieter than <see cref="SilenceDbfs"/>.</param>
/// <param name="PeakDbfs">The loudest frame's RMS level.</param>
/// <param name="LevelDbfs">RMS level over the whole session.</param>
public sealed record ListeningEnded(
    TimeSpan Time,
    long ActivationId,
    ActivationTrigger Trigger,
    TimeSpan Start,
    TimeSpan End,
    SegmentEndReason Reason,
    int Utterances,
    int Frames,
    int SpeechFrames,
    int SilentFrames,
    float PeakDbfs,
    float LevelDbfs) : SpeechEvent(Time)
{
    /// <summary>
    /// Below this a frame is digital silence, as a muted microphone sends. A quiet room through the
    /// laptop's array measured about −50 dBFS (7 Dec), so real input never gets this low.
    /// </summary>
    public const float SilenceDbfs = -90f;

    public TimeSpan Duration => End - Start;

    /// <summary>Every frame was digital silence: the microphone sent nothing at all.</summary>
    public bool Silent => Frames > 0 && SilentFrames == Frames;
}

/// <summary>Microphone level for the status bar, about ten times a second.</summary>
public sealed record InputLevel(TimeSpan Time, float RmsDbfs, float NoiseFloorDbfs, bool GateOpen, bool Speech) : SpeechEvent(Time);

/// <summary>The capture device changed state (started, switched device, lost access, ...).</summary>
public sealed record CaptureStatusChanged(TimeSpan Time, CaptureStatus Status) : SpeechEvent(Time);

/// <summary>Audio was lost (the pipeline fell behind or the device glitched).</summary>
public sealed record AudioDropped(TimeSpan Time, int Packets, string Reason) : SpeechEvent(Time);
