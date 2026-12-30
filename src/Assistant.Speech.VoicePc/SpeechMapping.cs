using Assistant.Contracts;
using VoicePc;
using VoicePc.Activation.Endpointing;
using VoicePc.Speech;
using ContractActivation = Assistant.Contracts.Activation;

namespace Assistant.Speech.VoicePc;

/// <summary>The shared app clock (<see cref="IClock"/>, ms since start) against the partner's MonoClock (QPC time as a TimeSpan).</summary>
public sealed class AppClock
{
    private readonly TimeSpan _zero;

    /// <summary>Pins app time 0 on the MonoClock timeline now, from the clock's current reading.</summary>
    public AppClock(IClock clock) => _zero = MonoClock.Now - TimeSpan.FromMilliseconds(clock.NowMs);

    /// <param name="monoAtZero">The MonoClock time of app time 0 (for tests).</param>
    public AppClock(TimeSpan monoAtZero) => _zero = monoAtZero;

    /// <summary>A MonoClock time as app milliseconds (never below 0).</summary>
    public long Ms(TimeSpan mono) => Math.Max(0, (long)Math.Round((mono - _zero).TotalMilliseconds));

    /// <summary>App milliseconds as a MonoClock time (for events sent back to the partner's bar, Block 11).</summary>
    public TimeSpan Mono(long ms) => _zero + TimeSpan.FromMilliseconds(ms);
}

/// <summary>
/// Block 4 -> Part 2: the partner's <see cref="TranscriptFinal"/> as a contract message.
/// </summary>
public static class SpeechMapping
{
    /// <summary>
    /// speech.final, or speech.no_speech when the transcript has no letters or digits. The
    /// utterance starts at the segment's first sample (<see cref="AudioSegment.StartTime"/>, pre-roll
    /// included): word times are the partner's offsets from it, so StartTime + offset is each word's
    /// absolute time. Part 2 rebuilds the start as t_ms - latency_ms - audio_ms, so audio_ms runs to
    /// the end of speech and latency_ms from there to the text being ready (t_ms).
    /// </summary>
    public static IContractMessage FromFinal(TranscriptFinal final, AppClock clock)
    {
        var segment = final.Segment;
        var transcript = final.Transcript;
        var tMs = clock.Ms(final.Time);
        var utteranceId = checked((int)segment.Id);
        var activation = ActivationOf(segment.Trigger);
        var endReason = EndReasonOf(segment.EndReason);
        if (transcript.IsEmpty)
        {
            return new SpeechNoSpeech
            {
                TMs = tMs,
                UtteranceId = utteranceId,
                AudioMs = Ms(segment.Duration),
                Activation = activation,
                EndReason = endReason,
            };
        }

        var startMs = Math.Min(clock.Ms(segment.StartTime), tMs);
        var audioMs = (int)Math.Clamp(clock.Ms(segment.SpeechEnd) - startMs, 0, tMs - startMs);
        var words = transcript.Words
            .Where(w => w.Text.Trim().Length > 0)
            .Select(w => new WordInfo(w.Text.Trim(), Ms(w.Start), Ms(w.End), Conf(w.Confidence)))
            .ToList();
        return SplitWords.Join(new SpeechResult
        {
            TMs = tMs,
            UtteranceId = utteranceId,
            Text = transcript.Text,
            Confidence = Conf(transcript.Confidence) ?? words.Select(w => w.Conf).Min() ?? 1.0,
            Words = words,
            Activation = activation,
            EndReason = endReason,
            Profile = Profile.Default,
            AudioMs = audioMs,
            LatencyMs = (int)(tMs - startMs - audioMs),
            Model = transcript.Model,
        });
    }

    /// <summary>Block 3's decode time, hotword count and the Shift flag for one final.</summary>
    public static DecodeInfo DecodeOf(TranscriptFinal final) => new(checked((int)final.Segment.Id),
        Ms(final.Transcript.DecodeTime), final.Transcript.Hotwords, final.Segment.ShiftHeld, final.Transcript.Ignored,
        Level(final.Segment.SpeechLevelDbfs), Level(final.Segment.NoiseFloorDbfs));

    /// <summary>A level to one decimal; null for the −120 dBFS that stands for "not measured".</summary>
    private static float? Level(float dbfs) => float.IsNaN(dbfs) || dbfs <= -119f ? null : MathF.Round(dbfs, 1);

    /// <summary>How long the decoded audio was, how much of it was not speech, and the limits it was cut by.</summary>
    /// <param name="carried">What <see cref="LengthCut"/> moved, if it is on.</param>
    public static SegmentAudio AudioOf(AudioSegment segment, EndpointerOptions limits, CarriedAudio carried = default) => new(checked((int)segment.Id),
        Ms(segment.Duration), Ms(limits.MaxSegment), Ms(limits.SoftSplitAfter),
        Ms(segment.SpeechStart - segment.StartTime), Ms(segment.EndTime - segment.SpeechEnd), carried.InMs, carried.OutMs);

    public static ContractActivation ActivationOf(ActivationTrigger trigger) => trigger switch
    {
        ActivationTrigger.HandsFree => ContractActivation.HandsFree,
        ActivationTrigger.WakeWord => ContractActivation.WakeWord,
        _ => ContractActivation.PushToTalk,
    };

    /// <summary>
    /// Pause -> silence; the length limits -> max_length; the talk key let go or hands-free turned
    /// off -> key_released; cancelled -> cancelled (Block 3 sends no final for these). Muted,
    /// device changed and flushed have no contract value: silence, the nearest.
    /// </summary>
    public static EndReason EndReasonOf(SegmentEndReason reason) => reason switch
    {
        SegmentEndReason.MaxLengthAtPause or SegmentEndReason.MaxLengthHardCut => EndReason.MaxLength,
        SegmentEndReason.Released or SegmentEndReason.ListeningStopped => EndReason.KeyReleased,
        SegmentEndReason.Cancelled => EndReason.Cancelled,
        _ => EndReason.Silence,
    };

    /// <summary>Part 2's listening mode as the partner's recognition mode (picks the end-of-speech pause).</summary>
    public static RecognitionMode RecognitionModeOf(Mode mode) => mode switch
    {
        Mode.Dictation => RecognitionMode.Dictation,
        Mode.Spelling => RecognitionMode.Spelling,
        Mode.Sleep => RecognitionMode.Sleep,
        _ => RecognitionMode.Command,
    };

    private static int Ms(TimeSpan span) => (int)Math.Max(0, Math.Round(span.TotalMilliseconds));

    private static double? Conf(float? value) => value is { } v ? Math.Round(Math.Clamp((double)v, 0, 1), 3) : null;
}
