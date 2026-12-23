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
    private AppSettings _now;
    private VoiceNow _seen;
    private bool _following;

    public LiveSettings(SettingsFile file, IVoice voice)
    {
        (_file, _voice, _now, _seen) = (file, voice, file.Start, voice.Now);
        Shown = new ConnectedSettings(_now);
        Shown.Appearance.PropertyChanged += (_, _) => Save(_now with { Appearance = Enum.Parse<Appearance>(Shown.Appearance.Selected.Name) });
        foreach (var (setting, change) in ((Switch, Func<VoiceSettings, bool, VoiceSettings>)[])
        [
            (Shown.HandsFree, (s, on) => s with { HandsFree = on }),
            (Shown.IgnoreOthers, (s, on) => s with { IgnoreOthers = on }),
            (Shown.LongerRequests, (s, on) => s with { LongerRequests = on }),
            (Shown.FaceAndHands, (s, on) => s with { FaceAndHands = on }),
        ])
            setting.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(Switch.IsOn) || _following) return;
                setting.Says = "";
                Save(_now with { Voice = change(_now.Voice, setting.IsOn) });
                _voice.Use(_now.Voice);
            };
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
            if (wentBack is not null) voice = voice with { IgnoreOthers = wentBack.To.IgnoreOthers, FaceAndHands = wentBack.To.FaceAndHands };

            foreach (var (setting, was, isNow) in ((Switch, bool, bool)[])
                [(Shown.IgnoreOthers, _now.Voice.IgnoreOthers, voice.IgnoreOthers), (Shown.FaceAndHands, _now.Voice.FaceAndHands, voice.FaceAndHands)])
            {
                setting.CanChange = !now.IsRestarting;
                setting.Says = wentBack is not null && was != isNow ? $"{AppInfo.Name} didn’t start with this {(was ? "on" : "off")}, so it’s {(isNow ? "on" : "off")} again. {wentBack.Why}".TrimEnd()
                    : now.IsRestarting ? StartsAgain
                    : setting.Says == StartsAgain ? "" : setting.Says;
                setting.IsOn = isNow;
            }
            Shown.HandsFree.IsOn = voice.HandsFree;
            if (voice != _now.Voice) Save(_now with { Voice = voice });
        }
        finally
        {
            _following = false;
        }
    }

    private void Save(AppSettings settings)
    {
        _now = settings;
        _file.Save(settings);
    }
}
