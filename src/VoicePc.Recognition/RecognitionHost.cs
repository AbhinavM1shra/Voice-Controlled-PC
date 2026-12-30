using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using VoicePc.Speech;
using VoicePc.Tracing;

namespace VoicePc.Recognition;

/// <summary>
/// Layer 3: reads Layer 2's events, shows live text while the user speaks and commits one final
/// transcript per utterance (architecture doc, Layer 3 "Streaming loop" and "Commit on endpoint").
/// </summary>
/// <remarks>
/// <para>Process model as in the doc ("Speech worker: Moonshine and sherpa-onnx decoding"): a pump
/// forwards every Layer 2 event unchanged, so consumers read one ordered stream; a live worker feeds
/// the streaming recogniser and publishes <see cref="TranscriptPartial"/>; a final worker decodes each
/// finished segment and publishes <see cref="TranscriptFinal"/>. Two workers, so a final never waits
/// behind caption decoding.</para>
/// <para>Ordering guarantees: a final follows its <see cref="UtteranceEnded"/>, finals come in
/// utterance order, and no partial of an utterance follows its final. Cancelled utterances get no
/// final. If the live worker falls behind, audio of utterances that have already ended is skipped
/// (the final pass covers them).</para>
/// <para>Early decode: when Layer 2 reports that an utterance has gone quiet
/// (<see cref="UtterancePausing"/>), the final worker decodes that audio straight away. If the utterance
/// then ends with exactly the same audio, gain and hotwords, its final reuses that result instead of
/// decoding again, so the decode overlaps the end-of-speech pause. Otherwise the early result is
/// dropped. <see cref="UtterancePausing"/> itself is not passed on.</para>
/// <para>Decode while speaking (20 Dec 2026, off by default): pieces of a long utterance
/// (<see cref="UtteranceChunk"/>) are decoded at its pauses, and the early and final decodes then only
/// decode what came after them. Other audio or hotwords at the end, or a failed piece: the whole
/// utterance is decoded as before.</para>
/// </remarks>
public sealed class RecognitionHost : IAsyncDisposable
{
    private readonly ChannelReader<SpeechEvent> input;
    private readonly ISegmentRecognizer? final;
    private readonly IStreamingRecognizer? live;
    private readonly IHotwordSource? hotwords;
    private readonly RecognitionOptions options;
    private readonly VoiceGate? gate;
    private readonly Action<long, string>? heardEarly;
    private readonly JsonlTrace? trace;
    private readonly Channel<SpeechEvent> output = Channel.CreateUnbounded<SpeechEvent>(
        new UnboundedChannelOptions { SingleReader = false, SingleWriter = false });
    private readonly BlockingCollection<LiveWork> liveQueue = new(new ConcurrentQueue<LiveWork>());
    private readonly BlockingCollection<FinalWork> finalQueue = new(new ConcurrentQueue<FinalWork>());
    private readonly ConcurrentDictionary<long, LiveResult> liveResults = new();
    private readonly object publishGate = new();
    private readonly HashSet<long> finalized = [];
    private readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long endedUpTo;
    private EarlyResult? early; // final worker only
    private readonly List<ChunkResult> chunks = []; // final worker only: one utterance's, in order, with no gaps
    private Task? pump;
    private Thread? liveThread;
    private Thread? finalThread;
    private int workersLeft;

    /// <param name="input">Layer 2's events (<c>ListeningHost.Events</c>).</param>
    /// <param name="final">The final-pass recogniser (Parakeet TDT), or null to commit the live text.</param>
    /// <param name="live">The streaming recogniser for captions, or null for no partials.</param>
    /// <param name="hotwords">Phrases to bias the final pass towards, read once per utterance.</param>
    /// <param name="gate">
    /// Drops hands-free utterances that are most likely someone else's voice (see <see cref="VoiceGate"/>);
    /// they still get a final, with empty text and <see cref="Transcript.Ignored"/> set. Null: no gate.
    /// </param>
    /// <param name="heardEarly">
    /// Told the text of each early decode with its utterance's id, on the final worker's thread: the user has
    /// paused and may still go on. Keep it short.
    /// </param>
    public RecognitionHost(ChannelReader<SpeechEvent> input, ISegmentRecognizer? final, IStreamingRecognizer? live,
        IHotwordSource? hotwords = null, RecognitionOptions? options = null, JsonlTrace? trace = null, VoiceGate? gate = null,
        Action<long, string>? heardEarly = null)
    {
        if (final is null && live is null)
        {
            throw new ArgumentException("Layer 3 needs a final recogniser, a live one, or both.");
        }
        this.input = input;
        this.final = final;
        this.live = live;
        this.hotwords = hotwords;
        this.options = options ?? new RecognitionOptions();
        this.gate = gate;
        this.heardEarly = heardEarly;
        this.trace = trace;
    }

