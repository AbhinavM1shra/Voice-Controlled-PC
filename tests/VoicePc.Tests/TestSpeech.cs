using VoicePc.Speech;

namespace VoicePc.Tests;

/// <summary>Builders for Layer 3 and 4 tests: segments with chosen pauses and transcripts with word timings.</summary>
internal static class TestSpeech
{
    private static long nextId = 1;

    /// <summary>A segment like Layer 2 emits, with the pauses and voiced spans the router looks at.</summary>
    public static AudioSegment Segment(
        RecognitionMode mode = RecognitionMode.Command,
        double pauseBefore = 2.0,
        double pauseAfter = 0.8,
        SegmentEndReason end = SegmentEndReason.Pause,
        ActivationTrigger trigger = ActivationTrigger.HandsFree,
        bool shift = false,
        bool continues = false,
        long activation = 1,
        double seconds = 2.0,
        (double Start, double End)[]? voiced = null,
        float speechDbfs = -20f)
    {
        long id = Interlocked.Increment(ref nextId);
        var start = TimeSpan.FromSeconds(100 + id * 10);
        var spans = (voiced ?? [(0.3, seconds - 0.15)])
            .Select(v => new SampleSpan((int)(v.Start * 16000), (int)((v.End - v.Start) * 16000))).ToList();
        return new AudioSegment
        {
            Id = id,
            ActivationId = activation,
            Samples = new float[(int)(seconds * 16000)],
            StartSample = 0,
            StartTime = start,
            SpeechStart = start + TimeSpan.FromSeconds(spans[0].Start / 16000.0),
            SpeechEnd = start + TimeSpan.FromSeconds(spans[^1].End / 16000.0),
            PauseBefore = TimeSpan.FromSeconds(pauseBefore),
            PauseAfter = TimeSpan.FromSeconds(pauseAfter),
            Trigger = trigger,
            ShiftHeld = shift,
            Mode = mode,
            EndReason = end,
            ContinuesPrevious = continues,
            VoicedSpans = spans,
            SpeechLevelDbfs = speechDbfs,
            PeakDbfs = -6f,
            NoiseFloorDbfs = -70f,
            EmittedAt = start + TimeSpan.FromSeconds(seconds + 0.3),
        };
    }

    /// <summary>A final transcript; words are spread evenly over the voiced audio unless given.</summary>
    public static TranscriptFinal Final(string text, AudioSegment segment, float? confidence = 0.95f, IReadOnlyList<TranscriptWord>? words = null)
    {
        if (words is null)
        {
            var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            double start = segment.VoicedSpans[0].Start / 16000.0;
            double end = segment.VoicedSpans[^1].End / 16000.0;
            double each = parts.Length == 0 ? 0 : (end - start) / parts.Length;
            words = parts.Select((w, i) => new TranscriptWord(w, TimeSpan.FromSeconds(start + i * each),
                TimeSpan.FromSeconds(start + (i + 1) * each), confidence)).ToList();
        }
        var transcript = new Transcript { Text = text, Words = words, Confidence = confidence, Model = "test" };
        return new TranscriptFinal(segment.EmittedAt, segment, transcript);
    }

    /// <summary>Words at explicit times (seconds from the segment start).</summary>
    public static List<TranscriptWord> Words(params (string Text, double Start, double End)[] words) =>
        words.Select(w => new TranscriptWord(w.Text, TimeSpan.FromSeconds(w.Start), TimeSpan.FromSeconds(w.End), 0.95f)).ToList();
}
