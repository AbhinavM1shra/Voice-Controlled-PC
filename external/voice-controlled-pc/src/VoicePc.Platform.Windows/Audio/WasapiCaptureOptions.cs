namespace VoicePc.Platform.Windows.Audio;

/// <summary>Which Windows capture processing the microphone stream asks for.</summary>
public enum CaptureCategory
{
    /// <summary>
    /// AudioCategory_Speech, mapped by drivers to the Speech signal-processing mode: "human voice
    /// capture (e.g. input to personal assistant)". Microsoft documents Communications, Speech and
    /// Other as the valid categories for capture streams. Default.
    /// </summary>
    Speech,

    /// <summary>AudioCategory_Other: the endpoint's default processing.</summary>
    Default,

    /// <summary>
    /// AudioCategory_Communications: the call pipeline (echo cancellation, noise suppression, AGC, and
    /// Voice Clarity where present). Tuned for human listeners and treated by Windows as a call;
    /// useful later if the assistant ever needs to listen while it talks.
    /// </summary>
    Communications,

    /// <summary>A raw stream (AUDCLNT_STREAMOPTIONS_RAW) that bypasses system effects.</summary>
    Raw,
}

/// <summary>Settings for <see cref="WasapiSpeechCapture"/>.</summary>
public sealed record WasapiCaptureOptions
{
    /// <summary>Endpoint id of a specific microphone, or null to follow the default recording device.</summary>
    public string? DeviceId { get; init; }

    public CaptureCategory Category { get; init; } = CaptureCategory.Speech;

    /// <summary>
    /// Ask the shared-mode engine to deliver 16 kHz mono float (AUTOCONVERTPCM | SRC_DEFAULT_QUALITY),
    /// as NAudio's WasapiRecorder does for a requested format. If the engine refuses, the device's mix
    /// format is captured and resampled in managed code instead.
    /// </summary>
    public bool EngineConversion { get; init; } = true;

    /// <summary>
    /// Follow the default device with Windows' automatic stream routing (ActivateAudioInterfaceAsync with
    /// DEVINTERFACE_AUDIO_CAPTURE, Windows 10 1607+), so a headset plugged in mid-session just works
    /// without reopening the stream. Falls back to reopening on IMMNotificationClient events.
    /// </summary>
    public bool UseStreamRouting { get; init; } = true;

    /// <summary>
    /// WASAPI buffer length. Generous, so a late read never overflows it and splits an utterance: the
    /// 6 Dec laptop run split one at an unexplained gap. Polling drains whatever is there every
    /// <see cref="PollMilliseconds"/>, so a longer buffer adds no latency; Microsoft's own capture
    /// sample asks for one second.
    /// </summary>
    public int BufferMilliseconds { get; init; } = 1000;

    /// <summary>How often the capture thread reads the buffer when not <see cref="EventDriven"/>.</summary>
    public int PollMilliseconds { get; init; } = 40;

    /// <summary>
    /// Event-driven reads wake the thread every engine period (about 10 ms). The default polls every
    /// 40 ms instead: a quarter of the wake-ups, and Layer 2 works in 32 ms frames with a 300 ms
    /// minimum pause anyway.
    /// </summary>
    public bool EventDriven { get; init; }
}
