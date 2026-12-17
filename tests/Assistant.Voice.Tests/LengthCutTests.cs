using System.Threading.Channels;
using Assistant.Speech.VoicePc;
using VoicePc;
using VoicePc.Speech;

namespace Assistant.Voice.Tests;

/// <summary>
/// Feedback round 3, step 2 (17 Dec 2026): a dictation cut at the length limit inside a sentence is
/// cut at the last pause between sentences instead, and the rest goes into the next one. Every sample
/// is decoded once, in order. Each sample's value here is its own number, so a lost one shows.
/// </summary>
public class LengthCutTests
{
    private static readonly LengthCutOptions Options = new();
    private static readonly TimeSpan Zero = TimeSpan.FromSeconds(100);

    private static TimeSpan At(double seconds) => Zero + TimeSpan.FromSeconds(seconds);

    private static int Sample(double seconds) => (int)Math.Round(seconds * AudioSegment.SampleRate);

    /// <summary>A segment from <paramref name="start"/> to <paramref name="end"/> s on one time line, with speech in the given stretches.</summary>
    private static AudioSegment Segment(long id, double start, double end, (double Start, double End)[] voiced,
        SegmentEndReason reason = SegmentEndReason.MaxLengthAtPause, RecognitionMode mode = RecognitionMode.Dictation, long activation = 1) => new()
    {
        Id = id,
        ActivationId = activation,
        Samples = Enumerable.Range(Sample(start), Sample(end) - Sample(start)).Select(i => (float)i).ToArray(),
        StartSample = Sample(start),
        StartTime = At(start),
        SpeechStart = At(voiced[0].Start),
        SpeechEnd = At(voiced[^1].End),
        PauseBefore = TimeSpan.FromSeconds(1),
        PauseAfter = TimeSpan.FromMilliseconds(200),
        Trigger = ActivationTrigger.HandsFree,
        ShiftHeld = false,
        Mode = mode,
        EndReason = reason,
        ContinuesPrevious = false,
        VoicedSpans = voiced.Select(v => new SampleSpan(Sample(v.Start) - Sample(start), Sample(v.End) - Sample(v.Start))).ToList(),
        SpeechLevelDbfs = -20,
        PeakDbfs = -6,
        NoiseFloorDbfs = -60,
        EmittedAt = At(end),
    };

    /// <summary>"... on the second floor of B | four zero two. One of them said ...": cut at a 0.3 s pause at 15.3 s; the sentence began after a 0.6 s pause at 12 s.</summary>
    private static AudioSegment CutInsideASentence(long id = 5) =>
        Segment(id, 0, 15.4, [(0.3, 4), (4.6, 8), (8.6, 11.4), (12, 13.5), (13.7, 15.3)]);

    private static AudioSegment Next(long id = 6, SegmentEndReason reason = SegmentEndReason.Pause) => Segment(id, 15.4, 20, [(15.6, 19.8)], reason);

    private static UtteranceStarted Started(AudioSegment of) =>
        new(of.SpeechStart, of.Id, of.ActivationId, of.StartTime, of.SpeechStart, of.PauseBefore, of.Trigger, of.ShiftHeld, of.Mode, of.ContinuesPrevious);

    private static UtteranceEnded Ended(AudioSegment segment) => new(segment.EmittedAt, segment);

    private static (Channel<SpeechEvent> Input, LengthCut Cut) Make(LengthCutOptions? options = null)
    {
        var input = Channel.CreateUnbounded<SpeechEvent>();
        return (input, new LengthCut(input.Reader, options ?? new LengthCutOptions { Wait = TimeSpan.FromSeconds(30) }));
    }

    /// <summary>Everything that comes out for these events; the channel is closed after them.</summary>
    private static async Task<(List<SpeechEvent> Out, LengthCut Cut)> Run(params SpeechEvent[] events)
    {
        var (input, cut) = Make();
        foreach (var e in events) input.Writer.TryWrite(e);
        input.Writer.Complete();
        var seen = new List<SpeechEvent>();
        await foreach (var e in cut.Events.ReadAllAsync()) seen.Add(e);
        return (seen, cut);
    }

