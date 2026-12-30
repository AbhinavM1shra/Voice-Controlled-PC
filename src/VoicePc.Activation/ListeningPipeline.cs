using VoicePc.Activation.Endpointing;
using VoicePc.Activation.Vad;
using VoicePc.Audio;
using VoicePc.Speech;

namespace VoicePc.Activation;

/// <summary>
/// Layers 1–2 processing core: capture packets in, utterance events out. Converts packets to 16 kHz
/// frames (Layer 1), applies the gate (talk key, hands-free, half-duplex mute), runs the VAD only
/// while the gate is open, and cuts utterances with the <see cref="Endpointer"/>. Single-threaded and
/// deterministic: the same packets and activation requests always give the same events, which is
/// what the tests and the WAV replay rely on. <see cref="ListeningHost"/> runs it on a thread.
/// </summary>
public sealed class ListeningPipeline : IDisposable
{
    private readonly ListeningOptions options;
    private readonly AudioFrontEnd front;
    private readonly IFrameVad vad;
    private readonly ActivationController activation;
    private readonly Action<SpeechEvent> publish;
    private readonly Endpointer endpointer;
    private readonly List<AudioFrame> frames = [];
    private readonly List<EndpointerEvent> endpointerEvents = [];
    private readonly List<ActivationInput> pendingInputs = [];
    private readonly long lookbackSamples;
    private readonly long trailingPadSamples;
    private readonly long releasePadSamples;
    private readonly long earlyDecodeLeadSamples;

    // Gate inputs as applied on the audio timeline.
    private bool talkKeyHeld;
    private bool shiftAtPress;
    private bool handsFree;
    private bool muted;
    private TimeSpan unmuteAt = TimeSpan.MinValue;
    private TimeSpan? releaseDeadline;
    private RecognitionMode mode = RecognitionMode.Command;

    // Listening session (one talk-key hold or hands-free period).
    private bool sessionOpen;
    private long nextVadFrame;
    private long activationId;
    private long lastSessionEnd;
    private ActivationTrigger sessionTrigger;
    private bool lastFrameSpeech;

    // What the session heard (published as ListeningEnded when it closes).
    private TimeSpan sessionStart;
    private int sessionUtterances;
    private int sessionFrames;
    private int sessionSpeechFrames;
    private int sessionSilentFrames;
    private double sessionSquares;
    private double sessionPeakSquare;

    // Utterances.
    private long nextUtteranceId = 1;
    private OpenUtterance? current;
    private bool pausingPublished; // an UtterancePausing went out for the current stretch of silence
    private bool commandComplete;  // the words before the current stretch of silence are a whole command (ActivationController.CommandComplete)
    private bool commandUnfinished; // they cannot be all of it (ActivationController.CommandUnfinished)
    private TimeSpan? lastSpeechEnd;
    private TimeSpan? firstFrameTime;
    private TimeSpan latestAudioTime;

    // Metering.
    private float noiseFloorDb = float.NaN;
    private TimeSpan nextLevelAt;
    private float levelPeakRms;
    private bool levelSpeech;

    public ListeningPipeline(IFrameVad vad, ActivationController activation, Action<SpeechEvent> publish, ListeningOptions? options = null)
    {
        this.options = options ?? new ListeningOptions();
        this.vad = vad;
        this.activation = activation;
        this.publish = publish;
        front = new AudioFrontEnd(this.options.RingBuffer);
        endpointer = new Endpointer(this.options.Endpointer,
            vad.OnsetLagFrames * SpeechAudio.FrameSize, vad.HangoverFrames * SpeechAudio.FrameSize);
        lookbackSamples = SpeechAudio.TimeToSamples(this.options.TalkKeyLookback);
        trailingPadSamples = SpeechAudio.TimeToSamples(this.options.Endpointer.TrailingPadding);
        releasePadSamples = SpeechAudio.TimeToSamples(this.options.ReleasePad);
        earlyDecodeLeadSamples = SpeechAudio.TimeToSamples(this.options.EarlyDecodeLead);
        mode = activation.Mode;
    }

    /// <summary>Layer 1's RAM ring buffer (for diagnostics).</summary>
    public AudioRingBuffer Ring => front.Ring;

