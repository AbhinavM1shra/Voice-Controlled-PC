using VoicePc.Speech;

namespace VoicePc.Activation.Endpointing;

/// <summary>Something the endpointer decided while processing a frame.</summary>
public abstract record EndpointerEvent;

/// <summary>Speech was confirmed; the utterance's audio starts at <see cref="UtteranceStart"/> (pre-roll included).</summary>
public sealed record UtteranceOpened(long UtteranceStart, long SpeechStart, bool ContinuesPrevious) : EndpointerEvent;

/// <summary>The utterance is complete: its audio is [<see cref="UtteranceStart"/>, <see cref="EndSample"/>).</summary>
public sealed record UtteranceClosed(
    long UtteranceStart,
    long EndSample,
    long SpeechStart,
    long SpeechEnd,
    long SilenceAfter,
    SegmentEndReason Reason,
    IReadOnlyList<(long Start, long End)> VoicedRuns,
    bool ContinuesPrevious) : EndpointerEvent;

/// <summary>
/// Turns a stream of per-frame speech/non-speech decisions into utterances, in absolute sample
/// numbers. Pure logic (no audio, no clock), so every rule is unit-tested.
/// </summary>
/// <remarks>
/// <para>An utterance opens once <see cref="EndpointerOptions.MinSpeech"/> of speech has accumulated
/// (gaps up to <see cref="EndpointerOptions.MaxGapBeforeConfirm"/> allowed), so blips never reach
/// Layer 3. It closes when the silence reaches the current mode's pause, at a shorter pause once it is
/// long, or at the hard length limit.</para>
/// <para>The VAD's reporting lags are corrected here: Silero through sherpa-onnx reports onset one
/// frame late (it needs two windows above threshold) and keeps reporting speech for one frame after
/// it ends.</para>
/// </remarks>
public sealed class Endpointer
{
    public enum Phase
    {
        /// <summary>No speech yet in this session (or since the last utterance).</summary>
        Idle,

        /// <summary>Speech seen but not yet long enough to open an utterance.</summary>
        Candidate,

        /// <summary>An utterance is open.</summary>
        Speaking,
    }

    private readonly long onsetLag;
    private readonly long hangover;
    private readonly long minSpeech;
    private readonly long maxGap;
    private readonly long leadingPad;
    private readonly long trailingPad;
    private readonly long maxSegment;
    private readonly long softSplitAfter;
    private readonly long softSplitPause;

    private readonly List<(long Start, long End)> runs = [];
    private long sessionFloor;
    private long previousUtteranceEnd = long.MinValue;
    private long candidateStart;
    private long candidateVoiced;
    private long gap;              // non-speech samples since the last frame reported as speech
    private long rawLastVoicedEnd; // end of the last frame reported as speech
    private long runStart;
    private bool runOpen;
    private long utteranceStart;
    private long speechStart;
    private bool continuesPrevious;

    public Endpointer(EndpointerOptions options, int onsetLagSamples, int hangoverSamples)
    {
        onsetLag = onsetLagSamples;
        hangover = hangoverSamples;
        minSpeech = Samples(options.MinSpeech);
        maxGap = Samples(options.MaxGapBeforeConfirm);
        leadingPad = Samples(options.LeadingPadding);
        trailingPad = Samples(options.TrailingPadding);
        maxSegment = Samples(options.MaxSegment);
        softSplitAfter = Samples(options.SoftSplitAfter);
        softSplitPause = Samples(options.SoftSplitPause);
    }

    public Phase State { get; private set; } = Phase.Idle;

    /// <summary>Silence since speech last ended, corrected for the VAD hangover; 0 while speech continues.</summary>
    public long SilenceSamples => State == Phase.Idle || gap == 0 ? 0 : gap + hangover;

    /// <summary>First sample of the open utterance's audio (valid while <see cref="State"/> is <see cref="Phase.Speaking"/>).</summary>
    public long UtteranceStart => utteranceStart;

