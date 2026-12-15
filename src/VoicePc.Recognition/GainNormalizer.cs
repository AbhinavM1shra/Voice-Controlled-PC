namespace VoicePc.Recognition;

/// <summary>
/// Raises quiet speech before the final decode. The Parakeet package notes that very quiet input is
/// affected by a sherpa-onnx front-end issue and advises normalising gain before the model sees it;
/// recognisers are trained on speech at ordinary levels. Only ever boosts, never attenuates, and
/// limits peaks so the boost cannot clip.
/// </summary>
public static class GainNormalizer
{
    /// <summary>The largest boost by default (dB).</summary>
    public const float DefaultMaxGainDb = 24f;

    /// <summary>
    /// Returns the gain (dB) applied and the audio to decode (the input itself when no gain is needed).
    /// </summary>
    /// <param name="samples">16 kHz mono audio.</param>
    /// <param name="speechLevelDbfs">RMS level of the voiced frames (Layer 2 measures it per segment).</param>
    /// <param name="targetDbfs">Level to raise quiet speech to (-23 dBFS sits in the middle of ordinary speech levels).</param>
    /// <param name="maxGainDb">Largest boost, so silence-heavy or noise-only audio is not blown up.</param>
    /// <param name="peakLimit">Highest absolute sample after the boost.</param>
    public static (float GainDb, float[] Samples) Normalize(float[] samples, float speechLevelDbfs,
        float targetDbfs = -23f, float maxGainDb = DefaultMaxGainDb, float peakLimit = 0.9f)
    {
        if (samples.Length == 0 || float.IsNaN(speechLevelDbfs) || speechLevelDbfs <= -119f || speechLevelDbfs >= targetDbfs)
        {
            return (0f, samples);
        }
        float peak = 0f;
        foreach (float x in samples)
        {
            peak = Math.Max(peak, Math.Abs(x));
        }
        if (peak <= 0f)
        {
            return (0f, samples);
        }
        float gainDb = Math.Min(targetDbfs - speechLevelDbfs, maxGainDb);
        float gain = MathF.Pow(10f, gainDb / 20f);
        gain = Math.Min(gain, peakLimit / peak);
        if (gain <= 1.01f)
        {
            return (0f, samples);
        }
        var output = new float[samples.Length];
        for (int i = 0; i < samples.Length; i++)
        {
            output[i] = samples[i] * gain;
        }
        return (20f * MathF.Log10(gain), output);
    }
}
