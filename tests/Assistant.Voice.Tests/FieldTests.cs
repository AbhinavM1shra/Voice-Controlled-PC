using Assistant.Field;

namespace Assistant.Voice.Tests;

/// <summary>The field test's own parts (Assistant.Field): the clips it writes and reads, and how it explains a miss.</summary>
public class FieldTests
{
    private static Heard HeardAs(string text, double confidence) => new(text, confidence, [], 1000, 50, 10);

    [Theory]
    [InlineData("click send", "Click send.", "ok", null, true)]
    [InlineData("click sent", "Click Cent.", "misheard", "x", true)]
    [InlineData("scroll up 2", "Scroll up two.", "spoken_only", "x", true)]
    [InlineData("close app", "Close app.", "not_confident", "x", true)]
    [InlineData("show me my sent items", "Show me my sent items.", "also_typed", "x", false)]
    public void A_miss_is_explained_in_order(string said, string heard, string cause, string? problem, bool typedMatched)
    {
        var confidence = cause == "not_confident" ? 0.04 : 0.95;

        Assert.Equal(cause, Causes.Of(said, HeardAs(heard, confidence), problem, typedMatched, confident: 0.85));
    }

    [Fact]
    public void Pauses_become_silences_and_words_are_escaped()
    {
        Assert.Equal($"new line<silence msec=\"{Tts.PauseMs}\"/>thanks &amp; bye", Tts.Xml("new line / thanks & bye"));
    }

    [Fact]
    public void A_clip_is_read_with_silence_around_it()
    {
        var path = Path.Combine(Path.GetTempPath(), $"field-test-{Guid.NewGuid():N}.wav");
        try
        {
            File.WriteAllBytes(path, Wav(16000, 1, [16384, -32768]));

            var samples = Tts.ReadWav(path, padMs: 10);

            Assert.Equal(160 + 2 + 160, samples.Length);
            Assert.Equal(0.5f, samples[160]);
            Assert.Equal(-1f, samples[161]);
            Assert.Equal(0f, samples[0]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_clip_in_another_format_is_refused()
    {
        var path = Path.Combine(Path.GetTempPath(), $"field-test-{Guid.NewGuid():N}.wav");
        try
        {
            File.WriteAllBytes(path, Wav(44100, 2, [0, 0]));

            Assert.Throws<InvalidDataException>(() => Tts.ReadWav(path, 0));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static byte[] Wav(int rate, short channels, short[] samples)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write("RIFF"u8);
        w.Write(36 + samples.Length * 2);
        w.Write("WAVE"u8);
        w.Write("fmt "u8);
        w.Write(16);
        w.Write((short)1);
        w.Write(channels);
        w.Write(rate);
        w.Write(rate * channels * 2);
        w.Write((short)(channels * 2));
        w.Write((short)16);
        w.Write("data"u8);
        w.Write(samples.Length * 2);
        foreach (var s in samples) w.Write(s);
        w.Flush();
        return stream.ToArray();
    }
}