    /// <summary>True while the gate is open and the VAD is running.</summary>
    public bool Listening => sessionOpen;

    /// <summary>Processes one capture packet.</summary>
    public void Process(CapturePacket packet)
    {
        frames.Clear();
        front.Push(packet, frames);
        foreach (var frame in frames)
        {
            OnFrame(frame);
        }
    }

    /// <summary>Closes the session and any open utterance (end of a WAV file, or shutdown).</summary>
    public void Flush(SegmentEndReason reason = SegmentEndReason.Flushed)
    {
        ApplyInputs(TimeSpan.MaxValue);
        if (sessionOpen)
        {
            CloseSession(front.Ring.EndSample, reason);
        }
    }

    public void Dispose() => vad.Dispose();

    private TimeSpan Now => options.UseAudioClock ? latestAudioTime : MonoClock.Now;

    private void OnFrame(AudioFrame frame)
    {
        firstFrameTime ??= frame.Timestamp;
        latestAudioTime = frame.EndTime;

        if (frame.Discontinuity && sessionOpen)
        {
            // The audio before this frame came from another device or an earlier stream: end the
            // utterance there and start a fresh session (no lookback across the gap).
            CloseSession(frame.StartSample, SegmentEndReason.DeviceChanged);
            lastSessionEnd = frame.StartSample;
        }

        ApplyInputs(frame.EndTime);

        bool gateOpen = GateOpenAt(frame.Timestamp);
        if (gateOpen && !sessionOpen)
        {
            OpenSession(Math.Max(frame.StartSample, lastSessionEnd), CurrentTrigger());
        }
        else if (!gateOpen && sessionOpen)
        {
            CloseSession(frame.StartSample, releaseDeadline is not null ? SegmentEndReason.Released : SegmentEndReason.ListeningStopped);
            releaseDeadline = null;
        }

        if (sessionOpen)
        {
            RunVadThrough(frame.Index);
            CheckReleaseTail(frame);
        }

        Meter(frame);
    }

    private bool GateOpenAt(TimeSpan time)
    {
        if (muted || time < unmuteAt)
        {
            return false;
        }
        return talkKeyHeld || handsFree || (releaseDeadline is { } deadline && time < deadline);
    }

    private ActivationTrigger CurrentTrigger() =>
        talkKeyHeld || releaseDeadline is not null ? ActivationTrigger.PushToTalk : ActivationTrigger.HandsFree;

    private void ApplyInputs(TimeSpan upTo)
    {
        activation.Drain(pendingInputs);
        if (pendingInputs.Count == 0)
        {
            return;
        }
        // Requests come from several threads; apply them in time order (stable, so equal times keep
        // their call order), and only once the audio has reached them (key presses usually arrive
        // before the audio of the same moment).
        if (pendingInputs.Count > 1)
        {
            var ordered = pendingInputs.OrderBy(i => i.Time).ToList();
            pendingInputs.Clear();
            pendingInputs.AddRange(ordered);
        }
        int applied = 0;
        while (applied < pendingInputs.Count && pendingInputs[applied].Time < upTo)
        {
            Apply(pendingInputs[applied]);
            applied++;
        }
        pendingInputs.RemoveRange(0, applied);
    }

