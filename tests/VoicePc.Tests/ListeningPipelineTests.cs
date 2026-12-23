using NUnit.Framework;
using VoicePc.Activation;
using VoicePc.Activation.Vad;
using VoicePc.Audio;
using VoicePc.Speech;

namespace VoicePc.Tests;

/// <summary>
/// Layer 1+2 pipeline behaviour with a deterministic energy "VAD" (a tone is speech, silence is not),
/// so gate, lookback, release tail, mute, device changes and timings can be checked exactly.
/// </summary>
[TestFixture]
public class ListeningPipelineTests
{
    private static readonly TimeSpan T0 = TimeSpan.FromSeconds(1000);
    private const double FrameMs = 32.0;

    private sealed class Harness
    {
        public Harness(ListeningOptions? options = null)
        {
            Activation = new ActivationController();
            Pipeline = new ListeningPipeline(new EnergyVad(), Activation, Events.Add, (options ?? new ListeningOptions()) with { UseAudioClock = true });
        }

        public ActivationController Activation { get; }
        public ListeningPipeline Pipeline { get; }
        public List<SpeechEvent> Events { get; } = [];
        public List<AudioSegment> Segments => Events.OfType<UtteranceEnded>().Select(e => e.Segment).ToList();

        /// <summary>Feeds 16 kHz audio in 10 ms packets starting at T0 + <paramref name="at"/> seconds.</summary>
        public void Feed(float[] audio, double at = 0, bool discontinuity = false)
        {
            var packets = TestAudio.Packets(audio, SpeechAudio.SampleRate, T0 + TimeSpan.FromSeconds(at), 160);
            for (int i = 0; i < packets.Count; i++)
            {
                var p = packets[i];
                if (i == 0 && discontinuity)
                {
                    p = new CapturePacket { Samples = p.Samples, SampleRate = p.SampleRate, Timestamp = p.Timestamp, Discontinuity = true };
                }
                Pipeline.Process(p);
            }
        }

        public static TimeSpan At(double seconds) => T0 + TimeSpan.FromSeconds(seconds);
    }

    private static float[] Tone(double seconds) => TestAudio.Sine(440, seconds, SpeechAudio.SampleRate, 0.3);

    private static float[] Quiet(double seconds) => TestAudio.Silence(seconds);

    private static double Sec(TimeSpan t) => (t - T0).TotalSeconds;

    [Test]
    public void HandsFreeCutsUtterancesAtPauses()
    {
        var h = new Harness();
        h.Activation.SetHandsFree(true, Harness.At(0));

        h.Feed(TestAudio.Concat(Quiet(1.0), Tone(0.5), Quiet(1.0), Tone(0.4), Quiet(1.0)));

        var segs = h.Segments;
        Assert.That(segs, Has.Count.EqualTo(2));
        Assert.That(Sec(segs[0].SpeechStart), Is.EqualTo(1.0).Within(FrameMs / 1000));
        Assert.That(Sec(segs[0].SpeechEnd), Is.EqualTo(1.5).Within(FrameMs / 1000));
        Assert.That(Sec(segs[0].StartTime), Is.EqualTo(0.7).Within(FrameMs / 1000)); // 300 ms pre-roll
        Assert.That(segs[0].Duration.TotalSeconds, Is.EqualTo(0.3 + 0.5 + 0.15).Within(2 * FrameMs / 1000));
        Assert.That(segs[0].PauseBefore.TotalSeconds, Is.EqualTo(1.0).Within(FrameMs / 1000));
        Assert.That(segs[0].PauseAfter.TotalMilliseconds, Is.InRange(300, 300 + FrameMs));
        Assert.That(segs[0].Trigger, Is.EqualTo(ActivationTrigger.HandsFree));
        Assert.That(segs[0].EndReason, Is.EqualTo(SegmentEndReason.Pause));
        Assert.That(segs[1].PauseBefore.TotalSeconds, Is.EqualTo(1.0).Within(FrameMs / 1000));
        Assert.That((segs[0].EmittedAt - segs[0].SpeechEnd).TotalMilliseconds, Is.InRange(300, 300 + FrameMs));
        Assert.That(segs[0].SpeechLevelDbfs, Is.EqualTo(20 * Math.Log10(0.3 / Math.Sqrt(2))).Within(1.0));
    }