    /// <summary>Layer 2's events followed through, plus partials and finals. Read it continuously.</summary>
    public ChannelReader<SpeechEvent> Events => output.Reader;

    /// <summary>Completes when the input is complete and every queued utterance has been decoded.</summary>
    public Task Completion => completion.Task;

    /// <summary>Name of the final recogniser, or of the live one when it also commits.</summary>
    public string FinalModel => final?.Name ?? live!.Name;

    public void Start()
    {
        if (pump is not null)
        {
            throw new InvalidOperationException("Already started.");
        }
        workersLeft = 1 + (live is not null ? 1 : 0);
        finalThread = new Thread(FinalLoop) { IsBackground = true, Name = "VoicePc recognition (final)" };
        finalThread.Start();
        if (live is not null)
        {
            liveThread = new Thread(LiveLoop) { IsBackground = true, Name = "VoicePc recognition (live)" };
            liveThread.Start();
        }
        pump = Task.Run(PumpAsync);
    }

    public async ValueTask DisposeAsync()
    {
        if (pump is null)
        {
            output.Writer.TryComplete();
            completion.TrySetResult();
        }
        else
        {
            await completion.Task.ConfigureAwait(false);
        }
        liveQueue.Dispose();
        finalQueue.Dispose();
    }

    private async Task PumpAsync()
    {
        try
        {
            await foreach (var e in input.ReadAllAsync().ConfigureAwait(false))
            {
                if (e is UtterancePausing pausing)
                {
                    // Layer 2's hint for this layer only: decode early, pass nothing on.
                    if (final is not null)
                    {
                        finalQueue.Add(new FinalWork(pausing.Preview, Early: true));
                    }
                    continue;
                }
                if (e is UtteranceChunk chunk)
                {
                    if (final is not null)
                    {
                        finalQueue.Add(new FinalWork(chunk.Preview, Early: true, ChunkStart: chunk.Start));
                    }
                    continue;
                }
                output.Writer.TryWrite(e);
                switch (e)
                {
                    case UtteranceStarted s when live is not null:
                        liveQueue.Add(new LiveWork(s.UtteranceId, LiveWorkKind.Start, null, s.StartTime));
                        break;
                    case UtteranceAudio a when live is not null:
                        liveQueue.Add(new LiveWork(a.UtteranceId, LiveWorkKind.Audio, a.Samples, TimeSpan.Zero));
                        break;
                    case UtteranceEnded ended:
                        bool cancelled = ended.Segment.EndReason == SegmentEndReason.Cancelled;
                        if (!cancelled)
                        {
                            liveResults.GetOrAdd(ended.Segment.Id, _ => new LiveResult());
                        }
                        // Only once a final recogniser exists may the live worker skip this utterance's backlog.
                        if (final is not null || cancelled)
                        {
                            Volatile.Write(ref endedUpTo, Math.Max(Volatile.Read(ref endedUpTo), ended.Segment.Id));
                        }
                        if (live is not null)
                        {
                            liveQueue.Add(new LiveWork(ended.Segment.Id, cancelled ? LiveWorkKind.Cancel : LiveWorkKind.End, null, TimeSpan.Zero));
                        }
                        if (!cancelled)
                        {
                            finalQueue.Add(new FinalWork(ended.Segment, Early: false));
                        }
                        break;
                }
            }
        }
        finally
        {
            liveQueue.CompleteAdding();
            finalQueue.CompleteAdding();
        }
    }

    /// <summary>
    /// One throw-away decode per recogniser before the first utterance: ONNX Runtime allocates and
    /// plans on the first run (here the first command took 594 ms against a 218 ms median).
    /// </summary>
    private static void WarmUp(Action decode)
    {
        try
        {
            decode();
        }
        catch
        {
            // A real decode will report the problem.
        }
    }

    private static float[] WarmUpAudio()
    {
        var x = new float[16000];
        var random = new Random(1);
        for (int i = 0; i < x.Length; i++)
        {
            x[i] = (float)((random.NextDouble() - 0.5) * 0.002);
        }
        return x;
    }