    private void Apply(ActivationInput input)
    {
        switch (input)
        {
            case TalkKeyDown down when !talkKeyHeld:
                talkKeyHeld = true;
                shiftAtPress = down.Shift;
                releaseDeadline = null;
                if (sessionOpen)
                {
                    sessionTrigger = ActivationTrigger.PushToTalk;
                    if (current is not null)
                    {
                        current.Trigger = ActivationTrigger.PushToTalk; // hands-free, and the key came a word late: still the user's own words
                    }
                }
                else if (!muted && down.Time >= unmuteAt)
                {
                    // Look back before the press so a word begun just before the key is kept.
                    long pressSample = Math.Min(front.Ring.SampleAtTime(down.Time), front.Ring.EndSample);
                    long floor = Math.Max(pressSample - lookbackSamples, Math.Max(front.Ring.OldestSample, lastSessionEnd));
                    if (unmuteAt > TimeSpan.MinValue)
                    {
                        floor = Math.Max(floor, front.Ring.SampleAtTime(unmuteAt));
                    }
                    long floorFrame = (floor + SpeechAudio.FrameSize - 1) / SpeechAudio.FrameSize;
                    OpenSession(floorFrame * SpeechAudio.FrameSize, ActivationTrigger.PushToTalk);
                }
                break;

            case TalkKeyUp up when talkKeyHeld:
                talkKeyHeld = false;
                if (handsFree)
                {
                    sessionTrigger = ActivationTrigger.HandsFree; // later utterances in this session are hands-free again
                }
                else
                {
                    releaseDeadline = up.Time + options.ReleaseTail;
                }
                break;

            case HandsFreeChanged hf when hf.On != handsFree:
                handsFree = hf.On;
                if (hf.On)
                {
                    releaseDeadline = null;
                }
                else if (!talkKeyHeld && sessionOpen)
                {
                    CloseSession(SampleAt(hf.Time), SegmentEndReason.ListeningStopped);
                }
                break;

            case PlaybackChanged p when p.Playing != muted:
                muted = p.Playing;
                if (muted && sessionOpen)
                {
                    CloseSession(SampleAt(p.Time), SegmentEndReason.Muted);
                }
                if (!muted)
                {
                    unmuteAt = p.Time + options.PlaybackGuard;
                }
                break;

            case ModeChanged m:
                mode = m.Mode;
                break;

            case CommandCompleted done:
                commandComplete = current?.Id == done.UtteranceId && endpointer.SilenceSamples > 0;
                return;

            case CommandNotFinished open:
                commandUnfinished = current?.Id == open.UtteranceId && endpointer.SilenceSamples > 0;
                return;

            case CancelRequested c when sessionOpen:
                if (!talkKeyHeld && !handsFree)
                {
                    // Cancelled in the release tail (or by typing during the press): nothing more
                    // from this press, so stop listening now instead of waiting out the tail.
                    CloseSession(SampleAt(c.Time), SegmentEndReason.Cancelled);
                    releaseDeadline = null;
                }
                else
                {
                    CloseUtterance(SampleAt(c.Time), SegmentEndReason.Cancelled);
                    endpointer.BeginSession(front.Ring.EndSample);
                }
                break;

            default:
                return; // no change
        }

        publish(new ActivationChanged(Now, talkKeyHeld, handsFree, muted, mode, sessionOpen));
    }

    private long SampleAt(TimeSpan time) =>
        Math.Clamp(front.Ring.SampleAtTime(time), front.Ring.OldestSample, front.Ring.EndSample);

    private void OpenSession(long floorSample, ActivationTrigger trigger)
    {
        sessionOpen = true;
        activationId++;
        sessionTrigger = trigger;
        vad.Reset();
        endpointer.BeginSession(floorSample);
        nextVadFrame = floorSample / SpeechAudio.FrameSize;
        lastFrameSpeech = false;
        sessionStart = front.Ring.TimeOfSample(floorSample);
        sessionUtterances = 0;
        sessionFrames = 0;
        sessionSpeechFrames = 0;
        sessionSilentFrames = 0;
        sessionSquares = 0;
        sessionPeakSquare = 0;
    }

    private void CloseSession(long atSample, SegmentEndReason reason)
    {
        long end = Math.Min(atSample, front.Ring.EndSample);
        CloseUtterance(end, reason);
        if (sessionOpen)
        {
            TimeSpan endTime = front.Ring.TimeOfSample(end);
            publish(new ListeningEnded(Now, activationId, sessionTrigger, sessionStart, endTime < sessionStart ? sessionStart : endTime,
                reason, sessionUtterances, sessionFrames, sessionSpeechFrames, sessionSilentFrames,
                SpeechAudio.ToDbfs(Math.Sqrt(sessionPeakSquare)),
                sessionFrames > 0 ? SpeechAudio.ToDbfs(Math.Sqrt(sessionSquares / sessionFrames)) : -120f));
        }
        sessionOpen = false;
        lastSessionEnd = end;
        lastFrameSpeech = false;
    }

