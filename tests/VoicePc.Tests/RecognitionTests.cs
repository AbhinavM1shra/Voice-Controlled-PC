using System.Threading.Channels;
using NUnit.Framework;
using VoicePc.Recognition;
using VoicePc.Recognition.Models;
using VoicePc.Recognition.Sherpa;
using VoicePc.Speech;

namespace VoicePc.Tests;

[TestFixture]
public class RecognitionTests
{
    [Test]
    public void TokensBecomeWordsWithTimingsAndConfidence()
    {
        // Parakeet-style output for "Close Word.": a cased first piece, a subword, and punctuation.
        var result = new RecognitionResult("Close Word.",
        [
            new(" C", 0.08f, 0.08f, MathF.Log(0.53f)),
            new("l", 0.16f, 0.08f, MathF.Log(0.98f)),
            new("ose", 0.24f, 0.16f, 0f),
            new(" Wor", 0.40f, 0.16f, MathF.Log(0.94f)),
            new("d", 0.56f, 0.08f, 0f),
            new(".", 0.64f, 0.08f, MathF.Log(0.52f)),
        ], TimeSpan.Zero);

        var words = TranscriptBuilder.Words(result);

        Assert.That(words.Select(w => w.Text), Is.EqualTo(new[] { "Close", "Word." }));
        Assert.That(words[0].Start.TotalSeconds, Is.EqualTo(0.08).Within(1e-4));
        Assert.That(words[0].End.TotalSeconds, Is.EqualTo(0.40).Within(1e-4));
        Assert.That(words[1].End.TotalSeconds, Is.EqualTo(0.64).Within(1e-4));
        // Geometric mean of the word's pieces; punctuation does not count.
        Assert.That(words[0].Confidence!.Value, Is.EqualTo(MathF.Pow(0.53f * 0.98f, 1f / 3f)).Within(1e-4));
        Assert.That(words[1].Confidence!.Value, Is.EqualTo(MathF.Sqrt(0.94f)).Within(1e-4));
        Assert.That(TranscriptBuilder.Confidence(words), Is.EqualTo(words[0].Confidence));
    }

    [Test]
    public void SpaceOnlyPiecesAndMissingTimingsAreHandled()
    {
        // "Click 7." comes out as " C" "lick" " " "7" ".": the bare space is a formatting choice.
        var result = new RecognitionResult("Click 7.",
        [
            new(" C", 0.1f, null, -0.1f), new("lick", 0.2f, null, 0f), new(" ", 0.4f, null, MathF.Log(0.4f)),
            new("7", 0.5f, null, 0f), new(".", 0.6f, null, -1f),
        ], TimeSpan.Zero);
        var words = TranscriptBuilder.Words(result, TimeSpan.FromSeconds(1));
        Assert.That(words.Select(w => w.Text), Is.EqualTo(new[] { "Click", "7." }));
        Assert.That(words[1].Confidence!.Value, Is.EqualTo(1f).Within(1e-6));
        Assert.That(words[0].Start.TotalSeconds, Is.EqualTo(1.1).Within(1e-4)); // shifted by the offset
        Assert.That(words[0].End.TotalSeconds, Is.EqualTo(1.4).Within(1e-4));   // until the next piece starts

        var untimed = TranscriptBuilder.Words(new RecognitionResult("hi there", [new(" hi", float.NaN, null, null), new(" there", float.NaN, null, null)], TimeSpan.Zero));
        Assert.That(untimed.Select(w => w.Text), Is.EqualTo(new[] { "hi", "there" }));
        Assert.That(untimed.All(w => w.Confidence is null), Is.True);
        Assert.That(TranscriptBuilder.Confidence(untimed), Is.Null);
    }

    [Test]
    public void ParsesSherpaOnnxResultJson()
    {
        const string json = """
            {"lang": "", "emotion": "", "event": "", "text": " Go back.", "timestamps": [0.08, 0.24, 0.40],
             "durations": [0.16, 0.08, 0.08], "tokens":[" Go", " back", "<0xE2>"], "ys_log_probs": [-0.1, -0.02, -0.5], "words": []}
            """;
        var result = SherpaOfflineRecognizer.ParseJson(json);
        Assert.That(result.Text, Is.EqualTo("Go back."));
        Assert.That(result.Tokens, Has.Count.EqualTo(3));
        Assert.That(result.Tokens[1].Text, Is.EqualTo(" back"));
        Assert.That(result.Tokens[1].Start, Is.EqualTo(0.24f).Within(1e-6));
        Assert.That(result.Tokens[0].Duration, Is.EqualTo(0.16f));
        Assert.That(result.Tokens[0].LogProb, Is.EqualTo(-0.1f));
        Assert.That(result.Tokens[2].Text, Is.EqualTo("")); // a lone UTF-8 byte cannot be shown
    }

