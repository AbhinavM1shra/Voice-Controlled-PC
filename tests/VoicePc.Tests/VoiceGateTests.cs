using System.Threading.Channels;
using NUnit.Framework;
using VoicePc.Recognition;
using VoicePc.Speech;

namespace VoicePc.Tests;

[TestFixture]
public class VoiceGateTests
{
    private static AudioSegment HandsFree(float speechDbfs, float noiseDbfs = -55f, RecognitionMode mode = RecognitionMode.Command) =>
        TestSpeech.Segment(mode, trigger: ActivationTrigger.HandsFree, speechDbfs: speechDbfs, seconds: 1.3) with { NoiseFloorDbfs = noiseDbfs };

    private static AudioSegment PushToTalk(float speechDbfs, float noiseDbfs = -55f) =>
        TestSpeech.Segment(trigger: ActivationTrigger.PushToTalk, speechDbfs: speechDbfs, seconds: 1.3) with { NoiseFloorDbfs = noiseDbfs };

    private static Transcript Heard(string text, float confidence) => new()
    {
        Text = text,
        Words = text.Split(' ').Select((w, i) => new TranscriptWord(w, TimeSpan.FromSeconds(i * 0.2), TimeSpan.FromSeconds(i * 0.2 + 0.2), confidence)).ToList(),
        Confidence = confidence,
        Model = "test",
    };

    [Test]
    public void SpeechAtTheRoomNoiseIsDroppedUnheard()
    {
        var gate = new VoiceGate();
        var far = gate.BeforeDecode(HandsFree(speechDbfs: -50f, noiseDbfs: -55f));
        Assert.That(far.Reason, Is.EqualTo(VoiceGateReason.NearNoiseFloor));
        Assert.That(far.SnrDb, Is.EqualTo(5f).Within(1e-4));
        Assert.That(gate.BeforeDecode(HandsFree(speechDbfs: -30f, noiseDbfs: -55f)).Passed, Is.True);
    }

    [Test]
    public void QuietSpeechIsKeptWhenItsWordsAreClear()
    {
        // 28 Dec 2026: a whisper, or the user leaning back, is 6-12 dB above the room and was dropped unheard.
        var gate = new VoiceGate();
        var whisper = HandsFree(speechDbfs: -48f, noiseDbfs: -55f);
        Assert.That(gate.BeforeDecode(whisper).Passed, Is.True);
        Assert.That(gate.AfterDecode(whisper, Heard("open notepad", 0.8f)).Passed, Is.True);

        var unclear = gate.AfterDecode(whisper, Heard("open notepad", 0.79f));
        Assert.That(unclear.Reason, Is.EqualTo(VoiceGateReason.NearNoiseFloor));
        Assert.That(unclear.Describe(whisper.SpeechLevelDbfs), Is.EqualTo("background voice: only 7 dB above the room noise, confidence 0.79"));
        Assert.That(gate.AfterDecode(whisper, new Transcript { Text = "open notepad", Model = "test" }).Passed, Is.False, "nothing says it was clear");
        Assert.That(gate.AfterDecode(whisper, new Transcript { Text = "", Model = "test" }).Passed, Is.True, "no words: nothing to judge");
        Assert.That(gate.UserLevelDbfs, Is.Null, "too quiet to learn the user's level from");
    }

    [Test]
    public void ALowerLimitOfTheUsersOwnHoldsForTheUnheardToo()
    {
        var gate = new VoiceGate(new VoiceGateOptions { MinSnrDb = 3f, MaxDropBelowUserDb = 30f, UserLevelDbfs = -20f }); // --gate-snr 3 --gate-drop 30
        var quiet = HandsFree(speechDbfs: -45f, noiseDbfs: -49f);
        Assert.That(gate.BeforeDecode(quiet).Passed, Is.True);
        Assert.That(gate.AfterDecode(quiet, Heard("open notepad", 0.6f)).Passed, Is.True);
    }