    /// <summary>Starts a listening session: nothing before <paramref name="floorSample"/> may become part of an utterance.</summary>
    public void BeginSession(long floorSample)
    {
        Reset();
        sessionFloor = floorSample;
    }

    /// <summary>Processes one classified frame.</summary>
    /// <param name="pauseSamples">The pause that ends an utterance in the current mode.</param>
    public void OnFrame(long frameStart, int frameLength, bool isSpeech, long pauseSamples, List<EndpointerEvent> output)
    {
        long frameEnd = frameStart + frameLength;
        switch (State)
        {
            case Phase.Idle:
                if (isSpeech)
                {
                    StartCandidate(frameStart, frameEnd);
                    if (candidateVoiced >= minSpeech)
                    {
                        Open(output);
                    }
                }
                break;

            case Phase.Candidate:
                if (isSpeech)
                {
                    long before = runOpen ? 0 : StartRun(frameStart);
                    candidateVoiced += frameLength + before;
                    gap = 0;
                    rawLastVoicedEnd = frameEnd;
                    if (candidateVoiced >= minSpeech)
                    {
                        Open(output);
                    }
                }
                else
                {
                    EndRunIfOpen();
                    gap += frameLength;
                    if (gap + hangover > maxGap)
                    {
                        Reset(); // a blip: drop it
                    }
                }
                break;

            case Phase.Speaking:
                if (isSpeech)
                {
                    if (!runOpen)
                    {
                        StartRun(frameStart);
                    }
                    gap = 0;
                    rawLastVoicedEnd = frameEnd;
                }
                else
                {
                    EndRunIfOpen();
                    gap += frameLength;
                    long silence = gap + hangover;
                    if (silence >= pauseSamples)
                    {
                        CloseAfterSilence(frameEnd, SegmentEndReason.Pause, trailingPad, output);
                        break;
                    }
                    if (frameEnd - utteranceStart >= softSplitAfter && silence >= softSplitPause)
                    {
                        CloseAfterSilence(frameEnd, SegmentEndReason.MaxLengthAtPause, Math.Min(trailingPad, silence / 2), output);
                        break;
                    }
                }

                if (frameEnd - utteranceStart >= maxSegment)
                {
                    long speechEnd = isSpeech ? frameEnd : CorrectedSpeechEnd();
                    Emit(frameEnd, speechEnd, frameEnd, SegmentEndReason.MaxLengthHardCut, output);
                    if (isSpeech)
                    {
                        OpenContinuation(frameEnd, output);
                    }
                }
                break;
        }
    }

    /// <summary>
    /// Ends the session at <paramref name="atSample"/> (talk key released, listening stopped, muted,
    /// device changed, cancelled or flushed). An open utterance is emitted; a candidate is dropped.
    /// </summary>
    public void Close(long atSample, SegmentEndReason reason, List<EndpointerEvent> output)
    {
        if (State == Phase.Speaking)
        {
            atSample = Math.Max(atSample, speechStart + 1);
            long speechEnd = Math.Min(gap > 0 ? CorrectedSpeechEnd() : rawLastVoicedEnd, atSample);
            long end = Math.Max(Math.Min(speechEnd + trailingPad, atSample), speechEnd);
            Emit(end, speechEnd, atSample, reason, output);
        }
        else
        {
            Reset();
        }
    }

    /// <summary>
    /// What <see cref="OnFrame"/> would emit if the open utterance ended on its pause right now, without
    /// changing any state; null unless an utterance is open and the silence already covers the trailing
    /// padding. From that point the audio of a pause-ended utterance cannot change unless speech
    /// resumes, which is what lets Layer 3 decode it before the pause is over.
    /// </summary>
    /// <param name="now">End of the last processed frame.</param>
    public UtteranceClosed? PreviewPauseClose(long now)
    {
        if (State != Phase.Speaking || runOpen || gap == 0 || SilenceSamples < trailingPad)
        {
            return null;
        }
        long speechEnd = CorrectedSpeechEnd();
        long end = Math.Max(Math.Min(speechEnd + trailingPad, now), utteranceStart + 1);
        var voiced = new List<(long Start, long End)>(runs.Count);
        foreach (var (start, stop) in runs)
        {
            long s = Math.Max(start, utteranceStart);
            long e = Math.Min(stop, end);
            if (e > s)
            {
                voiced.Add((s, e));
            }
        }
        return new UtteranceClosed(utteranceStart, end, speechStart, Math.Min(speechEnd, end),
            Math.Max(0, now - speechEnd), SegmentEndReason.Pause, voiced, continuesPrevious);
    }