    private void LiveLoop()
    {
        WarmUp(() =>
        {
            using var s = live!.StartSession();
            s.Accept(WarmUpAudio());
            s.Finish();
        });
        IStreamingSession? session = null;
        long sessionId = -1;
        TimeSpan sessionStart = TimeSpan.Zero;
        long samplesSeen = 0;
        string lastText = "";
        string lastPublished = "";
        TimeSpan? lastPublishAt = null;
        try
        {
            foreach (var work in liveQueue.GetConsumingEnumerable())
            {
                try
                {
                    switch (work.Kind)
                    {
                        case LiveWorkKind.Start:
                            session?.Dispose();
                            session = live!.StartSession();
                            sessionId = work.UtteranceId;
                            sessionStart = work.StartTime;
                            samplesSeen = 0;
                            lastText = lastPublished = "";
                            lastPublishAt = null;
                            break;

                        case LiveWorkKind.Audio when session is not null && work.UtteranceId == sessionId:
                            samplesSeen += work.Samples!.Length;
                            if (work.UtteranceId <= Volatile.Read(ref endedUpTo))
                            {
                                break; // behind: the final pass already has this utterance
                            }
                            lastText = session.Accept(work.Samples);
                            var audioCovered = TimeSpan.FromSeconds(samplesSeen / 16000.0);
                            TimeSpan now = options.UseAudioClock ? sessionStart + audioCovered : MonoClock.Now;
                            if (lastText != lastPublished && lastText.Length > 0
                                && (lastPublishAt is not { } previous || now - previous >= options.PartialInterval))
                            {
                                PublishPartial(new TranscriptPartial(now, sessionId, lastText, audioCovered));
                                lastPublished = lastText;
                                lastPublishAt = now;
                            }
                            break;

                        case LiveWorkKind.End when session is not null && work.UtteranceId == sessionId:
                            var result = liveResults.GetOrAdd(sessionId, _ => new LiveResult());
                            if (final is null)
                            {
                                lastText = session.Finish();
                            }
                            result.Complete(lastText);
                            session.Dispose();
                            session = null;
                            break;

                        case LiveWorkKind.End:
                            // The session never started (Start skipped or failed): nothing to add.
                            liveResults.GetOrAdd(work.UtteranceId, _ => new LiveResult()).Complete("");
                            break;

                        case LiveWorkKind.Cancel when session is not null && work.UtteranceId == sessionId:
                            session.Dispose();
                            session = null;
                            break;
                    }
                }
                catch (Exception ex)
                {
                    liveResults.GetOrAdd(work.UtteranceId, _ => new LiveResult()).Complete("");
                    Publish(new RecognitionError(MonoClock.Now, work.UtteranceId, $"Live recognition failed: {ex.Message}"));
                    session?.Dispose();
                    session = null;
                }
            }
        }
        finally
        {
            session?.Dispose();
            foreach (var r in liveResults.Values)
            {
                r.Complete(r.TextOrEmpty);
            }
            WorkerDone();
        }
    }

    private void FinalLoop()
    {
        if (final is not null)
        {
            // With the hotwords too: the first biased decode also builds the hotword graph.
            IReadOnlyList<string>? hot = final.SupportsHotwords ? hotwords?.For(RecognitionMode.Command) : null;
            WarmUp(() => final.Recognize(WarmUpAudio(), hot));
            WarmUp(() => final.Recognize([.. WarmUpAudio(), .. WarmUpAudio()], hot));
        }
        try
        {
            foreach (var (segment, isEarly, chunkStart) in finalQueue.GetConsumingEnumerable())
            {
                if (chunkStart is int from)
                {
                    DecodeChunk(segment, from);
                    continue;
                }
                if (isEarly)
                {
                    DecodeEarly(segment);
                    continue;
                }
                try
                {
                    var transcript = final is not null ? Decode(segment) : FromLive(segment);
                    TimeSpan time = options.UseAudioClock ? segment.EmittedAt + transcript.DecodeTime : MonoClock.Now;
                    PublishFinal(new TranscriptFinal(time, segment, transcript));
                }
                catch (Exception ex)
                {
                    PublishFinal(null, segment.Id);
                    Publish(new RecognitionError(MonoClock.Now, segment.Id, $"Recognition failed: {ex.Message}"));
                }
                finally
                {
                    liveResults.TryRemove(segment.Id, out _);
                }
            }
        }
        finally
        {
            WorkerDone();
        }
    }

