using VoicePc.Activation.Endpointing;

namespace VoicePc.Activation;

/// <summary>Layer 2 settings beyond the endpointer's.</summary>
public sealed record ListeningOptions
{
    public EndpointerOptions Endpointer { get; init; } = new();

    /// <summary>RAM pre-roll (architecture doc: 2 s). Must exceed <see cref="TalkKeyLookback"/> + <see cref="EndpointerOptions.LeadingPadding"/>.</summary>
    public TimeSpan RingBuffer { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// When the talk key goes down, the VAD also examines this much audio from before the press, so a
    /// word started a moment before the key is kept. Matches LiveKit's 0.5 s default prefix padding.
    /// </summary>
    public TimeSpan TalkKeyLookback { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// After the talk key is released, keep listening up to this long if the user is still speaking
    /// (people often let go before the last word ends; chat apps offer a "push-to-talk release delay"
    /// for the same reason). Ends at once if the user had already stopped.
    /// </summary>
    public TimeSpan ReleaseTail { get; init; } = TimeSpan.FromMilliseconds(300);

    /// <summary>After the assistant stops speaking, stay deaf this much longer so the room echo dies away.</summary>
    public TimeSpan PlaybackGuard { get; init; } = TimeSpan.FromMilliseconds(150);

    /// <summary>How often <see cref="Speech.InputLevel"/> is published.</summary>
    public TimeSpan LevelInterval { get; init; } = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// Stamp events with audio time instead of wall time. Use for WAV replay faster than real time,
    /// where "now" would make every latency look negative.
    /// </summary>
    public bool UseAudioClock { get; init; }
}
