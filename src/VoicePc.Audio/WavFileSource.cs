using NAudio.Wave;
using VoicePc.Speech;

namespace VoicePc.Audio;

/// <summary>
/// Replays a WAV file as if it were the microphone: same packet shape, same conversion path, with
/// timestamps on the <see cref="MonoClock"/> timeline. Used for the week-1 test set and for tests.
/// The file is read into memory; nothing is written back.
/// </summary>
public sealed class WavFileSource : IAudioSource
{
    private readonly string path;
    private readonly TimeSpan packetLength;
    private readonly bool realTime;
    private Thread? thread;
    private volatile bool stopping;

    /// <param name="path">Any PCM or IEEE-float WAV file, mono or multichannel, any sample rate.</param>
    /// <param name="packetLength">Packet size; 10–100 ms mimics a WASAPI buffer.</param>
    /// <param name="realTime">Pace packets in real time (for live testing with the talk key) instead of as fast as possible.</param>
    public WavFileSource(string path, TimeSpan? packetLength = null, bool realTime = false)
    {
        this.path = path;
        this.packetLength = packetLength ?? TimeSpan.FromMilliseconds(20);
        this.realTime = realTime;
    }

    public event Action<CapturePacket>? PacketCaptured;

    public event Action<CaptureStatus>? StatusChanged;

    public event Action? Completed;

    public bool SupportsBackpressure => !realTime;

    public void Start()
    {
        if (thread is not null)
        {
            throw new InvalidOperationException("Already started.");
        }
        stopping = false;
        thread = new Thread(Run) { IsBackground = true, Name = "VoicePc WAV replay" };
        thread.Start();
    }

    public void Stop()
    {
        stopping = true;
        if (thread is not null && thread != Thread.CurrentThread)
        {
            thread.Join();
        }
        thread = null;
    }

    public void Dispose() => Stop();

    private void Run()
    {
        try
        {
            var (samples, rate, description) = ReadMono(path);
            StatusChanged?.Invoke(new CaptureStatus(MicrophoneState.Capturing, Path.GetFileName(path), description, "WAV replay"));
            TimeSpan start = MonoClock.Now;
            foreach (var packet in Packetize(samples, rate, start, packetLength))
            {
                if (stopping)
                {
                    break;
                }
                if (realTime)
                {
                    TimeSpan wait = packet.Timestamp - MonoClock.Now;
                    if (wait > TimeSpan.Zero)
                    {
                        Thread.Sleep(wait);
                    }
                }
                PacketCaptured?.Invoke(packet);
            }
            StatusChanged?.Invoke(new CaptureStatus(MicrophoneState.Stopped, Path.GetFileName(path), description, "End of file"));
        }
        catch (Exception ex)
        {
            StatusChanged?.Invoke(new CaptureStatus(MicrophoneState.Stopped, Path.GetFileName(path), null, ex.Message));
        }
        Completed?.Invoke();
    }

    /// <summary>Reads a whole WAV file as mono float at its own sample rate.</summary>
    public static (float[] Samples, int SampleRate, string Description) ReadMono(string path)
    {
        using var reader = new WaveFileReader(path);
        var format = reader.WaveFormat;
        if (!PcmConverter.IsSupported(format))
        {
            throw new NotSupportedException($"{Path.GetFileName(path)}: unsupported WAV format {format}.");
        }
        var bytes = new byte[reader.Length];
        int read = 0;
        while (read < bytes.Length)
        {
            int n = reader.Read(bytes.AsSpan(read));
            if (n <= 0)
            {
                break;
            }
            read += n;
        }
        return (PcmConverter.ToMono(bytes.AsSpan(0, read), format), format.SampleRate, PcmConverter.Describe(format));
    }

    /// <summary>Splits mono samples into packets with timestamps starting at <paramref name="start"/>.</summary>
    public static IEnumerable<CapturePacket> Packetize(float[] samples, int sampleRate, TimeSpan start, TimeSpan packetLength)
    {
        int size = Math.Max(1, (int)Math.Round(packetLength.TotalSeconds * sampleRate));
        for (int offset = 0; offset < samples.Length; offset += size)
        {
            int count = Math.Min(size, samples.Length - offset);
            yield return new CapturePacket
            {
                Samples = samples.AsSpan(offset, count).ToArray(),
                SampleRate = sampleRate,
                Timestamp = start + TimeSpan.FromSeconds(offset / (double)sampleRate),
            };
        }
    }
}