    [Test]
    public void RebuildsTheBpeVocabFromTokensTxt()
    {
        string vocab = BpeVocab.FromTokens(["<unk> 0", "▁t 1", "▁th 2", "ξ 1022", "<blk> 1024"]);
        Assert.That(vocab, Is.EqualTo("<unk>\t0.0\n▁t\t-1.0\n▁th\t-2.0\nξ\t-1022.0\n"));
    }

    [Test]
    public void HotwordsAreCleanedForSherpaOnnx()
    {
        Assert.That(Hotwords.Clean("  Microsoft   Edge "), Is.EqualTo("Microsoft Edge"));
        Assert.That(Hotwords.Clean("Notepad++"), Is.EqualTo("Notepad++"));
        Assert.That(Hotwords.Clean("Save as / Export :2.0"), Is.EqualTo("Save as Export 2.0")); // no separators, no ':' scores
        Assert.That(Hotwords.Clean("Python 3.13 (64-bit)"), Is.EqualTo("Python 3.13 64-bit"));
        Assert.That(Hotwords.ToSherpaString(["Word", "Edge", "Word", "", "  "]), Is.EqualTo("Word/Edge"));
        Assert.That(HotwordLists.WithCapitals(["show desktop", "Edge"]), Is.EqualTo(new[] { "show desktop", "Show desktop", "Edge" }));
    }

    [Test]
    public void QuietSpeechIsRaisedButNeverClipped()
    {
        var quiet = TestAudio.Sine(300, 1, 16000, 0.01); // about -43 dBFS RMS
        var (gain, louder) = GainNormalizer.Normalize(quiet, -43f);
        Assert.That(gain, Is.EqualTo(20f).Within(0.1));
        Assert.That(TestAudio.Rms(louder), Is.EqualTo(0.1 / Math.Sqrt(2)).Within(0.002));

        var (none, same) = GainNormalizer.Normalize(quiet, -18f);
        Assert.That(none, Is.EqualTo(0f));
        Assert.That(same, Is.SameAs(quiet));

        var peaky = TestAudio.Sine(300, 1, 16000, 0.5);
        var (limited, output) = GainNormalizer.Normalize(peaky, -40f);
        Assert.That(output.Max(Math.Abs), Is.LessThanOrEqualTo(0.9001f));
        Assert.That(limited, Is.LessThan(5.2f));
    }

