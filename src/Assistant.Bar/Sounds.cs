using System.Runtime.InteropServices;
using VoicePc.Feedback;

namespace Assistant.Bar;

/// <summary>
/// The short sounds for listening on and off, a problem and a question. They are the same as in the partner's bar, whose own are inside his
/// project. They are made when the bar starts, and nothing waits while one plays.
/// </summary>
internal sealed class Sounds : IDisposable
{
    private const int PerSecond = 22050;

    /// <summary>Not loud: they play next to the microphone.</summary>
    private const double Loudest = 0.16;

    private readonly Dictionary<Earcon, (nint Wave, TimeSpan Length)> _sounds = [];

    /// <summary>The tests put something else here, so that nothing is heard.</summary>
    internal static Func<nint, bool> Play { get; set; } = wave => PlaySound(wave, 0, InMemory | AndGoOn | NothingElse);

    public Sounds()
    {
        Add(Earcon.ListeningOn, (660, 0.07), (0, 0.02), (880, 0.09));
        Add(Earcon.ListeningOff, (880, 0.07), (0, 0.02), (660, 0.09));
        Add(Earcon.Error, (311, 0.10), (0, 0.05), (277, 0.14));
        Add(Earcon.Attention, (988, 0.06), (0, 0.04), (988, 0.06));
    }

    public TimeSpan LengthOf(Earcon sound) => _sounds.TryGetValue(sound, out var known) ? known.Length : TimeSpan.Zero;

    public void Start(Earcon sound)
    {
        if (_sounds.TryGetValue(sound, out var known)) Play(known.Wave);
    }

    public void Dispose()
    {
        if (_sounds.Count == 0) return;
        Play(0); // whatever still reads the memory ends
        foreach (var (wave, _) in _sounds.Values) Marshal.FreeHGlobal(wave);
        _sounds.Clear();
    }

    private void Add(Earcon sound, params (double Hertz, double Seconds)[] tones)
    {
        var wave = Wave(tones);
        var memory = Marshal.AllocHGlobal(wave.Length);
        Marshal.Copy(wave, 0, memory, wave.Length);
        _sounds[sound] = (memory, TimeSpan.FromSeconds(tones.Sum(t => t.Seconds)));
    }

    /// <summary>A .wav file: 16 bits, one channel. Each tone begins and ends softly, or it would click.</summary>
    internal static byte[] Wave(params (double Hertz, double Seconds)[] tones)
    {
        var samples = new List<short>();
        foreach (var (hertz, seconds) in tones)
        {
            var count = (int)(seconds * PerSecond);
            var soft = Math.Min(count / 2, (int)(0.008 * PerSecond));
            for (var i = 0; i < count; i++)
            {
                var fromEdge = Math.Min(i, count - 1 - i);
                var strength = fromEdge < soft ? 0.5 - 0.5 * Math.Cos(Math.PI * fromEdge / soft) : 1;
                samples.Add((short)Math.Round(hertz <= 0 ? 0 : Math.Sin(2 * Math.PI * hertz * i / PerSecond) * strength * Loudest * short.MaxValue));
            }
        }
        using var stream = new MemoryStream();
        using var file = new BinaryWriter(stream);
        file.Write("RIFF"u8);
        file.Write(36 + samples.Count * 2);
        file.Write("WAVEfmt "u8);
        file.Write(16);
        file.Write((short)1);
        file.Write((short)1);
        file.Write(PerSecond);
        file.Write(PerSecond * 2);
        file.Write((short)2);
        file.Write((short)16);
        file.Write("data"u8);
        file.Write(samples.Count * 2);
        foreach (var sample in samples) file.Write(sample);
        file.Flush();
        return stream.ToArray();
    }

    private const uint InMemory = 0x0004, AndGoOn = 0x0001, NothingElse = 0x0002;

    [DllImport("winmm.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PlaySound(nint sound, nint module, uint how);
}
