using System.IO;
using Windows.Media.SpeechSynthesis;

namespace Assistant.RealRun;

/// <summary>Says things into the app's ear: with a voice of Windows, as a file in the folder that the app listens to.</summary>
internal sealed class Voices(string clips, string ear)
{
    private readonly string _clips = Directory.CreateDirectory(clips).FullName;
    private int _said;

    /// <summary>How loud the noise under the voice is, as a part of the voice; 0: none.</summary>
    public double Noise { get; set; }

    public static IReadOnlyList<string> Names { get; } = ["Zira", "David", "Mark", "Hazel", "George", "Susan"];

    public async Task<string> SayAsync(string voice, string words)
    {
        var clip = Path.Combine(_clips, $"{voice}-{string.Concat(words.Where(c => char.IsLetterOrDigit(c) || c == ' ')).Replace(' ', '_')}{(Noise > 0 ? $"-{Noise * 100:0}" : "")}.wav");
        if (!File.Exists(clip))
        {
            using var speaks = new SpeechSynthesizer { Voice = SpeechSynthesizer.AllVoices.First(v => v.DisplayName.Contains(voice, StringComparison.Ordinal)) };
            using var sound = (await speaks.SynthesizeTextToStreamAsync(words)).AsStreamForRead();
            var bytes = new MemoryStream();
            await sound.CopyToAsync(bytes);
            await File.WriteAllBytesAsync(clip, WithNoise(bytes.ToArray()));
        }
        // Whole, and only then in the folder.
        var next = Path.Combine(ear, $"{++_said:0000}");
        File.Copy(clip, next + ".part");
        File.Move(next + ".part", next + ".wav");
        return next + ".wav";
    }

    /// <summary>The same noise each time, over the 16-bit samples behind the header.</summary>
    private byte[] WithNoise(byte[] sound)
    {
        if (Noise <= 0) return sound;
        var (random, sum) = (new Random(1), 0.0);
        for (var i = 44; i + 1 < sound.Length; i += 2) sum += Math.Pow(BitConverter.ToInt16(sound, i), 2);
        var level = Math.Sqrt(sum / ((sound.Length - 44) / 2)) * Noise;
        for (var i = 44; i + 1 < sound.Length; i += 2)
        {
            var noise = Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble()) * level;
            BitConverter.TryWriteBytes(sound.AsSpan(i), (short)Math.Clamp(BitConverter.ToInt16(sound, i) + noise, short.MinValue, short.MaxValue));
        }
        return sound;
    }
}
