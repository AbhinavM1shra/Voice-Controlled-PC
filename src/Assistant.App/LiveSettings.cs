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

    public LiveSettings(SettingsFile file, IVoice voice)
    {
        (_file, _voice, _now, _seen) = (file, voice, file.Start, voice.Now);
        Shown = new ConnectedSettings(_now);
        Shown.Appearance.PropertyChanged += (_, _) => Save(_now with { Appearance = Enum.Parse<Appearance>(Shown.Appearance.Selected.Name) });
        _parts =
        [
            OnOff(Shown.HandsFree, s => s.HandsFree, (s, on) => s with { HandsFree = on }),
            OnOff(Shown.IgnoreOthers, s => s.IgnoreOthers, (s, on) => s with { IgnoreOthers = on }),
            OnOff(Shown.LongerRequests, s => s.LongerRequests, (s, on) => s with { LongerRequests = on }),
            OnOff(Shown.FaceAndHands, s => s.FaceAndHands, (s, on) => s with { FaceAndHands = on }),
        ];
        var window = Dispatcher.CurrentDispatcher;
        voice.Changed += () => window.BeginInvoke(Follow);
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
            // While it starts there is no bar yet, and that is nobody's wish.
            if (now.IsBarShown != before.IsBarShown && now.IsRunning) voice = voice with { IsBarShown = now.IsBarShown };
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
            if (voice != _now.Voice) Save(_now with { Voice = voice });
        }
        finally
        {
            _following = false;
        }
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

    // Asked of the settings themselves, which know it.
    private static bool NeedsRestart(Func<VoiceSettings, VoiceSettings> change) => change(new VoiceSettings()).NeedsRestartFrom(new VoiceSettings());

    /// <summary>The user has changed a setting.</summary>
    private void Use(Setting shown, Func<VoiceSettings, VoiceSettings> change)
    {
        if (_following) return;
        shown.Says = "";
        Save(_now with { Voice = change(_now.Voice) });
        _voice.Use(_now.Voice);
    }

    private void Save(AppSettings settings)
    {
        _now = settings;
        _file.Save(settings);
    }
}
