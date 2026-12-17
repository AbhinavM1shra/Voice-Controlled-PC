using System.Collections.Concurrent;
using System.Threading.Channels;
using VoicePc;
using VoicePc.Recognition;
using VoicePc.Speech;

namespace Assistant.Speech.VoicePc;

/// <summary>Settings for <see cref="LengthCut"/>.</summary>
public sealed record LengthCutOptions
{
    /// <summary>A pause this long at the cut is a sentence's end: the cut stays where it is.</summary>
    public TimeSpan SentencePause { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// The shortest pause the cut is moved to when no sentence's end was heard. Shorter ones are often inside a word:
    /// the closed lips of the p in "laptop" (17 Dec 2026, measured on steady speech: they did more harm than good).
    /// </summary>
    public TimeSpan MinPause { get; init; } = TimeSpan.FromMilliseconds(150);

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
/// limit to the end of a sentence, or else to a pause. Block 2 cuts a dictation at the first 200 ms pause after 15 s,
/// and at 20 s wherever it is, so the cut can fall inside a sentence. No audio is lost there, but words
/// are: Parakeet drops an unfinished piece of a sentence at the end of one utterance or the start of the
/// next ("on the second floor of B | four zero two. One of them said" came back without "four zero two").
/// So when speech goes on after such a cut, this takes the audio after the last sentence's end out of the cut
/// dictation and puts it in front of the next one. Each sample still ends up in exactly one dictation.
/// In steady speech no pause shows where a sentence ends (live run 17 Dec 2026: cut inside "canteen", typed "Candy"),
/// so the recogniser is asked: the last 10 s of a cut dictation are decoded once more just for that.
/// Sits between his ListeningHost and his RecognitionHost; dictation mode only; audio stays in memory.
/// </summary>
public sealed class LengthCut
{
    private readonly ChannelReader<SpeechEvent> _input;
    private readonly LengthCutOptions _options;
    private readonly Func<float[], IReadOnlyList<TranscriptWord>>? _hear;
    private readonly Channel<SpeechEvent> _output = Channel.CreateUnbounded<SpeechEvent>(new UnboundedChannelOptions { SingleWriter = true });
    private readonly ConcurrentDictionary<long, CarriedAudio> _carried = new();
    private UtteranceEnded? _held;
    private TimeSpan _heldUntil;
    private (long UtteranceId, AudioSegment Audio)? _rest;

    /// <param name="hear">
    /// Decodes audio into words with times: how the end of a sentence is found in steady speech, where no pause shows
    /// it. Null: by pauses only.
    /// </param>
    public LengthCut(ChannelReader<SpeechEvent> input, LengthCutOptions? options = null, Func<float[], IReadOnlyList<TranscriptWord>>? hear = null)
    {
        _hear = hear;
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
            && Split(cut, next.SpeechStart - cut.SpeechEnd, _options, _hear) is var (kept, rest))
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
    /// The cut dictation up to the last sentence's end, and the rest; null when the cut is best where it is. The end is
    /// the one the recogniser hears (<paramref name="hear"/>). When it hears none, the last good pause: the last one
    /// nearly as long as the longest near the end, since sentences are apart by more than words are, and the later it
    /// is, the less is decoded later.
    /// </summary>
    /// <param name="pauseAtCut">The silence from the cut dictation's last word to the next one's first; zero at a cut inside a word.</param>
    public static (AudioSegment Kept, AudioSegment Left)? Split(AudioSegment cut, TimeSpan pauseAtCut, LengthCutOptions options,
        Func<float[], IReadOnlyList<TranscriptWord>>? hear = null)
    {
        if (pauseAtCut >= options.SentencePause) return null;
        if (hear is not null && SentenceEnd(cut, options, hear) is { } end) return At(cut, end, TimeSpan.Zero);
        var least = Math.Max(SamplesIn(options.MinPause), SamplesIn(pauseAtCut) + 1);
        var spans = cut.VoicedSpans;
        var pauses = Enumerable.Range(1, Math.Max(0, spans.Count - 1))
            .Select(i => (After: i - 1, Length: spans[i].Start - spans[i - 1].End, Middle: (spans[i].Start + spans[i - 1].End) / 2))
            .Where(p => p.Length >= least && p.Middle >= SamplesIn(options.MinKept) && cut.Samples.Length - p.Middle <= SamplesIn(options.MaxCarried))
            .ToList();
        if (pauses.Count == 0) return null;
        var longest = pauses.Max(p => p.Length);
        var at = pauses.Last(p => p.Length >= 0.75 * longest);
        return At(cut, at.Middle, TimeIn(at.Length));
    }

    /// <summary>
    /// Where the last sentence but one ends in the part that may be moved, as the recogniser punctuates it; null when
    /// it hears no end there. Word times are good to about 80 ms, so the cut goes to the quietest point around them.
    /// </summary>
    private static int? SentenceEnd(AudioSegment cut, LengthCutOptions options, Func<float[], IReadOnlyList<TranscriptWord>> hear)
    {
        var from = Math.Max(SamplesIn(options.MinKept), cut.Samples.Length - SamplesIn(options.MaxCarried));
        if (from >= cut.Samples.Length) return null;
        IReadOnlyList<TranscriptWord> words;
        try
        {
            // As loud as Block 3 makes it for the real decode.
            words = hear(GainNormalizer.Normalize(cut.Samples[from..], cut.SpeechLevelDbfs).Samples);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return null; // the extra decode never costs the dictation itself
        }
        for (var k = words.Count - 2; k >= 0; k--)
        {
            if (!EndsSentence(words[k].Text, words[k + 1].Text)) continue;
            var first = Math.Max(0, from + SamplesIn(words[k].End) - Around);
            var last = Math.Min(cut.Samples.Length, from + SamplesIn(words[k + 1].Start) + Around);
            return Quietest(cut.Samples, Math.Min(first, last - 1), last);
        }
        return null;
    }

    /// <summary>How far around the recogniser's word times the quietest point is looked for (100 ms).</summary>
    private const int Around = AudioSegment.SampleRate / 10;

    private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase) { "dr.", "mr.", "mrs.", "ms.", "st.", "no.", "vs.", "etc.", "e.g.", "i.e." };

    /// <summary>"hall." before "Please": a full stop, question or exclamation mark, then a word that starts a sentence. Not "Dr. Sandeep" or "9 p.m. on".</summary>
    public static bool EndsSentence(string word, string next) =>
        word.Length > 1 && word[^1] is '.' or '?' or '!' && !Abbreviations.Contains(word) && next.Length > 0 && (char.IsUpper(next[0]) || char.IsDigit(next[0]));

    /// <summary>The middle of the quietest 30 ms between two samples.</summary>
    private static int Quietest(float[] samples, int from, int to)
    {
        var window = Math.Min(AudioSegment.SampleRate * 30 / 1000, to - from);
        double energy = 0;
        for (var i = from; i < from + window; i++) energy += samples[i] * samples[i];
        var (best, least) = (from, energy);
        for (var start = from + 1; start + window <= to; start++)
        {
            energy += samples[start + window - 1] * samples[start + window - 1] - samples[start - 1] * samples[start - 1];
            if (energy < least) (best, least) = (start, energy);
        }
        return best + window / 2;
    }

    /// <summary>The segment cut in two at a sample: in a pause, or inside a voiced stretch.</summary>
    private static (AudioSegment Kept, AudioSegment Left)? At(AudioSegment cut, int at, TimeSpan pause)
    {
        var before = cut.VoicedSpans.Where(s => s.Start < at).Select(s => new SampleSpan(s.Start, Math.Min(s.End, at) - s.Start)).ToList();
        var after = cut.VoicedSpans.Where(s => s.End > at).Select(s => new SampleSpan(Math.Max(s.Start, at) - at, s.End - Math.Max(s.Start, at))).ToList();
        if (before.Count == 0 || after.Count == 0) return null; // no speech on one side
        var kept = cut with
        {
            Samples = cut.Samples[..at],
            SpeechEnd = cut.StartTime + TimeIn(before[^1].End),
            PauseAfter = pause,
            EndReason = SegmentEndReason.MaxLengthAtPause,
            VoicedSpans = before,
        };
        var rest = cut with
        {
            Samples = cut.Samples[at..],
            StartSample = cut.StartSample + at,
            StartTime = cut.StartTime + TimeIn(at),
            SpeechStart = cut.StartTime + TimeIn(at + after[0].Start),
            PauseBefore = pause,
            ContinuesPrevious = true,
            VoicedSpans = after,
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