    private static List<AudioSegment> Segments(IEnumerable<SpeechEvent> events) => events.OfType<UtteranceEnded>().Select(e => e.Segment).ToList();

    private static void NothingLost(params AudioSegment[] segments)
    {
        var all = segments.SelectMany(s => s.Samples).ToList();
        Assert.Equal(Enumerable.Range((int)segments[0].StartSample, all.Count).Select(i => (float)i), all);
    }

    [Fact]
    public async Task A_cut_inside_a_sentence_moves_to_the_pause_before_it_and_the_rest_goes_into_the_next_dictation()
    {
        var (events, cut) = await Run(Ended(CutInsideASentence()), Started(Next()), Ended(Next()));

        Assert.Equal([typeof(UtteranceEnded), typeof(UtteranceStarted), typeof(UtteranceEnded)], events.Select(e => e.GetType()));
        var (first, second) = (Segments(events)[0], Segments(events)[1]);
        NothingLost(first, second);
        Assert.Equal(11.7, first.Duration.TotalSeconds, 3); // the middle of the 11.4-12 s pause
        Assert.Equal(At(11.4), first.SpeechEnd);
        Assert.Equal(SegmentEndReason.MaxLengthAtPause, first.EndReason);
        Assert.Equal(3, first.VoicedSpans.Count);

        Assert.Equal(6, second.Id);
        Assert.Equal(At(11.7), second.StartTime);
        Assert.Equal(At(20), second.EndTime);
        Assert.Equal(At(12), second.SpeechStart);
        Assert.Equal(SegmentEndReason.Pause, second.EndReason);
        Assert.True(second.ContinuesPrevious);
        Assert.Equal([(12.0, 13.5), (13.7, 15.3), (15.6, 19.8)],
            second.VoicedSpans.Select(s => (Math.Round(11.7 + s.Start / 16000.0, 3), Math.Round(11.7 + s.End / 16000.0, 3))));

        Assert.Equal(new CarriedAudio(0, 3700), cut.TakeCarried(5));
        Assert.Equal(new CarriedAudio(3700, 0), cut.TakeCarried(6));
        Assert.Equal(default, cut.TakeCarried(6)); // taken once
    }

    [Fact]
    public async Task The_hard_cut_at_20_s_moves_too()
    {
        var cutInAWord = Segment(1, 0, 20, [(0.3, 9), (9.4, 14), (14.4, 20)], SegmentEndReason.MaxLengthHardCut);
        var next = Segment(2, 20, 24, [(20, 23.8)], SegmentEndReason.Pause) with { ContinuesPrevious = true };

        var segments = Segments((await Run(Ended(cutInAWord), Started(next), Ended(next))).Out);

        NothingLost([.. segments]);
        Assert.Equal(14.2, segments[0].Duration.TotalSeconds, 3);
    }

    [Fact]
    public async Task A_dictation_can_take_audio_over_and_leave_some()
    {
        var second = Segment(6, 15.4, 31, [(15.6, 22), (22.6, 28), (28.6, 30.8)]);
        var third = Segment(7, 31, 34, [(31.1, 33.8)], SegmentEndReason.Pause);

        var (events, cut) = await Run(Ended(CutInsideASentence()), Started(second), Ended(second), Started(third), Ended(third));

        NothingLost([.. Segments(events)]);
        Assert.Equal([11.7, 28.3 - 11.7, 34 - 28.3], Segments(events).Select(s => Math.Round(s.Duration.TotalSeconds, 3)), (a, b) => Math.Abs(a - b) < 0.002);
        Assert.Equal(new CarriedAudio(3700, 2700), cut.TakeCarried(6));
    }