    private void CloseUtterance(long atSample, SegmentEndReason reason)
    {
        endpointerEvents.Clear();
        endpointer.Close(atSample, reason, endpointerEvents);
        HandleEndpointerEvents();
    }

    /// <summary>Runs the VAD over every frame not yet classified (more than one right after a talk-key press with lookback).</summary>
    private void RunVadThrough(long lastFrame)
    {
        // The key counts as held through the release tail too, where CheckReleaseTail ends the utterance.
        bool held = talkKeyHeld || releaseDeadline is not null;
        long heldPause = SpeechAudio.TimeToSamples(options.Endpointer.PauseFor(mode, talkKeyHeld: true));
        long handsFreePause = SpeechAudio.TimeToSamples(options.Endpointer.PauseFor(mode, handsFree: true));
        long unfinishedPause = mode == RecognitionMode.Command ? SpeechAudio.TimeToSamples(options.Endpointer.UnfinishedCommandPause) : 0;
        // The early decode does not wait for the longer pauses: its text is ready at the release.
        long earlyPause = SpeechAudio.TimeToSamples(options.Endpointer.PauseFor(mode));
        for (long index = Math.Max(nextVadFrame, front.Ring.OldestFrame); index <= lastFrame; index++)
        {
            bool letGo = !held && current?.Trigger == ActivationTrigger.PushToTalk; // with hands-free on: the command is over
            long pause = commandComplete || letGo ? earlyPause : held ? heldPause : handsFreePause;
            if (commandUnfinished && !letGo)
            {
                pause = Math.Max(pause, unfinishedPause);
            }
            ReadOnlySpan<float> samples = front.Ring.Frame(index);
            bool speech = vad.IsSpeech(samples);
            lastFrameSpeech = speech;
            CountFrame(samples, speech);
            endpointerEvents.Clear();
            endpointer.OnFrame(index * SpeechAudio.FrameSize, SpeechAudio.FrameSize, speech, pause, endpointerEvents);
            HandleEndpointerEvents();
            if (endpointer.SilenceSamples == 0)
            {
                commandComplete = commandUnfinished = false; // ended, or the user speaks on: "stop" ... "the music"
            }
            if (current is not null)
            {
                StreamUpTo((index + 1) * SpeechAudio.FrameSize);
                MaybePublishChunk((index + 1) * SpeechAudio.FrameSize, pause);
                MaybePublishPausing((index + 1) * SpeechAudio.FrameSize, pause, earlyPause);
            }
            nextVadFrame = index + 1;
        }
    }

    /// <summary>
    /// Once per stretch of silence inside an open utterance, when the pause is close enough to its end,
    /// publishes what the utterance will be if it ends there (<see cref="UtterancePausing"/>), so Layer 3
    /// can decode it during the rest of the pause.
    /// </summary>
    private void MaybePublishPausing(long now, long pause, long earlyPause)
    {
        long silence = endpointer.SilenceSamples;
        if (silence == 0)
        {
            pausingPublished = false; // speaking again: the next pause gets its own early decode
            return;
        }
        if (!options.EarlyDecode || pausingPublished || current is null || silence >= pause
            || silence < Math.Max(trailingPadSamples, earlyPause - earlyDecodeLeadSamples))
        {
            return;
        }
        if (endpointer.PreviewPauseClose(now) is { } preview)
        {
            pausingPublished = true;
            publish(new UtterancePausing(Now, BuildSegment(preview, Now)));
        }
    }

    /// <summary>At a pause inside a long utterance, hands what is new in it to Layer 3 (<see cref="UtteranceChunk"/>).</summary>
    private void MaybePublishChunk(long now, long pause)
    {
        long silence = endpointer.SilenceSamples;
        if (!options.DecodeWhileSpeaking || current is null || silence < SpeechAudio.TimeToSamples(options.ChunkPause) || silence >= pause
            || endpointer.PreviewPauseClose(now) is not { } preview)
        {
            return;
        }
        int from = current.ChunkedTo;
        if (preview.EndSample - current.StartSample - from < SpeechAudio.TimeToSamples(options.ChunkMin))
        {
            return;
        }
        var segment = BuildSegment(preview, Now);
        current.ChunkedTo = segment.Samples.Length;
        publish(new UtteranceChunk(Now, segment, from));
    }

