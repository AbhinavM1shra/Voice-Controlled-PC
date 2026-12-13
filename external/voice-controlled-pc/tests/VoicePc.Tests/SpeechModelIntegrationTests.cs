using System.Diagnostics;
using NUnit.Framework;
using VoicePc.Activation;
using VoicePc.Activation.Vad;
using VoicePc.Audio;
using VoicePc.Recognition;
using VoicePc.Recognition.Models;
using VoicePc.Recognition.Sherpa;
using VoicePc.Routing;
using VoicePc.Speech;

namespace VoicePc.Tests;

/// <summary>
/// Layers 3–4 with the real models through sherpa-onnx. Each test is skipped when its model is not
/// under models/ (or $VOICEPC_MODELS); run scripts/get-models to fetch them. The audio is the sample
/// recording that ships inside each model package, so no other test data is needed.
/// </summary>
[TestFixture]
public class SpeechModelIntegrationTests
{
    private static ModelFiles Require(ModelSpec spec)
    {
        var files = TestAudio.FindModel(spec);
        if (files is null)
        {
            Assert.Ignore($"{spec.Folder} not found; run scripts/get-models first.");
        }
        return files!;
    }

    private static float[] Read(string path)
    {
        var (samples, rate, _) = WavFileSource.ReadMono(path);
        return rate == 16000 ? samples : new StreamingResampler(rate, 16000).Process(samples);
    }

    [Test]
    public void ParakeetTranscribesWithWordTimingsAndConfidence()
    {
        var files = Require(ModelCatalog.ParakeetTdtV2Int8);
        using var recognizer = new SherpaOfflineRecognizer(new SherpaOfflineOptions { Model = files, NumThreads = 2 });
        float[] audio = Read(Path.Combine(files.Directory, "test_wavs", "0.wav"));
        recognizer.Recognize(audio); // warm-up
        var watch = Stopwatch.StartNew();
        var result = recognizer.Recognize(audio);
        watch.Stop();
        var words = TranscriptBuilder.Words(result);
        TestContext.Out.WriteLine($"Parakeet: \"{result.Text}\" in {watch.ElapsedMilliseconds} ms for {audio.Length / 16000.0:F1} s of audio");

        Assert.That(result.Text.ToLowerInvariant(), Does.Contain("old portrait"));
        Assert.That(words.Count, Is.GreaterThan(15));
        Assert.That(words.Zip(words.Skip(1)).All(p => p.First.Start <= p.Second.Start), Is.True, "word times ascend");
        Assert.That(words[^1].End.TotalSeconds, Is.InRange(5.0, audio.Length / 16000.0 + 0.1));
        Assert.That(TranscriptBuilder.Confidence(words)!.Value, Is.GreaterThan(0.5f));
    }

    [Test]
    public void ParakeetAcceptsPerUtteranceHotwords()
    {
        var files = Require(ModelCatalog.ParakeetTdtV2Int8);
        using var recognizer = new SherpaOfflineRecognizer(new SherpaOfflineOptions { Model = files, NumThreads = 2, EnableHotwords = true });
        Assert.That(recognizer.SupportsHotwords, Is.True);
        Assert.That(File.Exists(Path.Combine(files.Directory, BpeVocab.FileName)) || Directory.GetFiles(Path.GetTempPath(), "voicepc-*bpe.vocab").Length > 0, Is.True);
        float[] audio = Read(Path.Combine(files.Directory, "test_wavs", "0.wav"));
        var plain = recognizer.Recognize(audio);
        var biased = recognizer.Recognize(audio, ["Phoebe", "old portrait", "Microsoft Edge"]);
        TestContext.Out.WriteLine($"beam: \"{plain.Text}\"\nbiased: \"{biased.Text}\"");
        Assert.That(biased.Text.ToLowerInvariant(), Does.Contain("portrait"));
        Assert.That(biased.Tokens.All(t => t.LogProb is not null), Is.True);
    }

    [Test]
    public void TheStreamingModelProducesLiveText()
    {
        var files = Require(ModelCatalog.FastConformerStreaming80ms);
        using var recognizer = new SherpaStreamingRecognizer(new SherpaStreamingOptions { Model = files });
        float[] audio = Read(Path.Combine(files.Directory, "test_wavs", "0.wav"));
        using var session = recognizer.StartSession();
        var partials = new List<string>();
        for (int offset = 0; offset < audio.Length; offset += 640)
        {
            string text = session.Accept(audio.AsSpan(offset, Math.Min(640, audio.Length - offset)).ToArray());
            if (partials.Count == 0 || partials[^1] != text)
            {
                partials.Add(text);
            }
        }
        string final = session.Finish();
        TestContext.Out.WriteLine($"{partials.Count} distinct partials; final \"{final}\"");
        Assert.That(partials.Count, Is.GreaterThan(5), "text grows while audio arrives");
        Assert.That(final, Does.Contain("nightfall"));
    }

    [Test]
    public async Task Layers1To4RunEndToEndOnARecording()
    {
        string? silero = TestAudio.FindSileroModel();
        if (silero is null)
        {
            Assert.Ignore("models/silero_vad.onnx not found.");
        }
        var parakeet = Require(ModelCatalog.ParakeetTdtV2Int8);
        var streaming = TestAudio.FindModel(ModelCatalog.FastConformerStreaming80ms);
        string wav = Path.Combine(streaming?.Directory ?? parakeet.Directory, "test_wavs", "0.wav");

        var activation = new ActivationController();
        activation.SetMode(RecognitionMode.Dictation, TimeSpan.Zero);
        activation.SetHandsFree(true, TimeSpan.Zero);
        using var final = new SherpaOfflineRecognizer(new SherpaOfflineOptions { Model = parakeet, NumThreads = 2 });
        using IStreamingRecognizer? live = streaming is null ? null : new SherpaStreamingRecognizer(new SherpaStreamingOptions { Model = streaming });
        await using var listening = new ListeningHost(new WavFileSource(wav), new SileroVad(new SileroVadOptions { ModelPath = silero! }),
            activation, new ListeningOptions { UseAudioClock = true });
        await using var recognition = new RecognitionHost(listening.Events, final, live, options: new RecognitionOptions { UseAudioClock = true });
        await using var routing = new RoutingHost(recognition.Events, activation, TestGrammar.Create(),
            new RoutingOptions { StartMode = RecognitionMode.Dictation, FollowFocus = false }, useEventTime: true);
        routing.Start();
        recognition.Start();
        listening.Start();

        var events = new List<SpeechEvent>();
        await foreach (var e in routing.Events.ReadAllAsync())
        {
            events.Add(e);
        }

        var finals = events.OfType<TranscriptFinal>().ToList();
        var text = string.Join(' ', events.OfType<DictationTextRoute>().Select(r => r.Text));
        TestContext.Out.WriteLine($"{finals.Count} final(s): {text}");
        Assert.That(finals, Is.Not.Empty);
        Assert.That(text.ToLowerInvariant(), Does.Contain("nightfall"));
        Assert.That(events.OfType<RecognitionError>(), Is.Empty);
        Assert.That(events.OfType<RoutingModeChanged>().First().Mode, Is.EqualTo(RecognitionMode.Dictation));
    }
}
