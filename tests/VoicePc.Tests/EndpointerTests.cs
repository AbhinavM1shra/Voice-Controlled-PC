using NUnit.Framework;
using VoicePc.Activation.Endpointing;
using VoicePc.Audio;
using VoicePc.Speech;

namespace VoicePc.Tests;

[TestFixture]
public class EndpointerTests
{
    private const int F = SpeechAudio.FrameSize; // 512 samples = 32 ms
    private static readonly long CommandPause = SpeechAudio.TimeToSamples(TimeSpan.FromMilliseconds(300));
    private static readonly long DictationPause = SpeechAudio.TimeToSamples(TimeSpan.FromMilliseconds(800));

    /// <summary>Feeds a decision pattern ('#' speech, '.' silence), one frame per character.</summary>
    private static List<EndpointerEvent> Run(Endpointer e, string pattern, long pause, long firstFrame = 0)
    {
        var events = new List<EndpointerEvent>();
        for (int i = 0; i < pattern.Length; i++)
        {
            e.OnFrame((firstFrame + i) * F, F, pattern[i] == '#', pause, events);
        }
        return events;
    }

    private static Endpointer Exact(EndpointerOptions? o = null) => new(o ?? new EndpointerOptions(), 0, 0);

    private static Endpointer SileroLike(EndpointerOptions? o = null) => new(o ?? new EndpointerOptions(), F, F);

    [Test]
    public void BlipShorterThanMinimumSpeechIsDropped()
    {
        var e = Exact();
        e.BeginSession(0);

        var events = Run(e, new string('.', 20) + "#####" + new string('.', 30), CommandPause); // 160 ms of speech

        Assert.That(events, Is.Empty);
        Assert.That(e.State, Is.EqualTo(Endpointer.Phase.Idle));
    }

    [Test]
    public void UtteranceOpensAfterMinimumSpeechAndClosesAfterThePause()
    {
        var e = Exact();
        e.BeginSession(0);

        var events = Run(e, new string('.', 20) + new string('#', 20) + new string('.', 12), CommandPause);

        Assert.That(events, Has.Count.EqualTo(2));
        var opened = (UtteranceOpened)events[0];
        var closed = (UtteranceClosed)events[1];
        long speechStart = 20 * F;
        long speechEnd = 40 * F;
        Assert.That(opened.SpeechStart, Is.EqualTo(speechStart));
        Assert.That(opened.UtteranceStart, Is.EqualTo(speechStart - SpeechAudio.TimeToSamples(TimeSpan.FromMilliseconds(300))));
        Assert.That(closed.SpeechEnd, Is.EqualTo(speechEnd));
        Assert.That(closed.EndSample, Is.EqualTo(speechEnd + SpeechAudio.TimeToSamples(TimeSpan.FromMilliseconds(150))));
        Assert.That(closed.Reason, Is.EqualTo(SegmentEndReason.Pause));
        Assert.That(closed.SilenceAfter, Is.GreaterThanOrEqualTo(CommandPause));
        Assert.That(closed.SilenceAfter, Is.LessThan(CommandPause + F));
        Assert.That(closed.VoicedRuns, Has.Count.EqualTo(1));
    }

    [Test]
    public void ShortGapsInsideTheConfirmingSpeechAreTolerated()
    {
        var e = Exact();
        e.BeginSession(0);

        // 96 ms, 128 ms gap, 128 ms: 224 ms of speech within the 160 ms gap tolerance.
        var events = Run(e, "...###....####" + new string('.', 12), CommandPause);

        Assert.That(events.OfType<UtteranceOpened>().Count(), Is.EqualTo(1));
        var closed = events.OfType<UtteranceClosed>().Single();
        Assert.That(closed.SpeechStart, Is.EqualTo(3 * F));
        Assert.That(closed.VoicedRuns, Has.Count.EqualTo(2));
    }

    [Test]
    public void LongerGapsBeforeConfirmationDropTheCandidate()
    {
        var e = Exact();
        e.BeginSession(0);

        var events = Run(e, "...####......###......" + new string('.', 12), CommandPause); // 192 ms gap, never 200 ms in one go

        Assert.That(events, Is.Empty);
    }

    [Test]
    public void ThePauseThatEndsAnUtteranceDependsOnTheMode()
    {
        // Two words 480 ms apart: two commands, but one dictated phrase.
        string twoWords = new string('#', 15) + new string('.', 15) + new string('#', 15) + new string('.', 30);

        var command = Exact();
        command.BeginSession(0);
        var dictation = Exact();
        dictation.BeginSession(0);

        Assert.That(Run(command, twoWords, CommandPause).OfType<UtteranceClosed>().Count(), Is.EqualTo(2));
        var phrase = Run(dictation, twoWords, DictationPause).OfType<UtteranceClosed>().ToList();
        Assert.That(phrase, Has.Count.EqualTo(1));
        Assert.That(phrase[0].VoicedRuns, Has.Count.EqualTo(2));
    }

