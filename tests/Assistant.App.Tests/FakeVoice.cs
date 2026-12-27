using Assistant.App.Engine;
using Assistant.App.ViewModels;

namespace Assistant.App.Tests;

/// <summary>A voice control that is what a test says it is, and remembers what was asked of it.</summary>
internal sealed class FakeVoice(VoiceState state = VoiceState.Starting) : IVoice
{
    private VoiceNow _now = new(state, "Right Shift");

    public VoiceNow Now
    {
        get => _now;
        set
        {
            _now = value;
            Changed?.Invoke();
        }
    }

    public event Action? Changed;

    public event Action? OpenAsked;

    public event Action? QuitAsked;

    public void AskToQuit() => QuitAsked?.Invoke();

    /// <summary>"Open voice control" was said.</summary>
    public void AskToOpen() => OpenAsked?.Invoke();

    public List<string> Asked { get; } = [];

    /// <summary>How long it takes to stop.</summary>
    public Task Stopping { get; init; } = Task.CompletedTask;

    public void Start() => Asked.Add("start");

    public Task StopAsync()
    {
        Asked.Add("stop");
        return Stopping;
    }

    public void TryAgain() => Asked.Add("try again");

    public void WokeUp() => Asked.Add("check");

    /// <summary>Who practises now; null: nobody.</summary>
    public IPractises? Practises { get; private set; }

    public IDisposable Practise(IPractises who)
    {
        Practises = who;
        return new End(this);
    }

    private sealed class End(FakeVoice voice) : IDisposable
    {
        public void Dispose() => voice.Practises = null;
    }

    public bool IsBusy { get; set; }

    /// <summary>What was to be on the status bar.</summary>
    /// <summary>What the app told on the bar.</summary>
    public List<string> Told { get; } = [];

    public void Tell(Assistant.Bar.AppNoteKind what, string name = "", string text = "", int percent = 0) => Told.Add($"{what} {name} {text} {(percent > 0 ? percent : "")}".Trim());

    public event Action<Assistant.Bar.BarAct>? BarPressed;

    public void PressOnBar(Assistant.Bar.BarAct act) => BarPressed?.Invoke(act);

    public IUpdates Updates { get; init; } = new NoUpdates();

    public IRemoval Removal { get; init; } = new NoRemoval();

    public bool Acts { get; set; } = true;

    /// <summary>The settings on the pages, for tests of set-up.</summary>
    public ConnectedSettings? Shown { get; set; }

    /// <summary>As in this copy, which is for development.</summary>
    public IStartUp? StartUp { get; init; } = new RealStartUp(new Voice.StartWithWindows(null!, null, AppInfo.Id));

    /// <summary>Everything is here, and somebody has added it by hand.</summary>
    public IModels Models { get; init; } = FakeModels.AllByHand();

    /// <summary>What typing a test sentence gives.</summary>
    public bool? Types { get; set; } = true;

    public Task<bool?> TryTypingAsync(string text)
    {
        Asked.Add($"type {text}");
        return Task.FromResult(Types);
    }

    public SetUpParts? SetUp { get; init; }

    /// <summary>What the language model needs for two questions.</summary>
    public double? Seconds { get; set; }

    public Task<double?> TimeLongerRequestAsync() => Task.FromResult(Seconds);

    /// <summary>What the next check finds.</summary>
    public TaskCompletionSource<CheckResult?> Finds { get; set; } = new();

    public Task<CheckResult?> CheckAsync() => Finds.Task;

    public IReadOnlyList<string> Lines => Noted;

    public List<string> Noted { get; } = [];

    public void Note(string line, Exception? error = null) => Noted.Add(line);

    public Task<string?> SaveReportAsync(string to)
    {
        Asked.Add($"report {to}");
        return Task.FromResult(Problem);
    }

    public void Dictate(bool on) => Asked.Add(on ? "dictate" : "commands");

    public void Pause(bool on) => Asked.Add(on ? "pause" : "resume");

    /// <summary>The settings it was given, in order.</summary>
    public List<VoiceSettings> Used { get; } = [];

    public void Use(VoiceSettings settings, string by = "")
    {
        Used.Add(settings);
        ChangedBy.Add(by);
    }

    /// <summary>What was said to have changed the settings, each time.</summary>
    public List<string> ChangedBy { get; } = [];

