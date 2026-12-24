using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.Json;
using Assistant.Understand.Config;
using NAudio.CoreAudioApi;
using VoicePc.Speech;
using Windows.Media.Control;

namespace Assistant.Voice;

/// <summary>Another app's sound: its volume and mute, as the Windows volume mixer has them.</summary>
public interface IAppSound
{
    /// <summary>The same for the same app's sound later, even in another run.</summary>
    string Id { get; }
    float Volume { get; set; }
    bool Muted { get; set; }
}

/// <summary>What quietening needs from Windows; tests use a fake. Every call is made on one thread.</summary>
public interface IQuietPlatform
{
    /// <summary>The sounds of every app but this one on the default output.</summary>
    IReadOnlyList<IAppSound> OtherApps();

    /// <summary>Pauses what is playing; the returned action starts it again.</summary>
    Action? PauseMedia();

    void KeepAwake(bool on);
}

/// <summary>
/// Other apps' sound while the user speaks (20 Dec 2026, understand.yaml dictation.quiet_audio; idea
/// from Hex, MIT): turned down or muted when the talk key goes down or a hands-free utterance starts,
/// and put back when it ends. Also keeps the PC awake meanwhile. All of it runs on a thread of its own
/// and a failure only means the sound stays as it was: dictation never waits for it.
/// </summary>
/// <remarks>
/// Windows remembers each app's volume, so a crash while it is down would leave it down: what was
/// changed is noted in a small file first (app paths and volumes), and the next start puts it back.
/// </remarks>
public sealed class QuietAudioWhileSpeaking : IDisposable
{
    /// <summary>A tap of the talk key (Right Shift typed by habit, the double tap) does not touch the sound.</summary>
    private static readonly TimeSpan Tap = TimeSpan.FromMilliseconds(120);

    private readonly DictationConfig _config;
    private readonly IQuietPlatform _platform;
    private readonly Action<string>? _log;
    private readonly string? _journal;
    private readonly BlockingCollection<bool> _wanted = [];
    private readonly Thread _thread;
    private readonly List<Changed> _changed = [];
    private Action? _resume;
    private bool _quiet;
    private bool _talkKey;
    private bool _utterance;
    private bool _asked;
    private int _disposed;

    private sealed record Changed(IAppSound Sound, float Before, float Set, bool Mute);

    /// <summary>One line of the file: what to put back after a crash.</summary>
    public sealed record Noted(string Id, float Before, float Set, bool Mute);

    public QuietAudioWhileSpeaking(DictationConfig config, IQuietPlatform platform, string? journal = null, Action<string>? log = null)
    {
        _config = config;
        _platform = platform;
        _journal = journal;
        _log = log;
        AppDomain.CurrentDomain.ProcessExit += OnExit;
        _thread = new Thread(Run) { IsBackground = true, Name = "quiet other audio" };
        _thread.Start();
    }

    public const string JournalName = "quietened.json";

