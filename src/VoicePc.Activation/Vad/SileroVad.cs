using System.Security.Cryptography;
using SherpaOnnx;
using VoicePc.Audio;

namespace VoicePc.Activation.Vad;

/// <summary>Settings for <see cref="SileroVad"/>.</summary>
public sealed record SileroVadOptions
{
    /// <summary>Silero VAD v6.3 from the official <c>silero-vad</c> 6.3 package (MIT). Fetched by scripts/get-models.*.</summary>
    public const string PinnedSha256 = "f6f4407b41e05e277e7f5cfd9b9ae957b1dfe763c6076a934734c0b448e09b31";

    public required string ModelPath { get; init; }

    /// <summary>
    /// Expected SHA-256 of the model, or null to skip the check. sherpa-onnx terminates the whole
    /// process when a model fails its checks, so a wrong or truncated file must be caught here first.
    /// </summary>
    public string? ExpectedSha256 { get; init; } = PinnedSha256;

    /// <summary>Speech probability threshold. 0.5 is the Silero, LiveKit and OpenAI default; speech then continues while the probability stays above threshold − 0.15.</summary>
    public float Threshold { get; init; } = 0.5f;
}

/// <summary>
/// Silero VAD through sherpa-onnx (architecture doc: "Silero VAD (MIT) through sherpa-onnx
/// (Apache-2.0)"), used as a per-frame classifier; <see cref="Endpointing.Endpointer"/> applies the
/// timing rules, because they change with the recognition mode while sherpa-onnx fixes its own
/// durations when the detector is created.
/// </summary>
/// <remarks>
/// <para>Measured against the official Silero model run frame by frame in onnxruntime: with the
/// settings below, sherpa-onnx reports speech one frame after the model's probability first crosses
/// the threshold and stops one frame after it falls below the hysteresis threshold.</para>
/// <para>Two sherpa-onnx details matter: its C API replaces a zero min-silence or min-speech duration
/// with its defaults (0.5 s and 0.25 s), so tiny positive values are used; and Silero v5/v6 windows
/// carry 64 samples of context, so the detector is primed with 64 zeros to align its windows with
/// our 512-sample frames.</para>
/// </remarks>
public sealed class SileroVad : IFrameVad
{
    private const int ContextSamples = 64;
    private readonly VoiceActivityDetector detector;
    private readonly float[] buffer = new float[SpeechAudio.FrameSize];
    private readonly float[] priming = new float[ContextSamples];

    public SileroVad(SileroVadOptions options)
    {
        VerifyModel(options.ModelPath, options.ExpectedSha256);

        var config = new VadModelConfig();
        config.SileroVad.Model = options.ModelPath;
        config.SileroVad.Threshold = options.Threshold;
        config.SileroVad.MinSilenceDuration = 0.001f; // see remarks: 0 would become 0.5 s
        config.SileroVad.MinSpeechDuration = 0.001f;  // 0 would become 0.25 s
        config.SileroVad.MaxSpeechDuration = 3600f;   // never let sherpa-onnx force a split; the endpointer does it
        config.SileroVad.WindowSize = SpeechAudio.FrameSize;
        config.SampleRate = SpeechAudio.SampleRate;
        config.NumThreads = 1;
        config.Provider = "cpu";
        config.Debug = 0;
        detector = new VoiceActivityDetector(config, 30);
        detector.AcceptWaveform(priming);
    }

    public int OnsetLagFrames => 1;

    public int HangoverFrames => 1;

    public bool IsSpeech(ReadOnlySpan<float> frame)
    {
        if (frame.Length != SpeechAudio.FrameSize)
        {
            throw new ArgumentException($"Expected {SpeechAudio.FrameSize} samples.", nameof(frame));
        }
        frame.CopyTo(buffer);
        detector.AcceptWaveform(buffer);
        bool speech = detector.IsSpeechDetected();
        if (!detector.IsEmpty())
        {
            detector.Clear(); // we do not use sherpa-onnx's own segments
        }
        return speech;
    }

    public void Reset()
    {
        detector.Reset();
        detector.AcceptWaveform(priming);
    }

    public void Dispose() => detector.Dispose();

    /// <summary>Checks the model file exists and matches the pinned hash.</summary>
    public static void VerifyModel(string path, string? expectedSha256)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"Silero VAD model not found at '{path}'. Run scripts/get-models.ps1 (Windows) or scripts/get-models.sh.", path);
        }
        if (expectedSha256 is null)
        {
            return;
        }
        using var stream = File.OpenRead(path);
        string actual = Convert.ToHexStringLower(SHA256.HashData(stream));
        if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"'{path}' has SHA-256 {actual}, expected {expectedSha256}. Re-run scripts/get-models, or pass the new hash if you changed the model on purpose.");
        }
    }
}