    [Test]
    public void SpeechMuchQuieterThanTheUserIsDroppedUnlessItIsClear()
    {
        var gate = new VoiceGate();
        var colleague = HandsFree(speechDbfs: -38f, noiseDbfs: -60f); // 22 dB above the noise: passes on its own
        Assert.That(gate.AfterDecode(colleague, Heard("lunch at one", 0.7f)).Passed, Is.True, "no level learnt yet: only the noise check");

        // Push-to-talk is surely the user: it teaches their level.
        foreach (var level in new[] { -24f, -22f, -23f })
        {
            gate.AfterDecode(PushToTalk(level), Heard("open notepad", 0.9f));
        }
        Assert.That(gate.UserLevelDbfs, Is.EqualTo(-23f));

        Assert.That(gate.BeforeDecode(colleague).Passed, Is.True, "quiet, but worth hearing");
        var decision = gate.AfterDecode(colleague, Heard("lunch at one", 0.7f));
        Assert.That(decision.Reason, Is.EqualTo(VoiceGateReason.QuieterThanUser));
        Assert.That(decision.Describe(colleague.SpeechLevelDbfs), Does.Contain("15 dB quieter than you, confidence 0.70"));
        Assert.That(gate.AfterDecode(colleague, Heard("open notepad", 0.9f)).Passed, Is.True, "the user, after a few loud commands");
        Assert.That(gate.AfterDecode(HandsFree(speechDbfs: -28f), Heard("open notepad", 0.6f)).Passed, Is.True, "the user a little quieter than usual");
        Assert.That(gate.BeforeDecode(HandsFree(speechDbfs: -44f, noiseDbfs: -60f)).Reason, Is.EqualTo(VoiceGateReason.QuieterThanUser), "21 dB down: unheard");
    }

    [Test]
    public void PushToTalkIsNeverGated()
    {
        var gate = new VoiceGate(new VoiceGateOptions { UserLevelDbfs = -20f });
        var quiet = PushToTalk(speechDbfs: -50f, noiseDbfs: -55f);
        Assert.That(gate.BeforeDecode(quiet).Passed, Is.True);
        Assert.That(gate.AfterDecode(quiet, Heard("click save", 0.1f)).Passed, Is.True);
        Assert.That(gate.MaxGainDb(quiet, 24f), Is.EqualTo(24f));
    }

    [Test]
    public void UnsureHandsFreeCommandsAreDroppedAndDictationHasALowerBar()
    {
        var gate = new VoiceGate();
        var unsure = gate.AfterDecode(HandsFree(-25f), Heard("close all windows", 0.42f));
        Assert.That(unsure.Reason, Is.EqualTo(VoiceGateReason.LowConfidence));
        Assert.That(unsure.Confidence, Is.EqualTo(0.42f).Within(1e-4));
        Assert.That(gate.AfterDecode(HandsFree(-25f, mode: RecognitionMode.Dictation), Heard("the meeting moved to four", 0.42f)).Passed, Is.True);
        Assert.That(gate.AfterDecode(HandsFree(-25f), Heard("close all windows", 0.8f)).Passed, Is.True);
        Assert.That(gate.AfterDecode(HandsFree(-25f), new Transcript { Text = "", Model = "test" }).Passed, Is.True, "no words: nothing to judge");
    }

    [Test]
    public void ConfidentCloseHandsFreeSpeechTeachesTheLevelButBackgroundDoesNot()
    {
        var gate = new VoiceGate();
        gate.AfterDecode(HandsFree(-22f, noiseDbfs: -60f), Heard("open word", 0.95f));
        Assert.That(gate.UserLevelDbfs, Is.EqualTo(-22f));
        gate.AfterDecode(HandsFree(-40f, noiseDbfs: -60f), Heard("lunch at one", 0.95f)); // far below the user: not learnt
        gate.AfterDecode(HandsFree(-24f, noiseDbfs: -60f), Heard("scroll down", 0.6f));   // not sure enough: not learnt
        Assert.That(gate.UserLevelDbfs, Is.EqualTo(-22f));

        var ptOnly = new VoiceGate(new VoiceGateOptions { LearnFromHandsFreeAbove = null });
        ptOnly.AfterDecode(HandsFree(-22f, noiseDbfs: -60f), Heard("open word", 0.95f));
        Assert.That(ptOnly.UserLevelDbfs, Is.Null);
    }

    [Test]
    public void TheLevelIsTheMedianOfRecentUtterances()
    {
        var gate = new VoiceGate(new VoiceGateOptions { UserLevelWindow = 3 });
        foreach (var level in new[] { -40f, -20f, -21f, -60f, -22f })
        {
            gate.Learn(level);
        }
        Assert.That(gate.UserLevelDbfs, Is.EqualTo(-22f)); // the last three: -21, -60, -22
    }

    [Test]
    public void OffMeansEverythingPasses()
    {
        var gate = new VoiceGate(new VoiceGateOptions { UserLevelDbfs = -20f }) { Enabled = false };
        Assert.That(gate.BeforeDecode(HandsFree(-50f, -55f)).Passed, Is.True);
        Assert.That(gate.AfterDecode(HandsFree(-50f, -55f), Heard("hello there", 0.1f)).Passed, Is.True);
        gate.Enabled = true;
        Assert.That(gate.BeforeDecode(HandsFree(-50f, -55f)).Passed, Is.False);
    }