    [Test]
    public void ModelFilesAreCheckedBeforeSherpaOnnxSeesThem()
    {
        string root = Path.Combine(Path.GetTempPath(), $"voicepc-models-{Guid.NewGuid():N}");
        var spec = ModelCatalog.ParakeetTdtV2Int8;
        Directory.CreateDirectory(Path.Combine(root, spec.Folder));
        try
        {
            Assert.That(ModelFiles.Locate(ModelCatalog.FastConformerStreaming80ms, root), Is.Null);
            var files = ModelFiles.Locate(spec, root)!;
            Assert.Throws<FileNotFoundException>(files.EnsurePresent);
            foreach (var f in spec.Files)
            {
                File.WriteAllBytes(files.Path(f.Name), new byte[3]);
            }
            Assert.Throws<InvalidDataException>(files.EnsurePresent); // truncated
            Assert.That(ModelCatalog.Find("parakeet-tdt-0.6b-v2-int8"), Is.SameAs(spec));
            Assert.That(ModelCatalog.Find(spec.Folder), Is.SameAs(spec));
            Assert.That(ModelCatalog.Find("parakeet-unified-en-0.6b-int8"), Is.SameAs(ModelCatalog.ParakeetUnifiedInt8));
            Assert.That((spec.SilenceAfter, spec.HearsYeahInNoise), Is.EqualTo((TimeSpan.Zero, false)), "the v2 decodes as it always did");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // ---- The host, with fake recognisers ----

    private static async Task<List<SpeechEvent>> RunHost(ISegmentRecognizer? final, IStreamingRecognizer? live, IEnumerable<SpeechEvent> input,
        IHotwordSource? hotwords = null, RecognitionOptions? options = null)
    {
        var channel = Channel.CreateUnbounded<SpeechEvent>();
        foreach (var e in input)
        {
            channel.Writer.TryWrite(e);
        }
        channel.Writer.Complete();
        await using var host = new RecognitionHost(channel.Reader, final, live, hotwords, options ?? new RecognitionOptions { PartialInterval = TimeSpan.Zero, UseAudioClock = true });
        host.Start();
        var output = new List<SpeechEvent>();
        await foreach (var e in host.Events.ReadAllAsync())
        {
            output.Add(e);
        }
        await host.Completion;
        return output;
    }

    /// <summary>Layer 2's events for one utterance: started, audio in 0.1 s chunks, ended.</summary>
    private static IEnumerable<SpeechEvent> Utterance(AudioSegment segment, SegmentEndReason end = SegmentEndReason.Pause)
    {
        yield return new UtteranceStarted(segment.StartTime, segment.Id, segment.ActivationId, segment.StartTime, segment.SpeechStart,
            segment.PauseBefore, segment.Trigger, segment.ShiftHeld, segment.Mode, false);
        for (int offset = 0; offset < segment.Samples.Length; offset += 1600)
        {
            var chunk = segment.Samples.AsSpan(offset, Math.Min(1600, segment.Samples.Length - offset)).ToArray();
            yield return new UtteranceAudio(segment.StartTime, segment.Id, segment.StartSample + offset, chunk);
        }
        var final = end == segment.EndReason ? segment : segment with { EndReason = end };
        yield return new UtteranceEnded(final.EmittedAt, final);
    }

    [Test]
    public async Task EachUtteranceGetsOneFinalAfterItEnds()
    {
        var a = TestSpeech.Segment(seconds: 1.0);
        var b = TestSpeech.Segment(seconds: 1.5);
        var cancelled = TestSpeech.Segment(seconds: 0.8);
        var events = await RunHost(new FakeFinal(), new FakeLive(),
            [.. Utterance(a), new InputLevel(TimeSpan.Zero, -30, -60, true, true), .. Utterance(cancelled, SegmentEndReason.Cancelled), .. Utterance(b)]);

        var finals = events.OfType<TranscriptFinal>().ToList();
        Assert.That(finals.Select(f => f.Segment.Id), Is.EqualTo(new[] { a.Id, b.Id }));
        Assert.That(finals[0].Transcript.Text, Is.EqualTo("utterance of 1.00 s"));
        Assert.That(finals[0].Transcript.Words, Has.Count.EqualTo(4));
        Assert.That(finals[0].Transcript.Model, Is.EqualTo("fake-final"));
        foreach (var f in finals)
        {
            int ended = events.FindIndex(e => e is UtteranceEnded u && u.Segment.Id == f.Segment.Id);
            Assert.That(ended, Is.LessThan(events.IndexOf(f)), "final after its UtteranceEnded");
            int lastPartial = events.FindLastIndex(e => e is TranscriptPartial p && p.UtteranceId == f.Segment.Id);
            Assert.That(lastPartial, Is.LessThan(events.IndexOf(f)), "no partial after the final");
        }
        Assert.That(events.OfType<InputLevel>().Count(), Is.EqualTo(1)); // Layer 2 events pass through
        // No assertion that partials exist: here every event is queued at once, so the live worker may
        // rightly skip the audio of utterances that have already ended (see PartialsArriveWhileSpeaking).
    }

    [Test]
    public async Task PartialsArriveWhileSpeaking()
    {
        var a = TestSpeech.Segment(seconds: 1.0);
        var events = Utterance(a).ToList();
        var channel = Channel.CreateUnbounded<SpeechEvent>();
        await using var host = new RecognitionHost(channel.Reader, new FakeFinal(), new FakeLive(), null,
            new RecognitionOptions { PartialInterval = TimeSpan.Zero, UseAudioClock = true });
        host.Start();
        foreach (var e in events.Take(events.Count - 1))
        {
            channel.Writer.TryWrite(e); // started and audio, but not yet ended
        }

        var output = new List<SpeechEvent>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!output.OfType<TranscriptPartial>().Any())
        {
            output.Add(await host.Events.ReadAsync(timeout.Token));
        }
        channel.Writer.TryWrite(events[^1]);
        channel.Writer.Complete();
        await foreach (var e in host.Events.ReadAllAsync())
        {
            output.Add(e);
        }

        var partial = output.OfType<TranscriptPartial>().First();
        Assert.That(partial.UtteranceId, Is.EqualTo(a.Id));
        Assert.That(partial.Text, Does.StartWith("live "));
        Assert.That(output.IndexOf(partial), Is.LessThan(output.FindIndex(e => e is TranscriptFinal)));
        Assert.That(output.OfType<TranscriptFinal>().Single().Transcript.Model, Is.EqualTo("fake-final"));
    }

    [Test]
    public async Task WithoutAFinalRecogniserTheLiveTextIsCommitted()
    {
        var a = TestSpeech.Segment(seconds: 1.0);
        var events = await RunHost(null, new FakeLive(), Utterance(a));
        var final = events.OfType<TranscriptFinal>().Single();
        Assert.That(final.Transcript.Text, Is.EqualTo("live 10 chunks"));
        Assert.That(final.Transcript.Model, Is.EqualTo("fake-live"));
    }

    [Test]
    public async Task HotwordsFollowTheUtterancesMode()
    {
        var fake = new FakeFinal();
        var hotwords = new CompositeHotwordSource(
            new StaticHotwordSource(["Notepad"]),
            new ModeHotwordSource(new Dictionary<RecognitionMode, IReadOnlyList<string>> { [RecognitionMode.Spelling] = ["Alpha"] }));
        var spelling = TestSpeech.Segment(RecognitionMode.Spelling, seconds: 1.1);
        var command = TestSpeech.Segment(RecognitionMode.Command, seconds: 1.2);
        var events = await RunHost(fake, null, [.. Utterance(spelling), .. Utterance(command)], hotwords);
        Assert.That(fake.Calls.Single(c => c.Length == 17600).Hotwords, Is.EqualTo(new[] { "Notepad", "Alpha" }));
        Assert.That(fake.Calls.Single(c => c.Length == 19200).Hotwords, Is.EqualTo(new[] { "Notepad" }));
        Assert.That(events.OfType<TranscriptFinal>().First().Transcript.Hotwords, Is.EqualTo(2));
    }

    [Test]
    public async Task ARecogniserFailureIsReportedAndTheNextUtteranceStillWorks()
    {
        var a = TestSpeech.Segment(seconds: 1.1);
        var b = TestSpeech.Segment(seconds: 1.2);
        var events = await RunHost(new FakeFinal { FailOnLength = 17600 }, null, [.. Utterance(a), .. Utterance(b)]);
        Assert.That(events.OfType<RecognitionError>().Single().UtteranceId, Is.EqualTo(a.Id));
        Assert.That(events.OfType<TranscriptFinal>().Single().Segment.Id, Is.EqualTo(b.Id));
    }

    /// <summary>Feeds one utterance with a pause hint carrying <paramref name="preview"/>, letting the early decode finish before the end arrives.</summary>
    private static async Task<(List<SpeechEvent> Events, FakeFinal Fake)> RunWithPauseHint(AudioSegment segment, AudioSegment preview)
    {
        var fake = new FakeFinal();
        var events = Utterance(segment).ToList();
        var channel = Channel.CreateUnbounded<SpeechEvent>();
        await using var host = new RecognitionHost(channel.Reader, fake, null, null,
            new RecognitionOptions { PartialInterval = TimeSpan.Zero, UseAudioClock = true });
        host.Start();
        foreach (var e in events.Take(events.Count - 1))
        {
            channel.Writer.TryWrite(e);
        }
        channel.Writer.TryWrite(new UtterancePausing(preview.EmittedAt, preview));
        Assert.That(fake.WaitForCall(preview.Samples.Length, TimeSpan.FromSeconds(10)), Is.True, "early decode started");
        channel.Writer.TryWrite(events[^1]);
        channel.Writer.Complete();
        var output = new List<SpeechEvent>();
        await foreach (var e in host.Events.ReadAllAsync())
        {
            output.Add(e);
        }
        return (output, fake);
    }

    [Test]
    public async Task AnEarlyDecodeIsUsedWhenTheUtteranceEndsWithTheSameAudio()
    {
        var a = TestSpeech.Segment(seconds: 1.3);
        var (events, fake) = await RunWithPauseHint(a, a);

        var final = events.OfType<TranscriptFinal>().Single();
        Assert.That(final.Transcript.EarlyDecode, Is.True);
        Assert.That(final.Transcript.Text, Is.EqualTo("utterance of 1.30 s"));
        Assert.That(fake.CallsOf(20800), Is.EqualTo(1), "decoded once, during the pause");
        Assert.That(events.OfType<UtterancePausing>(), Is.Empty, "the hint is not passed on");
    }

    [Test]
    public async Task TheEarlyTextIsToldBeforeTheUtteranceEnds()
    {
        var a = TestSpeech.Segment(seconds: 1.3);
        var heard = new List<(long Id, string Text)>();
        var told = new TaskCompletionSource();
        var channel = Channel.CreateUnbounded<SpeechEvent>();
        await using var host = new RecognitionHost(channel.Reader, new FakeFinal(), null, null,
            new RecognitionOptions { PartialInterval = TimeSpan.Zero, UseAudioClock = true },
            heardEarly: (id, text) =>
            {
                heard.Add((id, text));
                told.TrySetResult();
            });
        host.Start();
        foreach (var e in Utterance(a).ToList()[..^1]) channel.Writer.TryWrite(e);
        channel.Writer.TryWrite(new UtterancePausing(a.EmittedAt, a));
        await told.Task.WaitAsync(TimeSpan.FromSeconds(10)); // the utterance is still open
        channel.Writer.Complete();

        Assert.That(heard, Is.EqualTo(new[] { (a.Id, "utterance of 1.30 s") }));
    }

    [Test]
    public async Task AnEarlyDecodeOfOtherAudioIsThrownAway()
    {
        var a = TestSpeech.Segment(seconds: 1.3);
        var (events, fake) = await RunWithPauseHint(a, a with { Samples = new float[17600] }); // the user spoke on after the hint

        var final = events.OfType<TranscriptFinal>().Single();
        Assert.That(final.Transcript.EarlyDecode, Is.False);
        Assert.That(final.Transcript.Text, Is.EqualTo("utterance of 1.30 s"));
        Assert.That(fake.CallsOf(17600), Is.EqualTo(1));
        Assert.That(fake.CallsOf(20800), Is.EqualTo(1));
    }

    /// <summary>One utterance of 3 s with a piece decoded after 2.1 s (the warm-up decodes 1 and 2 s), before its end arrives.</summary>
    private static async Task<(Transcript Final, FakeFinal Fake)> RunWithPiece(AudioSegment segment, AudioSegment preview, FakeFinal? recogniser = null)
    {
        var fake = recogniser ?? new FakeFinal();
        var events = Utterance(segment).ToList();
        var channel = Channel.CreateUnbounded<SpeechEvent>();
        await using var host = new RecognitionHost(channel.Reader, fake, null, null, new RecognitionOptions { UseAudioClock = true, NormalizeGain = false });
        host.Start();
        channel.Writer.TryWrite(new UtteranceChunk(preview.EmittedAt, preview, 0));
        Assert.That(fake.WaitForCall(preview.Samples.Length, TimeSpan.FromSeconds(10)), Is.True, "the piece is decoded at once");
        foreach (var e in events)
        {
            channel.Writer.TryWrite(e);
        }
        channel.Writer.Complete();
        var output = new List<SpeechEvent>();
        await foreach (var e in host.Events.ReadAllAsync())
        {
            output.Add(e);
        }
        Assert.That(output.OfType<UtteranceChunk>(), Is.Empty, "the piece is not passed on");
        return (output.OfType<TranscriptFinal>().Single().Transcript, fake);
    }

    private static AudioSegment ThreeSeconds() => TestSpeech.Segment(seconds: 3.0, voiced: [(0.3, 1.8), (2.3, 2.8)]);

    private static AudioSegment FirstPiece(AudioSegment s) => s with { Samples = s.Samples[..33600], VoicedSpans = [s.VoicedSpans[0]] };

    [Test]
    public async Task OnlyWhatCameAfterTheDecodedPieceIsDecodedAtTheEnd()
    {
        var a = ThreeSeconds();
        var (final, fake) = await RunWithPiece(a, FirstPiece(a));
        Assert.That(final.Text, Is.EqualTo("utterance of 2.10 s utterance of 0.90 s"));
        Assert.That(fake.CallsOf(48000), Is.Zero);
    }

    [Test]
    public async Task SilenceAfterThePieceIsNotDecoded()
    {
        var a = ThreeSeconds();
        a = a with { VoicedSpans = [a.VoicedSpans[0]] };
        var (final, fake) = await RunWithPiece(a, FirstPiece(a));
        Assert.That(final.Text, Is.EqualTo("utterance of 2.10 s"));
        Assert.That(fake.CallsOf(48000), Is.Zero);
        Assert.That(fake.CallsOf(14400), Is.Zero);
    }

    [Test]
    public async Task AFailedOrDifferentPieceMeansTheWholeUtteranceIsDecoded()
    {
        var a = ThreeSeconds();
        var (failed, _) = await RunWithPiece(a, FirstPiece(a), new FakeFinal { FailOnLength = 33600 });
        Assert.That(failed.Text, Is.EqualTo("utterance of 3.00 s"));

        var other = FirstPiece(a);
        other = other with { Samples = [.. other.Samples.Select(_ => 0.1f)] };
        var (different, _) = await RunWithPiece(a, other);
        Assert.That(different.Text, Is.EqualTo("utterance of 3.00 s"));
    }

    [Test]
    public void JoinedPiecesKeepTheirWordsAndTimes()
    {
        var joined = TranscriptBuilder.Join([
            (0, new RecognitionResult("One two", [new(" One", 0.1f, 0.1f, 0f), new(" two", 0.3f, 0.1f, 0f)], TimeSpan.Zero)),
            (32000, new RecognitionResult("three.", [new("three", 0.2f, 0.1f, 0f), new(".", 0.4f, 0.1f, 0f)], TimeSpan.Zero))]);
        var words = TranscriptBuilder.Words(joined);
        Assert.That(joined.Text, Is.EqualTo("One two three."));
        Assert.That(words.Select(w => w.Text), Is.EqualTo(new[] { "One", "two", "three." }));
        Assert.That(words[2].Start.TotalSeconds, Is.EqualTo(2.2).Within(1e-3));
    }

    [TestCase("while", "water while")]
    [TestCase("While", "water. While")]
    public void AFullStopAtAJoinGoesWhenTheSentenceWentOn(string next, string expected)
    {
        var joined = TranscriptBuilder.Join([
            (0, new RecognitionResult("water.", [new(" water", 0.1f, 0.1f, 0f), new(".", 0.3f, 0.1f, 0f)], TimeSpan.Zero)),
            (16000, new RecognitionResult(next, [new(" " + next, 0.2f, 0.1f, 0f)], TimeSpan.Zero))]);
        Assert.That(joined.Text, Is.EqualTo(expected));
        Assert.That(string.Join(' ', TranscriptBuilder.Words(joined).Select(w => w.Text)), Is.EqualTo(expected));
    }

    [Test]
    public void NeedsAtLeastOneRecogniser()
    {
        Assert.Throws<ArgumentException>(() => _ = new RecognitionHost(Channel.CreateUnbounded<SpeechEvent>().Reader, null, null));
    }

    /// <summary>Returns "utterance of N s"; fails for audio of <see cref="FailOnLength"/> samples. Records every call.</summary>
    private sealed class FakeFinal : ISegmentRecognizer
    {
        public int? FailOnLength { get; init; }

        public List<(int Length, string[]? Hotwords)> Calls { get; } = [];

        public string Name => "fake-final";

        public int CallsOf(int length)
        {
            lock (Calls)
            {
                return Calls.Count(c => c.Length == length);
            }
        }

        /// <summary>Waits until a decode of <paramref name="length"/> samples has returned.</summary>
        public bool WaitForCall(int length, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            lock (Calls)
            {
                while (!Calls.Any(c => c.Length == length))
                {
                    var left = deadline - DateTime.UtcNow;
                    if (left <= TimeSpan.Zero || !Monitor.Wait(Calls, left))
                    {
                        return Calls.Any(c => c.Length == length);
                    }
                }
            }
            // The final worker handles the end only after this decode has returned and been kept.
            return true;
        }

        public bool SupportsHotwords => true;

        public RecognitionResult Recognize(float[] samples, IReadOnlyList<string>? hotwords = null)
        {
            lock (Calls)
            {
                Calls.Add((samples.Length, hotwords?.ToArray()));
                Monitor.PulseAll(Calls);
            }
            if (samples.Length == FailOnLength)
            {
                throw new InvalidOperationException("boom");
            }
            double seconds = samples.Length / 16000.0;
            string text = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"utterance of {seconds:F2} s");
            var tokens = text.Split(' ').Select((w, i) => new RecognizedToken(" " + w, 0.1f * i, 0.1f, -0.05f)).ToList();
            return new RecognitionResult(text, tokens, TimeSpan.FromMilliseconds(5));
        }

        public void Dispose()
        {
        }
    }

    private sealed class FakeLive : IStreamingRecognizer
    {
        public string Name => "fake-live";

        public IStreamingSession StartSession() => new Session();

        public void Dispose()
        {
        }

        private sealed class Session : IStreamingSession
        {
            private int chunks;

            public string Accept(float[] samples)
            {
                chunks++;
                return $"live {chunks} chunks";
            }

            public string Finish() => $"live {chunks} chunks";

            public void Dispose()
            {
            }
        }
    }
}
