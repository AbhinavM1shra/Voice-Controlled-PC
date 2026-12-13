using System.Buffers.Binary;
using NAudio.Wave;
using NUnit.Framework;
using VoicePc.Audio;

namespace VoicePc.Tests;

[TestFixture]
public class PcmConverterTests
{
    [Test]
    public void Pcm16StereoIsAveragedToMono()
    {
        var format = new WaveFormat(48000, 16, 2);
        var bytes = new byte[8];
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(0), 16384);  // L  0.5
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(2), -16384); // R -0.5
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(4), 8192);   // L  0.25
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(6), 8192);   // R  0.25

        float[] mono = PcmConverter.ToMono(bytes, format);

        Assert.That(mono, Has.Length.EqualTo(2));
        Assert.That(mono[0], Is.EqualTo(0f).Within(1e-6));
        Assert.That(mono[1], Is.EqualTo(0.25f).Within(1e-6));
    }

    [Test]
    public void Pcm24IsScaledCorrectly()
    {
        var format = new WaveFormat(16000, 24, 1);
        // 0x400000 = 2^22 = half scale; 0xC00000 = -2^22
        byte[] bytes = [0x00, 0x00, 0x40, 0x00, 0x00, 0xC0];

        float[] mono = PcmConverter.ToMono(bytes, format);

        Assert.That(mono[0], Is.EqualTo(0.5f).Within(1e-6));
        Assert.That(mono[1], Is.EqualTo(-0.5f).Within(1e-6));
    }

    [Test]
    public void ExtensibleFloatWithFourChannels()
    {
        // A typical mic-array mix format: WAVE_FORMAT_EXTENSIBLE, IEEE float, 4 channels.
        var format = new WaveFormatExtensible(48000, 32, 4, useIeeeFloat: true, validBitsPerSample: 32, channelMask: 0);
        var bytes = new byte[16];
        float[] channels = [0.1f, 0.2f, 0.3f, 0.4f];
        for (int c = 0; c < 4; c++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(c * 4), channels[c]);
        }

        float[] mono = PcmConverter.ToMono(bytes, format);

        Assert.That(PcmConverter.IsSupported(format), Is.True);
        Assert.That(mono[0], Is.EqualTo(0.25f).Within(1e-6));
    }

    [Test]
    public void Pcm8IsUnsigned()
    {
        float[] mono = PcmConverter.ToMono(new byte[] { 128, 255, 0 }, new WaveFormat(8000, 8, 1));

        Assert.That(mono[0], Is.EqualTo(0f).Within(1e-6));
        Assert.That(mono[1], Is.EqualTo(127f / 128f).Within(1e-6));
        Assert.That(mono[2], Is.EqualTo(-1f).Within(1e-6));
    }

    [Test]
    public void CompressedFormatsAreRejected()
    {
        var format = WaveFormat.CreateMuLawFormat(8000, 1);

        Assert.That(PcmConverter.IsSupported(format), Is.False);
        Assert.Throws<NotSupportedException>(() => PcmConverter.ToMono(new byte[4], format));
    }
}

[TestFixture]
public class StreamingResamplerTests
{
    // Measured on the WDL 64-tap sinc filter: flat to 6 kHz, -1.7 dB at 7 kHz, and tones that would
    // alias (above 8 kHz) are cut by about 56 dB at 10 kHz and over 100 dB from 12 kHz.
    [TestCase(48000, 300.0)]
    [TestCase(48000, 1000.0)]
    [TestCase(48000, 6000.0)]
    [TestCase(44100, 1000.0)]
    [TestCase(44100, 6000.0)]
    [TestCase(8000, 1000.0)]
    [TestCase(24000, 3000.0)]
    public void PassbandToneKeepsItsLevel(int inputRate, double frequency)
    {
        double gain = GainDb(inputRate, frequency);

        Assert.That(gain, Is.InRange(-0.5, 0.5));
    }

