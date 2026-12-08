using System.Security;

namespace Assistant.Field;

/// <summary>
/// The Windows voices installed here (SAPI 5, through COM, so no package): each case is written
/// as a 16 kHz mono 16-bit WAV, the format Block 1 records in. " / " in a case is a pause.
/// Synthetic speech only: no microphone audio is ever written.
/// </summary>
public static class Tts
{
    private const int Format16kHz16BitMono = 18; // SpeechAudioFormatType.SAFT16kHz16BitMono
    private const int CreateForWrite = 3;        // SpeechStreamFileMode.SSFMCreateForWrite
    private const int SpeakXml = 8;              // SpeechVoiceSpeakFlags.SVSFIsXML

    /// <summary>A pause long enough for Part 2's pause rule (300 ms) and short of Block 2's dictation end (800 ms).</summary>
    public const int PauseMs = 600;

    /// <summary>The English voices, by SAPI description ("Microsoft David Desktop - English (United States)").</summary>
    public static IReadOnlyList<string> EnglishVoices()
    {
        dynamic voice = New("SAPI.SpVoice");
        dynamic tokens = voice.GetVoices();
        var names = new List<string>();
        for (var i = 0; i < (int)tokens.Count; i++)
        {
            string description = tokens.Item(i).GetDescription();
            if (description.Contains("English", StringComparison.OrdinalIgnoreCase)) names.Add(description);
        }
        return names;
    }

    /// <summary>Speaks <paramref name="text"/> in the named voice into a WAV file.</summary>
    public static void Speak(string voiceName, string text, string path, int rate)
    {
        dynamic voice = New("SAPI.SpVoice");
        dynamic tokens = voice.GetVoices();
        for (var i = 0; i < (int)tokens.Count; i++)
        {
            dynamic token = tokens.Item(i);
            if ((string)token.GetDescription() == voiceName) voice.Voice = token;
        }
        voice.Rate = rate;
        dynamic stream = New("SAPI.SpFileStream");
        stream.Format.Type = Format16kHz16BitMono;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        stream.Open(path, CreateForWrite, false);
        try
        {
            voice.AudioOutputStream = stream;
            voice.Speak(Xml(text), SpeakXml);
        }
        finally
        {
            stream.Close();
        }
    }

    /// <summary>SAPI XML: the words escaped, each " / " a silence.</summary>
    public static string Xml(string text) =>
        string.Join($"<silence msec=\"{PauseMs}\"/>", text.Split(" / ").Select(part => SecurityElement.Escape(part.Trim())));

    /// <summary>16 kHz mono 16-bit PCM WAV to samples in [-1, 1], with <paramref name="padMs"/> of silence each side (Block 1's pre-roll and the end pause).</summary>
    public static float[] ReadWav(string path, int padMs)
    {
        var bytes = File.ReadAllBytes(path);
        var pos = 12; // "RIFF" size "WAVE"
        while (pos + 8 <= bytes.Length)
        {
            var id = System.Text.Encoding.ASCII.GetString(bytes, pos, 4);
            var size = BitConverter.ToInt32(bytes, pos + 4);
            if (id == "fmt ")
            {
                var channels = BitConverter.ToInt16(bytes, pos + 10);
                var rate = BitConverter.ToInt32(bytes, pos + 12);
                var bits = BitConverter.ToInt16(bytes, pos + 22);
                if (channels != 1 || rate != 16000 || bits != 16) throw new InvalidDataException($"{path}: {channels} ch, {rate} Hz, {bits} bit; need 1 ch, 16000 Hz, 16 bit.");
            }
            else if (id == "data")
            {
                var count = Math.Min(size, bytes.Length - pos - 8) / 2;
                var pad = padMs * 16;
                var samples = new float[pad + count + pad];
                for (var i = 0; i < count; i++) samples[pad + i] = BitConverter.ToInt16(bytes, pos + 8 + i * 2) / 32768f;
                return samples;
            }
            pos += 8 + size + (size & 1);
        }
        throw new InvalidDataException($"{path}: no data chunk.");
    }

    private static dynamic New(string progId) =>
        Activator.CreateInstance(Type.GetTypeFromProgID(progId) ?? throw new PlatformNotSupportedException($"{progId}: Windows text-to-speech is not available."))!;
}
