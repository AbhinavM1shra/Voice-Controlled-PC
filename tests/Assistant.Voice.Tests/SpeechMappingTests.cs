using Assistant.Contracts;
using Assistant.Speech.VoicePc;
using Assistant.Voice.Tests.Support;
using VoicePc;
using VoicePc.Speech;
using ContractActivation = Assistant.Contracts.Activation;

namespace Assistant.Voice.Tests;

/// <summary>
/// Block 4 -> Part 2: the partner's TranscriptFinal as speech.final / speech.no_speech.
/// Every message must match contract.schema.json, and Part 2's
/// rebuilt timeline (start = t_ms - latency_ms - audio_ms, word = start + offset) must land on
/// the partner's absolute times (Segment.StartTime + word offset).
/// </summary>
public class SpeechMappingTests
{
    /// <summary>App time 0 sits at MonoClock 5 s.</summary>
    private static readonly AppClock Clock = new(TimeSpan.FromSeconds(5));

    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    internal static AudioSegment Segment(long id = 7, double start = 10, double speechStart = 10.3, double speechEnd = 11.2,
        double length = 1.5, SegmentEndReason end = SegmentEndReason.Pause, ActivationTrigger trigger = ActivationTrigger.PushToTalk,
        bool shift = false) => new()
    {
        Id = id,
        ActivationId = 1,
        Samples = new float[(int)(length * AudioSegment.SampleRate)],
        StartSample = 0,
        StartTime = S(start),
        SpeechStart = S(speechStart),
        SpeechEnd = S(speechEnd),
        PauseBefore = TimeSpan.Zero,
        PauseAfter = S(0.3),
        Trigger = trigger,
        ShiftHeld = shift,
        Mode = RecognitionMode.Command,
        EndReason = end,
        ContinuesPrevious = false,
        VoicedSpans = [],
        SpeechLevelDbfs = -20,
        PeakDbfs = -3,
        NoiseFloorDbfs = -60,
        EmittedAt = S(11.5),
    };

    private static Transcript Heard(string text, params (string Word, double Start, double End, float? Conf)[] words) => new()
    {
        Text = text,
        Words = words.Select(w => new TranscriptWord(w.Word, S(w.Start), S(w.End), w.Conf)).ToList(),
        Confidence = words.Length == 0 || words.Any(w => w.Conf is null) ? null : words.Min(w => w.Conf),
        Model = "parakeet-tdt-0.6b-v2-int8",
        DecodeTime = TimeSpan.FromMilliseconds(120),
        Hotwords = 42,
    };

    private static TranscriptFinal Final(Transcript transcript, AudioSegment? segment = null, double at = 11.6) =>
        new(S(at), segment ?? Segment(), transcript);

    private static readonly Transcript ToggleBold = Heard("Toggle bold.", ("Toggle", 0.32, 0.72, 0.96f), ("bold.", 0.72, 1.12, 0.71f));

    [Fact]
    public void A_final_is_a_valid_speech_final()
    {
        var speech = Assert.IsType<SpeechResult>(SpeechMapping.FromFinal(Final(ToggleBold), Clock));

        ContractSchema.AssertValid(speech);
        Assert.Equal(7, speech.UtteranceId);
        Assert.Equal("Toggle bold.", speech.Text);
        Assert.Equal(6600, speech.TMs);
        Assert.Equal("parakeet-tdt-0.6b-v2-int8", speech.Model);
        Assert.Equal(Profile.Default, speech.Profile);
        Assert.Equal(["Toggle", "bold."], speech.Words.Select(w => w.W));
    }

    [Fact]
    public void Utterance_confidence_is_the_partners_lowest_word()
    {
        var speech = (SpeechResult)SpeechMapping.FromFinal(Final(ToggleBold), Clock);

        Assert.Equal(0.71, speech.Confidence, 3);
        Assert.Equal([0.96, 0.71], speech.Words.Select(w => Math.Round(w.Conf!.Value, 2)));
    }

    [Fact]
    public void Word_times_are_offsets_from_the_first_sample_and_rebuild_the_absolute_times()
    {
        var speech = (SpeechResult)SpeechMapping.FromFinal(Final(ToggleBold), Clock);

        Assert.Equal((320, 720), (speech.Words[0].StartMs, speech.Words[0].EndMs));
        Assert.Equal((720, 1120), (speech.Words[1].StartMs, speech.Words[1].EndMs));

        // audio_ms: first sample (10 s) to end of speech (11.2 s); latency_ms: end of speech to text ready (11.6 s).
        Assert.Equal(1200, speech.AudioMs);
        Assert.Equal(400, speech.LatencyMs);

        // Part 2 rebuilds the start as t_ms - latency_ms - audio_ms: MonoClock 10 s is app time 5000.
        var start = speech.TMs - speech.LatencyMs - speech.AudioMs;
        Assert.Equal(5000, start);
        // "bold." starts at StartTime + 0.72 s = MonoClock 10.72 s = app 5720.
        Assert.Equal(Clock.Ms(S(10) + S(0.72)), start + speech.Words[1].StartMs!.Value);
    }

