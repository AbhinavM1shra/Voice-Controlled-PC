using Assistant.Understand.Config;
using Assistant.Voice;
using VoicePc;
using VoicePc.Speech;

namespace Assistant.Voice.Tests;

/// <summary>Other apps' sound while the user speaks (20 Dec 2026, dictation.quiet_audio).</summary>
public sealed class QuietAudioTests : IDisposable
{
    private sealed class Sound(string id, float volume) : IAppSound
    {
        public string Id => id;
        public float Volume { get; set; } = volume;
        public bool Muted { get; set; }
    }

    private sealed class FakePlatform : IQuietPlatform
    {
        public List<Sound> Sounds { get; } = [new("music", 0.8f), new("browser", 1f)];
        public bool Awake { get; private set; }
        public bool Paused { get; private set; }
        public bool Fails { get; set; }
        public IReadOnlyList<IAppSound> OtherApps() => Fails ? throw new InvalidOperationException("no device") : Sounds;
        public void KeepAwake(bool on) => Awake = on;

        public Action? PauseMedia()
        {
            Paused = true;
            return () => Paused = false;
        }
    }

    private readonly FakePlatform _platform = new();
    private readonly string _journal = Path.Combine(Path.GetTempPath(), $"quiet-{Guid.NewGuid():N}.json");

    public void Dispose() => File.Delete(_journal);

    private static ActivationChanged Key(bool held) => new(TimeSpan.Zero, held, false, false, RecognitionMode.Command, held);

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 2000 && !done(); i++) await Task.Delay(10);
        Assert.True(done());
    }

    [Fact]
    public async Task The_sound_goes_down_while_the_key_is_held_and_comes_back()
    {
        using var quiet = new QuietAudioWhileSpeaking(new DictationConfig(), _platform, _journal);

        quiet.On(Key(true));
        await Until(() => _platform.Sounds[1].Volume < 0.5f);
        Assert.Equal(0.16f, _platform.Sounds[0].Volume, 3);
        Assert.True(_platform.Awake);
        Assert.True(File.Exists(_journal));

        quiet.On(Key(false));
        await Until(() => !_platform.Awake);
        Assert.Equal([0.8f, 1f], _platform.Sounds.Select(s => s.Volume));
        Assert.False(File.Exists(_journal));
    }

    [Fact]
    public async Task A_tap_does_not_touch_the_sound()
    {
        using var quiet = new QuietAudioWhileSpeaking(new DictationConfig(), _platform, _journal);

        quiet.On(Key(true));
        quiet.On(Key(false));
        await Task.Delay(250);

        Assert.Equal([0.8f, 1f], _platform.Sounds.Select(s => s.Volume));
        Assert.False(_platform.Awake);
    }

    [Fact]
    public async Task A_volume_the_user_changed_meanwhile_is_left()
    {
        using var quiet = new QuietAudioWhileSpeaking(new DictationConfig(), _platform, _journal);
        quiet.On(Key(true));
        await Until(() => _platform.Sounds[1].Volume < 0.5f);

        _platform.Sounds[0].Volume = 0.5f;
        quiet.On(Key(false));
        await Until(() => !_platform.Awake);

        Assert.Equal([0.5f, 1f], _platform.Sounds.Select(s => s.Volume));
    }

    [Fact]
    public async Task Mute_leaves_what_was_muted_already()
    {
        _platform.Sounds[0].Muted = true;
        using var quiet = new QuietAudioWhileSpeaking(new DictationConfig { QuietAudio = QuietAudio.Mute }, _platform, _journal);
        quiet.On(Key(true));
        await Until(() => _platform.Sounds[1].Muted);

        quiet.On(Key(false));
        await Until(() => !_platform.Awake);

        Assert.True(_platform.Sounds[0].Muted);
        Assert.False(_platform.Sounds[1].Muted);
    }

    [Fact]
    public async Task Media_is_paused_and_started_again_when_asked_for()
    {
        using var quiet = new QuietAudioWhileSpeaking(new DictationConfig { QuietAudio = QuietAudio.Off, PauseMedia = true }, _platform, _journal);
        quiet.On(Key(true));
        await Until(() => _platform.Paused);
        quiet.On(Key(false));
        await Until(() => !_platform.Paused);
        Assert.Equal([0.8f, 1f], _platform.Sounds.Select(s => s.Volume));
    }

    [Fact]
    public async Task Closing_while_the_key_is_held_puts_the_sound_back()
    {
        // Closing waits for it. How long at most doesn't matter here, and next to other tests three seconds were too few.
        var quiet = new QuietAudioWhileSpeaking(new DictationConfig(), _platform, _journal) { LongestClose = TimeSpan.FromSeconds(60) };
        quiet.On(Key(true));
        await Until(() => _platform.Sounds[1].Volume < 0.5f);

        quiet.Dispose();

        Assert.Equal([0.8f, 1f], _platform.Sounds.Select(s => s.Volume));
    }

    [Fact]
    public async Task A_run_that_crashed_is_put_right_by_the_next_one()
    {
        _platform.Sounds[0].Volume = 0.16f;
        File.WriteAllText(_journal, """[{"Id":"music","Before":0.8,"Set":0.16,"Mute":false}]""");

        using var quiet = new QuietAudioWhileSpeaking(new DictationConfig(), _platform, _journal);

        await Until(() => !File.Exists(_journal));
        Assert.Equal(0.8f, _platform.Sounds[0].Volume);
    }

    [Fact]
    public async Task A_failure_is_only_logged()
    {
        _platform.Fails = true;
        var log = new List<string>();
        using var quiet = new QuietAudioWhileSpeaking(new DictationConfig(), _platform, _journal, why => { lock (log) log.Add(why); });
        quiet.On(Key(true));
        await Until(() => { lock (log) return log.Count > 0; });
        quiet.On(Key(false));
        await Until(() => !_platform.Awake);
    }
}