    [Test]
    public void StreamedAudioMatchesTheFinalSegment()
    {
        var h = new Harness();
        h.Activation.SetHandsFree(true, Harness.At(0));

        h.Feed(TestAudio.Concat(Quiet(1.0), Tone(0.6), Quiet(1.0)));

        var started = h.Events.OfType<UtteranceStarted>().Single();
        var chunks = h.Events.OfType<UtteranceAudio>().Where(a => a.UtteranceId == started.UtteranceId).ToList();
        var segment = h.Segments.Single();
        int ended = h.Events.FindIndex(e => e is UtteranceEnded);
        Assert.That(h.Events.FindIndex(e => e is UtteranceStarted), Is.LessThan(h.Events.FindIndex(e => e is UtteranceAudio)));
        Assert.That(h.Events.FindLastIndex(e => e is UtteranceAudio), Is.LessThan(ended));
        Assert.That(chunks[0].StartSample, Is.EqualTo(segment.StartSample));
        for (int i = 1; i < chunks.Count; i++)
        {
            Assert.That(chunks[i].StartSample, Is.EqualTo(chunks[i - 1].StartSample + chunks[i - 1].Samples.Length), "chunks are contiguous");
        }
        float[] streamed = chunks.SelectMany(c => c.Samples).ToArray();
        Assert.That(streamed.Length, Is.GreaterThanOrEqualTo(segment.Samples.Length));
        Assert.That(streamed.Take(segment.Samples.Length).ToArray(), Is.EqualTo(segment.Samples));
    }

    [Test]
    public void ThePauseHintCarriesTheAudioTheUtteranceEndsWith()
    {
        var h = new Harness();
        h.Activation.SetHandsFree(true, Harness.At(0));

        h.Feed(TestAudio.Concat(Quiet(1.0), Tone(0.5), Quiet(1.0)));

        var pausing = h.Events.OfType<UtterancePausing>().Single();
        var segment = h.Segments.Single();
        Assert.That(h.Events.IndexOf(pausing), Is.LessThan(h.Events.FindIndex(e => e is UtteranceEnded)));
        Assert.That(pausing.Preview.Id, Is.EqualTo(segment.Id));
        Assert.That(pausing.Preview.Samples, Is.EqualTo(segment.Samples));
        Assert.That(pausing.Preview.VoicedSpans, Is.EqualTo(segment.VoicedSpans));
        Assert.That(pausing.Preview.SpeechLevelDbfs, Is.EqualTo(segment.SpeechLevelDbfs));
        // Sent once the 150 ms trailing padding is heard, so about 150 ms before the 300 ms pause ends.
        Assert.That((pausing.Time - segment.SpeechEnd).TotalMilliseconds, Is.InRange(150, 150 + FrameMs));
        Assert.That((segment.EmittedAt - pausing.Time).TotalMilliseconds, Is.InRange(150 - FrameMs, 150 + FrameMs));
    }

    [Test]
    public void SpeakingAgainAfterThePauseHintGetsANewHintAtTheNextPause()
    {
        // Dictation (800 ms pause): a 600 ms breath passes the hint point (500 ms) but does not end the utterance.
        var h = new Harness();
        h.Activation.SetMode(RecognitionMode.Dictation, Harness.At(0));
        h.Activation.SetHandsFree(true, Harness.At(0));

        h.Feed(TestAudio.Concat(Quiet(1.0), Tone(0.4), Quiet(0.6), Tone(0.4), Quiet(1.5)));

        var hints = h.Events.OfType<UtterancePausing>().ToList();
        var segment = h.Segments.Single();
        Assert.That(hints, Has.Count.EqualTo(2));
        Assert.That(hints[0].Preview.Samples.Length, Is.LessThan(segment.Samples.Length)); // stale: the user went on
        Assert.That(hints[1].Preview.Samples, Is.EqualTo(segment.Samples));
    }

    [Test]
    public void ShortBreathsInDictationGetNoPauseHint()
    {
        var h = new Harness();
        h.Activation.SetMode(RecognitionMode.Dictation, Harness.At(0));
        h.Activation.SetHandsFree(true, Harness.At(0));

        h.Feed(TestAudio.Concat(Quiet(1.0), Tone(0.4), Quiet(0.3), Tone(0.4), Quiet(1.5)));

        Assert.That(h.Events.OfType<UtterancePausing>().Count(), Is.EqualTo(1)); // only the final pause
    }