    [Fact]
    public void No_confidence_from_the_model_falls_back_to_the_lowest_word_then_to_one()
    {
        var someWords = Heard("open notepad", ("open", 0.2, 0.5, 0.9f), ("notepad", 0.5, 1.0, null)) with { Confidence = null };
        var speech = (SpeechResult)SpeechMapping.FromFinal(Final(someWords), Clock);
        ContractSchema.AssertValid(speech);
        Assert.Equal(0.9, speech.Confidence, 3);
        Assert.Null(speech.Words[1].Conf);

        var none = Heard("open notepad", ("open", 0.2, 0.5, null), ("notepad", 0.5, 1.0, null));
        var plain = (SpeechResult)SpeechMapping.FromFinal(Final(none), Clock);
        ContractSchema.AssertValid(plain);
        Assert.Equal(1.0, plain.Confidence);
    }

    [Fact]
    public void A_model_without_timestamps_gives_no_words_and_still_validates()
    {
        var speech = (SpeechResult)SpeechMapping.FromFinal(Final(Heard("new line") with { Confidence = 0.88f }), Clock);

        ContractSchema.AssertValid(speech);
        Assert.Empty(speech.Words);
        Assert.Equal(0.88, speech.Confidence, 3);
    }

    [Fact]
    public void Blank_words_are_dropped_and_words_are_trimmed()
    {
        var speech = (SpeechResult)SpeechMapping.FromFinal(Final(Heard("next item", (" next", 0.1, 0.4, 0.9f), (" ", 0.4, 0.4, 0.9f), ("item ", 0.4, 0.8, 0.95f))), Clock);

        Assert.Equal(["next", "item"], speech.Words.Select(w => w.W));
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData(" ... ")]
    public void No_letters_or_digits_is_speech_no_speech(string text)
    {
        var none = Assert.IsType<SpeechNoSpeech>(SpeechMapping.FromFinal(Final(Heard(text)), Clock));

        ContractSchema.AssertValid(none);
        Assert.Equal(7, none.UtteranceId);
        Assert.Equal(1500, none.AudioMs); // the whole segment
        Assert.Equal(EndReason.Silence, none.EndReason);
    }

    [Theory]
    [InlineData(SegmentEndReason.Pause, EndReason.Silence)]
    [InlineData(SegmentEndReason.MaxLengthAtPause, EndReason.MaxLength)]
    [InlineData(SegmentEndReason.MaxLengthHardCut, EndReason.MaxLength)]
    [InlineData(SegmentEndReason.Released, EndReason.KeyReleased)]
    [InlineData(SegmentEndReason.ListeningStopped, EndReason.KeyReleased)]
    [InlineData(SegmentEndReason.Cancelled, EndReason.Cancelled)]
    [InlineData(SegmentEndReason.Muted, EndReason.Silence)]
    [InlineData(SegmentEndReason.DeviceChanged, EndReason.Silence)]
    [InlineData(SegmentEndReason.Flushed, EndReason.Silence)]
    public void End_reasons(SegmentEndReason partner, EndReason contract)
    {
        Assert.Equal(contract, SpeechMapping.EndReasonOf(partner));
        var speech = SpeechMapping.FromFinal(Final(ToggleBold, Segment(end: partner)), Clock);
        ContractSchema.AssertValid(speech);
    }

    [Fact]
    public void Every_partner_end_reason_has_a_mapping()
    {
        foreach (var reason in Enum.GetValues<SegmentEndReason>())
        {
            Assert.True(Enum.IsDefined(SpeechMapping.EndReasonOf(reason)));
        }
    }

    [Theory]
    [InlineData(ActivationTrigger.PushToTalk, ContractActivation.PushToTalk)]
    [InlineData(ActivationTrigger.HandsFree, ContractActivation.HandsFree)]
    [InlineData(ActivationTrigger.WakeWord, ContractActivation.WakeWord)]
    public void Activation(ActivationTrigger partner, ContractActivation contract)
    {
        var speech = (SpeechResult)SpeechMapping.FromFinal(Final(ToggleBold, Segment(trigger: partner)), Clock);

        ContractSchema.AssertValid(speech);
        Assert.Equal(contract, speech.Activation);
    }