    private void StartCandidate(long frameStart, long frameEnd)
    {
        runs.Clear();
        State = Phase.Candidate;
        long floor = Math.Max(sessionFloor, previousUtteranceEnd);
        candidateStart = Math.Max(frameStart - onsetLag, floor);
        candidateVoiced = frameEnd - candidateStart;
        gap = 0;
        rawLastVoicedEnd = frameEnd;
        runStart = candidateStart;
        runOpen = true;
    }

    /// <summary>Opens a voiced run inside a candidate or utterance; returns the onset-lag samples added before the frame.</summary>
    private long StartRun(long frameStart)
    {
        long previousEnd = runs.Count > 0 ? runs[^1].End : long.MinValue;
        runStart = Math.Max(frameStart - onsetLag, Math.Max(previousEnd, sessionFloor));
        runOpen = true;
        return frameStart - runStart;
    }

    private void EndRunIfOpen()
    {
        if (runOpen)
        {
            runs.Add((runStart, Math.Max(runStart, rawLastVoicedEnd - hangover)));
            runOpen = false;
        }
    }

    private long CorrectedSpeechEnd() => Math.Max(speechStart, rawLastVoicedEnd - hangover);

    private void Open(List<EndpointerEvent> output)
    {
        long floor = Math.Max(sessionFloor, previousUtteranceEnd);
        speechStart = Math.Max(candidateStart, floor);
        utteranceStart = Math.Max(speechStart - leadingPad, floor);
        continuesPrevious = false;
        State = Phase.Speaking;
        output.Add(new UtteranceOpened(utteranceStart, speechStart, false));
    }

    private void OpenContinuation(long at, List<EndpointerEvent> output)
    {
        runs.Clear();
        utteranceStart = at;
        speechStart = at;
        continuesPrevious = true;
        runStart = at;
        runOpen = true;
        gap = 0;
        rawLastVoicedEnd = at;
        State = Phase.Speaking;
        output.Add(new UtteranceOpened(at, at, true));
    }

    private void CloseAfterSilence(long now, SegmentEndReason reason, long pad, List<EndpointerEvent> output)
    {
        long speechEnd = CorrectedSpeechEnd();
        Emit(Math.Min(speechEnd + pad, now), speechEnd, now, reason, output);
    }

    private void Emit(long end, long speechEnd, long now, SegmentEndReason reason, List<EndpointerEvent> output)
    {
        end = Math.Max(end, utteranceStart + 1);
        if (runOpen)
        {
            runs.Add((runStart, Math.Min(Math.Max(runStart, speechEnd), end)));
            runOpen = false;
        }
        var voiced = new List<(long Start, long End)>(runs.Count);
        foreach (var (start, stop) in runs)
        {
            long s = Math.Max(start, utteranceStart);
            long e = Math.Min(stop, end);
            if (e > s)
            {
                voiced.Add((s, e));
            }
        }
        output.Add(new UtteranceClosed(utteranceStart, end, speechStart, Math.Min(speechEnd, end),
            Math.Max(0, now - speechEnd), reason, voiced, continuesPrevious));
        previousUtteranceEnd = end;
        Reset();
    }

    private void Reset()
    {
        State = Phase.Idle;
        runs.Clear();
        runOpen = false;
        gap = 0;
        candidateVoiced = 0;
    }

    private static long Samples(TimeSpan t) => (long)Math.Round(t.TotalSeconds * Audio.SpeechAudio.SampleRate);
}
