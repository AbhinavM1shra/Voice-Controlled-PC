using System.Runtime.InteropServices;
using VoicePc.Bar.Interop;
using VoicePc.Feedback;

namespace VoicePc.Bar;

/// <summary>
/// Short sounds for listening on and off, errors and questions (architecture doc, Layer 9 "Earcons",
/// an option macOS Voice Control also offers). Synthesised at start-up as small WAVs in unmanaged
/// memory and played asynchronously with PlaySound, so nothing ships as a file and nothing blocks.
/// </summary>
internal sealed class Earcons : IDisposable
{
    private const int SampleRate = 22050;
    private readonly Dictionary<Earcon, (IntPtr Wav, TimeSpan Length)> sounds = [];
    private bool disposed;

    /// <param name="volume">Peak amplitude, 0–1. Kept low: these play next to the microphone.</param>
    public Earcons(double volume = 0.16)
    {
        Add(Earcon.ListeningOn, volume, (660, 0.07), (0, 0.02), (880, 0.09));
        Add(Earcon.ListeningOff, volume, (880, 0.07), (0, 0.02), (660, 0.09));
        Add(Earcon.Error, volume, (311, 0.10), (0, 0.05), (277, 0.14));
        Add(Earcon.Attention, volume, (988, 0.06), (0, 0.04), (988, 0.06));
    }

    /// <summary>Starts the sound and returns how long it lasts (zero when there is none).</summary>
    public TimeSpan Play(Earcon earcon)
    {
        if (disposed || !sounds.TryGetValue(earcon, out var sound))
        {
            return TimeSpan.Zero;
        }
        return Native.PlaySound(sound.Wav, IntPtr.Zero, Native.SND_MEMORY | Native.SND_ASYNC | Native.SND_NODEFAULT)
            ? sound.Length
            : TimeSpan.Zero;
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        Native.PlaySound(IntPtr.Zero, IntPtr.Zero, 0); // stop anything still reading the memory
        foreach (var (wav, _) in sounds.Values)
        {
            Marshal.FreeHGlobal(wav);
        }
        sounds.Clear();
    }

    private void Add(Earcon earcon, double volume, params (double Hz, double Seconds)[] tones)
    {
        byte[] wav = Synthesize(volume, tones);
        IntPtr memory = Marshal.AllocHGlobal(wav.Length);
        Marshal.Copy(wav, 0, memory, wav.Length);
        sounds[earcon] = (memory, TimeSpan.FromSeconds(tones.Sum(t => t.Seconds)));
    }

    /// <summary>16-bit mono PCM; each tone has 8 ms raised-cosine edges so it does not click.</summary>
    internal static byte[] Synthesize(double volume, params (double Hz, double Seconds)[] tones)
    {
        var samples = new List<short>();
        foreach (var (hz, seconds) in tones)
        {
            int n = (int)(seconds * SampleRate);
            int edge = Math.Min(n / 2, (int)(0.008 * SampleRate));
            for (int i = 0; i < n; i++)
            {
                double envelope = 1;
                if (i < edge)
                {
                    envelope = 0.5 - 0.5 * Math.Cos(Math.PI * i / edge);
                }
                else if (i >= n - edge)
                {
                    envelope = 0.5 - 0.5 * Math.Cos(Math.PI * (n - 1 - i) / edge);
                }
                double value = hz <= 0 ? 0 : Math.Sin(2 * Math.PI * hz * i / SampleRate) * envelope * volume;
                samples.Add((short)Math.Round(value * short.MaxValue));
            }
        }
        int dataBytes = samples.Count * 2;
        using var stream = new MemoryStream(44 + dataBytes);
        using var w = new BinaryWriter(stream);
        w.Write("RIFF"u8);
        w.Write(36 + dataBytes);
        w.Write("WAVE"u8);
        w.Write("fmt "u8);
        w.Write(16);
        w.Write((short)1);              // PCM
        w.Write((short)1);              // mono
        w.Write(SampleRate);
        w.Write(SampleRate * 2);        // bytes per second
        w.Write((short)2);              // block align
        w.Write((short)16);             // bits per sample
        w.Write("data"u8);
        w.Write(dataBytes);
        foreach (short s in samples)
        {
            w.Write(s);
        }
        w.Flush();
        return stream.ToArray();
    }
}
