using Assistant.App.Saved;
using Assistant.Bar;
using Assistant.Voice;
using VoicePc.Speech;

namespace Assistant.App.Engine;

/// <summary>
/// The app's own status bar (Assistant.Bar) as the engine sees it: this joins the two, which don't know each other. The bar is there from the first start
/// of voice control until the app ends, also while the engine starts again or does not run.
/// </summary>
internal sealed class OwnBar : IHostBar, IAsyncDisposable
{
    private readonly Lock _gate = new();
    private BarWishes _first;
    private StatusBar? _bar;
    private bool _ended;

    public OwnBar(AppSettings settings) =>
        _first = new BarWishes { AppName = AppInfo.Name, Sounds = settings.Voice.Sounds, Appearance = settings.Appearance, AtBottom = settings.BarAtBottom };

    /// <summary>The user has hidden it with its ✕.</summary>
    public event Action? HiddenByUser;

    /// <summary>A button on it that is not the engine's.</summary>
    public event Action<BarAct>? Pressed;

    public event Action<string, Exception?>? Trouble;

    /// <summary>It has given up: see <see cref="HasFailed"/>.</summary>
    public event Action? Failed;

    /// <summary>It does not work, also after a few tries. "Show the bar" tries again.</summary>
    public bool HasFailed { get; private set; }

    /// <summary>Makes it, once. Call it when the app's own thread and resources are there.</summary>
    public void Open()
    {
        lock (_gate)
        {
            if (_bar is not null || _ended) return;
            _bar = new StatusBar(_first);
            _bar.HiddenByUser += () => HiddenByUser?.Invoke();
            _bar.Pressed += act => Pressed?.Invoke(act);
            _bar.Trouble += (what, error) => Trouble?.Invoke(what, error);
            _bar.Failed += () =>
            {
                HasFailed = true;
                Failed?.Invoke();
            };
        }
    }

    public bool IsShown => Now is { IsShown: true };

    public void Show(bool on)
    {
        if (on) HasFailed = false;
        if (Now is { } bar) bar.Show(on);
        else Change(w => w with { IsShown = on });
    }

    public void Change(Func<BarWishes, BarWishes> change)
    {
        lock (_gate)
        {
            if (_bar is null) _first = change(_first);
            else _bar.Change(change);
        }
    }

    public void Post(SpeechEvent e) => Now?.Post(e);

    /// <summary>Something of the app's own.</summary>
    public void Tell(AppNoteKind what, string name, string text, int percent) => Now?.Post(new AppNote(global::VoicePc.MonoClock.Now, what) { Name = name, Text = text, Percent = percent });

    /// <summary>What was heard is gone from it.</summary>
    public void Forget() => Now?.Forget();

    public void Connect(HostBarButtons? buttons) => Now?.Connect(buttons is null ? null : new BarButtons
    {
        TalkKey = buttons.TalkKey, FollowsFocus = buttons.FollowsFocus, HandsFree = buttons.HandsFree, Mode = buttons.Mode, Stop = buttons.Stop, Undo = buttons.Undo, Answer = buttons.Answer, TypeIt = buttons.TypeIt, AskAgain = buttons.AskAgain, CameraOff = buttons.CameraOff,
        Help = buttons.Help, PlaysSound = buttons.PlaysSound,
    });

    /// <summary>How voice control is doing, when it isn't the engine that says so.</summary>
    public void Say(VoiceNow now) => Change(w => w with
    {
        Phase = now.State switch
        {
            VoiceState.Starting => BarPhase.Starting,
            VoiceState.Failed or VoiceState.Broken => BarPhase.Stopped,
            _ => BarPhase.Running,
        },
        Why = now.State is VoiceState.Failed or VoiceState.Broken ? now.Words : "",
    });

    private StatusBar? Now
    {
        get
        {
            lock (_gate) return _bar;
        }
    }

    public async ValueTask DisposeAsync()
    {
        StatusBar? bar;
        lock (_gate) (bar, _ended) = (_bar, true);
        if (bar is not null) await bar.DisposeAsync().ConfigureAwait(false);
    }
}