    /// <summary>So long closing waits for the sound to come back. What isn't back by then the next start puts right.</summary>
    internal TimeSpan LongestClose { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>Nothing in the settings needs this.</summary>
    public static bool IsOff(DictationConfig config) => config is { QuietAudio: Understand.Config.QuietAudio.Off, PauseMedia: false, KeepAwake: false };

    /// <summary>The speech events, in order (VoicePcSpeechSource.OnEvent).</summary>
    public void On(SpeechEvent e)
    {
        switch (e)
        {
            case ActivationChanged a: _talkKey = a.TalkKeyHeld; break;
            case UtteranceStarted: _utterance = true; break;
            case UtteranceEnded: _utterance = false; break;
            default: return;
        }
        var want = _talkKey || _utterance;
        if (want == _asked) return;
        _asked = want;
        try
        {
            _wanted.Add(want);
        }
        catch (InvalidOperationException) { } // closing
    }

    private void Run()
    {
        Try("putting back the sound after a crash", RestoreNoted);
        foreach (var next in _wanted.GetConsumingEnumerable())
        {
            var want = next;
            if (want && !_quiet && _wanted.TryTake(out var after, Tap)) want = after;
            while (_wanted.TryTake(out var later)) want = later; // only the latest matters
            if (want && !_quiet) Try("quietening other apps", Quieten);
            else if (!want && _quiet) Try("putting the sound back", Restore);
        }
        if (_quiet) Try("putting the sound back", Restore);
    }

    private void Quieten()
    {
        _quiet = true;
        if (_config.KeepAwake) Try("keeping the PC awake", () => _platform.KeepAwake(true));
        if (_config.PauseMedia) Try("pausing media", () => _resume = _platform.PauseMedia());
        if (_config.QuietAudio == Understand.Config.QuietAudio.Off) return;
        var mute = _config.QuietAudio == Understand.Config.QuietAudio.Mute;
        foreach (var sound in _platform.OtherApps())
        {
            try
            {
                if (sound.Muted) continue;
                var before = sound.Volume;
                var set = mute ? before : (float)(before * _config.DuckTo);
                if (!mute && before - set < 0.005f) continue; // already silent
                _changed.Add(new Changed(sound, before, set, mute));
            }
            catch (Exception e) when (IsAudioError(e)) { } // that app has gone
        }
        if (_changed.Count == 0) return;
        Note(); // before the change, so that a crash in between is covered
        foreach (var c in _changed)
        {
            try
            {
                if (c.Mute) c.Sound.Muted = true;
                else c.Sound.Volume = c.Set;
            }
            catch (Exception e) when (IsAudioError(e)) { }
        }
    }

    private void Restore()
    {
        _quiet = false;
        foreach (var c in _changed) PutBack(c.Sound, c.Before, c.Set, c.Mute);
        _changed.Clear();
        if (_journal is not null) File.Delete(_journal);
        if (_resume is { } resume)
        {
            _resume = null;
            Try("starting media again", resume);
        }
        if (_config.KeepAwake) Try("letting the PC sleep", () => _platform.KeepAwake(false));
    }

    /// <summary>Only what is still as this class left it: the user may have moved the slider meanwhile.</summary>
    private static void PutBack(IAppSound sound, float before, float set, bool mute)
    {
        try
        {
            if (mute)
            {
                if (sound.Muted) sound.Muted = false;
            }
            else if (Math.Abs(sound.Volume - set) < 0.01f) sound.Volume = before;
        }
        catch (Exception e) when (IsAudioError(e)) { }
    }

    private void Note()
    {
        if (_journal is null) return;
        Try("noting the volumes", () =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_journal)!);
            File.WriteAllText(_journal, JsonSerializer.Serialize(_changed.Select(c => new Noted(c.Sound.Id, c.Before, c.Set, c.Mute))));
        });
    }

    private void RestoreNoted()
    {
        if (_journal is null || !File.Exists(_journal)) return;
        try
        {
            var noted = JsonSerializer.Deserialize<List<Noted>>(File.ReadAllText(_journal)) ?? [];
            var sounds = _platform.OtherApps();
            foreach (var n in noted)
                foreach (var sound in sounds.Where(s => s.Id == n.Id)) PutBack(sound, n.Before, n.Set, n.Mute);
            _log?.Invoke("other apps' sound was still down from a run that ended early: put back");
        }
        finally
        {
            File.Delete(_journal);
        }
    }

    private void Try(string what, Action action)
    {
        try
        {
            action();
        }
        catch (Exception e)
        {
            _log?.Invoke($"{what} failed: {e.GetType().Name}: {e.Message}");
        }
    }

    private static bool IsAudioError(Exception e) => e is COMException or InvalidOperationException or InvalidCastException or ArgumentException;

    private void OnExit(object? sender, EventArgs e) => Dispose();

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        AppDomain.CurrentDomain.ProcessExit -= OnExit;
        _wanted.CompleteAdding();
        // It writes to the disk first, and on a busy PC that took longer than a second (24 Dec 2026): then the sound of other apps stayed low.
        _thread.Join(LongestClose);
    }
}

/// <summary>The Windows volume mixer (NAudio), media controls and the sleep timer.</summary>
public sealed partial class WindowsQuietPlatform : IQuietPlatform
{
    private sealed class Sound(AudioSessionControl session, string id) : IAppSound
    {
        public string Id => id;

        public float Volume
        {
            get => session.SimpleAudioVolume.Volume;
            set => session.SimpleAudioVolume.Volume = value;
        }

        public bool Muted
        {
            get => session.SimpleAudioVolume.Mute;
            set => session.SimpleAudioVolume.Mute = value;
        }
    }

    public IReadOnlyList<IAppSound> OtherApps()
    {
        using var devices = new MMDeviceEnumerator();
        if (!devices.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)) return [];
        var sessions = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).AudioSessionManager.Sessions;
        var sounds = new List<IAppSound>();
        for (var i = 0; i < sessions.Count; i++)
        {
            var session = sessions[i];
            if (session.GetProcessID != (uint)Environment.ProcessId) sounds.Add(new Sound(session, session.GetSessionIdentifier));
        }
        return sounds;
    }

    public Action? PauseMedia()
    {
        var manager = GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().GetAwaiter().GetResult();
        var paused = new List<GlobalSystemMediaTransportControlsSession>();
        foreach (var session in manager.GetSessions())
        {
            if (session.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
                && session.TryPauseAsync().AsTask().GetAwaiter().GetResult()) paused.Add(session);
        }
        if (paused.Count == 0) return null;
        return () =>
        {
            foreach (var session in paused)
            {
                // Not if the user stopped it, or started it again, meanwhile.
                if (session.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused)
                    _ = session.TryPlayAsync().AsTask().GetAwaiter().GetResult();
            }
        };
    }

    private const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 1;

    public void KeepAwake(bool on) => SetThreadExecutionState(on ? ES_CONTINUOUS | ES_SYSTEM_REQUIRED : ES_CONTINUOUS);

    [LibraryImport("kernel32.dll")]
    private static partial uint SetThreadExecutionState(uint flags);
}