    [TestCase(48000, 10000.0, -50.0)]
    [TestCase(48000, 12000.0, -100.0)]
    [TestCase(44100, 10000.0, -50.0)]
    [TestCase(32000, 10000.0, -100.0)]
    public void ToneAboveNyquistIsRejected(int inputRate, double frequency, double maxGainDb)
    {
        Assert.That(GainDb(inputRate, frequency), Is.LessThan(maxGainDb));
    }

    [Test]
    public void OutputLengthFollowsTheRatio()
    {
        var resampler = new StreamingResampler(44100, 16000);

        float[] output = resampler.Process(TestAudio.Sine(440, 2.0, 44100));

        Assert.That(output.Length, Is.InRange(32000 - 64, 32000));
    }

    [Test]
    public void ChunkedInputGivesTheSameOutputAsOneBlock()
    {
        float[] input = TestAudio.Concat(TestAudio.Sine(523, 0.7, 48000), TestAudio.Noise(0.5, -20, seed: 3, rate: 48000));
        float[] whole = new StreamingResampler(48000, 16000).Process(input);

        var chunked = new List<float>();
        var resampler = new StreamingResampler(48000, 16000);
        var random = new Random(11);
        for (int offset = 0; offset < input.Length;)
        {
            int n = Math.Min(random.Next(1, 3000), input.Length - offset);
            chunked.AddRange(resampler.Process(input.AsSpan(offset, n)));
            offset += n;
        }

        Assert.That(chunked.Count, Is.EqualTo(whole.Length));
        for (int i = 0; i < whole.Length; i++)
        {
            Assert.That(chunked[i], Is.EqualTo(whole[i]).Within(1e-5), $"sample {i}");
        }
    }

    private static double GainDb(int inputRate, double frequency)
    {
        var resampler = new StreamingResampler(inputRate, SpeechAudio.SampleRate);
        float[] input = TestAudio.Sine(frequency, 1.0, inputRate);
        var output = new List<float>();
        foreach (float[] chunk in input.Chunk(inputRate / 50))
        {
            output.AddRange(resampler.Process(chunk));
        }
        float[] y = output.ToArray();
        double outRms = TestAudio.Rms(y.AsSpan(800, y.Length - 1600)); // skip the filter's edges
        return 20 * Math.Log10(Math.Max(outRms, 1e-12) / TestAudio.Rms(input));
    }
}

[TestFixture]
public class AudioRingBufferTests
{
    private static AudioFrame Frame(long index, float value, TimeSpan time) =>
        new(index, Enumerable.Repeat(value, SpeechAudio.FrameSize).ToArray(), time, false);

    [Test]
    public void KeepsOnlyTheNewestFramesAndReadsAcrossTheWrap()
    {
        var ring = new AudioRingBuffer(capacityFrames: 4);
        for (int i = 0; i < 6; i++)
        {
            ring.Write(Frame(i, i, SpeechAudio.FrameDuration * i));
        }

        Assert.That(ring.OldestFrame, Is.EqualTo(2));
        Assert.That(ring.OldestSample, Is.EqualTo(2 * SpeechAudio.FrameSize));
        Assert.That(ring.EndSample, Is.EqualTo(6 * SpeechAudio.FrameSize));

        // Read the last half of frame 3 through the first half of frame 4 (crosses the wrap point).
        float[] span = ring.Read(3 * SpeechAudio.FrameSize + 256, 512);
        Assert.That(span[0], Is.EqualTo(3f));
        Assert.That(span[255], Is.EqualTo(3f));
        Assert.That(span[256], Is.EqualTo(4f));
        Assert.That(span[511], Is.EqualTo(4f));
    }

    [Test]
    public void RefusesAudioThatIsGone()
    {
        var ring = new AudioRingBuffer(capacityFrames: 2);
        for (int i = 0; i < 3; i++)
        {
            ring.Write(Frame(i, 0, TimeSpan.Zero));
        }

        Assert.That(ring.Contains(0, 10), Is.False);
        Assert.Throws<ArgumentOutOfRangeException>(() => ring.Read(0, 10));
        Assert.Throws<InvalidOperationException>(() => ring.Write(Frame(7, 0, TimeSpan.Zero)));
    }

