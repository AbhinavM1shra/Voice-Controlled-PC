using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using VoicePc.Audio;
using VoicePc.Speech;

namespace Assistant.Speech.VoicePc;

/// <summary>A microphone that is on now.</summary>
/// <param name="Id">Windows' own id for it. It stays the same when it is unplugged and comes back.</param>
/// <param name="Name">Windows' name for it, for the user.</param>
public sealed record Microphone(string Id, string Name);

/// <summary>The microphones that are on now, and news when that changes. The tests have one without Windows.</summary>
public interface IMicrophones : IDisposable
{
    /// <summary>In Windows' order.</summary>
    IReadOnlyList<Microphone> Now { get; }

    /// <summary>Done when <see cref="Now"/> has been read for the first time.</summary>
    Task Ready { get; }

    /// <summary>One was plugged in or out, turned on or off. Raised on any thread.</summary>
    event Action? Changed;
}

/// <summary>Windows' microphones. Everything here happens on threads of its own: Windows' news must not call back into its sound system.</summary>
public sealed class WindowsMicrophones : IMicrophones
{
    private readonly Lock _gate = new();
    private readonly Task _open;
    private MMDeviceEnumerator? _windows;
    private MMDeviceNotificationClient? _news;
    private Task _work;
    private bool _looks, _disposed;

    /// <summary><see cref="Now"/> is empty until <see cref="Ready"/>, a moment later.</summary>
    public WindowsMicrophones()
    {
        _work = _open = Task.Run(() =>
        {
            try
            {
                _windows = new MMDeviceEnumerator();
                Now = Read(_windows);
                _news = _windows.CreateNotificationClient(useSynchronizationContext: false);
                _news.DeviceStateChanged += (_, _) => Look();
                _news.DeviceAdded += (_, _) => Look();
                _news.DeviceRemoved += (_, _) => Look();
            }
            catch (Exception e) when (e is COMException or InvalidOperationException or UnauthorizedAccessException)
            {
                // Without Windows' sound service there are none.
            }
        });
    }

    /// <summary>One whose list has been read, for the thread that needs it now.</summary>
    public static WindowsMicrophones ReadNow()
    {
        var microphones = new WindowsMicrophones();
        microphones.Ready.Wait(TimeSpan.FromSeconds(3));
        return microphones;
    }

    public Task Ready => _open;

    public IReadOnlyList<Microphone> Now { get; private set; } = [];

    public event Action? Changed;

    // One thing plugged in is several pieces of news: they are looked at once.
    private void Look()
    {
        lock (_gate)
        {
            if (_looks || _disposed) return;
            _looks = true;
            _work = _work.ContinueWith(async _ =>
            {
                await Task.Delay(200).ConfigureAwait(false);
                lock (_gate)
                {
                    _looks = false;
                    if (_disposed) return;
                }
                var now = Read(_windows!);
                if (now.SequenceEqual(Now)) return;
                Now = now;
                Changed?.Invoke();
            }, TaskScheduler.Default).Unwrap();
        }
    }

    private static List<Microphone> Read(MMDeviceEnumerator windows)
    {
        var found = new List<Microphone>();
        try
        {
            foreach (var device in windows.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            {
                using (device)
                {
                    try
                    {
                        found.Add(new Microphone(device.ID, device.FriendlyName));
                    }
                    catch (Exception e) when (e is COMException or InvalidOperationException)
                    {
                        // It went away while it was looked at.
                    }
                }
            }
        }
        catch (Exception e) when (e is COMException or InvalidOperationException)
        {
        }
        return found;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _work = _work.ContinueWith(_ =>
            {
                _news?.Dispose();
                _windows?.Dispose();
            }, TaskScheduler.Default);
        }
    }
}

/// <summary>
/// The microphone the user chose while it is there, and Windows' default while it is not (stage 4 of the new UI, 24 Dec 2026).
/// It changes from one to the other by itself, in the middle of listening: what was being said then is cut in two there.
/// </summary>
public sealed class ChosenMicrophone : IAudioSource
{
    private readonly string _id;
    private readonly IMicrophones _microphones;
    private readonly Func<string?, IAudioSource> _open;
    private readonly Lock _gate = new();
    private readonly Lock _news = new();
    private IAudioSource? _source;
    private string? _uses;
    private bool _started;

    /// <param name="id">The one that was chosen.</param>
    /// <param name="microphones">Which ones are there. It is disposed with this.</param>
    /// <param name="open">Opens one, not started yet; null: Windows' default.</param>
    public ChosenMicrophone(string id, IMicrophones microphones, Func<string?, IAudioSource> open)
    {
        (_id, _microphones, _open) = (id, microphones, open);
        _microphones.Changed += Follow;
    }

    public event Action<CapturePacket>? PacketCaptured;

    public event Action<CaptureStatus>? StatusChanged;

    /// <summary>Never raised: a microphone does not end.</summary>
    public event Action? Completed
    {
        add { }
        remove { }
    }

    public bool SupportsBackpressure => false;

    public void Start()
    {
        lock (_gate)
        {
            _started = true;
            Use(Wanted);
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            _started = false;
            _source?.Stop();
        }
    }

    public void Dispose()
    {
        _microphones.Changed -= Follow;
        lock (_gate)
        {
            _started = false;
            Leave();
        }
        _microphones.Dispose();
    }

    private string? Wanted => _microphones.Now.Any(m => m.Id.Equals(_id, StringComparison.OrdinalIgnoreCase)) ? _id : null;

    private void Follow()
    {
        lock (_gate)
        {
            if (_started && Wanted != _uses) Use(Wanted);
        }
    }

    // Under the lock.
    private void Use(string? id)
    {
        Leave();
        _uses = id;
        _source = _open(id);
        _source.PacketCaptured += OnPacket;
        _source.StatusChanged += OnStatus;
        _source.Start();
    }

    private void Leave()
    {
        if (_source is not { } source) return;
        // First these: that this one stops is no news.
        source.PacketCaptured -= OnPacket;
        source.StatusChanged -= OnStatus;
        _source = null;
        source.Dispose();
    }

    private void OnPacket(CapturePacket packet) => PacketCaptured?.Invoke(packet);

    private void OnStatus(CaptureStatus status)
    {
        lock (_news) StatusChanged?.Invoke(status);
    }
}
