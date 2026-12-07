using SherpaOnnx;
using VoicePc.Recognition.Models;

namespace VoicePc.Recognition.Sherpa;

/// <summary>Settings for <see cref="SherpaStreamingRecognizer"/>.</summary>
public sealed record SherpaStreamingOptions
{
    public required ModelFiles Model { get; init; }

    /// <summary>
    /// Decoder threads. One is enough for captions: the 80 ms FastConformer ran at 0.48× real time
    /// on one 2.1 GHz Xeon thread here, and a laptop P-core is faster.
    /// </summary>
    public int NumThreads { get; init; } = 1;

    /// <summary>Let ONNX Runtime's worker threads spin (its default). Off: see <see cref="SherpaProvider"/>.</summary>
    public bool AllowSpinning { get; init; }
}

/// <summary>
/// A sherpa-onnx streaming recogniser for live captions (architecture doc, Layer 3 "Streaming loop":
/// feed 16 kHz frames, show partial lines, finalise at the VAD endpoint). Endpointing stays with
/// Layer 2, so sherpa-onnx's own endpoint rules are off.
/// </summary>
public sealed class SherpaStreamingRecognizer : IStreamingRecognizer
{
    private readonly OnlineRecognizer recognizer;

    public SherpaStreamingRecognizer(SherpaStreamingOptions options)
    {
        var spec = options.Model.Spec;
        if (spec.Kind != ModelKind.NemoStreamingTransducer)
        {
            throw new NotSupportedException($"{spec.Name} is not a streaming model.");
        }
        options.Model.EnsurePresent();
        var config = new OnlineRecognizerConfig();
        config.FeatConfig.SampleRate = 16000;
        config.ModelConfig.Transducer.Encoder = options.Model.Path(spec.Encoder!);
        config.ModelConfig.Transducer.Decoder = options.Model.Path(spec.Decoder!);
        config.ModelConfig.Transducer.Joiner = options.Model.Path(spec.Joiner!);
        config.ModelConfig.Tokens = options.Model.Path(spec.Tokens);
        config.ModelConfig.NumThreads = options.NumThreads;
        config.ModelConfig.Provider = SherpaProvider.Cpu(options.AllowSpinning);
        config.ModelConfig.Debug = 0;
        config.DecodingMethod = "greedy_search";
        config.EnableEndpoint = 0;
        recognizer = new OnlineRecognizer(config);
        Name = spec.Name;
    }

    public string Name { get; }

    public IStreamingSession StartSession() => new Session(recognizer);

    public void Dispose() => recognizer.Dispose();

    private sealed class Session(OnlineRecognizer recognizer) : IStreamingSession
    {
        private readonly OnlineStream stream = recognizer.CreateStream();
        private string text = "";

        public string Accept(float[] samples)
        {
            stream.AcceptWaveform(16000, samples);
            DecodeReady();
            return text;
        }

        public string Finish()
        {
            // Trailing padding lets the last chunk through the cache-aware encoder (sherpa-onnx's
            // examples feed 0.66 s of zeros before input_finished for the same reason).
            stream.AcceptWaveform(16000, new float[16000 * 66 / 100]);
            stream.InputFinished();
            DecodeReady();
            return text;
        }

        public void Dispose() => stream.Dispose();

        private void DecodeReady()
        {
            bool decoded = false;
            while (recognizer.IsReady(stream))
            {
                recognizer.Decode(stream);
                decoded = true;
            }
            if (decoded)
            {
                text = recognizer.GetResult(stream).Text.Trim();
            }
        }
    }
}