    private Transcript Decode(AudioSegment segment)
    {
        var watch = Stopwatch.StartNew();
        string? liveText = liveResults.TryGetValue(segment.Id, out var lr) ? lr.TextOrNull : null;
        if (gate?.BeforeDecode(segment) is { Passed: false } early)
        {
            // Someone else's voice by its level: not worth a decode.
            return new Transcript
            {
                Text = "",
                Model = final!.Name,
                DecodeTime = watch.Elapsed,
                LiveText = liveText,
                Ignored = early.Describe(segment.SpeechLevelDbfs),
            };
        }
        float gainDb = 0;
        float[] audio = segment.Samples;
        (gainDb, audio) = Louder(segment, audio);
        IReadOnlyList<string>? hot = final!.SupportsHotwords ? hotwords?.For(segment.Mode) : null;
        var reused = TakeEarly(segment, gainDb, hot);
        var result = reused ?? AfterChunks(segment, hot) ?? final.Recognize(audio, hot);
        var words = TranscriptBuilder.Words(result);
        var transcript = new Transcript
        {
            Text = result.Text,
            Words = words,
            Confidence = TranscriptBuilder.Confidence(words),
            Model = final.Name,
            DecodeTime = watch.Elapsed,
            LiveText = liveText,
            Hotwords = hot is null ? 0 : Math.Min(hot.Count, Sherpa.Hotwords.MaxPhrases),
            GainDb = gainDb,
            EarlyDecode = reused is not null,
        };
        if (gate?.AfterDecode(segment, transcript) is { Passed: false } late)
        {
            return transcript with
            {
                Text = "",
                Words = [],
                Confidence = null,
                Ignored = late.Describe(segment.SpeechLevelDbfs),
                IgnoredText = transcript.Text,
                DecodeTime = watch.Elapsed,
            };
        }
        return transcript;
    }

    /// <summary>
    /// Decodes a pausing utterance ahead of its end, with the gain and hotwords its final would use
    /// now, and keeps the result for <see cref="TakeEarly"/>. Skipped when the utterance has already
    /// ended (its final is queued right behind) or when the voice gate would drop it unheard.
    /// </summary>
    private void DecodeEarly(AudioSegment preview)
    {
        if (preview.Id <= Volatile.Read(ref endedUpTo) || gate?.BeforeDecode(preview) is { Passed: false })
        {
            return;
        }
        try
        {
            float gainDb = 0;
            float[] audio = preview.Samples;
            (gainDb, audio) = Louder(preview, audio);
            IReadOnlyList<string>? hot = final!.SupportsHotwords ? hotwords?.For(preview.Mode) : null;
            early = new EarlyResult(preview.Id, preview.Samples, gainDb, hot?.ToArray(), AfterChunks(preview, hot) ?? final.Recognize(audio, hot));
            heardEarly?.Invoke(preview.Id, early.Result.Text);
        }
        catch
        {
            early = null; // the real decode will run and report any failure
        }
    }

    /// <summary>Some of <paramref name="segment"/>'s audio, raised by the segment's speech level.</summary>
    private (float GainDb, float[] Audio) Louder(AudioSegment segment, float[] audio)
    {
        if (!options.NormalizeGain)
        {
            return (0, audio);
        }
        float maxGain = gate?.MaxGainDb(segment, GainNormalizer.DefaultMaxGainDb) ?? GainNormalizer.DefaultMaxGainDb;
        return GainNormalizer.Normalize(audio, segment.SpeechLevelDbfs, options.GainTargetDbfs, maxGain);
    }

    /// <summary>Decodes one piece of an utterance that goes on (<see cref="UtteranceChunk"/>).</summary>
    private void DecodeChunk(AudioSegment preview, int start)
    {
        if (chunks.Count > 0 && chunks[0].Id != preview.Id)
        {
            chunks.Clear();
        }
        // A piece before this one is missing (it failed), or the utterance is over: decoded whole.
        if (start != (chunks.Count == 0 ? 0 : chunks[^1].End) || preview.Id <= Volatile.Read(ref endedUpTo)
            || gate?.BeforeDecode(preview) is { Passed: false })
        {
            return;
        }
        try
        {
            IReadOnlyList<string>? hot = final!.SupportsHotwords ? hotwords?.For(preview.Mode) : null;
            float[] samples = preview.Samples[start..];
            var result = final.Recognize(Louder(preview, samples).Audio, hot);
            if (result.Text.Trim().Length > 0)
            {
                chunks.Add(new ChunkResult(preview.Id, start, samples, hot?.ToArray(), result));
            }
        }
        catch
        {
            // Not kept: the real decode will run and report any failure.
        }
    }