    private void CountFrame(ReadOnlySpan<float> samples, bool speech)
    {
        double squares = 0;
        foreach (float x in samples)
        {
            squares += x * x;
        }
        double meanSquare = samples.Length == 0 ? 0 : squares / samples.Length;
        sessionFrames++;
        sessionSquares += meanSquare;
        sessionPeakSquare = Math.Max(sessionPeakSquare, meanSquare);
        if (SpeechAudio.ToDbfs(Math.Sqrt(meanSquare)) < ListeningEnded.SilenceDbfs)
        {
            sessionSilentFrames++;
        }
        if (speech)
        {
            sessionSpeechFrames++;
        }
    }

    private void CheckReleaseTail(AudioFrame frame)
    {
        if (releaseDeadline is not { } deadline || talkKeyHeld || handsFree)
        {
            return;
        }
        bool userFinished = endpointer.State switch
        {
            Endpointer.Phase.Idle => true,
            Endpointer.Phase.Speaking => endpointer.SilenceSamples > 0 && endpointer.SilenceSamples >= releasePadSamples,
            _ => false, // a candidate may still become an utterance before the deadline
        };
        if (userFinished || frame.EndTime >= deadline)
        {
            CloseSession(frame.EndSample, SegmentEndReason.Released);
            releaseDeadline = null;
        }
    }

    private void HandleEndpointerEvents()
    {
        foreach (var e in endpointerEvents)
        {
            switch (e)
            {
                case UtteranceOpened opened:
                    StartUtterance(opened);
                    break;
                case UtteranceClosed closed:
                    FinishUtterance(closed);
                    break;
            }
        }
        endpointerEvents.Clear();
    }

    private void StartUtterance(UtteranceOpened opened)
    {
        var ring = front.Ring;
        TimeSpan startTime = ring.TimeOfSample(opened.UtteranceStart);
        TimeSpan speechStart = ring.TimeOfSample(opened.SpeechStart);
        TimeSpan pauseBefore = opened.ContinuesPrevious
            ? TimeSpan.Zero
            : speechStart - (lastSpeechEnd ?? firstFrameTime ?? speechStart);
        sessionUtterances++;
        pausingPublished = false;
        current = new OpenUtterance(nextUtteranceId++, activationId, opened.UtteranceStart, startTime, speechStart, pauseBefore,
            sessionTrigger, sessionTrigger == ActivationTrigger.PushToTalk && shiftAtPress, mode, opened.ContinuesPrevious,
            float.IsNaN(noiseFloorDb) ? -120f : noiseFloorDb);
        publish(new UtteranceStarted(Now, current.Id, current.ActivationId, startTime, speechStart, pauseBefore,
            current.Trigger, current.ShiftHeld, current.Mode, current.ContinuesPrevious));
    }

    /// <summary>Appends audio up to <paramref name="endSample"/> to the open utterance and streams it.</summary>
    private void StreamUpTo(long endSample)
    {
        if (current is null || endSample <= current.CoveredEnd)
        {
            return;
        }
        var ring = front.Ring;
        long start = Math.Max(current.CoveredEnd, ring.OldestSample);
        int count = (int)(Math.Min(endSample, ring.EndSample) - start);
        if (count <= 0)
        {
            return;
        }
        float[] chunk = ring.Read(start, count);
        current.Audio.AddRange(chunk);
        current.CoveredEnd = start + count;
        publish(new UtteranceAudio(Now, current.Id, start, chunk));
    }

    private void FinishUtterance(UtteranceClosed closed)
    {
        if (current is null)
        {
            return;
        }
        StreamUpTo(closed.EndSample);
        var segment = BuildSegment(closed, Now);
        lastSpeechEnd = segment.SpeechEnd;
        current = null;
        pausingPublished = false;
        publish(new UtteranceEnded(segment.EmittedAt, segment));
    }

