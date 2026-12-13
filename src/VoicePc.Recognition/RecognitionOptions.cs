namespace VoicePc.Recognition;

/// <summary>Layer 3 settings.</summary>
public sealed record RecognitionOptions
{
    /// <summary>
    /// Shortest time between two published partials of one utterance. sherpa-onnx's simulated
    /// streaming examples refresh every 0.2 s and Moonshine's transcriber every 0.5 s by default; the
    /// architecture doc wants captions less than 0.5 s behind the voice.
    /// </summary>
    public TimeSpan PartialInterval { get; init; } = TimeSpan.FromMilliseconds(200);

    /// <summary>Raise quiet speech before the final decode (see <see cref="GainNormalizer"/>).</summary>
    public bool NormalizeGain { get; init; } = true;

    /// <summary>Level quiet speech is raised to.</summary>
    public float GainTargetDbfs { get; init; } = -23f;

    /// <summary>
    /// When there is no final recogniser, how long the final may wait for the live recogniser to
    /// finish an utterance before giving up.
    /// </summary>
    public TimeSpan LiveFinalTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Stamp events with audio time (WAV replay faster than real time); mirrors <c>ListeningOptions.UseAudioClock</c>.</summary>
    public bool UseAudioClock { get; init; }
}
