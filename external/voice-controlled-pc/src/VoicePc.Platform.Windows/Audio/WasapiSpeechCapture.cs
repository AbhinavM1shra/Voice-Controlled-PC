using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using VoicePc.Audio;
using VoicePc.Speech;

namespace VoicePc.Platform.Windows.Audio;

/// <summary>
/// Layer 1 microphone: WASAPI in shared mode, so screen readers and other assistive tools keep the
/// microphone (exclusive mode would lock them out). Built on NAudio 3's low-level <see cref="AudioClient"/>
/// rather than <see cref="WasapiRecorder"/>, because the recorder's builder cannot request the Speech
/// stream category; the capture loop otherwise mirrors WasapiRecorder's (lease-based reads, silent
/// packets zeroed, QPC timestamps per packet).
/// </summary>
/// <remarks>
/// <para>All COM work happens on one dedicated MTA thread that owns the stream. On any failure the
/// thread reports the reason and reopens with back-off, which covers unplugged devices, the Windows
/// Audio service restarting and the microphone privacy switch being turned back on.</para>
/// <para>Packets are raised on the capture thread; handlers must only queue them.</para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class WasapiSpeechCapture : IAudioSource
{
    private const int E_ACCESSDENIED = unchecked((int)0x80070005);
    private const int E_NOTFOUND = unchecked((int)0x80070490);
    private const int AUDCLNT_E_DEVICE_INVALIDATED = unchecked((int)0x88890004);
    private const int AUDCLNT_E_DEVICE_IN_USE = unchecked((int)0x8889000A);
    private const int AUDCLNT_E_SERVICE_NOT_RUNNING = unchecked((int)0x88890010);
    private const long ReferenceTimePerMillisecond = 10_000;

    private readonly WasapiCaptureOptions options;
    private readonly ManualResetEventSlim stopSignal = new(false);
    private readonly object statusGate = new();
    private Thread? thread;
    private MMDeviceEnumerator? enumerator;
    private MMDeviceNotificationClient? notifications;

    // Set from Windows' notification thread, read by the capture thread. Notification handlers must
    // not call back into the audio stack (NAudio warns this can deadlock), so they only set flags.
    private volatile bool defaultDeviceChanged;
    private volatile bool reopenRequested;

    // The Windows mute of the microphone the stream is on (the mic-mute key on most laptops, or Sound
    // settings). A muted endpoint still delivers packets, all silence, so without this the user only
    // sees that nothing is heard. Followed on the capture thread; the change notification sets flags.
    private MMDevice? muteDevice;
    private volatile bool deviceMuted;
    private volatile bool muteChanged;

    public WasapiSpeechCapture(WasapiCaptureOptions? options = null)
    {
        this.options = options ?? new WasapiCaptureOptions();
        Status = new CaptureStatus(MicrophoneState.Stopped, null, null, null);
    }

    public event Action<CapturePacket>? PacketCaptured;

    public event Action<CaptureStatus>? StatusChanged;

    /// <summary>Never raised: a microphone does not end.</summary>
    public event Action? Completed
    {
        add { }
        remove { }
    }

    /// <summary>A microphone must never be blocked: if Layer 2 falls behind, packets are dropped and the gap is marked.</summary>
    public bool SupportsBackpressure => false;

    /// <summary>The latest status (also delivered through <see cref="StatusChanged"/>).</summary>
    public CaptureStatus Status { get; private set; }

    public void Start()
    {
        if (thread is not null)
        {
            throw new InvalidOperationException("Capture already started.");
        }
        stopSignal.Reset();
        thread = new Thread(Run) { IsBackground = true, Name = "VoicePc WASAPI capture" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }

    public void Stop()
    {
        stopSignal.Set();
        if (thread is not null && thread != Thread.CurrentThread)
        {
            thread.Join(TimeSpan.FromSeconds(5));
        }
        thread = null;
    }

    public void Dispose()
    {
        Stop();
        stopSignal.Dispose();
    }

    private void Run()
    {
        // Windows' scheduling class for audio threads, so a busy CPU (both recognisers decoding) never
        // delays the reads long enough to lose audio.
        using var audioPriority = Mmcss.Join("Audio");
        Report(MicrophoneState.Starting, null, null, null);
        try
        {
            enumerator = new MMDeviceEnumerator();
            notifications = enumerator.CreateNotificationClient(useSynchronizationContext: false);
            notifications.DefaultDeviceChanged += OnDefaultDeviceChanged;
            notifications.DeviceStateChanged += OnDeviceStateChanged;
        }
        catch (Exception ex)
        {
            // Not fatal: without notifications we still recover from errors by reopening.
            Report(MicrophoneState.Starting, null, null, $"Device notifications unavailable: {ex.Message}");
        }

        TimeSpan backoff = TimeSpan.FromMilliseconds(500);
        while (!stopSignal.IsSet)
        {
            CaptureSession? session = null;
            try
            {
                session = OpenSession();
                backoff = TimeSpan.FromMilliseconds(500);
                WatchMute();
                Report(MicrophoneState.Capturing, session.DeviceName, session.FormatDescription, session.Detail);
                RunSession(session);
            }
            catch (Exception ex) when (!stopSignal.IsSet)
            {
                var (state, message) = Classify(ex);
                Report(state, session?.DeviceName, null, message);
                TimeSpan wait = state is MicrophoneState.AccessDenied or MicrophoneState.NoDevice ? TimeSpan.FromSeconds(2) : backoff;
                stopSignal.Wait(wait);
                backoff = TimeSpan.FromTicks(Math.Min(backoff.Ticks * 2, TimeSpan.FromSeconds(5).Ticks));
            }
            catch (Exception)
            {
                // Stopping: nothing to report.
            }
            finally
            {
                StopWatchingMute();
                session?.Dispose();
            }
        }

        notifications?.Dispose();
        enumerator?.Dispose();
        Report(MicrophoneState.Stopped, null, null, null);
    }

    private void RunSession(CaptureSession session)
    {
        AudioCaptureClient capture = session.Client.AudioCaptureClient;
        session.Client.Start();
        bool markDiscontinuity = true; // the first packet of every session starts a new stretch of audio
        int glitches = 0;
        int bytesPerFrame = session.Format.BlockAlign;
        int pollMilliseconds = Math.Clamp(options.PollMilliseconds, 5, Math.Max(5, options.BufferMilliseconds / 2));

        while (!stopSignal.IsSet)
        {
            if (session.FrameEvent is not null)
            {
                WaitHandle.WaitAny([session.FrameEvent, stopSignal.WaitHandle], 3 * options.BufferMilliseconds);
            }
            else
            {
                stopSignal.Wait(pollMilliseconds);
            }
            if (stopSignal.IsSet)
            {
                break;
            }

            if (defaultDeviceChanged)
            {
                defaultDeviceChanged = false;
                if (session.Routed)
                {
                    // Windows moves a routed stream by itself; tell Layer 2 the acoustics changed.
                    markDiscontinuity = true;
                    WatchMute(); // the new microphone has its own mute
                    Report(MicrophoneState.Capturing, DefaultDeviceName(), session.FormatDescription, $"{session.Detail}; Windows switched the default microphone");
                }
                else if (options.DeviceId is null)
                {
                    reopenRequested = true;
                }
            }
            if (reopenRequested)
            {
                reopenRequested = false;
                return; // the outer loop opens the new device
            }
            if (muteChanged)
            {
                muteChanged = false;
                Report(MicrophoneState.Capturing, null, null, session.Detail);
            }

            int packetFrames = capture.GetNextPacketSize();
            while (packetFrames > 0)
            {
                using (var lease = capture.GetBufferLease(bytesPerFrame))
                {
                    int frames = lease.FrameCount;
                    AudioClientBufferFlags flags = lease.Flags;
                    // A silent packet's buffer contents are undefined, so deliver real silence.
                    float[] mono = (flags & AudioClientBufferFlags.Silent) != 0
                        ? new float[frames]
                        : PcmConverter.ToMono(lease.Buffer, session.Format);
                    TimeSpan timestamp = (flags & AudioClientBufferFlags.TimestampError) == 0 && lease.QPCPosition > 0
                        ? MonoClock.FromQpc100ns(lease.QPCPosition)
                        : MonoClock.Now - TimeSpan.FromSeconds(frames / (double)session.Format.SampleRate);
                    // A glitch (the engine or driver flagged lost data on the same stream) is only
                    // reported: a few missing milliseconds inside an utterance cost less than cutting
                    // it in two. The laptop's driver flagged one every ~13 s, idle or not (7 Dec).
                    // Only a new session or a new default microphone starts a fresh stretch of audio.
                    bool glitch = !markDiscontinuity && (flags & AudioClientBufferFlags.DataDiscontinuity) != 0;
                    bool discontinuity = markDiscontinuity;
                    markDiscontinuity = false;
                    if (glitch)
                    {
                        glitches++;
                        Report(MicrophoneState.Capturing, null, null,
                            $"{session.Detail}; {glitches} glitch(es) so far: the driver reported lost audio (utterances carry on)");
                    }

                    PacketCaptured?.Invoke(new CapturePacket
                    {
                        Samples = mono,
                        SampleRate = session.Format.SampleRate,
                        Timestamp = timestamp,
                        Discontinuity = discontinuity,
                    });
                }
                packetFrames = capture.GetNextPacketSize();
            }
        }
    }

    /// <summary>
    /// Opens the stream, trying the preferred settings first and relaxing them one at a time:
    /// requested category + 16 kHz from the engine, then the device mix format, then the default
    /// category. Each attempt uses a fresh client, since a failed Initialize leaves one unusable.
    /// </summary>
    private CaptureSession OpenSession()
    {
        var attempts = new List<(bool WithCategory, bool EngineConversion)>();
        foreach (bool withCategory in options.Category == CaptureCategory.Default ? [false] : new[] { true, false })
        {
            if (options.EngineConversion)
            {
                attempts.Add((withCategory, true));
            }
            attempts.Add((withCategory, false));
        }

        Exception? last = null;
        var notes = new List<string>();
        foreach (var (withCategory, engineConversion) in attempts)
        {
            if (stopSignal.IsSet)
            {
                break;
            }
            CaptureEndpoint? endpoint = null;
            try
            {
                endpoint = OpenEndpoint(notes);
                AudioClient client = endpoint.Client;
                WaveFormat mix = client.MixFormat;

                string categoryNote = "default processing";
                if (withCategory)
                {
                    if (!client.SupportsAudioClient2)
                    {
                        throw new NotSupportedException("IAudioClient2 is unavailable, so the stream category cannot be set.");
                    }
                    switch (options.Category)
                    {
                        case CaptureCategory.Speech:
                            client.SetClientProperties(AudioStreamCategory.Speech);
                            break;
                        case CaptureCategory.Communications:
                            client.SetClientProperties(AudioStreamCategory.Communications);
                            break;
                        case CaptureCategory.Raw:
                            client.SetClientProperties(AudioStreamCategory.Other, AudioClientStreamOptions.Raw);
                            break;
                    }
                    categoryNote = $"{options.Category} category";
                }

                WaveFormat format = engineConversion ? WaveFormat.CreateIeeeFloatWaveFormat(SpeechAudio.SampleRate, 1) : mix;
                if (!PcmConverter.IsSupported(format))
                {
                    throw new NotSupportedException($"Unsupported mix format {format}.");
                }
                var flags = AudioClientStreamFlags.None;
                if (engineConversion)
                {
                    flags |= AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality;
                }
                if (options.EventDriven)
                {
                    flags |= AudioClientStreamFlags.EventCallback;
                }
                long bufferDuration = options.BufferMilliseconds * ReferenceTimePerMillisecond;
                client.Initialize(AudioClientShareMode.Shared, flags, bufferDuration, 0, format, Guid.Empty);

                EventWaitHandle? frameEvent = null;
                if (options.EventDriven)
                {
                    frameEvent = new EventWaitHandle(false, EventResetMode.AutoReset);
                    client.SetEventHandle(frameEvent.SafeWaitHandle.DangerousGetHandle());
                }

                string formatDescription = engineConversion
                    ? $"{PcmConverter.Describe(format)} (engine converts from {PcmConverter.Describe(mix)})"
                    : $"{PcmConverter.Describe(format)} (resampled to 16 kHz in the app)";
                notes.Insert(0, categoryNote);
                if (endpoint.Routed)
                {
                    notes.Add("follows the default device (stream routing)");
                }
                var session = new CaptureSession(endpoint, format, frameEvent, formatDescription, string.Join("; ", notes));
                endpoint = null; // owned by the session now
                return session;
            }
            catch (Exception ex) when (!IsFatalForAllAttempts(ex))
            {
                last = ex;
                notes.Add($"{(withCategory ? options.Category.ToString() : "default")} category with {(engineConversion ? "16 kHz" : "mix format")} refused (0x{ex.HResult:X8})");
            }
            finally
            {
                endpoint?.Dispose();
            }
        }
        throw last ?? new InvalidOperationException("Could not open the microphone.");
    }

    // Access denied or no device will fail every variation the same way, so stop trying them.
    private static bool IsFatalForAllAttempts(Exception ex) => ex.HResult is E_ACCESSDENIED or E_NOTFOUND;

    private CaptureEndpoint OpenEndpoint(List<string> notes)
    {
        if (options.DeviceId is null && options.UseStreamRouting)
        {
            try
            {
                AudioClient routed = AudioClient.ActivateDefaultDeviceAsync(DataFlow.Capture).GetAwaiter().GetResult();
                return new CaptureEndpoint(routed, null, DefaultDeviceName(), routed: true);
            }
            catch (Exception ex) when (ex.HResult != E_ACCESSDENIED)
            {
                if (!notes.Contains("stream routing unavailable"))
                {
                    notes.Add("stream routing unavailable");
                }
            }
        }

        var devices = enumerator ?? throw new InvalidOperationException("No device enumerator.");
        MMDevice device = options.DeviceId is null
            ? devices.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console)
            : devices.GetDevice(options.DeviceId);
        try
        {
            if (device.State != DeviceState.Active)
            {
                throw new COMException($"Microphone '{device.FriendlyName}' is {device.State}.", E_NOTFOUND);
            }
            return new CaptureEndpoint(device.CreateAudioClient(), device, device.FriendlyName, routed: false);
        }
        catch
        {
            device.Dispose();
            throw;
        }
    }

    private string? DefaultDeviceName()
    {
        try
        {
            if (enumerator is not null && enumerator.TryGetDefaultAudioEndpoint(DataFlow.Capture, Role.Console, out var device))
            {
                using (device)
                {
                    return device.FriendlyName;
                }
            }
        }
        catch
        {
            // Name lookup is cosmetic.
        }
        return null;
    }

    private void OnDefaultDeviceChanged(object? sender, DefaultDeviceChangedEventArgs e)
    {
        if (e.Flow == DataFlow.Capture && e.Role == Role.Console && options.DeviceId is null)
        {
            defaultDeviceChanged = true;
        }
    }

    /// <summary>
    /// Starts following the mute of the microphone in use: the pinned device, or the default one that a
    /// routed stream follows. Best effort: without it, Layer 2 still reports holds that heard only silence.
    /// </summary>
    private void WatchMute()
    {
        StopWatchingMute();
        deviceMuted = false; // until this device says otherwise
        MMDevice? device = null;
        try
        {
            if (enumerator is null)
            {
                return;
            }
            if (options.DeviceId is not null)
            {
                device = enumerator.GetDevice(options.DeviceId);
            }
            else if (!enumerator.TryGetDefaultAudioEndpoint(DataFlow.Capture, Role.Console, out device))
            {
                return;
            }
            AudioEndpointVolume volume = device.AudioEndpointVolume;
            volume.OnVolumeNotification += OnVolumeNotification;
            deviceMuted = volume.Mute;
            muteDevice = device;
            device = null; // kept until StopWatchingMute
        }
        catch (Exception)
        {
            deviceMuted = false; // unknown: say nothing rather than something wrong
        }
        finally
        {
            device?.Dispose();
        }
    }

    private void StopWatchingMute()
    {
        if (muteDevice is not { } device)
        {
            return;
        }
        muteDevice = null;
        try
        {
            device.AudioEndpointVolume.OnVolumeNotification -= OnVolumeNotification;
        }
        catch (Exception)
        {
            // The device may already be gone; disposing below still unregisters the notification.
        }
        device.Dispose();
    }

    // Windows' notification thread (NAudio found no synchronisation context on the capture thread):
    // it fires for every volume change too, so only a change of mute raises the flag.
    private void OnVolumeNotification(AudioVolumeNotificationData data)
    {
        if (data.Muted != deviceMuted)
        {
            deviceMuted = data.Muted;
            muteChanged = true;
        }
    }

    private void OnDeviceStateChanged(object? sender, DeviceStateChangedEventArgs e)
    {
        // A pinned microphone came back: reopen now instead of waiting for the back-off.
        if (options.DeviceId is not null && e.NewState == DeviceState.Active
            && string.Equals(e.DeviceId, options.DeviceId, StringComparison.OrdinalIgnoreCase))
        {
            reopenRequested = true;
        }
    }

    private static (MicrophoneState State, string Message) Classify(Exception ex) => ex.HResult switch
    {
        E_ACCESSDENIED => (MicrophoneState.AccessDenied,
            "Windows blocked the microphone. Turn on Settings > Privacy & security > Microphone > " +
            "'Microphone access' and 'Let desktop apps access your microphone'."),
        E_NOTFOUND => (MicrophoneState.NoDevice,
            "No working microphone. Plug one in or enable it in Settings > System > Sound > Input."),
        AUDCLNT_E_DEVICE_INVALIDATED => (MicrophoneState.Reconnecting, "The microphone went away; reopening."),
        AUDCLNT_E_DEVICE_IN_USE => (MicrophoneState.Reconnecting, "Another app holds the microphone in exclusive mode; retrying."),
        AUDCLNT_E_SERVICE_NOT_RUNNING => (MicrophoneState.Reconnecting, "The Windows Audio service is not running; retrying."),
        _ => (MicrophoneState.Reconnecting, $"{ex.Message} (0x{ex.HResult:X8}); retrying."),
    };

    private void Report(MicrophoneState state, string? device, string? format, string? detail)
    {
        CaptureStatus status;
        lock (statusGate)
        {
            status = new CaptureStatus(state, device ?? Status.DeviceName, format ?? (state == MicrophoneState.Capturing ? Status.Format : null), detail,
                DeviceMuted: state == MicrophoneState.Capturing && deviceMuted);
            if (status == Status)
            {
                return;
            }
            Status = status;
        }
        StatusChanged?.Invoke(status);
    }

    /// <summary>An activated (not yet initialised) audio client and what it is attached to.</summary>
    private sealed class CaptureEndpoint(AudioClient client, MMDevice? device, string? name, bool routed) : IDisposable
    {
        public AudioClient Client { get; } = client;

        public MMDevice? Device { get; } = device;

        public string? Name { get; } = name;

        public bool Routed { get; } = routed;

        public void Dispose()
        {
            try
            {
                Client.Dispose();
            }
            finally
            {
                Device?.Dispose();
            }
        }
    }

    /// <summary>An initialised stream.</summary>
    private sealed class CaptureSession(CaptureEndpoint endpoint, WaveFormat format, EventWaitHandle? frameEvent,
        string formatDescription, string detail) : IDisposable
    {
        public AudioClient Client => endpoint.Client;

        public bool Routed => endpoint.Routed;

        public string? DeviceName => endpoint.Name;

        public WaveFormat Format { get; } = format;

        public EventWaitHandle? FrameEvent { get; } = frameEvent;

        public string FormatDescription { get; } = formatDescription;

        public string Detail { get; } = detail;

        public void Dispose()
        {
            try
            {
                Client.Stop();
            }
            catch
            {
                // The device may already be gone.
            }
            try
            {
                Client.Reset();
            }
            catch
            {
                // Same.
            }
            endpoint.Dispose();
            FrameEvent?.Dispose();
        }
    }
}