    [Test]
    public void ALongUtteranceIsHandedOverInPiecesAtItsPauses()
    {
        var audio = TestAudio.Concat(Quiet(1.0), Tone(3), Quiet(0.5), Tone(3), Quiet(0.5), Tone(2), Quiet(0.5), Tone(4), Quiet(0.5), Tone(1), Quiet(1.5));
        List<SpeechEvent> Hear(bool on)
        {
            var h = new Harness(new ListeningOptions { DecodeWhileSpeaking = on });
            h.Activation.SetMode(RecognitionMode.Dictation, Harness.At(0));
            h.Activation.SetHandsFree(true, Harness.At(0));
            h.Feed(audio);
            return h.Events;
        }

        var events = Hear(true);
        var pieces = events.OfType<UtteranceChunk>().ToList();
        var segment = events.OfType<UtteranceEnded>().Single().Segment;
        Assert.That(pieces, Has.Count.EqualTo(2)); // after 6.5 s and 13.5 s: the other pauses come too soon after one
        Assert.That(pieces[0].Start, Is.EqualTo(0));
        Assert.That(pieces[1].Start, Is.EqualTo(pieces[0].Preview.Samples.Length));
        foreach (var p in pieces)
        {
            Assert.That(segment.Samples.Take(p.Preview.Samples.Length).ToArray(), Is.EqualTo(p.Preview.Samples));
        }
        Assert.That(Hear(false).OfType<UtteranceChunk>(), Is.Empty);
    }

    [Test]
    public void ThePauseHintCanBeTurnedOff()
    {
        var h = new Harness(new ListeningOptions { EarlyDecode = false });
        h.Activation.SetHandsFree(true, Harness.At(0));

        h.Feed(TestAudio.Concat(Quiet(1.0), Tone(0.5), Quiet(1.0)));

        Assert.That(h.Events.OfType<UtterancePausing>(), Is.Empty);
        Assert.That(h.Segments, Has.Count.EqualTo(1));
    }

    [Test]
    public void NothingIsHeardWhileTheGateIsClosed()
    {
        var h = new Harness();

        h.Feed(TestAudio.Concat(Quiet(0.5), Tone(1.0), Quiet(1.0)));

        Assert.That(h.Events.OfType<UtteranceStarted>(), Is.Empty);
        Assert.That(h.Events.OfType<InputLevel>().Any(), Is.True);
        Assert.That(h.Pipeline.Listening, Is.False);
    }

    [Test]
    public void TalkKeyLookbackKeepsAWordStartedBeforeThePress()
    {
        var h = new Harness();
        h.Activation.TalkKeyDown(Harness.At(1.2), shift: false); // 200 ms after the word began
        h.Activation.TalkKeyUp(Harness.At(2.5));

        h.Feed(TestAudio.Concat(Quiet(1.0), Tone(0.6), Quiet(2.0)));

        var seg = h.Segments.Single();
        Assert.That(Sec(seg.SpeechStart), Is.EqualTo(1.0).Within(FrameMs / 1000));
        Assert.That(Sec(seg.StartTime), Is.GreaterThanOrEqualTo(0.7 - FrameMs / 1000)); // never before press − 500 ms
        Assert.That(seg.Trigger, Is.EqualTo(ActivationTrigger.PushToTalk));
        Assert.That(seg.EndReason, Is.EqualTo(SegmentEndReason.Pause));
    }

    [Test]
    public void ReleasingWhileSpeakingKeepsTheTailThenEnds()
    {
        var h = new Harness();
        h.Activation.TalkKeyDown(Harness.At(0.9), shift: false);
        h.Activation.TalkKeyUp(Harness.At(2.0));

        h.Feed(TestAudio.Concat(Quiet(1.0), Tone(2.0), Quiet(1.0)));

        var seg = h.Segments.Single();
        Assert.That(seg.EndReason, Is.EqualTo(SegmentEndReason.Released));
        Assert.That(Sec(seg.EndTime), Is.EqualTo(2.3).Within(FrameMs / 1000)); // release + 300 ms tail
        Assert.That(seg.PauseAfter, Is.EqualTo(TimeSpan.Zero));
        Assert.That(h.Pipeline.Listening, Is.False);
    }