    /// <summary>
    /// The pieces already decoded plus a decode of the rest, or null when they cannot stand for the
    /// start of <paramref name="segment"/>: none, other audio, or other hotwords by now.
    /// </summary>
    private RecognitionResult? AfterChunks(AudioSegment segment, IReadOnlyList<string>? hot)
    {
        if (chunks.Count == 0 || chunks[0].Id != segment.Id || chunks[^1].End > segment.Samples.Length
            || chunks.Any(c => !(hot is null ? c.Hotwords is null : c.Hotwords is not null && hot.SequenceEqual(c.Hotwords))
                || !segment.Samples.AsSpan(c.Start, c.Samples.Length).SequenceEqual(c.Samples)))
        {
            return null;
        }
        int rest = chunks[^1].End;
        var parts = chunks.Select(c => (c.Start, c.Result)).ToList();
        if (segment.VoicedSpans.Any(v => v.Start + v.Length > rest))
        {
            var last = final!.Recognize(Louder(segment, segment.Samples[rest..]).Audio, hot);
            if (last.Text.Trim().Length == 0)
            {
                return null; // speech, yet no words: with all of it the recogniser may hear them
            }
            parts.Add((rest, last));
        }
        return TranscriptBuilder.Join(parts);
    }

    /// <summary>The early result for <paramref name="segment"/> if it was decoded from the same audio, gain and hotwords; consumed either way.</summary>
    private RecognitionResult? TakeEarly(AudioSegment segment, float gainDb, IReadOnlyList<string>? hot)
    {
        var e = early;
        if (e is null || e.Id != segment.Id)
        {
            return null;
        }
        early = null;
        bool same = gainDb == e.GainDb
            && segment.Samples.AsSpan().SequenceEqual(e.Samples)
            && (hot is null ? e.Hotwords is null : e.Hotwords is not null && hot.SequenceEqual(e.Hotwords));
        return same ? e.Result : null;
    }

    private Transcript FromLive(AudioSegment segment)
    {
        var watch = Stopwatch.StartNew();
        var result = liveResults.GetOrAdd(segment.Id, _ => new LiveResult());
        string text = result.Wait(options.LiveFinalTimeout) ?? "";
        return new Transcript { Text = text, Model = live!.Name, DecodeTime = watch.Elapsed, LiveText = text };
    }

    private void PublishPartial(TranscriptPartial partial)
    {
        lock (publishGate)
        {
            if (finalized.Contains(partial.UtteranceId))
            {
                return;
            }
            Publish(partial);
        }
    }

    private void PublishFinal(TranscriptFinal? finalEvent, long? failedId = null)
    {
        lock (publishGate)
        {
            long id = finalEvent?.Segment.Id ?? failedId!.Value;
            finalized.Add(id);
            finalized.RemoveWhere(x => x < id - 50); // keep the set small; ids only grow
            if (finalEvent is not null)
            {
                Publish(finalEvent);
            }
        }
    }

    private void Publish(SpeechEvent e)
    {
        output.Writer.TryWrite(e);
        trace?.Write(e);
    }

    private void WorkerDone()
    {
        if (Interlocked.Decrement(ref workersLeft) == 0)
        {
            output.Writer.TryComplete();
            completion.TrySetResult();
        }
    }

    private enum LiveWorkKind
    {
        Start,
        Audio,
        End,
        Cancel,
    }

    private readonly record struct FinalWork(AudioSegment Segment, bool Early, int? ChunkStart = null);

    private sealed record ChunkResult(long Id, int Start, float[] Samples, string[]? Hotwords, RecognitionResult Result)
    {
        public int End => Start + Samples.Length;
    }

    private sealed record EarlyResult(long Id, float[] Samples, float GainDb, string[]? Hotwords, RecognitionResult Result);

    private readonly record struct LiveWork(long UtteranceId, LiveWorkKind Kind, float[]? Samples, TimeSpan StartTime);

    /// <summary>The live recogniser's text for one utterance, handed to the final worker.</summary>
    private sealed class LiveResult
    {
        private readonly TaskCompletionSource<string> done = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string? TextOrNull => done.Task.IsCompletedSuccessfully ? done.Task.Result : null;

        public string TextOrEmpty => TextOrNull ?? "";

        public void Complete(string text) => done.TrySetResult(text);

        public string? Wait(TimeSpan timeout) => done.Task.Wait(timeout) ? done.Task.Result : null;
    }
}