    [Fact]
    public async Task A_cut_at_a_sentences_end_stays()
    {
        var cut = CutInsideASentence();
        var next = Segment(6, 15.6, 20, [(15.9, 19.8)], SegmentEndReason.Pause); // 0.6 s after the last word

        var segments = Segments((await Run(Ended(cut), Started(next), Ended(next))).Out);

        Assert.Same(cut, segments[0]);
        Assert.Same(next, segments[1]);
    }

    [Fact]
    public async Task A_dictation_that_ends_at_the_cut_goes_on_whole_after_a_short_wait()
    {
        var (input, cut) = Make(new LengthCutOptions { Wait = TimeSpan.FromMilliseconds(50) });
        var last = CutInsideASentence();

        input.Writer.TryWrite(Ended(last)); // and nothing after it

        using var tooLong = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var e = Assert.IsType<UtteranceEnded>(await cut.Events.ReadAsync(tooLong.Token));
        Assert.Same(last, e.Segment);
        input.Writer.Complete();
    }

    [Fact]
    public async Task Letting_the_key_go_ends_the_wait()
    {
        var (input, cut) = Make();
        var last = CutInsideASentence();

        input.Writer.TryWrite(Ended(last));
        input.Writer.TryWrite(new InputLevel(At(15.5), -50, -60, true, false)); // the bar's level does not wait
        input.Writer.TryWrite(new ListeningEnded(At(15.6), 1, ActivationTrigger.PushToTalk, Zero, At(15.6), SegmentEndReason.Released, 1, 1, 1, 0, 0, 0));

        using var tooLong = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Assert.IsType<InputLevel>(await cut.Events.ReadAsync(tooLong.Token));
        Assert.Same(last, Assert.IsType<UtteranceEnded>(await cut.Events.ReadAsync(tooLong.Token)).Segment);
        Assert.IsType<ListeningEnded>(await cut.Events.ReadAsync(tooLong.Token));
        input.Writer.Complete();
    }

    [Fact]
    public async Task Esc_in_the_next_dictation_does_not_take_the_words_said_before_the_cut()
    {
        var cancelled = Next(reason: SegmentEndReason.Cancelled);

        var segments = Segments((await Run(Ended(CutInsideASentence()), Started(cancelled), Ended(cancelled))).Out);

        NothingLost([.. segments]);
        Assert.Equal((6, 3.7), (segments[1].Id, Math.Round(segments[1].Duration.TotalSeconds, 3)));
        Assert.NotEqual(SegmentEndReason.Cancelled, segments[1].EndReason);
    }

    [Fact]
    public async Task Anything_else_passes_unchanged()
    {
        var command = CutInsideASentence() with { Mode = RecognitionMode.Command };
        var ordinary = CutInsideASentence(7) with { EndReason = SegmentEndReason.Pause };
        var otherPress = Next(9) with { ActivationId = 2 };
        SpeechEvent[] events = [Ended(command), Started(ordinary), Ended(ordinary), Ended(CutInsideASentence(8)), Started(otherPress), Ended(otherPress)];

        var (seen, _) = await Run(events);

        Assert.Equal(events, seen);
    }

    [Fact]
    public void Without_a_pause_to_move_to_the_cut_stays()
    {
        Assert.Null(LengthCut.Split(Segment(1, 0, 20, [(0.3, 20)]), TimeSpan.Zero, Options)); // no pause at all
        Assert.Null(LengthCut.Split(Segment(1, 0, 20, [(0.3, 8), (8.6, 20)]), TimeSpan.Zero, Options)); // too far back: more than 10 s would move
        Assert.Null(LengthCut.Split(Segment(1, 0, 14.5, [(0.3, 4), (4.6, 14.5)]), TimeSpan.Zero, Options)); // too little would stay
        Assert.Null(LengthCut.Split(Segment(1, 0, 15.4, [(0.3, 12), (12.2, 15.3)]), TimeSpan.FromMilliseconds(300), Options)); // the cut's own pause is longer
    }