    [Test]
    public void SwitchingModeMidPauseAppliesTheNewPauseAtOnce()
    {
        var e = Exact();
        e.BeginSession(0);
        var events = Run(e, new string('#', 15) + new string('.', 5), DictationPause);
        Assert.That(events.OfType<UtteranceClosed>(), Is.Empty);

        // Layer 4 switches to command mode: 160 ms of silence so far, 300 ms needed now.
        events = Run(e, new string('.', 5), CommandPause, firstFrame: 20);

        var closed = events.OfType<UtteranceClosed>().Single();
        Assert.That(closed.SilenceAfter, Is.InRange(CommandPause, CommandPause + F));
    }

    [Test]
    public void LeadingPadNeverReachesBeforeTheSessionOrThePreviousUtterance()
    {
        var e = Exact();
        e.BeginSession(5 * F); // talk key pressed at frame 5 (after lookback)

        var events = Run(e, "......" + new string('#', 10) + new string('.', 11) + new string('#', 10) + new string('.', 12), CommandPause);

        var opens = events.OfType<UtteranceOpened>().ToList();
        var closes = events.OfType<UtteranceClosed>().ToList();
        Assert.That(opens, Has.Count.EqualTo(2));
        Assert.That(opens[0].UtteranceStart, Is.EqualTo(5 * F));
        Assert.That(opens[1].UtteranceStart, Is.EqualTo(closes[0].EndSample));
    }

    [Test]
    public void LongDictationSplitsAtAShortPauseAfterFifteenSeconds()
    {
        var e = Exact();
        e.BeginSession(0);
        // Speech in 2 s bursts separated by 256 ms pauses (shorter than the 800 ms dictation pause).
        string burst = new string('#', 62) + new string('.', 8);
        var events = Run(e, string.Concat(Enumerable.Repeat(burst, 12)) + new string('.', 30), DictationPause);

        var closes = events.OfType<UtteranceClosed>().ToList();
        Assert.That(closes[0].Reason, Is.EqualTo(SegmentEndReason.MaxLengthAtPause));
        double firstLength = (closes[0].EndSample - closes[0].UtteranceStart) / (double)SpeechAudio.SampleRate;
        Assert.That(firstLength, Is.InRange(15.0, 20.0));
        Assert.That(closes.All(c => c.EndSample - c.UtteranceStart <= 20 * SpeechAudio.SampleRate), Is.True);
    }

    [Test]
    public void ContinuousSpeechIsCutAtTwentySecondsAndContinued()
    {
        var e = Exact();
        e.BeginSession(0);

        var events = Run(e, new string('#', 25 * 1000 / 32) + new string('.', 30), DictationPause);

        var closes = events.OfType<UtteranceClosed>().ToList();
        var opens = events.OfType<UtteranceOpened>().ToList();
        Assert.That(closes, Has.Count.EqualTo(2));
        Assert.That(closes[0].Reason, Is.EqualTo(SegmentEndReason.MaxLengthHardCut));
        Assert.That(closes[0].EndSample - closes[0].UtteranceStart, Is.InRange(20 * 16000, 20 * 16000 + F));
        Assert.That(opens[1].ContinuesPrevious, Is.True);
        Assert.That(opens[1].UtteranceStart, Is.EqualTo(closes[0].EndSample)); // no gap, no overlap
        Assert.That(closes[1].ContinuesPrevious, Is.True);
        Assert.That(closes[1].Reason, Is.EqualTo(SegmentEndReason.Pause));
    }

    [Test]
    public void ClosingWhileSpeakingEndsAtTheReleasePoint()
    {
        var e = Exact();
        e.BeginSession(0);
        var events = Run(e, "..." + new string('#', 20), CommandPause);
        Assert.That(e.State, Is.EqualTo(Endpointer.Phase.Speaking));

        e.Close(23 * F, SegmentEndReason.Released, events);

        var closed = events.OfType<UtteranceClosed>().Single();
        Assert.That(closed.EndSample, Is.EqualTo(23 * F));
        Assert.That(closed.SpeechEnd, Is.EqualTo(23 * F));
        Assert.That(closed.SilenceAfter, Is.EqualTo(0));
        Assert.That(closed.Reason, Is.EqualTo(SegmentEndReason.Released));
        Assert.That(e.State, Is.EqualTo(Endpointer.Phase.Idle));
    }

    [Test]
    public void ClosingDuringACandidateDropsIt()
    {
        var e = Exact();
        e.BeginSession(0);
        var events = Run(e, "..###", CommandPause);

        e.Close(5 * F, SegmentEndReason.Released, events);

        Assert.That(events, Is.Empty);
    }

    [Test]
    public void SileroLagsAreCorrected()
    {
        // The VAD reports speech one frame late and holds it one frame too long.
        var e = SileroLike();
        e.BeginSession(0);

        var events = Run(e, new string('.', 10) + new string('#', 12) + new string('.', 12), CommandPause);

        var closed = events.OfType<UtteranceClosed>().Single();
        Assert.That(closed.SpeechStart, Is.EqualTo(9 * F));  // one frame earlier than reported
        Assert.That(closed.SpeechEnd, Is.EqualTo(21 * F));   // one frame earlier than reported
        Assert.That(closed.SilenceAfter, Is.GreaterThanOrEqualTo(CommandPause));
    }
}
