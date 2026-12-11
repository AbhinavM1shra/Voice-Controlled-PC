using VoicePc.Activation.Vad;
using VoicePc.Audio;

namespace VoicePc.Tests;

/// <summary>Signal generators and helpers shared by the tests.</summary>
internal static class TestAudio
{
    public static float[] Sine(double frequency, double seconds, int rate, double amplitude = 0.5)
    {
        var x = new float[(int)Math.Round(seconds * rate)];
        for (int i = 0; i < x.Length; i++)
        {
            x[i] = (float)(amplitude * Math.Sin(2 * Math.PI * frequency * i / rate));
        }
        return x;
    }

    public static float[] Silence(double seconds, int rate = SpeechAudio.SampleRate) => new float[(int)Math.Round(seconds * rate)];

    public static float[] Noise(double seconds, double rmsDbfs, int seed, int rate = SpeechAudio.SampleRate)
    {
        var random = new Random(seed);
        double scale = Math.Pow(10, rmsDbfs / 20) * Math.Sqrt(3); // uniform in [-a, a] has RMS a/√3
        var x = new float[(int)Math.Round(seconds * rate)];
        for (int i = 0; i < x.Length; i++)
        {
            x[i] = (float)((random.NextDouble() * 2 - 1) * scale);
        }
        return x;
    }

    public static float[] Concat(params float[][] parts) => parts.SelectMany(p => p).ToArray();

    public static double Rms(ReadOnlySpan<float> x)
    {
        double sum = 0;
        foreach (float v in x)
        {
            sum += v * v;
        }
        return x.Length == 0 ? 0 : Math.Sqrt(sum / x.Length);
    }

    /// <summary>Splits samples into packets like a capture device would.</summary>
    public static List<CapturePacket> Packets(float[] samples, int rate, TimeSpan start, int packetSamples)
        => WavFileSource.Packetize(samples, rate, start, TimeSpan.FromSeconds(packetSamples / (double)rate)).ToList();

    /// <summary>Finds a speech model's folder under models/ (or $VOICEPC_MODELS), or null when it is missing or incomplete.</summary>
    public static VoicePc.Recognition.Models.ModelFiles? FindModel(VoicePc.Recognition.Models.ModelSpec spec)
    {
        var roots = new List<string>();
        string? env = Environment.GetEnvironmentVariable("VOICEPC_MODELS");
        if (env is not null)
        {
            roots.Add(env);
        }
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            roots.Add(Path.Combine(dir.FullName, "models"));
        }
        foreach (string root in roots)
        {
            var files = VoicePc.Recognition.Models.ModelFiles.Locate(spec, root);
            if (files is null)
            {
                continue;
            }
            try
            {
                files.EnsurePresent();
                return files;
            }
            catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException)
            {
            }
        }
        return null;
    }

    /// <summary>Finds models/silero_vad.onnx (or $VOICEPC_MODELS), or null.</summary>
    public static string? FindSileroModel()
    {
        string? env = Environment.GetEnvironmentVariable("VOICEPC_MODELS");
        if (env is not null && File.Exists(Path.Combine(env, "silero_vad.onnx")))
        {
            return Path.Combine(env, "silero_vad.onnx");
        }
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "models", "silero_vad.onnx");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        return null;
    }
}

/// <summary>A deterministic stand-in for Silero: a frame is speech when its RMS exceeds 0.01.</summary>
internal sealed class EnergyVad : IFrameVad
{
    public bool IsSpeech(ReadOnlySpan<float> frame) => TestAudio.Rms(frame) > 0.01;

    public void Reset()
    {
    }

    public int OnsetLagFrames => 0;

    public int HangoverFrames => 0;

    public void Dispose()
    {
    }
}
