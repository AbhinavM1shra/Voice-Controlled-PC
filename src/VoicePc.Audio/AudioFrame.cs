namespace VoicePc.Audio;

/// <summary>One 32 ms frame (512 samples at 16 kHz) of the pipeline's continuous sample stream.</summary>
public sealed class AudioFrame
{
    public AudioFrame(long index, float[] samples, TimeSpan timestamp, bool discontinuity)
    {
        if (samples.Length != SpeechAudio.FrameSize)
        {
            throw new ArgumentException($"A frame must hold {SpeechAudio.FrameSize} samples.", nameof(samples));
        }
        Index = index;
        Samples = samples;
        Timestamp = timestamp;
        Discontinuity = discontinuity;

        double sumSquares = 0;
        float peak = 0;
        foreach (float s in samples)
        {
            sumSquares += s * s;
            float a = Math.Abs(s);
            if (a > peak)
            {
                peak = a;
            }
        }
        Rms = (float)Math.Sqrt(sumSquares / samples.Length);
        Peak = peak;
    }

    /// <summary>Frame number since the pipeline started.</summary>
    public long Index { get; }

    /// <summary>Index of the first sample in the 16 kHz stream.</summary>
    public long StartSample => Index * SpeechAudio.FrameSize;

    /// <summary>Index just past the last sample.</summary>
    public long EndSample => StartSample + SpeechAudio.FrameSize;

    public float[] Samples { get; }

    /// <summary>Time of the first sample on the <see cref="MonoClock"/> timeline.</summary>
    public TimeSpan Timestamp { get; }

    /// <summary>Time just after the last sample.</summary>
    public TimeSpan EndTime => Timestamp + SpeechAudio.FrameDuration;

    /// <summary>The audio before this frame is not contiguous with it (device switch, glitch or dropped packets).</summary>
    public bool Discontinuity { get; }

    public float Rms { get; }

    public float Peak { get; }

    public float RmsDbfs => SpeechAudio.ToDbfs(Rms);
}
