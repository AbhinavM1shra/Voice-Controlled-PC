namespace VoicePc.Audio;

/// <summary>
/// One block of captured audio, already converted to mono float32 but still at the source's
/// sample rate. Produced by an <see cref="IAudioSource"/> on its own thread.
/// </summary>
public sealed class CapturePacket
{
    /// <summary>Mono samples in [-1, 1].</summary>
    public required float[] Samples { get; init; }

    /// <summary>Sample rate of <see cref="Samples"/> (16 kHz when the audio engine converted for us).</summary>
    public required int SampleRate { get; init; }

    /// <summary>Time of <c>Samples[0]</c> on the <see cref="MonoClock"/> timeline (WASAPI's QPC position for live capture).</summary>
    public required TimeSpan Timestamp { get; init; }

    /// <summary>
    /// Audio before this packet is not contiguous with it: the device was switched or reopened, the
    /// driver reported a glitch, or packets were dropped. Layer 2 closes any open utterance here.
    /// </summary>
    public bool Discontinuity { get; init; }
}

/// <summary>A source of microphone (or replayed) audio.</summary>
public interface IAudioSource : IDisposable
{
    /// <summary>Raised on the source's thread for each captured packet. Handlers must be quick.</summary>
    event Action<CapturePacket>? PacketCaptured;

    /// <summary>Raised when the device starts, switches, loses access, and so on.</summary>
    event Action<VoicePc.Speech.CaptureStatus>? StatusChanged;

    /// <summary>Raised once when a finite source (a WAV file) has delivered everything. Live sources never raise it.</summary>
    event Action? Completed;

    /// <summary>
    /// True when the consumer may block the source's thread while it catches up (a WAV file replayed
    /// faster than real time). A microphone must never be blocked; its packets are dropped instead.
    /// </summary>
    bool SupportsBackpressure { get; }

    void Start();

    void Stop();
}
