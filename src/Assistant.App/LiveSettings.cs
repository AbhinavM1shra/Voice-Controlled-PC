using System.Windows.Threading;
using Assistant.App.Engine;
using Assistant.App.Saved;
using Assistant.App.ViewModels;
using Assistant.Theme;

namespace Assistant.App;

/// <summary>
/// The settings of the real app: what the user changes on the pages is saved and goes to the engine, and what changes there,
/// such as hands-free with a double tap of the talk key, is saved and shown on the pages. Use it on the window's thread.
/// </summary>
internal sealed class LiveSettings
{
    private const string StartsAgain = "Starting again…";

    private readonly SettingsFile _file;
    private readonly IVoice _voice;
    private readonly IReadOnlyList<Part> _parts;
    private AppSettings _now;
    private VoiceNow _seen;
    private bool _following;
    private string _missing = "";

    public LiveSettings(SettingsFile file, IVoice voice)
    {
        (_file, _voice, _now, _seen) = (file, voice, file.Start, voice.Now);
        Shown = new ConnectedSettings(_now);
        Shown.Appearance.PropertyChanged += (_, _) =>
        {
            var appearance = Enum.Parse<Appearance>(Shown.Appearance.Selected.Name);
            Save(_now with { Appearance = appearance });
            _voice.SetAppearance(appearance);
        };
        Shown.BarPosition.PropertyChanged += (_, _) =>
        {
            Save(_now with { BarAtBottom = Shown.BarPosition.Selected.Name == ConnectedSettings.Positions[1] });
            _voice.PlaceBar(_now.BarAtBottom);
        };
        Shown.ShowBar.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Switch.IsOn) && !_following) ShowBar(Shown.ShowBar.IsOn);
        };
        foreach (var setting in (Switch[])[Shown.ShowPanel, Shown.MarkUnsure]) setting.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(Switch.IsOn)) return;
            Save(_now with { ShowsWords = Shown.ShowPanel.IsOn, MarksUnsure = Shown.MarkUnsure.IsOn });
            // Just turned on it is there at once, and not only with the next dictation.
            _voice.UseWords(_now.ShowsWords, _now.MarksUnsure, showsEmpty: setting == Shown.ShowPanel);
        };
        voice.UseWords(_now.ShowsWords, _now.MarksUnsure, showsEmpty: false);
        _parts =
        [
            OneOf(Shown.Microphone, s => s.Microphone?.Id ?? "", (s, m) => s with { Microphone = m.Id.Length > 0 ? new MicrophoneChoice(m.Id, m.Name) : null }),
            OneOf(Shown.TalkKey, s => s.TalkKey, (s, key) => s with { TalkKey = key.Id }),
            OnOff(Shown.Sounds, s => s.Sounds, (s, on) => s with { Sounds = on }),
            OneOf(Shown.Documents, s => ConnectedSettings.Styles[s.TidyDocuments ? 0 : 1], (s, style) => s with { TidyDocuments = style.Id == ConnectedSettings.Styles[0] }),
            OneOf(Shown.Editors, s => ConnectedSettings.Styles[s.TidyEditors ? 0 : 1], (s, style) => s with { TidyEditors = style.Id == ConnectedSettings.Styles[0] }),
            OneOf(Shown.LargeNumbers, s => ConnectedSettings.Numbers[s.IndianNumbers ? 1 : 0], (s, number) => s with { IndianNumbers = number.Id == ConnectedSettings.Numbers[1] }),
            OnOff(Shown.LearnNames, s => s.LearnCorrections, (s, on) => s with { LearnCorrections = on }),
            OnOff(Shown.StartInTextBoxes, s => s.StartsInTextBoxes, (s, on) => s with { StartsInTextBoxes = on }),
            OneOf(Shown.Camera, s => s.Camera, (s, camera) => s with { Camera = camera.Id }),
            OnOff(Shown.CameraOffWhenAway, s => s.CameraOffWhenAway, (s, on) => s with { CameraOffWhenAway = on }),
            OnOff(Shown.PointWithHead, s => s.PointWithHead, (s, on) => s with { PointWithHead = on }),
            OnOff(Shown.FaceGestures, s => s.FaceGestures, (s, on) => s with { FaceGestures = on }),
            OnOff(Shown.HandGestures, s => s.HandGestures, (s, on) => s with { HandGestures = on }),
            OnOff(Shown.ClickByHolding, s => s.ClickByHolding, (s, on) => s with { ClickByHolding = on }),
            OnOff(Shown.Dictation, s => s.Dictation, (s, on) => s with { Dictation = on }),
            OnOff(Shown.ListsByVoice, s => s.ListsByVoice, (s, on) => s with { ListsByVoice = on }),
            OnOff(Shown.ClickThis, s => s.ClickThis, (s, on) => s with { ClickThis = on }),
            OnOff(Shown.HandsFree, s => s.HandsFree, (s, on) => s with { HandsFree = on }),
            OnOff(Shown.IgnoreOthers, s => s.IgnoreOthers, (s, on) => s with { IgnoreOthers = on }),
            OnOff(Shown.LongerRequests, s => s.LongerRequests, (s, on) => s with { LongerRequests = on }),
            OnOff(Shown.FaceAndHands, s => s.FaceAndHands, (s, on) => s with { FaceAndHands = on }),
        ];
        Shown.Steadiness.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Level.Value)) Change(s => s with { Steadiness = (int)Math.Round(Shown.Steadiness.Value) });
        };
        foreach (var gesture in Shown.Gestures.All) gesture.Use.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Switch.IsOn)) Change(s => s with { Gestures = Shown.Gestures.On });
        };
        Shown.PointWithHead.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Switch.IsOn)) SayWhatNeedsTheHead();
        };
        SayWhatNeedsTheHead();
        Shown.KeepActivity.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Switch.IsOn)) KeepActivity();
        };
        Shown.DeleteAfter.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Choice.Selected)) KeepActivity();
        };
        foreach (var setting in (Setting[])[Shown.UpdateByItself, Shown.CheckForUpdates, Shown.EarlyVersions, Shown.UpdateChecks, Shown.AskBigDownloads]) setting.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Switch.IsOn) or nameof(Choice.Selected)) UseUpdates();
        };
        voice.Updates.Use(_now.Updates);
        // Off deletes the file. When the settings could not be read, that is not what the user has chosen.
        if (_now.KeepsActivity || file.Problem is null) voice.Activity.Keep(_now.KeepsActivity, _now.ActivityDays);
        var window = Dispatcher.CurrentDispatcher;
        voice.Changed += () => window.BeginInvoke(Follow);
        voice.PanelClosed += () => window.BeginInvoke(() => Shown.ShowPanel.IsOn = false);
        voice.MicrophonesChanged += () => window.BeginInvoke(OfferMicrophones);
        OfferMicrophones();
        voice.CamerasChanged += () => window.BeginInvoke(OfferCameras);
        OfferCameras();
        file.Changed += () => window.BeginInvoke(() => ProblemChanged?.Invoke());
    }

    /// <summary>What the pages show and change.</summary>
    public ConnectedSettings Shown { get; }

    /// <summary>What went wrong with the file, for Home; null: nothing.</summary>
    public string? Problem => _file.Problem;

    public event Action? ProblemChanged;

    /// <summary>Done when every change so far is in the file.</summary>
    public Task Saved => _file.Saved;

    public WindowPlace? Window
    {
        get => _now.Window;
        set
        {
            if (value is not null && value != _now.Window) Save(_now with { Window = value });
        }
    }

    public bool KnowsTheIcon
    {
        get => _now.KnowsTheIcon;
        set => Save(_now with { KnowsTheIcon = value });
    }

    /// <summary>What the engine has changed itself. Only what is another value than the last time: what the user has just changed may not be there yet.</summary>
    private void Follow()
    {
        var (before, now) = (_seen, _voice.Now);
        _seen = now;
        _following = true;
        try
        {
            var voice = _now.Voice;
            if (now.HandsFree != before.HandsFree) voice = voice with { HandsFree = now.HandsFree };
            // Hidden while it was still starting counts, too. When the bar doesn't work, that is nobody's wish.
            if (now.IsRunning && !now.HasBarFailed && (now.IsBarShown != before.IsBarShown || !before.IsRunning)) voice = voice with { IsBarShown = now.IsBarShown };
            var wentBack = now.WentBack is { } back && !ReferenceEquals(back, before.WentBack) ? now.WentBack : null;
            if (wentBack is not null) voice = voice.StartedAs(wentBack.To);

            foreach (var part in _parts)
            {
                if (part.NeedsRestart)
                {
                    var setting = part.Shown;
                    var (was, isNow) = (part.Words(_now.Voice), part.Words(voice));
                    setting.CanChange = !now.IsRestarting;
                    setting.Says = wentBack is not null && was != isNow ? $"{AppInfo.Name} didn’t start with {(setting is Switch ? "this " : "")}{was}, so it’s {isNow} again. {wentBack.Why}".TrimEnd()
                        : now.IsRestarting ? StartsAgain
                        : setting.Says == StartsAgain ? "" : setting.Says;
                }
                part.Show(voice);
            }
            Shown.ShowBar.IsOn = voice.IsBarShown;
            if (voice != _now.Voice) Save(_now with { Voice = voice });
            SayWhereTheMicrophoneIs();
        }
        finally
        {
            _following = false;
        }
    }

    /// <summary>The microphones that are on now, and the chosen one also while it isn't there.</summary>
    private void OfferMicrophones()
    {
        if (_voice.Microphones is not { } there) return;
        _following = true;
        try
        {
            var chosen = _now.Voice.Microphone;
            Shown.Microphone.Offer([("", ConnectedSettings.DefaultMicrophone), .. there.Select(m => (m.Id, m.Name)),
                .. chosen is not null && !there.Any(m => IsSame(m, chosen)) ? ((string, string)[])[(chosen.Id, chosen.Name)] : []]);
        }
        finally
        {
            _following = false;
        }
        SayWhereTheMicrophoneIs();
    }

    private void SayWhereTheMicrophoneIs()
    {
        var setting = Shown.Microphone;
        var missing = _voice.Microphones is { } there && _now.Voice.Microphone is { } chosen && !there.Any(m => IsSame(m, chosen))
            ? $"“{chosen.Name}” isn’t connected, so it uses Windows’ default" : "";
        // Other words about it, such as that it starts again, are more important.
        if (setting.Says.Length > 0 && setting.Says != _missing) return;
        setting.Says = _missing = missing;
    }

    // As with the microphones: the chosen one is in the list also while it isn't there.
    private void OfferCameras()
    {
        if (_voice.Cameras is not { } there) return;
        _following = true;
        try
        {
            var chosen = _now.Voice.Camera;
            Shown.Camera.Offer([("", ConnectedSettings.FrontCamera), .. there.Select(c => (c, c)), .. chosen.Length > 0 && !there.Contains(chosen) ? ((string, string)[])[(chosen, chosen)] : []]);
        }
        finally
        {
            _following = false;
        }
        SayWhereTheCameraIs();
    }

    private void SayWhereTheCameraIs()
    {
        if (_voice.Cameras is not { } there || Shown.Camera.Says == StartsAgain) return;
        var chosen = _now.Voice.Camera;
        Shown.Camera.Says = there.Count == 0 ? "No camera found" : chosen.Length > 0 && !there.Contains(chosen) ? $"“{chosen}” isn’t connected, so it uses the one in front" : "";
    }

    private void SayWhatNeedsTheHead()
    {
        var head = Shown.PointWithHead.IsOn;
        (Shown.ClickByHolding.CanChange, Shown.ClickByHolding.Says) = (head, head ? "" : NeedsHead);
        (Shown.Steadiness.CanChange, Shown.Steadiness.Says) = (head, head ? "" : NeedsHead);
    }

    private const string NeedsHead = "Only when you point with your head";

    /// <summary>
    /// Shows the status bar or hides it, and keeps that. Not with the other settings of the engine: it works at once, also while the engine is busy or
    /// doesn't run, and a bar that has failed is tried again although it was to be shown all the time.
    /// </summary>
    public void ShowBar(bool on)
    {
        Save(_now with { Voice = _now.Voice with { IsBarShown = on } });
        _following = true;
        try
        {
            Shown.ShowBar.IsOn = on;
        }
        finally
        {
            _following = false;
        }
        _voice.ShowBar(on);
    }

    /// <summary>Opens or closes the window with the camera's picture.</summary>
    public void ShowCamera(bool on) => _voice.ShowCamera(on);

    private static bool IsSame(MicrophoneChoice one, MicrophoneChoice other) => one.Id.Equals(other.Id, StringComparison.OrdinalIgnoreCase);

    /// <summary>"Test" next to the microphone: listens for a moment, and says in the row what it heard.</summary>
    public async Task TestMicrophoneAsync()
    {
        var setting = Shown.Microphone;
        if (!setting.CanChange) return; // it is being tested, or starts again
        setting.CanChange = false;
        setting.Says = "Listening. Say something";
        var hears = await _voice.TestMicrophoneAsync();
        setting.CanChange = !_voice.Now.IsRestarting;
        setting.Says = hears switch
        {
            MicrophoneHears.You => "It hears you",
            MicrophoneHears.Little => "Very quiet. Move closer or turn it up in Windows",
            MicrophoneHears.Nothing => "No sound",
            _ => $"This needs {AppInfo.Name}, and it isn’t running",
        };
    }

    private void UseUpdates()
    {
        var asks = Shown.AskBigDownloads.IsOn;
        Save(_now with { AsksBigDownloads = asks, Updates = new UpdateWishes(Shown.UpdateByItself.IsOn, int.Parse(Shown.CheckForUpdates.Selected.Id, System.Globalization.CultureInfo.InvariantCulture), Shown.EarlyVersions.IsOn, Shown.UpdateChecks.IsOn, asks) });
        _voice.Updates.Use(_now.Updates);
    }

    private void KeepActivity()
    {
        (Shown.DeleteAfter.CanChange, Shown.DeleteAfter.Says) = (Shown.KeepActivity.IsOn, Shown.KeepActivity.IsOn ? "" : ConnectedSettings.OnlyWhenKept);
        Save(_now with { KeepsActivity = Shown.KeepActivity.IsOn, ActivityDays = int.Parse(Shown.DeleteAfter.Selected.Id, System.Globalization.CultureInfo.InvariantCulture) });
        _voice.Activity.Keep(_now.KeepsActivity, _now.ActivityDays);
    }

    /// <summary>One setting of the engine, and where it is on the pages.</summary>
    /// <param name="Words">What it is set to, in words: "on", or "“F8”".</param>
    /// <param name="Show">Shows what it is set to.</param>
    /// <param name="NeedsRestart">It is only read when the engine starts.</param>
    private sealed record Part(Setting Shown, Func<VoiceSettings, string> Words, Action<VoiceSettings> Show, bool NeedsRestart);

    private Part OnOff(Switch shown, Func<VoiceSettings, bool> get, Func<VoiceSettings, bool, VoiceSettings> set)
    {
        shown.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Switch.IsOn)) Use(shown, s => set(s, shown.IsOn));
        };
        return new Part(shown, s => get(s) ? "on" : "off", s => shown.IsOn = get(s), NeedsRestart(s => set(s, !get(s))));
    }

    private Part OneOf(Choice shown, Func<VoiceSettings, string> get, Func<VoiceSettings, Choice.Option, VoiceSettings> set)
    {
        shown.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Choice.Selected)) Use(shown, s => set(s, shown.Selected));
        };
        return new Part(shown, s => $"“{shown.Options.FirstOrDefault(o => o.Id == get(s))?.Name}”", s => shown.SelectId(get(s)), NeedsRestart(s => set(s, new Choice.Option(shown, "another", "another"))));
    }

    // Asked of the settings themselves, which know it: without the camera, and with it.
    private static bool NeedsRestart(Func<VoiceSettings, VoiceSettings> change) =>
        ((VoiceSettings[])[new VoiceSettings(), new VoiceSettings(FaceAndHands: true)]).Any(s => change(s).NeedsRestartFrom(s));

    /// <summary>The user has changed a setting.</summary>
    private void Use(Setting shown, Func<VoiceSettings, VoiceSettings> change)
    {
        if (_following) return;
        shown.Says = "";
        Change(change);
        SayWhereTheMicrophoneIs();
        SayWhereTheCameraIs();
    }

    private void Change(Func<VoiceSettings, VoiceSettings> change)
    {
        if (_following) return;
        Save(_now with { Voice = change(_now.Voice) });
        _voice.Use(_now.Voice, Shown.ChangedAt);
    }

    private void Save(AppSettings settings)
    {
        _now = settings;
        _file.Save(settings);
    }
}