    [Test]
    public void MapsSamplesToTimesAndBack()
    {
        var ring = new AudioRingBuffer(capacityFrames: 8);
        TimeSpan start = TimeSpan.FromSeconds(100);
        for (int i = 0; i < 5; i++)
        {
            ring.Write(Frame(i, 0, start + SpeechAudio.FrameDuration * i));
        }

        TimeSpan t = ring.TimeOfSample(2 * SpeechAudio.FrameSize + 160); // 10 ms into frame 2
        Assert.That((t - start).TotalMilliseconds, Is.EqualTo(74.0).Within(0.01));
        Assert.That(ring.SampleAtTime(t), Is.EqualTo(2 * SpeechAudio.FrameSize + 160));
        Assert.That(ring.SampleAtTime(start + TimeSpan.FromMilliseconds(500)), Is.EqualTo(8000)); // extrapolated
    }
}

[TestFixture]
public class AudioFrontEndTests
{
    [Test]
    public void OddSizedPacketsBecomeContiguousFrames()
    {
        var front = new AudioFrontEnd(TimeSpan.FromSeconds(2));
        float[] ramp = Enumerable.Range(0, 5000).Select(i => i / 5000f).ToArray();
        var frames = new List<AudioFrame>();
        int offset = 0;
        TimeSpan start = TimeSpan.FromSeconds(10);
        foreach (int size in new[] { 100, 700, 333, 1, 2000, 1866 })
        {
            front.Push(new CapturePacket
            {
                Samples = ramp.AsSpan(offset, size).ToArray(),
                SampleRate = SpeechAudio.SampleRate,
                Timestamp = start + SpeechAudio.SamplesToTime(offset),
            }, frames);
            offset += size;
        }

        Assert.That(frames, Has.Count.EqualTo(5000 / SpeechAudio.FrameSize));
        for (int f = 0; f < frames.Count; f++)
        {
            Assert.That(frames[f].Index, Is.EqualTo(f));
            Assert.That(frames[f].Samples[0], Is.EqualTo(ramp[f * SpeechAudio.FrameSize]));
            Assert.That((frames[f].Timestamp - start).TotalMilliseconds, Is.EqualTo(32.0 * f).Within(0.01));
        }
    }

    [Test]
    public void ResamplesToSixteenKilohertz()
    {
        var front = new AudioFrontEnd(TimeSpan.FromSeconds(2));
        var frames = new List<AudioFrame>();
        foreach (var packet in TestAudio.Packets(TestAudio.Sine(1000, 1.0, 48000), 48000, TimeSpan.Zero, 480))
        {
            front.Push(packet, frames);
        }

        Assert.That(front.IsResampling, Is.True);
        Assert.That(frames.Count * SpeechAudio.FrameSize, Is.InRange(16000 - SpeechAudio.FrameSize - 64, 16000));
        Assert.That(frames[10].Rms, Is.EqualTo(0.5 / Math.Sqrt(2)).Within(0.01));
    }

    [Test]
    public void ADiscontinuityPadsThePartialFrameAndFlagsTheNextOne()
    {
        var front = new AudioFrontEnd(TimeSpan.FromSeconds(2));
        var frames = new List<AudioFrame>();
        front.Push(new CapturePacket { Samples = Enumerable.Repeat(0.5f, 700).ToArray(), SampleRate = 16000, Timestamp = TimeSpan.Zero }, frames);
        front.Push(new CapturePacket
        {
            Samples = Enumerable.Repeat(0.25f, 600).ToArray(),
            SampleRate = 16000,
            Timestamp = TimeSpan.FromSeconds(5),
            Discontinuity = true,
        }, frames);

        Assert.That(frames, Has.Count.EqualTo(3));
        Assert.That(frames[1].Samples[187], Is.EqualTo(0.5f));   // the 700th sample
        Assert.That(frames[1].Samples[188], Is.EqualTo(0f));     // zero padding
        Assert.That(frames[1].Discontinuity, Is.False);
        Assert.That(frames[2].Discontinuity, Is.True);
        Assert.That(frames[2].Timestamp, Is.EqualTo(TimeSpan.FromSeconds(5)));
    }
}
