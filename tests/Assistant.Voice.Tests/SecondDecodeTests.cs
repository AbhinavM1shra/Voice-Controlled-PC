using Assistant.Speech.VoicePc;
using VoicePc.Recognition;

namespace Assistant.Voice.Tests;

/// <summary>
/// Feedback experiment 1 (15 Dec 2026): in dictation, Block 4's decode is repeated without hotwords
/// so the two can be compared. The first decode is what Part 2 gets, always.
/// </summary>
public class SecondDecodeTests
{
    private static readonly string[] Hot = ["Word", "word"];

    private static RecognitionResult Result(string text) =>
        new(text, [new RecognizedToken("▁" + text.Trim(), 0, 0.1f, MathF.Log(0.9f))], TimeSpan.FromMilliseconds(40));

    private sealed class FakeRecognizer(Func<IReadOnlyList<string>?, RecognitionResult> decode) : ISegmentRecognizer
    {
        public int Decodes { get; private set; }

        public string Name => "fake";

        public bool SupportsHotwords => true;

        public RecognitionResult Recognize(float[] samples, IReadOnlyList<string>? hotwords = null)
        {
            Decodes++;
            return decode(hotwords);
        }

        public void Dispose()
        {
        }
    }

    private static FakeRecognizer Fake(string boosted = " Word", string plain = " world") =>
        new(hot => hot is { Count: > 0 } ? Result(boosted) : Result(plain));

    [Fact]
    public void Off_it_decodes_once()
    {
        var inner = Fake();
        using var second = new SecondDecode(inner);

        Assert.Equal(" Word", second.Recognize(new float[1600], Hot).Text);
        Assert.Equal(1, inner.Decodes);
        Assert.Null(second.Take(" Word"));
    }

    [Fact]
    public void On_it_decodes_again_without_hotwords_and_hands_that_over_once()
    {
        var inner = Fake();
        using var second = new SecondDecode(inner) { Enabled = true };

        var result = second.Recognize(new float[1600], Hot);

        Assert.Equal(" Word", result.Text); // Part 2 gets the first decode
        Assert.Equal(2, inner.Decodes);
        var taken = second.Take(" Word");
        Assert.NotNull(taken);
        Assert.Equal(" world", taken.Value.Plain.Text);
        Assert.Equal(["world"], SecondDecode.Words(taken.Value.Plain));
        Assert.Null(second.Take(" Word")); // once
    }

    [Fact]
    public void Without_hotwords_or_words_there_is_nothing_to_compare()
    {
        var inner = Fake(boosted: " .");
        using var second = new SecondDecode(inner) { Enabled = true };

        second.Recognize(new float[1600], null);
        second.Recognize(new float[1600], []);
        second.Recognize(new float[1600], Hot); // only punctuation heard

        Assert.Equal(3, inner.Decodes);
    }

    [Fact]
    public void A_failed_second_decode_never_costs_the_first()
    {
        var inner = new FakeRecognizer(hot => hot is { Count: > 0 } ? Result(" Word") : throw new InvalidOperationException("decoder"));
        using var second = new SecondDecode(inner) { Enabled = true };

        Assert.Equal(" Word", second.Recognize(new float[1600], Hot).Text);
        Assert.Null(second.Take(" Word"));
    }

    [Fact]
    public void Only_the_latest_few_wait_to_be_taken()
    {
        var count = 0;
        var inner = new FakeRecognizer(hot => hot is { Count: > 0 } ? Result($" w{count++}") : Result(" plain"));
        using var second = new SecondDecode(inner) { Enabled = true };

        for (var i = 0; i < SecondDecode.Keep + 2; i++) second.Recognize(new float[1600], Hot);

        Assert.Null(second.Take(" w0"));
        Assert.Null(second.Take(" w1"));
        Assert.NotNull(second.Take(" w2"));
        Assert.NotNull(second.Take($" w{SecondDecode.Keep + 1}"));
    }
}