    [Fact]
    public void Decode_info_carries_the_partners_decode_time_hotwords_and_shift()
    {
        var info = SpeechMapping.DecodeOf(Final(ToggleBold, Segment(shift: true)));

        Assert.Equal((7, 120, 42, true, (string?)null), (info.UtteranceId, info.DecodeMs, info.Hotwords, info.ShiftHeld, info.Ignored));
    }

    [Fact]
    public void Decode_info_carries_how_loud_the_speech_and_the_room_were()
    {
        var info = SpeechMapping.DecodeOf(Final(ToggleBold, Segment() with { SpeechLevelDbfs = -31.26f, NoiseFloorDbfs = -58.04f }));
        Assert.Equal((-31.3f, -58f), (info.SpeechDbfs, info.NoiseDbfs));

        var unmeasured = SpeechMapping.DecodeOf(Final(ToggleBold, Segment() with { SpeechLevelDbfs = -120f, NoiseFloorDbfs = float.NaN }));
        Assert.Null(unmeasured.SpeechDbfs);
        Assert.Null(unmeasured.NoiseDbfs);
    }

    /// <summary>Feedback round 3: what feedback.utterance logs about the audio.</summary>
    [Fact]
    public void Audio_info_carries_the_length_the_limits_and_what_was_kept_around_the_speech()
    {
        var segment = Segment();
        segment = segment with { SpeechStart = segment.StartTime + TimeSpan.FromMilliseconds(300), SpeechEnd = segment.EndTime - TimeSpan.FromMilliseconds(150) };

        var audio = SpeechMapping.AudioOf(segment, new global::VoicePc.Activation.Endpointing.EndpointerOptions(), new CarriedAudio(0, 3700));

        Assert.Equal(new SegmentAudio(7, (int)Math.Round(segment.Duration.TotalMilliseconds), 20000, 15000, 300, 150, 0, 3700), audio);
    }

    [Fact]
    public void Times_before_app_zero_clamp_to_zero_and_stay_valid()
    {
        var early = new AppClock(TimeSpan.FromSeconds(10.5)); // app 0 after the segment began
        var speech = (SpeechResult)SpeechMapping.FromFinal(Final(ToggleBold), early);

        ContractSchema.AssertValid(speech);
        Assert.Equal(0, speech.TMs - speech.LatencyMs - speech.AudioMs);
        Assert.True(speech.AudioMs >= 0 && speech.LatencyMs >= 0);
    }

    [Theory]
    [InlineData(Mode.Command, RecognitionMode.Command)]
    [InlineData(Mode.Dictation, RecognitionMode.Dictation)]
    [InlineData(Mode.Spelling, RecognitionMode.Spelling)]
    [InlineData(Mode.Sleep, RecognitionMode.Sleep)]
    [InlineData(Mode.Ignore, RecognitionMode.Command)]
    public void Part_2_mode_to_the_partners_recognition_mode(Mode mode, RecognitionMode expected) =>
        Assert.Equal(expected, SpeechMapping.RecognitionModeOf(mode));

    // ---- words the recogniser writes in two ----------------------------------------------------------------

    [Theory]
    [InlineData("What is the weather to day?", "What is the weather today?")]
    [InlineData("To day", "Today")]
    [InlineData("Will it rain to morrow", "Will it rain tomorrow")]
    [InlineData("a note about to morrow's meeting", "a note about tomorrow's meeting")]
    [InlineData("Set volume to fifty per cent.", "Set volume to fifty percent.")]
    [InlineData("what is on to night", "what is on tonight")]
    [InlineData("it changes from day to day", "it changes from day to day")]
    [InlineData("switch to day view", "switch to day view")]
    [InlineData("go to day three", "go to day three")]
    [InlineData("switch to night mode", "switch to night mode")]
    [InlineData("say it to, day after day", "say it to, day after day")]
    public void Today_and_percent_are_one_word(string heard, string written)
    {
        var words = heard.Split(' ').Select((w, i) => new WordInfo(w, i * 100, i * 100 + 90, 0.9 - i * 0.01)).ToList();
        var speech = new SpeechResult
        {
            TMs = 1, UtteranceId = 1, Text = heard, Confidence = 0.8, Words = words, Activation = ContractActivation.PushToTalk, EndReason = EndReason.KeyReleased,
            Profile = Profile.Default, AudioMs = 1, LatencyMs = 0, Model = "test",
        };
        var joined = SplitWords.Join(speech);
        Assert.Equal(written, joined.Text);
        Assert.Equal(written.Split(' '), joined.Words.Select(w => w.W));
        Assert.Equal((words[0].StartMs, words[^1].EndMs), (joined.Words[0].StartMs, joined.Words[^1].EndMs));
        Assert.Equal(words.Min(w => w.Conf), joined.Words.Min(w => w.Conf));
    }
}
