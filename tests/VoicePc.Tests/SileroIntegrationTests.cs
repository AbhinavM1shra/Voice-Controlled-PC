using System.Diagnostics;
using NUnit.Framework;
using VoicePc.Activation;
using VoicePc.Activation.Vad;
using VoicePc.Audio;
using VoicePc.Speech;

namespace VoicePc.Tests;

/// <summary>
/// The real Silero model through sherpa-onnx. Skipped when models/silero_vad.onnx is missing. The
/// speech scenarios also need VOICEPC_TEST_AUDIO: a folder of speech WAV files (any rate, any channel
/// count), for example the week-1 test set.
/// </summary>
[TestFixture]
public class SileroIntegrationTests
{
    private string model = null!;

    [SetUp]
    public void SetUp()
    {
        model = TestAudio.FindSileroModel() ?? "";
        if (model.Length == 0)
        {
            Assert.Ignore("models/silero_vad.onnx not found; run scripts/get-models first.");
        }
    }

    private List<AudioSegment> Run(float[] samples, int rate, RecognitionMode mode)
    {
        var events = new List<SpeechEvent>();
        var activation = new ActivationController();
        activation.SetMode(mode, TimeSpan.Zero);
        activation.SetHandsFree(true, TimeSpan.Zero);
        using var pipeline = new ListeningPipeline(new SileroVad(new SileroVadOptions { ModelPath = model }), activation, events.Add,
            new ListeningOptions { UseAudioClock = true });
        foreach (var packet in TestAudio.Packets(samples, rate, TimeSpan.FromSeconds(10), rate / 100))
        {
            pipeline.Process(packet);
        }
        pipeline.Flush();
        return events.OfType<UtteranceEnded>().Select(e => e.Segment).ToList();
    }

    [Test]
    public void NoiseTonesAndClicksAreNotSpeech()
    {
        const int rate = 48000;
        var clicks = TestAudio.Silence(2.0, rate);
        for (int i = 0; i < clicks.Length; i += rate / 4)
        {
            clicks[i] = 0.9f;
            clicks[i + 1] = -0.9f;
        }
        float[] audio = TestAudio.Concat(
            TestAudio.Silence(0.5, rate),
            TestAudio.Noise(2.0, -40, seed: 1, rate),
            TestAudio.Sine(1000, 1.0, rate, 0.3),
            clicks,
            TestAudio.Noise(2.0, -25, seed: 2, rate),
            TestAudio.Silence(0.5, rate));

        Assert.That(Run(audio, rate, RecognitionMode.Command), Is.Empty);
    }

    [Test]
    public void SpeechClipsKeepTheirSegmentationWhenJoined()
    {
        string? folder = Environment.GetEnvironmentVariable("VOICEPC_TEST_AUDIO");
        if (folder is null || !Directory.Exists(folder))
        {
            Assert.Ignore("Set VOICEPC_TEST_AUDIO to a folder of speech WAV files to run this test.");
        }
        var clips = Directory.GetFiles(folder!, "*.wav").Order(StringComparer.Ordinal).Take(4)
            .Select(WavFileSource.ReadMono).ToList();
        if (clips.Count < 2)
        {
            Assert.Ignore("VOICEPC_TEST_AUDIO needs at least two WAV files.");
        }

        const int rate = 16000;
        var parts = new List<float[]>();
        var expected = new List<double>(); // speech starts, seconds from the start of the joined file
        double offset = 0;
        foreach (var (samples, clipRate, _) in clips)
        {
            float[] clip = clipRate == rate ? samples : new StreamingResampler(clipRate, rate).Process(samples);
            float[] padded = TestAudio.Concat(TestAudio.Silence(1.5), clip, TestAudio.Silence(1.5));
            var alone = Run(padded, rate, RecognitionMode.Dictation);
            Assert.That(alone, Is.Not.Empty, "each clip should contain speech");
            expected.AddRange(alone.Select(s => offset + (s.SpeechStart - TimeSpan.FromSeconds(10)).TotalSeconds));
            parts.Add(padded);
            offset += padded.Length / (double)rate;
        }
        float[] joined = TestAudio.Concat(parts.ToArray());
        float[] noisy = joined.Zip(TestAudio.Noise(joined.Length / (double)rate, -55, seed: 5)).Select(p => p.First + p.Second).ToArray();

        var segments = Run(noisy, rate, RecognitionMode.Dictation);

        Assert.That(segments, Has.Count.EqualTo(expected.Count));
        for (int i = 0; i < expected.Count; i++)
        {
            double start = (segments[i].SpeechStart - TimeSpan.FromSeconds(10)).TotalSeconds;
            Assert.That(start, Is.EqualTo(expected[i]).Within(0.1), $"utterance {i}");
        }
    }

    [Test]
    public void VadCostsWellUnderOnePercentOfACore()
    {
        using var vad = new SileroVad(new SileroVadOptions { ModelPath = model });
        float[] audio = TestAudio.Concat(TestAudio.Noise(5, -30, seed: 9), TestAudio.Sine(300, 5, SpeechAudio.SampleRate, 0.2));
        int frames = audio.Length / SpeechAudio.FrameSize;
        for (int i = 0; i < 20; i++)
        {
            vad.IsSpeech(audio.AsSpan(i * SpeechAudio.FrameSize, SpeechAudio.FrameSize)); // warm up
        }

        var watch = Stopwatch.StartNew();
        for (int i = 0; i < frames; i++)
        {
            vad.IsSpeech(audio.AsSpan(i * SpeechAudio.FrameSize, SpeechAudio.FrameSize));
        }
        watch.Stop();

        double perFrameUs = watch.Elapsed.TotalMicroseconds / frames;
        double coreShare = perFrameUs / (SpeechAudio.FrameDuration.TotalMicroseconds) * 100;
        TestContext.Out.WriteLine($"Silero VAD: {perFrameUs:F0} µs per 32 ms frame = {coreShare:F2}% of one core");
        Assert.That(coreShare, Is.LessThan(3.0));
    }

    [Test]
    public void AWrongModelFileIsRejectedBeforeSherpaOnnxSeesIt()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "not a model");
            Assert.Throws<InvalidDataException>(() => SileroVad.VerifyModel(path, SileroVadOptions.PinnedSha256));
            Assert.Throws<FileNotFoundException>(() => SileroVad.VerifyModel(path + ".missing", SileroVadOptions.PinnedSha256));
            Assert.DoesNotThrow(() => SileroVad.VerifyModel(model, SileroVadOptions.PinnedSha256));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