    /// <summary>The segment for the open utterance cut as <paramref name="closed"/> says (its audio must already be streamed).</summary>
    private AudioSegment BuildSegment(UtteranceClosed closed, TimeSpan emittedAt)
    {
        var current = this.current!;
        var ring = front.Ring;
        int length = (int)Math.Clamp(closed.EndSample - current.StartSample, 0, current.Audio.Count);
        float[] samples = current.Audio.GetRange(0, length).ToArray();

        var spans = new List<SampleSpan>(closed.VoicedRuns.Count);
        double voicedSquares = 0;
        long voicedCount = 0;
        foreach (var (start, end) in closed.VoicedRuns)
        {
            int s = (int)Math.Clamp(start - current.StartSample, 0, length);
            int e = (int)Math.Clamp(end - current.StartSample, 0, length);
            if (e > s)
            {
                spans.Add(new SampleSpan(s, e - s));
                for (int i = s; i < e; i++)
                {
                    voicedSquares += samples[i] * samples[i];
                }
                voicedCount += e - s;
            }
        }
        float peak = 0;
        foreach (float x in samples)
        {
            peak = Math.Max(peak, Math.Abs(x));
        }

        TimeSpan speechEnd = ring.TimeOfSample(closed.SpeechEnd);
        var segment = new AudioSegment
        {
            Id = current.Id,
            ActivationId = current.ActivationId,
            Samples = samples,
            StartSample = current.StartSample,
            StartTime = current.StartTime,
            SpeechStart = current.SpeechStart,
            SpeechEnd = speechEnd < current.SpeechStart ? current.SpeechStart : speechEnd,
            PauseBefore = current.PauseBefore,
            PauseAfter = SpeechAudio.SamplesToTime(closed.SilenceAfter),
            Trigger = current.Trigger,
            ShiftHeld = current.ShiftHeld,
            Mode = current.Mode,
            EndReason = closed.Reason,
            ContinuesPrevious = current.ContinuesPrevious,
            VoicedSpans = spans,
            SpeechLevelDbfs = voicedCount > 0 ? SpeechAudio.ToDbfs(Math.Sqrt(voicedSquares / voicedCount)) : -120f,
            PeakDbfs = SpeechAudio.ToDbfs(peak),
            NoiseFloorDbfs = current.NoiseFloorDbfs,
            EmittedAt = emittedAt,
        };
        return segment;
    }

    private void Meter(AudioFrame frame)
    {
        // Noise floor by minimum tracking: falls quickly to quiet frames, rises about 1 dB/s.
        float db = frame.RmsDbfs;
        noiseFloorDb = float.IsNaN(noiseFloorDb) ? db
            : db < noiseFloorDb ? noiseFloorDb + (db - noiseFloorDb) * 0.3f
            : noiseFloorDb + 0.03f;

        levelPeakRms = Math.Max(levelPeakRms, frame.Rms);
        levelSpeech |= sessionOpen && lastFrameSpeech;
        if (frame.EndTime >= nextLevelAt)
        {
            publish(new InputLevel(Now, SpeechAudio.ToDbfs(levelPeakRms), noiseFloorDb, sessionOpen, levelSpeech));
            levelPeakRms = 0;
            levelSpeech = false;
            nextLevelAt = frame.EndTime + options.LevelInterval;
        }
    }

    private sealed class OpenUtterance(long id, long activationId, long startSample, TimeSpan startTime, TimeSpan speechStart,
        TimeSpan pauseBefore, ActivationTrigger trigger, bool shiftHeld, RecognitionMode mode, bool continuesPrevious, float noiseFloorDbfs)
    {
        public long Id { get; } = id;
        public long ActivationId { get; } = activationId;
        public long StartSample { get; } = startSample;
        public TimeSpan StartTime { get; } = startTime;
        public TimeSpan SpeechStart { get; } = speechStart;
        public TimeSpan PauseBefore { get; } = pauseBefore;
        public ActivationTrigger Trigger { get; set; } = trigger;
        public bool ShiftHeld { get; } = shiftHeld;
        public RecognitionMode Mode { get; } = mode;
        public bool ContinuesPrevious { get; } = continuesPrevious;
        public float NoiseFloorDbfs { get; } = noiseFloorDbfs;
        public List<float> Audio { get; } = new(SpeechAudio.SampleRate * 4);
        public long CoveredEnd { get; set; } = startSample;
        public int ChunkedTo { get; set; }
    }
}
