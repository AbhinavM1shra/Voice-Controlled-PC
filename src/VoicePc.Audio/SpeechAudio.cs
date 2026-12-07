namespace VoicePc.Audio;

/// <summary>
/// The pipeline's internal audio format: 16 kHz mono float32, the input Silero VAD, Moonshine and
/// Parakeet all expect (architecture doc, Layer 1 "Format"), cut into 512-sample (32 ms) frames,
/// the window Silero VAD v5/v6 uses at 16 kHz.
/// </summary>
public static class SpeechAudio
{
    public const int SampleRate = 16000;
    public const int FrameSize = 512;

    public static readonly TimeSpan FrameDuration = SamplesToTime(FrameSize);

    public static TimeSpan SamplesToTime(long samples) => new(samples * TimeSpan.TicksPerSecond / SampleRate);

    public static long TimeToSamples(TimeSpan time) => (long)Math.Round(time.Ticks * (double)SampleRate / TimeSpan.TicksPerSecond);

    /// <summary>Whole frames needed to cover <paramref name="time"/> (rounded up).</summary>
    public static int FramesFor(TimeSpan time) => (int)Math.Ceiling(TimeToSamples(time) / (double)FrameSize);

    /// <summary>Level of an RMS or peak amplitude in dBFS, floored at -120.</summary>
    public static float ToDbfs(double amplitude) => amplitude <= 1e-6 ? -120f : (float)(20 * Math.Log10(amplitude));
}