    [Test]
    public void ReleasingAfterTheUserStoppedEndsWithoutWaitingForThePause()
    {
        var h = new Harness();
        h.Activation.TalkKeyDown(Harness.At(0.9), shift: false);
        h.Activation.TalkKeyUp(Harness.At(1.3));

        h.Feed(TestAudio.Concat(Quiet(1.0), Tone(0.25), Quiet(1.0)));

        var seg = h.Segments.Single();
        Assert.That(seg.EndReason, Is.EqualTo(SegmentEndReason.Released));
        // Closed once 100 ms of silence (ReleasePad) followed the word, well before the 300 ms command pause.
        Assert.That((seg.EmittedAt - seg.SpeechEnd).TotalMilliseconds, Is.InRange(100, 100 + 1.5 * FrameMs));
    }

    [Test]
    public void TheReleasePadIsASetting()
    {
        var h = new Harness(new ListeningOptions { ReleasePad = TimeSpan.FromMilliseconds(150) });
        h.Activation.TalkKeyDown(Harness.At(0.9), shift: false);
        h.Activation.TalkKeyUp(Harness.At(1.3));

        h.Feed(TestAudio.Concat(Quiet(1.0), Tone(0.25), Quiet(1.0)));

        var seg = h.Segments.Single();
        Assert.That((seg.EmittedAt - seg.SpeechEnd).TotalMilliseconds, Is.InRange(150, 150 + 2 * FrameMs));
    }

    [Test]
    public void SilenceBeforeTheReleaseCountsSoListeningEndsAtTheRelease()
    {
        var h = new Harness();
        h.Activation.TalkKeyDown(Harness.At(0.9), shift: false);
        h.Activation.TalkKeyUp(Harness.At(1.75)); // the word ended 250 ms earlier

        h.Feed(TestAudio.Concat(Quiet(1.0), Tone(0.5), Quiet(1.0)));

        var ended = h.Events.OfType<ListeningEnded>().Single();
        Assert.That((ended.End - Harness.At(1.75)).TotalMilliseconds, Is.InRange(0, 2 * FrameMs));
    }

    [Test]
    public void AShortGapInsideAWordAtTheReleaseIsNotTheEnd()
    {
        var h = new Harness();
        h.Activation.TalkKeyDown(Harness.At(0.9), shift: false);
        h.Activation.TalkKeyUp(Harness.At(1.52));

        h.Feed(TestAudio.Concat(Quiet(1.0), Tone(0.5), Quiet(0.06), Tone(0.15), Quiet(1.0)));

        var seg = h.Segments.Single();
        Assert.That(Sec(seg.SpeechEnd), Is.EqualTo(1.71).Within(2 * FrameMs / 1000)); // "ap-ple" is kept whole
    }

    [Test]
    public void ShiftWithTheTalkKeyIsCarriedToTheSegment()
    {
        var h = new Harness();
        h.Activation.TalkKeyDown(Harness.At(0.5), shift: true);
        h.Activation.TalkKeyUp(Harness.At(2.5));

        h.Feed(TestAudio.Concat(Quiet(1.0), Tone(0.5), Quiet(2.0)));

        Assert.That(h.Segments.Single().ShiftHeld, Is.True);
    }

    [Test]
    public void PlaybackMutesListeningAndClosesTheUtterance()
    {
        var h = new Harness();
        h.Activation.SetHandsFree(true, Harness.At(0));
        h.Activation.BeginPlayback(Harness.At(1.5));
        h.Activation.EndPlayback(Harness.At(2.5));

        h.Feed(TestAudio.Concat(Quiet(1.0), Tone(1.0), Quiet(1.0), Tone(0.5), Quiet(1.0)));

        var segs = h.Segments;
        Assert.That(segs, Has.Count.EqualTo(2));
        Assert.That(segs[0].EndReason, Is.EqualTo(SegmentEndReason.Muted));
        Assert.That(Sec(segs[0].EndTime), Is.EqualTo(1.5).Within(FrameMs / 1000));
        Assert.That(Sec(segs[1].SpeechStart), Is.EqualTo(3.0).Within(FrameMs / 1000));
    }