    public void SetAppearance(Assistant.Theme.Appearance appearance) => Asked.Add($"colours: {appearance}");

    public (System.Windows.Media.Color Line, System.Windows.Media.Color Halo, System.Windows.Media.Color OnLine)? Overlay { get; private set; }

    public void SetOverlay(System.Windows.Media.Color line, System.Windows.Media.Color halo, System.Windows.Media.Color onLine) => Overlay = (line, halo, onLine);

    /// <summary>Where a card of the app is.</summary>
    public System.Windows.Rect? Kept { get; private set; }

    public void KeepFree(System.Windows.Rect? card) => Kept = card;

    /// <summary>The last wish for the panel: "panel, marks, shows empty".</summary>
    public string Words { get; private set; } = "";

    public void UseWords(bool panel, bool marks, bool showsEmpty) => Words = $"{(panel ? "panel" : "")} {(marks ? "marks" : "")} {(panel && showsEmpty ? "empty" : "")}".Replace("  ", " ").Trim();

    public event Action? PanelClosed;

    public void ClosePanel() => PanelClosed?.Invoke();

    public void PlaceBar(bool atBottom) => Asked.Add(atBottom ? "bar at the bottom" : "bar at the top");

    public void ShowBar(bool on) => Asked.Add(on ? "show the bar" : "hide the bar");

    public IReadOnlyList<SayGroup> WhatCanISay() => [new("Apps", [new("open <app>", ""), new("close window", "It asks first")]), new("Tips", [new("stop", "Stops what is running")])];

    /// <summary>The real ones, but only in memory.</summary>
    public IReadOnlyList<MicrophoneChoice>? Microphones { get; private set; }

    public event Action? MicrophonesChanged;

    /// <summary>What is plugged in from now on.</summary>
    public void PlugIn(params MicrophoneChoice[] microphones)
    {
        Microphones = microphones;
        MicrophonesChanged?.Invoke();
    }

    public IReadOnlyList<string>? Cameras { get; private set; }

    public event Action? CamerasChanged;

    public void PlugInCameras(params string[] cameras)
    {
        Cameras = cameras;
        CamerasChanged?.Invoke();
    }

    public void TurnCamera(bool on) => Asked.Add(on ? "turn the camera on" : "turn the camera off");

    public void ShowCamera(bool on) => Asked.Add(on ? "show the camera" : "hide the camera");

    public void GuideFace(bool on, bool points = false) => Asked.Add(on ? "guide the face" : points ? "the face is done, and the head points" : "the face is done");

    public void MeasureFace(FaceMeasure what, string? gesture = null) => Asked.Add($"measure {what}{(gesture is null ? "" : $" {gesture}")}");

    /// <summary>What the next test of the microphone says.</summary>
    public TaskCompletionSource<MicrophoneHears?> Hears { get; set; } = new();

    public Task<MicrophoneHears?> TestMicrophoneAsync() => Hears.Task;

    public IYourWords YourWords { get; init; } = new RealYourWords(new Voice.UserFiles(null), _ => { }, () => Voice.AppIndex.Build([], new Dictionary<string, string>()));

    /// <summary>The real list, but only in memory.</summary>
    public IActivity Activity { get; init; } = new RealActivity(new Voice.UserFiles(null));

    public IParts Parts { get; init; } = new RealParts(new Voice.PartsOnDisk(Path.GetTempPath(), Path.GetTempPath(), Path.GetTempPath()));

    /// <summary>What Windows says the next time it is asked.</summary>
    public Permissions Allows { get; set; } = new(Permission.Allowed, Permission.Allowed);

    public IPermissions? Permissions => new FakePermissions(this);

    private sealed class FakePermissions(FakeVoice voice) : IPermissions
    {
        public Task<Permissions> LookAsync() => Task.FromResult(voice.Allows);
    }

    /// <summary>What saving and forgetting say.</summary>
    public string? Problem { get; set; }

    public Task<string?> SaveCopyAsync(string to)
    {
        Asked.Add($"save a copy in {to}");
        return Task.FromResult(Problem);
    }

    public Task<string?> ForgetEverythingAsync()
    {
        Asked.Add("forget everything");
        return Task.FromResult(Problem);
    }

    public bool IsPretend => false;
}
