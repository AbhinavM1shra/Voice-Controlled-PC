namespace VoicePc.Activation.Vad;

/// <summary>A voice activity detector that classifies consecutive 32 ms frames of 16 kHz audio.</summary>
public interface IFrameVad : IDisposable
{
    /// <summary>
    /// Classifies the next 512-sample frame. Frames must be consecutive; call <see cref="Reset"/>
    /// before a frame that does not follow the previous one.
    /// </summary>
    bool IsSpeech(ReadOnlySpan<float> frame);

    /// <summary>Clears the detector's state.</summary>
    void Reset();

    /// <summary>How many frames late the detector reports the start of speech.</summary>
    int OnsetLagFrames { get; }

    /// <summary>How many frames the detector keeps reporting speech after it ends.</summary>
    int HangoverFrames { get; }
}