    [Test]
    public void ADeviceChangeEndsTheUtterance()
    {
        var h = new Harness();
        h.Activation.SetHandsFree(true, Harness.At(0));

        h.Feed(TestAudio.Concat(Quiet(1.0), Tone(0.5)));
        h.Feed(TestAudio.Concat(Tone(0.5), Quiet(1.0)), at: 1.5, discontinuity: true);

        var segs = h.Segments;
        Assert.That(segs[0].EndReason, Is.EqualTo(SegmentEndReason.DeviceChanged));
        Assert.That(Sec(segs[0].EndTime), Is.EqualTo(1.5).Within(FrameMs / 1000));
        Assert.That(segs, Has.Count.EqualTo(2));
    }

    [Test]
    public void CancelledUtterancesAreMarked()
    {
        var h = new Harness();
        h.Activation.SetHandsFree(true, Harness.At(0));
        h.Activation.CancelUtterance(Harness.At(1.5));

        h.Feed(TestAudio.Concat(Quiet(1.0), Tone(1.0), Quiet(1.0)));

        Assert.That(h.Segments[0].EndReason, Is.EqualTo(SegmentEndReason.Cancelled));
    }

    [Test]
    public void TypingDuringAPressCancelsItAndStopsListeningAtOnce()
    {
        // What the talk-key hook sends when a letter goes down while the talk key is held.
        var h = new Harness();
        h.Activation.TalkKeyDown(Harness.At(0.9), shift: false);
        h.Activation.TalkKeyUp(Harness.At(1.5));
        h.Activation.CancelUtterance(Harness.At(1.5));

        h.Feed(TestAudio.Concat(Quiet(1.0), Tone(2.0), Quiet(1.0)));

        var seg = h.Segments.Single(); // no release tail: nothing more, though the speech went on
        Assert.That(seg.EndReason, Is.EqualTo(SegmentEndReason.Cancelled));
        Assert.That(Sec(seg.EndTime), Is.EqualTo(1.5).Within(FrameMs / 1000));
        Assert.That(h.Pipeline.Listening, Is.False);
    }

    [Test]
    public void DictationModeWaitsLongerThanCommandMode()
    {
        float[] twoWords = TestAudio.Concat(Quiet(1.0), Tone(0.4), Quiet(0.5), Tone(0.4), Quiet(1.5));

        var command = new Harness();
        command.Activation.SetHandsFree(true, Harness.At(0));
        command.Feed(twoWords);

        var dictation = new Harness();
        dictation.Activation.SetMode(RecognitionMode.Dictation, Harness.At(0));
        dictation.Activation.SetHandsFree(true, Harness.At(0));
        dictation.Feed(twoWords);

        Assert.That(command.Segments, Has.Count.EqualTo(2));
        Assert.That(dictation.Segments, Has.Count.EqualTo(1));
        Assert.That(dictation.Segments[0].Mode, Is.EqualTo(RecognitionMode.Dictation));
        Assert.That(dictation.Segments[0].VoicedSpans, Has.Count.EqualTo(2));
        Assert.That((dictation.Segments[0].EmittedAt - dictation.Segments[0].SpeechEnd).TotalMilliseconds, Is.InRange(800, 800 + FrameMs));
    }

    [Test]
    public void FlushClosesAnOpenUtterance()
    {
        var h = new Harness();
        h.Activation.SetHandsFree(true, Harness.At(0));
        h.Feed(TestAudio.Concat(Quiet(1.0), Tone(1.0)));

        h.Pipeline.Flush();

        Assert.That(h.Segments.Single().EndReason, Is.EqualTo(SegmentEndReason.Flushed));
    }

    [Test]
    public void ActivationChangesArePublished()
    {
        var h = new Harness();
        h.Activation.TalkKeyDown(Harness.At(0.5), shift: false);
        h.Activation.TalkKeyUp(Harness.At(1.0));

        h.Feed(Quiet(2.0));

        var changes = h.Events.OfType<ActivationChanged>().ToList();
        Assert.That(changes.Count, Is.GreaterThanOrEqualTo(2));
        Assert.That(changes[0].TalkKeyHeld, Is.True);
        Assert.That(changes[0].GateOpen, Is.True);
        Assert.That(changes[1].TalkKeyHeld, Is.False);
    }

    // ---- ListeningEnded: what each listening session heard (8 Dec) ----

