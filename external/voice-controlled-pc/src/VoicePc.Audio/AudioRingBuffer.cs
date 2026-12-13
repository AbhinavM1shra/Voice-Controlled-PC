namespace VoicePc.Audio;

/// <summary>
/// The last few seconds of 16 kHz audio, in RAM only (architecture doc, Layer 1 "Ring buffer": keep
/// the last 2 s as pre-roll so the first syllable spoken before the VAD fires is not lost; audio is
/// never written to disk). Indexed by absolute frame and sample numbers. Single-threaded: only the
/// pipeline thread touches it.
/// </summary>
public sealed class AudioRingBuffer
{
    private readonly float[] samples;
    private readonly TimeSpan[] timestamps;

    public AudioRingBuffer(TimeSpan length)
        : this(Math.Max(2, SpeechAudio.FramesFor(length)))
    {
    }

    public AudioRingBuffer(int capacityFrames)
    {
        if (capacityFrames < 2)
        {
            throw new ArgumentOutOfRangeException(nameof(capacityFrames));
        }
        CapacityFrames = capacityFrames;
        samples = new float[capacityFrames * SpeechAudio.FrameSize];
        timestamps = new TimeSpan[capacityFrames];
    }

    public int CapacityFrames { get; }

    /// <summary>Total frames written since creation.</summary>
    public long FramesWritten { get; private set; }

    public long OldestFrame => Math.Max(0, FramesWritten - CapacityFrames);

    public long OldestSample => OldestFrame * SpeechAudio.FrameSize;

    /// <summary>Index just past the newest sample.</summary>
    public long EndSample => FramesWritten * SpeechAudio.FrameSize;

    public void Write(AudioFrame frame)
    {
        if (frame.Index != FramesWritten)
        {
            throw new InvalidOperationException($"Frames must be written in order: expected {FramesWritten}, got {frame.Index}.");
        }
        int slot = (int)(frame.Index % CapacityFrames);
        frame.Samples.CopyTo(samples.AsSpan(slot * SpeechAudio.FrameSize, SpeechAudio.FrameSize));
        timestamps[slot] = frame.Timestamp;
        FramesWritten++;
    }

    public bool Contains(long startSample, int count) =>
        count >= 0 && startSample >= OldestSample && startSample + count <= EndSample;

    /// <summary>Copies <paramref name="destination"/>.Length samples starting at <paramref name="startSample"/>.</summary>
    public void Copy(long startSample, Span<float> destination)
    {
        if (!Contains(startSample, destination.Length))
        {
            throw new ArgumentOutOfRangeException(nameof(startSample),
                $"Samples [{startSample}, {startSample + destination.Length}) are not in the buffer [{OldestSample}, {EndSample}).");
        }
        int capacity = samples.Length;
        int done = 0;
        while (done < destination.Length)
        {
            int offset = (int)((startSample + done) % capacity);
            int run = Math.Min(destination.Length - done, capacity - offset);
            samples.AsSpan(offset, run).CopyTo(destination[done..]);
            done += run;
        }
    }

    public float[] Read(long startSample, int count)
    {
        var result = new float[count];
        Copy(startSample, result);
        return result;
    }

    /// <summary>Samples of one buffered frame.</summary>
    public ReadOnlySpan<float> Frame(long frameIndex)
    {
        if (frameIndex < OldestFrame || frameIndex >= FramesWritten)
        {
            throw new ArgumentOutOfRangeException(nameof(frameIndex));
        }
        int slot = (int)(frameIndex % CapacityFrames);
        return samples.AsSpan(slot * SpeechAudio.FrameSize, SpeechAudio.FrameSize);
    }

    /// <summary>Time of a buffered frame's first sample.</summary>
    public TimeSpan FrameTime(long frameIndex)
    {
        if (frameIndex < OldestFrame || frameIndex >= FramesWritten)
        {
            throw new ArgumentOutOfRangeException(nameof(frameIndex));
        }
        return timestamps[(int)(frameIndex % CapacityFrames)];
    }

    /// <summary>Time of any sample: exact inside the buffer, extrapolated from the nearest buffered frame outside it.</summary>
    public TimeSpan TimeOfSample(long sampleIndex)
    {
        if (FramesWritten == 0)
        {
            return SpeechAudio.SamplesToTime(sampleIndex);
        }
        long frame = Math.Clamp(sampleIndex / SpeechAudio.FrameSize, OldestFrame, FramesWritten - 1);
        long offset = sampleIndex - frame * SpeechAudio.FrameSize;
        return FrameTime(frame) + SpeechAudio.SamplesToTime(offset);
    }

    /// <summary>The sample captured at <paramref name="time"/>, extrapolated from the newest frame.</summary>
    public long SampleAtTime(TimeSpan time)
    {
        if (FramesWritten == 0)
        {
            return 0;
        }
        long newest = FramesWritten - 1;
        TimeSpan newestTime = FrameTime(newest);
        return newest * SpeechAudio.FrameSize + SpeechAudio.TimeToSamples(time - newestTime);
    }
}
