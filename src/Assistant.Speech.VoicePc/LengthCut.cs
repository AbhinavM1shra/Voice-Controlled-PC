using System.Collections.Concurrent;
using System.Threading.Channels;
using VoicePc;
using VoicePc.Speech;

namespace Assistant.Speech.VoicePc;

/// <summary>Settings for <see cref="LengthCut"/>.</summary>
public sealed record LengthCutOptions
{
    /// <summary>A pause this long at the cut is a sentence's end: the cut stays where it is.</summary>
    public TimeSpan SentencePause { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>The shortest pause the cut is moved to: about the shortest his VAD reports (one 32 ms frame and its lag).</summary>
    public TimeSpan MinPause { get; init; } = TimeSpan.FromMilliseconds(60);

    /// <summary>The most audio carried into the next dictation; with his 20 s limit, no decode is longer than 30 s.</summary>
    public TimeSpan MaxCarried { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>The least audio left in the dictation that was cut.</summary>
    public TimeSpan MinKept { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long a cut dictation waits to see whether speech goes on: <see cref="SentencePause"/> plus the
    /// 200 ms Block 2 needs to open the next utterance, less the 200 ms pause it already waited, and a margin.
    /// </summary>
    public TimeSpan Wait { get; init; } = TimeSpan.FromMilliseconds(900);
}

/// <summary>
/// Feedback round 3, step 2 (17 Dec 2026, Assistant.Voice --feedback only): moves a cut at the length
/// limit to a pause between sentences. Block 2 cuts a dictation at the first 200 ms pause after 15 s,
/// and at 20 s wherever it is, so the cut can fall inside a sentence. No audio is lost there, but words
/// are: Parakeet drops an unfinished piece of a sentence at the end of one utterance or the start of the
/// next ("on the second floor of B | four zero two. One of them said" came back without "four zero two").
/// So when speech goes on after such a cut, this takes the audio after the last good pause out of the cut
/// dictation and puts it in front of the next one. Each sample is still decoded exactly once.
/// Sits between his ListeningHost and his RecognitionHost; dictation mode only; audio stays in memory.
/// </summary>
public sealed class LengthCut
{
    private readonly ChannelReader<SpeechEvent> _input;
    private readonly LengthCutOptions _options;
    private readonly Channel<SpeechEvent> _output = Channel.CreateUnbounded<SpeechEvent>(new UnboundedChannelOptions { SingleWriter = true });
    private readonly ConcurrentDictionary<long, CarriedAudio> _carried = new();
    private UtteranceEnded? _held;
    private TimeSpan _heldUntil;
    private (long UtteranceId, AudioSegment Audio)? _rest;

    public LengthCut(ChannelReader<SpeechEvent> input, LengthCutOptions? options = null)
    {
        _input = input;
        _options = options ?? new LengthCutOptions();
        _ = Task.Run(RunAsync);
    }

    /// <summary>Block 2's events in order, with the audio of cut dictations moved.</summary>
    public ChannelReader<SpeechEvent> Events => _output.Reader;

    /// <summary>The audio moved into and out of an utterance; zero when none was. Forgets it.</summary>
    public CarriedAudio TakeCarried(long utteranceId) => _carried.TryRemove(utteranceId, out var moved) ? moved : default;

    private async Task RunAsync()
    {
        Exception? failure = null;
        try
        {
            while (await NextAsync().ConfigureAwait(false))
            {
                while (_input.TryRead(out var e)) On(e);
            }
            Release();
        }
        catch (Exception e)
        {
            failure = e;
        }
        _output.Writer.TryComplete(failure);
    }

    /// <summary>Waits for an event; a held dictation goes on as it is when none came in time.</summary>
    private async Task<bool> NextAsync()
    {
        if (_held is not null)
        {
            using var wait = new CancellationTokenSource(Max(_heldUntil - MonoClock.Now, TimeSpan.Zero));
            try
            {
                return await _input.WaitToReadAsync(wait.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Release();
            }
        }
        return await _input.WaitToReadAsync().ConfigureAwait(false);
    }

    private void On(SpeechEvent e)
    {
        if (_held is not null && MonoClock.Now >= _heldUntil && e is not UtteranceStarted) Release();
        switch (e)
        {
            case UtteranceStarted started when _held is { } held:
                Continue(held.Segment, started);
                break;
            case UtteranceEnded or ListeningEnded:
                Release();
                break;
        }
        if (e is UtteranceEnded ended)
        {
            ended = ended with { Segment = WithCarried(ended.Segment) };
            if (ended.Segment is { Mode: RecognitionMode.Dictation, EndReason: SegmentEndReason.MaxLengthAtPause or SegmentEndReason.MaxLengthHardCut })
            {
                _held = ended;
                _heldUntil = MonoClock.Now + _options.Wait;
                return;
            }
            e = ended;
        }
        _output.Writer.TryWrite(e);
    }

    /// <summary>Speech went on after the cut: the cut dictation goes out, without the audio that belongs to the next.</summary>
    private void Continue(AudioSegment cut, UtteranceStarted next)
    {
        if (next.ActivationId == cut.ActivationId && next.Mode == cut.Mode
            && Split(cut, next.SpeechStart - cut.SpeechEnd, _options) is var (kept, rest))
        {
            _held = _held! with { Segment = kept };
            _rest = (next.UtteranceId, rest);
            Moved(cut.Id, rest.Duration, outwards: true);
        }
        Release();
    }

    /// <summary>Lets the held dictation go on.</summary>
    private void Release()
    {
        if (_held is { } held) _output.Writer.TryWrite(held);
        _held = null;
    }

    private AudioSegment WithCarried(AudioSegment segment)
    {
        if (_rest is not { } rest) return segment;
        _rest = null;
        if (rest.UtteranceId != segment.Id) return segment;
        Moved(segment.Id, rest.Audio.Duration, outwards: false);
        // Esc drops what was being said, not the words already said before the cut.
        return segment.EndReason == SegmentEndReason.Cancelled
            ? rest.Audio with { Id = segment.Id, EmittedAt = segment.EmittedAt }
            : Join(rest.Audio, segment);
    }

    private void Moved(long id, TimeSpan audio, bool outwards)
    {
        var ms = (int)Math.Round(audio.TotalMilliseconds);
        _carried.AddOrUpdate(id, _ => outwards ? new(0, ms) : new(ms, 0), (_, was) => outwards ? was with { OutMs = ms } : was with { InMs = ms });
    }

    /// <summary>
    /// The cut dictation up to the last good pause, and the rest; null when the cut is best where it
    /// is. The pause is the last one nearly as long as the longest near the end: sentences are apart
    /// by more than words are, and the later it is, the less is decoded later.
    /// </summary>
    /// <param name="pauseAtCut">The silence from the cut dictation's last word to the next one's first; zero at a cut inside a word.</param>
    public static (AudioSegment Kept, AudioSegment Left)? Split(AudioSegment cut, TimeSpan pauseAtCut, LengthCutOptions options)
    {
        if (pauseAtCut >= options.SentencePause) return null;
        var least = Math.Max(SamplesIn(options.MinPause), SamplesIn(pauseAtCut) + 1);
        var spans = cut.VoicedSpans;
        var pauses = Enumerable.Range(1, Math.Max(0, spans.Count - 1))
            .Select(i => (After: i - 1, Length: spans[i].Start - spans[i - 1].End, Middle: (spans[i].Start + spans[i - 1].End) / 2))
            .Where(p => p.Length >= least && p.Middle >= SamplesIn(options.MinKept) && cut.Samples.Length - p.Middle <= SamplesIn(options.MaxCarried))
            .ToList();
        if (pauses.Count == 0) return null;
        var longest = pauses.Max(p => p.Length);
        var at = pauses.Last(p => p.Length >= 0.75 * longest);

        var pause = TimeIn(at.Length);
        var kept = cut with
        {
            Samples = cut.Samples[..at.Middle],
            SpeechEnd = cut.StartTime + TimeIn(spans[at.After].End),
            PauseAfter = pause,
            EndReason = SegmentEndReason.MaxLengthAtPause,
            VoicedSpans = spans.Take(at.After + 1).ToList(),
        };
        var rest = cut with
        {
            Samples = cut.Samples[at.Middle..],
            StartSample = cut.StartSample + at.Middle,
            StartTime = cut.StartTime + TimeIn(at.Middle),
            SpeechStart = cut.StartTime + TimeIn(spans[at.After + 1].Start),
            PauseBefore = pause,
            ContinuesPrevious = true,
            VoicedSpans = spans.Skip(at.After + 1).Select(s => new SampleSpan(s.Start - at.Middle, s.Length)).ToList(),
        };
        return (kept, rest);
    }

    /// <summary>The next dictation with the carried audio in front of it. Its own times stay right: the carried part ends where it starts.</summary>
    public static AudioSegment Join(AudioSegment rest, AudioSegment next)
    {
        var startTime = next.StartTime - rest.Duration;
        return next with
        {
            Samples = [.. rest.Samples, .. next.Samples],
            StartSample = next.StartSample - rest.Samples.Length,
            StartTime = startTime,
            SpeechStart = startTime + (rest.SpeechStart - rest.StartTime),
            PauseBefore = rest.PauseBefore,
            ContinuesPrevious = true,
            VoicedSpans = [.. rest.VoicedSpans, .. next.VoicedSpans.Select(s => new SampleSpan(s.Start + rest.Samples.Length, s.Length))],
            SpeechLevelDbfs = Math.Max(rest.SpeechLevelDbfs, next.SpeechLevelDbfs),
            PeakDbfs = Math.Max(rest.PeakDbfs, next.PeakDbfs),
            NoiseFloorDbfs = rest.NoiseFloorDbfs,
        };
    }

    private static int SamplesIn(TimeSpan time) => (int)Math.Round(time.TotalSeconds * AudioSegment.SampleRate);

    private static TimeSpan TimeIn(int samples) => TimeSpan.FromSeconds(samples / (double)AudioSegment.SampleRate);

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
}

/// <summary>Audio <see cref="LengthCut"/> moved: taken over from the dictation before, and left to the one after.</summary>
public readonly record struct CarriedAudio(int InMs, int OutMs);