    /// <summary>20 s of steady speech, quiet only for 40 ms at 13.2 s, between "day." and "Lunch".</summary>
    private static AudioSegment Steady()
    {
        var samples = Enumerable.Range(0, Sample(20)).Select(i => i >= Sample(13.18) && i < Sample(13.22) ? 0f : 0.1f).ToArray();
        return Segment(1, 0, 20, [(0.3, 20)], SegmentEndReason.MaxLengthHardCut) with { Samples = samples };
    }

    private static TranscriptWord Word(string text, double start, double end) =>
        new(text, TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end), 0.9f);

    [Fact]
    public void In_steady_speech_the_cut_goes_where_the_recogniser_hears_a_sentence_end()
    {
        // Live run 17 Dec 2026: "... on the first day. Lunch is at 1 and Can|teen closes at 3", typed "Candy".
        float[]? heard = null;
        var split = LengthCut.Split(Steady(), TimeSpan.Zero, Options, audio =>
        {
            heard = audio;
            return [Word("hall.", 0.4, 0.8), Word("Please", 0.9, 1.2), Word("day.", 2.8, 3.1), Word("Lunch", 3.3, 3.6), Word("and", 9.2, 9.4), Word("Candy.", 9.5, 10)];
        });

        Assert.Equal(Sample(10), heard!.Length); // only what may be moved is decoded for this
        var (kept, left) = split!.Value;
        Assert.Equal(13.2, kept.Duration.TotalSeconds, 2);
        Assert.Equal(20, (kept.Duration + left.Duration).TotalSeconds, 3);
        Assert.Equal((Sample(0.3), kept.Samples.Length), (kept.VoicedSpans[0].Start, kept.VoicedSpans[0].End));
        Assert.Equal((0, left.Samples.Length), (left.VoicedSpans[0].Start, left.VoicedSpans[0].End));
        Assert.Equal(kept.EndTime, left.StartTime);
        Assert.True(left.ContinuesPrevious);
    }

    [Fact]
    public void Without_a_sentence_end_or_when_the_extra_decode_fails_the_pauses_decide()
    {
        var pauses = Segment(1, 0, 20, [(0.3, 12), (12.6, 20)]);
        Assert.Equal(12.3, LengthCut.Split(pauses, TimeSpan.Zero, Options, _ => [Word("so", 1, 1.2), Word("on.", 9, 9.5)])!.Value.Kept.Duration.TotalSeconds, 3);
        Assert.Equal(12.3, LengthCut.Split(pauses, TimeSpan.Zero, Options, _ => throw new InvalidOperationException())!.Value.Kept.Duration.TotalSeconds, 3);
        Assert.Null(LengthCut.Split(Steady(), TimeSpan.Zero, Options, _ => []));
        // A cut in a pause between sentences is right already: nothing is decoded.
        Assert.Null(LengthCut.Split(pauses, TimeSpan.FromMilliseconds(600), Options, _ => throw new InvalidOperationException("decoded")));
    }

    [Fact]
    public void A_pause_as_short_as_the_one_inside_a_word_is_no_place_to_cut() =>
        Assert.Null(LengthCut.Split(Segment(1, 0, 20, [(0.3, 14), (14.1, 20)]), TimeSpan.Zero, Options)); // the p of "laptop"

    [Theory]
    [InlineData("hall.", "Please", true)]
    [InlineData("ready?", "Yes", true)]
    [InlineData("day.", "3", true)]
    [InlineData("Dr.", "Sandeep", false)]
    [InlineData("p.m.", "on", false)]
    [InlineData("hall", "Please", false)]
    public void Where_a_sentence_ends(string word, string next, bool ends) => Assert.Equal(ends, LengthCut.EndsSentence(word, next));

    [Fact]
    public void Of_pauses_about_as_long_the_last_one_is_taken()
    {
        var split = LengthCut.Split(Segment(1, 0, 20, [(0.3, 11), (11.6, 14), (14.5, 17), (17.2, 20)]), TimeSpan.Zero, Options);

        Assert.Equal(14.25, split!.Value.Kept.Duration.TotalSeconds, 3); // 0.5 s, not the 0.6 s at 11 s or the 0.2 s at 17 s
    }
}
