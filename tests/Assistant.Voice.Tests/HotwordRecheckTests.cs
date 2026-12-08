using Assistant.Speech.VoicePc;
using VoicePc.Recognition;

namespace Assistant.Voice.Tests;

/// <summary>
/// Block 4's recheck of a boosted decode, on the field test's own example: "close app" heard
/// right with hotwords, but "▁a" 0.01 "pp" 0.15 gives "app" 0.04; without them "▁app" is 0.67.
/// </summary>
public class HotwordRecheckTests
{
    private static readonly string[] Hot = ["close app", "Close app"];

    private static RecognizedToken T(string text, float prob) => new(text, 0, 0.08f, MathF.Log(prob));

    private static RecognitionResult Result(string text, params RecognizedToken[] tokens) => new(text, tokens, TimeSpan.FromMilliseconds(50));

    private static readonly RecognitionResult BoostedCloseApp =
        Result(" Close app.", T("▁C", 0.79f), T("l", 1f), T("ose", 0.98f), T("▁a", 0.01f), T("pp", 0.15f), T(".", 0.53f));

    private static readonly RecognitionResult PlainCloseApp =
        Result(" Close app.", T("▁C", 0.79f), T("l", 1f), T("ose", 0.99f), T("▁app", 0.67f), T(".", 0.47f));

    /// <summary>Gives one result with hotwords and another without, and counts the decodes.</summary>
    private sealed class FakeRecognizer(RecognitionResult boosted, RecognitionResult plain) : ISegmentRecognizer
    {
        public int Decodes { get; private set; }

        public string Name => "fake";

        public bool SupportsHotwords => true;

        public RecognitionResult Recognize(float[] samples, IReadOnlyList<string>? hotwords = null)
        {
            Decodes++;
            return hotwords is { Count: > 0 } ? boosted : plain;
        }

        public void Dispose()
        {
        }
    }

    private static IReadOnlyList<float?> Confidences(RecognitionResult result) => TranscriptBuilder.Words(result).Select(w => w.Confidence).ToList();

    [Fact]
    public void The_same_words_without_hotwords_give_each_word_its_better_confidence()
    {
        var inner = new FakeRecognizer(BoostedCloseApp, PlainCloseApp);
        using var recheck = new HotwordRecheck(inner, recheckBelow: 0.85);
        bool? same = null;
        recheck.Rechecked += (s, _) => same = s;

        var result = recheck.Recognize(new float[16000], Hot);

        Assert.Equal(2, inner.Decodes);
        Assert.True(same);
        Assert.Equal(" Close app.", result.Text); // the boosted words and casing stay
        var confidences = Confidences(result);
        Assert.Equal(0.92, confidences[0]!.Value, 2); // "Close": max(0.92, 0.92)
        Assert.Equal(0.67, confidences[1]!.Value, 2); // "app.": was 0.04
        Assert.Equal(TimeSpan.FromMilliseconds(100), result.DecodeTime);
    }

    [Fact]
    public void Other_words_without_hotwords_leave_the_boosted_result_as_it_is()
    {
        var plain = Result(" Go to send items.", T("▁G", 0.98f), T("o", 1f), T("▁to", 1f), T("▁se", 0.73f), T("nd", 1f), T("▁it", 1f), T("em", 1f), T("s", 1f));
        var boosted = Result(" Go to Sent Items.", T("▁G", 0.98f), T("o", 1f), T("▁to", 1f), T("▁S", 0.05f), T("ent", 0.66f), T("▁It", 0.84f), T("em", 1f), T("s", 1f));
        using var recheck = new HotwordRecheck(new FakeRecognizer(boosted, plain), 0.85);
        bool? same = null;
        recheck.Rechecked += (s, _) => same = s;

        var result = recheck.Recognize(new float[16000], ["Sent Items"]);

        Assert.False(same);
        Assert.Equal(boosted.Tokens, result.Tokens);
    }

    [Fact]
    public void A_confident_boosted_decode_is_not_decoded_again()
    {
        var confident = Result(" Click Attach File.", T("▁C", 1f), T("lick", 1f), T("▁Att", 0.96f), T("ach", 1f), T("▁File", 0.97f));
        var inner = new FakeRecognizer(confident, PlainCloseApp);
        using var recheck = new HotwordRecheck(inner, 0.85);

        Assert.Same(confident, recheck.Recognize(new float[16000], Hot));
        Assert.Equal(1, inner.Decodes);
    }

    [Fact]
    public void Without_hotwords_there_is_nothing_to_recheck()
    {
        var inner = new FakeRecognizer(BoostedCloseApp, PlainCloseApp);
        using var recheck = new HotwordRecheck(inner, 0.85);

        recheck.Recognize(new float[16000], null);
        recheck.Recognize(new float[16000], []);

        Assert.Equal(2, inner.Decodes);
    }

    [Fact]
    public void Long_dictation_is_decoded_once()
    {
        var tokens = Enumerable.Range(0, 7).Select(_ => T("▁word", 0.5f)).ToArray();
        var inner = new FakeRecognizer(Result(" word word word word word word word", tokens), PlainCloseApp);
        using var recheck = new HotwordRecheck(inner, 0.85);

        recheck.Recognize(new float[16000], Hot);

        Assert.Equal(1, inner.Decodes);
    }

    [Fact]
    public void Case_and_punctuation_do_not_make_words_different()
    {
        var a = TranscriptBuilder.Words(Result(" Switch to Word.", T("▁S", 1f), T("witch", 1f), T("▁to", 1f), T("▁W", 0.35f), T("ord", 1f), T(".", 0.85f)));
        var b = TranscriptBuilder.Words(Result(" Switch to word", T("▁S", 1f), T("witch", 1f), T("▁to", 1f), T("▁wor", 0.65f), T("d", 1f)));

        Assert.True(HotwordRecheck.SameWords(a, b));
    }

    [Fact]
    public void Raise_leaves_a_result_alone_when_its_words_cannot_be_lined_up()
    {
        // His builder makes the leading "-" a word of its own (with no confidence); this does not.
        var odd = Result(" - yes", T("▁-", 0.9f), T("▁yes", 0.5f));

        var raised = HotwordRecheck.Raise(odd, [0.9f, 0.9f]);

        Assert.Same(odd, raised);
    }
}
