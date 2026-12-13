using System.Buffers.Binary;
using NAudio.Wave;

namespace VoicePc.Audio;

/// <summary>
/// Converts interleaved WASAPI / WAV sample data to mono float32 by averaging the channels.
/// Handles the formats a shared-mode capture stream or a WAV file can carry: IEEE float 32/64 and
/// PCM 8/16/24/32, plain or WAVE_FORMAT_EXTENSIBLE.
/// </summary>
public static class PcmConverter
{
    private static readonly Guid SubtypePcm = new("00000001-0000-0010-8000-00aa00389b71");
    private static readonly Guid SubtypeIeeeFloat = new("00000003-0000-0010-8000-00aa00389b71");

    /// <summary>True when <see cref="ToMono"/> can read <paramref name="format"/>.</summary>
    public static bool IsSupported(WaveFormat format) => TryDescribe(format, out _, out _);

    /// <summary>Short human-readable description, for example "48000 Hz, 2 ch, float32".</summary>
    public static string Describe(WaveFormat format)
    {
        string kind = TryDescribe(format, out bool isFloat, out int bits)
            ? (isFloat ? $"float{bits}" : $"pcm{bits}")
            : format.Encoding.ToString();
        return $"{format.SampleRate} Hz, {format.Channels} ch, {kind}";
    }

    /// <summary>Converts whole frames of <paramref name="data"/> to mono float samples.</summary>
    public static float[] ToMono(ReadOnlySpan<byte> data, WaveFormat format)
    {
        if (!TryDescribe(format, out bool isFloat, out int bits))
        {
            throw new NotSupportedException($"Unsupported capture format: {format}");
        }

        int channels = format.Channels;
        int bytesPerSample = bits / 8;
        int blockAlign = bytesPerSample * channels;
        int frames = data.Length / blockAlign;
        var output = new float[frames];
        float scale = 1f / channels;

        for (int f = 0; f < frames; f++)
        {
            var frame = data.Slice(f * blockAlign, blockAlign);
            float sum = 0;
            for (int c = 0; c < channels; c++)
            {
                sum += ReadSample(frame.Slice(c * bytesPerSample, bytesPerSample), isFloat, bits);
            }
            output[f] = sum * scale;
        }
        return output;
    }

    private static float ReadSample(ReadOnlySpan<byte> s, bool isFloat, int bits)
    {
        if (isFloat)
        {
            return bits == 32
                ? BinaryPrimitives.ReadSingleLittleEndian(s)
                : (float)BinaryPrimitives.ReadDoubleLittleEndian(s);
        }
        return bits switch
        {
            8 => (s[0] - 128) / 128f,
            16 => BinaryPrimitives.ReadInt16LittleEndian(s) / 32768f,
            24 => ((s[0] << 8) | (s[1] << 16) | (s[2] << 24)) / 2147483648f,
            32 => BinaryPrimitives.ReadInt32LittleEndian(s) / 2147483648f,
            _ => 0f,
        };
    }

    private static bool TryDescribe(WaveFormat format, out bool isFloat, out int bits)
    {
        bits = format.BitsPerSample;
        isFloat = false;
        switch (format.Encoding)
        {
            case WaveFormatEncoding.Pcm:
                return bits is 8 or 16 or 24 or 32;
            case WaveFormatEncoding.IeeeFloat:
                isFloat = true;
                return bits is 32 or 64;
            case WaveFormatEncoding.Extensible when format is WaveFormatExtensible ext:
                // Container size (BitsPerSample) decides the layout; a 24-in-32 stream is left-justified,
                // so reading it as 32-bit PCM is correct.
                if (ext.SubFormat == SubtypePcm)
                {
                    return bits is 8 or 16 or 24 or 32;
                }
                if (ext.SubFormat == SubtypeIeeeFloat)
                {
                    isFloat = true;
                    return bits is 32 or 64;
                }
                return false;
            default:
                return false;
        }
    }
}
