using System.Collections.Concurrent;
using VoicePc.Speech;

namespace VoicePc.Audio;

/// <summary>
/// For tests of the whole app (28 Dec 2026): stands in for the microphone in a quiet room, and hears the WAV
/// files it is given, one after the other at real speed, while everything else runs as in use. Unlike
/// <see cref="WavFileSource"/> it goes on until it is stopped. Nothing is recorded.
/// </summary>
public sealed class FileMicrophone : IAudioSource
{
    /// <summary>The room, between the files and under them: a real microphone is never digitally silent.</summary>
    public const float RoomDbfs = -62;

    private static readonly int PacketSize = SpeechAudio.SampleRate / 50; // 20 ms, as a device buffer
    private readonly ConcurrentQueue<(float[] Samples, TaskCompletionSource Heard)> waiting = new();
    private readonly Random room = new(28);
    private readonly float roomPeak = MathF.Pow(10, RoomDbfs / 20) * MathF.Sqrt(3); // evenly spread noise: RMS = peak / √3
    private Thread? thread;
    private volatile bool stopping;

    public event Action<CapturePacket>? PacketCaptured;

    public event Action<CaptureStatus>? StatusChanged;

    /// <summary>Never raised: like a microphone, it does not end by itself.</summary>
    public event Action? Completed
    {
        add { }
        remove { }
    }

    public bool SupportsBackpressure => false;

    /// <summary>Hears this 16 kHz WAV file once those before it are over. Completes with its last sound.</summary>
    /// <exception cref="NotSupportedException">The file has another sample rate or format.</exception>
    public Task HearAsync(string path)
    {
        var (samples, rate, _) = WavFileSource.ReadMono(path);
        if (rate != SpeechAudio.SampleRate)
        {
            throw new NotSupportedException($"{Path.GetFileName(path)}: {SpeechAudio.SampleRate} Hz is needed, not {rate} Hz.");
        }
        var heard = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        waiting.Enqueue((samples, heard));
        return heard.Task;
    }

    public void Start()
    {
        if (thread is not null)
        {
            throw new InvalidOperationException("Already started.");
        }
        stopping = false;
        thread = new Thread(Run) { IsBackground = true, Name = "VoicePc sound files" };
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
        while (waiting.TryDequeue(out var left))
        {
            left.Heard.TrySetCanceled();
        }
    }

    public void Dispose() => Stop();

    private void Run()
    {
        StatusChanged?.Invoke(new CaptureStatus(MicrophoneState.Capturing, "sound files", $"{SpeechAudio.SampleRate} Hz, mono", "No microphone: it hears the files it is given"));
        TimeSpan start = MonoClock.Now;
        long sent = 0;
        (float[] Samples, TaskCompletionSource Heard)? playing = null;
        int at = 0;
        var over = new List<TaskCompletionSource>();
        while (!stopping)
        {
            var packet = new float[PacketSize];
            for (int i = 0; i < packet.Length; i++)
            {
                packet[i] = ((float)room.NextDouble() * 2 - 1) * roomPeak;
            }
            for (int filled = 0; filled < packet.Length;)
            {
                if (playing is null)
                {
                    if (!waiting.TryDequeue(out var next))
                    {
                        break;
                    }
                    playing = next;
                    at = 0;
                }
                var (samples, heard) = playing.Value;
                int take = Math.Min(packet.Length - filled, samples.Length - at);
                for (int i = 0; i < take; i++)
                {
                    packet[filled + i] = Math.Clamp(packet[filled + i] + samples[at + i], -1f, 1f);
                }
                filled += take;
                at += take;
                if (at >= samples.Length)
                {
                    over.Add(heard);
                    playing = null;
                }
            }
            TimeSpan timestamp = start + SpeechAudio.SamplesToTime(sent);
            sent += packet.Length;
            // As from a device: a packet is there once its last sample has been captured.
            TimeSpan wait = start + SpeechAudio.SamplesToTime(sent) - MonoClock.Now;
            if (wait > TimeSpan.Zero)
            {
                Thread.Sleep(wait);
            }
            PacketCaptured?.Invoke(new CapturePacket { Samples = packet, SampleRate = SpeechAudio.SampleRate, Timestamp = timestamp });
            foreach (var heard in over)
            {
                heard.TrySetResult();
            }
            over.Clear();
        }
        playing?.Heard.TrySetCanceled();
        StatusChanged?.Invoke(new CaptureStatus(MicrophoneState.Stopped, "sound files", null, "Stopped"));
    }
}
