using Assistant.App.Engine;

namespace Assistant.App.Pretend;

/// <summary>An engine that always works and does nothing: for --pretend, the pictures and the tests.</summary>
internal sealed class PretendVoice(PretendApp app) : IVoice
{
    public VoiceNow Now { get; } = new(VoiceState.Ready, app.TalkKey, $"Your microphone, camera and speech were checked when it started. Hold {app.TalkKey} and say what you need.");

    public event Action? OpenAsked
    {
        add { }
        remove { }
    }

    public event Action? QuitAsked
    {
        add { }
        remove { }
    }

    public event Action? Changed
    {
        add { }
        remove { }
    }

    public void Start()
    {
    }

    public Task StopAsync() => Task.CompletedTask;

    public void TryAgain()
    {
    }

    public void WokeUp()
    {
    }

    public IDisposable Practise(IPractises who) => throw new NotSupportedException();

    public bool IsBusy => false;

    public void Tell(Assistant.Bar.AppNoteKind what, string name = "", string text = "", int percent = 0)
    {
    }

    public event Action<Assistant.Bar.BarAct>? BarPressed
    {
        add { }
        remove { }
    }

    public IUpdates Updates { get; } = new NoUpdates();

    public IRemoval Removal { get; } = new NoRemoval();

    public bool Acts => false;

    public IStartUp? StartUp => null;

    public IModels Models { get; } = new PretendModels();

    public void Dictate(bool on)
    {
    }

    public Task<bool?> TryTypingAsync(string text) => Task.FromResult<bool?>(null);

    public SetUpParts? SetUp => null;

    public Task<double?> TimeLongerRequestAsync() => Task.FromResult<double?>(null);

    public Task<CheckResult?> CheckAsync() => Task.FromResult<CheckResult?>(null);

    public IReadOnlyList<string> Lines => [];

    public Task<string?> SaveReportAsync(string to) => Task.FromResult<string?>(null);

    public void Note(string line, Exception? error = null)
    {
    }

    public void Pause(bool on)
    {
    }

    public void Use(VoiceSettings settings, string by = "")
    {
    }

    public void SetAppearance(Assistant.Theme.Appearance appearance) { }

    public void SetOverlay(System.Windows.Media.Color line, System.Windows.Media.Color halo, System.Windows.Media.Color onLine) { }

    public void KeepFree(System.Windows.Rect? card) { }

    public void PlaceBar(bool atBottom) { }

    public void UseWords(bool panel, bool marks, bool showsEmpty) { }

    public event Action? PanelClosed
    {
        add { }
        remove { }
    }

    public void ShowBar(bool on)
    {
    }

    public IReadOnlyList<SayGroup> WhatCanISay() => [];

    public IReadOnlyList<MicrophoneChoice>? Microphones => null;

    public event Action? MicrophonesChanged
    {
        add { }
        remove { }
    }

    public IReadOnlyList<string>? Cameras => null;

    public event Action? CamerasChanged
    {
        add { }
        remove { }
    }

    public void TurnCamera(bool on)
    {
    }

    public void ShowCamera(bool on)
    {
    }

    public void GuideFace(bool on, bool points = false)
    {
    }

    public void MeasureFace(FaceMeasure what, string? gesture = null)
    {
    }

    public Task<MicrophoneHears?> TestMicrophoneAsync() => Task.FromResult<MicrophoneHears?>(null);

    public IYourWords YourWords => app.YourWords;

    public IActivity Activity { get; } = new PretendActivity();

    public IPermissions? Permissions => null;

    public Task<string?> SaveCopyAsync(string to) => Task.FromResult<string?>(null);

    public Task<string?> ForgetEverythingAsync() => Task.FromResult<string?>(null);

    public IParts Parts { get; } = new PretendParts();

    public bool IsPretend => true;

    private sealed class PretendParts : IParts
    {
        // The design's: 661 MB and 4.2 GB.
        public Task<PartSizes> SizesAsync() => Task.FromResult(new PartSizes(661L << 20, 4_509_715_661, null));
    }
}
