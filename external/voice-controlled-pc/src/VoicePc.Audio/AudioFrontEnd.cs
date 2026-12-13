namespace VoicePc.Audio;

/// <summary>
/// Layer 1's last step: turns capture packets (mono, any rate) into contiguous 16 kHz 32 ms frames
/// with QPC timestamps, and keeps them in the RAM ring buffer. Single-threaded.
/// </summary>
public sealed class AudioFrontEnd
{
    private readonly float[] pending = new float[SpeechAudio.FrameSize];
    private int pendingCount;
    private TimeSpan pendingStartTime;
    private bool nextFrameDiscontinuity;
    private StreamingResampler? resampler;

    public AudioFrontEnd(TimeSpan ringLength)
    {
        Ring = new AudioRingBuffer(ringLength);
    }

    public AudioRingBuffer Ring { get; }

    /// <summary>Sample rate of the last packet (16 kHz when the audio engine converts for us).</summary>
    public int SourceSampleRate { get; private set; }

    /// <summary>True when packets need resampling in managed code.</summary>
    public bool IsResampling => resampler is not null;

    /// <summary>Converts one packet; completed frames are written to the ring and appended to <paramref name="output"/>.</summary>
    public void Push(CapturePacket packet, List<AudioFrame> output)
    {
        if (packet.Discontinuity && Ring.FramesWritten + pendingCount > 0)
        {
            // Finish the partial frame from before the gap with silence so no audio is lost,
            // and make sure the resampler does not blend audio across the gap.
            if (pendingCount > 0)
            {
                pending.AsSpan(pendingCount).Clear();
                pendingCount = SpeechAudio.FrameSize;
                EmitFrame(output);
            }
            nextFrameDiscontinuity = true;
            resampler = null;
        }

        SourceSampleRate = packet.SampleRate;
        ReadOnlySpan<float> samples;
        TimeSpan firstSampleTime;
        if (packet.SampleRate == SpeechAudio.SampleRate)
        {
            resampler = null;
            samples = packet.Samples;
            firstSampleTime = packet.Timestamp;
        }
        else
        {
            if (resampler is null || resampler.InputRate != packet.SampleRate)
            {
                resampler = new StreamingResampler(packet.SampleRate, SpeechAudio.SampleRate);
            }
            float[] converted = resampler.Process(packet.Samples);
            samples = converted;
            // The newest output sample lags the end of the input by the resampler's buffered input.
            TimeSpan inputEnd = packet.Timestamp + TimeSpan.FromSeconds(packet.Samples.Length / (double)packet.SampleRate);
            TimeSpan outputEnd = inputEnd - TimeSpan.FromSeconds(resampler.LatencySeconds);
            firstSampleTime = outputEnd - SpeechAudio.SamplesToTime(converted.Length);
        }

        if (samples.IsEmpty)
        {
            return;
        }

        // Re-anchor the pending frame to this packet's timestamp, so frame times follow the QPC
        // clock rather than drifting with the device's sample clock.
        pendingStartTime = firstSampleTime - SpeechAudio.SamplesToTime(pendingCount);

        int offset = 0;
        while (offset < samples.Length)
        {
            int take = Math.Min(SpeechAudio.FrameSize - pendingCount, samples.Length - offset);
            samples.Slice(offset, take).CopyTo(pending.AsSpan(pendingCount));
            pendingCount += take;
            offset += take;
            if (pendingCount == SpeechAudio.FrameSize)
            {
                EmitFrame(output);
            }
        }
    }

    private void EmitFrame(List<AudioFrame> output)
    {
        var frame = new AudioFrame(Ring.FramesWritten, pending.ToArray(), pendingStartTime, nextFrameDiscontinuity);
        Ring.Write(frame);
        output.Add(frame);
        nextFrameDiscontinuity = false;
        pendingStartTime += SpeechAudio.FrameDuration;
        pendingCount = 0;
    }
}