    [Test]
    public void EachHoldIsSummarisedAfterItsUtterance()
    {
        var h = new Harness();
        h.Activation.TalkKeyDown(Harness.At(0.9), shift: false);
        h.Activation.TalkKeyUp(Harness.At(2.0));

        h.Feed(TestAudio.Concat(Quiet(1.0), Tone(0.6), Quiet(1.4)));

        var ended = h.Events.OfType<ListeningEnded>().Single();
        Assert.That(ended.ActivationId, Is.EqualTo(h.Segments.Single().ActivationId));
        Assert.That(h.Events.IndexOf(ended), Is.GreaterThan(h.Events.FindIndex(e => e is UtteranceEnded)));
        Assert.That(ended.Trigger, Is.EqualTo(ActivationTrigger.PushToTalk));
        Assert.That(ended.Reason, Is.EqualTo(SegmentEndReason.Released));
        Assert.That(ended.Utterances, Is.EqualTo(1));
        Assert.That(Sec(ended.Start), Is.EqualTo(0.4).Within(FrameMs / 1000)); // press − 500 ms lookback
        Assert.That(Sec(ended.End), Is.InRange(2.0, 2.3 + FrameMs / 1000));   // release, at most the 300 ms tail later
        Assert.That(ended.Frames, Is.EqualTo((int)Math.Round(ended.Duration.TotalMilliseconds / FrameMs)).Within(1));
        Assert.That(ended.SpeechFrames * FrameMs, Is.EqualTo(600).Within(2 * FrameMs));
        Assert.That(ended.Silent, Is.False);
        Assert.That(ended.PeakDbfs, Is.EqualTo(20 * Math.Log10(0.3 / Math.Sqrt(2))).Within(0.5));
        Assert.That(ended.LevelDbfs, Is.LessThan(ended.PeakDbfs)); // the quiet part of the hold pulls the average down
    }

    [Test]
    public void AHoldOnAMutedMicrophoneIsSilent()
    {
        var h = new Harness();
        h.Activation.TalkKeyDown(Harness.At(1.0), shift: false);
        h.Activation.TalkKeyUp(Harness.At(2.0));

        h.Feed(Quiet(3.0)); // what a muted endpoint delivers: exact zeros

        var ended = h.Events.OfType<ListeningEnded>().Single();
        Assert.That(ended.Utterances, Is.EqualTo(0));
        Assert.That(ended.SpeechFrames, Is.EqualTo(0));
        Assert.That(ended.Frames, Is.GreaterThan(40)); // 500 ms lookback + 1 s hold
        Assert.That(ended.SilentFrames, Is.EqualTo(ended.Frames));
        Assert.That(ended.Silent, Is.True);
        Assert.That(ended.PeakDbfs, Is.EqualTo(-120f));
        Assert.That(ended.Duration.TotalSeconds, Is.EqualTo(1.5).Within(2 * FrameMs / 1000)); // nothing heard, so no tail
    }

    [Test]
    public void AQuietRoomIsNotSilence()
    {
        var h = new Harness();
        h.Activation.TalkKeyDown(Harness.At(1.0), shift: false);
        h.Activation.TalkKeyUp(Harness.At(2.0));

        h.Feed(TestAudio.Noise(3.0, -60, seed: 7)); // below the VAD, far above digital silence

        var ended = h.Events.OfType<ListeningEnded>().Single();
        Assert.That(ended.Utterances, Is.EqualTo(0));
        Assert.That(ended.SpeechFrames, Is.EqualTo(0));
        Assert.That(ended.SilentFrames, Is.EqualTo(0));
        Assert.That(ended.Silent, Is.False);
        Assert.That(ended.LevelDbfs, Is.EqualTo(-60).Within(1.0));
    }

    [Test]
    public void HandsFreeIsOneSessionUntilItIsTurnedOff()
    {
        var h = new Harness();
        h.Activation.SetHandsFree(true, Harness.At(0.5));
        h.Activation.SetHandsFree(false, Harness.At(4.0));

        h.Feed(TestAudio.Concat(Quiet(1.0), Tone(0.5), Quiet(1.0), Tone(0.4), Quiet(2.0)));

        var ended = h.Events.OfType<ListeningEnded>().Single();
        Assert.That(ended.Trigger, Is.EqualTo(ActivationTrigger.HandsFree));
        Assert.That(ended.Reason, Is.EqualTo(SegmentEndReason.ListeningStopped));
        Assert.That(ended.Utterances, Is.EqualTo(2));
        Assert.That(Sec(ended.End), Is.EqualTo(4.0).Within(FrameMs / 1000));
    }
}