    [Test]
    public void HandsFreeGainIsCapped()
    {
        var gate = new VoiceGate();
        Assert.That(gate.MaxGainDb(HandsFree(-40f), GainNormalizer.DefaultMaxGainDb), Is.EqualTo(12f));
    }

    // ---- In Layer 3 ----

    [Test]
    public async Task ABackgroundVoiceGetsAnEmptyFinalWithoutADecode()
    {
        var gate = new VoiceGate(new VoiceGateOptions { UserLevelDbfs = -22f });
        var recognizer = new CountingRecognizer(confidence: 0.9f);
        var colleague = HandsFree(-43f, noiseDbfs: -60f);
        var user = HandsFree(-23f, noiseDbfs: -60f);

        var finals = await RunHost(recognizer, gate, colleague, user);

        Assert.That(recognizer.Calls, Is.EqualTo(1), "only the user's utterance is decoded");
        Assert.That(finals.Select(f => f.Segment.Id), Is.EqualTo(new[] { colleague.Id, user.Id }), "every utterance still gets its final, in order");
        Assert.That(finals[0].Transcript.IsEmpty, Is.True);
        Assert.That(finals[0].Transcript.Ignored, Does.StartWith("background voice"));
        Assert.That(finals[1].Transcript.Text, Is.EqualTo("open notepad"));
        Assert.That(finals[1].Transcript.Ignored, Is.Null);
    }

    [TestCase(0.9f, null)]
    [TestCase(0.7f, "background voice: -40 dBFS, 18 dB quieter than you, confidence 0.70")]
    public async Task AQuietVoiceIsDecodedAndKeptOnlyWhenItIsClear(float confidence, string? ignored)
    {
        var recognizer = new CountingRecognizer(confidence);
        var finals = await RunHost(recognizer, new VoiceGate(new VoiceGateOptions { UserLevelDbfs = -22f }), HandsFree(-40f, noiseDbfs: -60f));

        Assert.That(recognizer.Calls, Is.EqualTo(1));
        Assert.That(finals.Single().Transcript.Ignored, Is.EqualTo(ignored));
        Assert.That(finals.Single().Transcript.Text, Is.EqualTo(ignored is null ? "open notepad" : ""));
    }

    [Test]
    public async Task AnUnsureCommandIsDecodedThenDroppedKeepingWhatWasHeard()
    {
        var finals = await RunHost(new CountingRecognizer(confidence: 0.3f), new VoiceGate(), HandsFree(-25f, noiseDbfs: -60f));
        var t = finals.Single().Transcript;
        Assert.That(t.IsEmpty, Is.True);
        Assert.That(t.Ignored, Does.StartWith("unclear speech"));
        Assert.That(t.IgnoredText, Is.EqualTo("open notepad"));
    }

    [Test]
    public async Task WithoutAGateNothingChanges()
    {
        var finals = await RunHost(new CountingRecognizer(confidence: 0.3f), null, HandsFree(-48f, noiseDbfs: -55f));
        Assert.That(finals.Single().Transcript.Text, Is.EqualTo("open notepad"));
    }

    private static async Task<List<TranscriptFinal>> RunHost(ISegmentRecognizer recognizer, VoiceGate? gate, params AudioSegment[] segments)
    {
        var channel = Channel.CreateUnbounded<SpeechEvent>();
        foreach (var s in segments)
        {
            channel.Writer.TryWrite(new UtteranceEnded(s.EmittedAt, s));
        }
        channel.Writer.Complete();
        await using var host = new RecognitionHost(channel.Reader, recognizer, null, null,
            new RecognitionOptions { UseAudioClock = true }, gate: gate);
        host.Start();
        var finals = new List<TranscriptFinal>();
        await foreach (var e in host.Events.ReadAllAsync())
        {
            if (e is TranscriptFinal f)
            {
                finals.Add(f);
            }
        }
        await host.Completion;
        return finals;
    }

    /// <summary>Always hears "open notepad" at one confidence; counts real decodes (not the warm-up ones).</summary>
    private sealed class CountingRecognizer(float confidence) : ISegmentRecognizer
    {
        public int Calls { get; private set; }

        public string Name => "counting";

        public bool SupportsHotwords => false;

        public RecognitionResult Recognize(float[] samples, IReadOnlyList<string>? hotwords = null)
        {
            if (samples.Length != 16000 && samples.Length != 32000)
            {
                Calls++; // the host warms up on 1 s and 2 s of noise; the test segments are 1.3 s
            }
            float logProb = MathF.Log(confidence);
            return new RecognitionResult("open notepad", [new(" open", 0f, 0.2f, logProb), new(" notepad", 0.2f, 0.3f, logProb)], TimeSpan.Zero);
        }

        public void Dispose()
        {
        }
    }
}
