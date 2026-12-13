using NAudio.Dsp;

namespace VoicePc.Audio;

/// <summary>
/// Push-style mono resampler built on NAudio's Cockos WDL resampler in 64-tap windowed-sinc mode.
/// NAudio's own notes say its older linear+IIR mode "lost about 2 dB at 10 kHz and 20 dB at 18 kHz
/// and let aliasing through", which is why NAudio 3.4 makes sinc the default; we select it explicitly
/// because NAudio 3.3 still defaults to linear.
/// </summary>
/// <remarks>
/// Live capture normally asks the Windows audio engine for 16 kHz directly, so this runs only when the
/// engine could not convert, and for WAV replay (so test files take the same path as the microphone).
/// Group delay is about 32 input samples (0.7 ms at 48 kHz), small enough to ignore in timestamps.
/// </remarks>
public sealed class StreamingResampler
{
    private readonly WdlResampler wdl = new();

    public StreamingResampler(int inputRate, int outputRate)
    {
        if (inputRate <= 0 || outputRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(inputRate), "Sample rates must be positive.");
        }
        InputRate = inputRate;
        OutputRate = outputRate;
        wdl.SetMode(interp: true, filtercnt: 0, sinc: true, sinc_size: 64, sinc_interpsize: 32);
        wdl.SetFilterParms();
        wdl.SetFeedMode(true); // input-driven: we say how much input we have
        wdl.SetRates(inputRate, outputRate);
    }

    public int InputRate { get; }

    public int OutputRate { get; }

    /// <summary>Input received but not yet turned into output, in seconds.</summary>
    public double LatencySeconds => wdl.GetCurrentLatency();

    /// <summary>Resamples one block. Output is delayed by the filter, so the first call returns slightly fewer samples.</summary>
    public float[] Process(ReadOnlySpan<float> input)
    {
        if (input.IsEmpty)
        {
            return [];
        }

        var output = new List<float>((int)(input.Length * (double)OutputRate / InputRate) + 16);
        while (!input.IsEmpty)
        {
            int accepted = wdl.ResamplePrepare(input.Length, 1, out Span<float> inBuffer);
            if (accepted <= 0)
            {
                break;
            }
            input[..accepted].CopyTo(inBuffer);
            input = input[accepted..];

            int capacity = (int)Math.Ceiling(accepted * (double)OutputRate / InputRate) + 64;
            var block = new float[capacity];
            int produced = wdl.ResampleOut(block, accepted, capacity, 1);
            output.AddRange(block.AsSpan(0, produced));
        }
        return output.ToArray();
    }
}
