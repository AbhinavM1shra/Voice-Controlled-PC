using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Assistant.App.Engine;

namespace Assistant.App.ViewModels;

/// <summary>How voice control is doing, in words, for everything that shows it. It changes on the window's own thread.</summary>
internal sealed class VoiceViewModel : Observable
{
    private readonly IVoice _voice;

    /// <summary>Make it on the window's thread.</summary>
    public VoiceViewModel(IVoice voice)
    {
        _voice = voice;
        Now = voice.Now;
        TryAgain = new RelayCommand(voice.TryAgain);
        PauseOrResume = new RelayCommand(() => voice.Pause(!Now.IsPaused));
        CheckAgain = voice.IsPretend ? null : new RelayCommand(() => _ = CheckAsync());
        ShowOrHideBar = new RelayCommand(() => voice.ShowBar(!Now.IsBarShown));
        var window = Dispatcher.CurrentDispatcher;
        // Never Invoke: whoever brings the news would wait for the window.
        voice.Changed += () => window.BeginInvoke(Refresh);
        // It can have changed before the line above.
        Refresh();
    }

    public VoiceNow Now { get; private set; }

    public string Title => Now.State switch
    {
        VoiceState.Starting => "Starting…",
        // Home says further down that the bar has stopped, so not "everything". One that is only hidden works.
        VoiceState.Ready when Now.HasBarFailed => $"{AppInfo.Name} works, but the bar doesn’t",
        VoiceState.Ready => "Everything’s working",
        VoiceState.CantHear => "It can’t hear you",
        VoiceState.Paused => "Paused",
        VoiceState.Broken => $"{AppInfo.Name} has stopped",
        _ => $"{AppInfo.Name} didn’t start",
    };

    public string Text => Now switch
    {
        { Words.Length: > 0 } => Now.Words,
        { IsRunning: true } when _checked.Length > 0 => _checked,
        { State: VoiceState.Starting } => "This takes a few seconds.",
        { State: VoiceState.Ready, HandsFree: true } => $"Just say what you need. You don’t have to hold {Now.TalkKey}.",
        { State: VoiceState.Ready } => $"Hold {Now.TalkKey} and say what you need.",
        { State: VoiceState.Paused, HandsFree: true } => "Say “wake up” or press Resume.",
        { State: VoiceState.Paused } => $"Hold {Now.TalkKey} and say “wake up”, or press Resume.",
        _ => "",
    };

    /// <summary>It doesn't run, and "Try again" can help.</summary>
    public bool HasFailed => Now.State is VoiceState.Failed or VoiceState.Broken;

    public ICommand TryAgain { get; }

    /// <summary>The engine can be paused, and says what can be said.</summary>
    public bool IsRunning => Now.IsRunning;

    /// <summary>The button does the other one of the two, also when it was the voice that paused or resumed.</summary>
    public string PauseName => Now.IsPaused ? "Resume" : "Pause";

    public Geometry PauseIcon => (Geometry)Application.Current.FindResource(Now.IsPaused ? "Icon.Play" : "Icon.Pause");

    public ICommand PauseOrResume { get; }

    /// <summary>Uses each part once and says how it went, on Home. Null with pretend data.</summary>
    public ICommand? CheckAgain { get; }

    public bool CanCheck => !_checking && Now is { IsRunning: true, IsRestarting: false };

    /// <summary>The check is over, and <see cref="Text"/> says how it went.</summary>
    public event Action? HasChecked;

    private string _checked = "";
    private bool _checking;

    private async Task CheckAsync()
    {
        if (!CanCheck) return;
        (_checking, _checked) = (true, "Checking. This takes a few seconds.");
        Changed("");
        var found = await _voice.CheckAsync();
        (_checking, _checked) = (false, found is null ? "" : Words(found));
        Changed("");
        if (found is not null) HasChecked?.Invoke();
    }

    private static string Words(CheckResult found)
    {
        var each = string.Join(" ", (string[])
        [
            $"Microphone: {(found.Microphone ? "works" : "doesn’t answer")}.",
            $"Talk key: {(found.TalkKey ? "works" : "doesn’t answer")}.",
            $"Longer requests: {found.LongerRequests switch { true => "work", false => "don’t answer", _ when found.IsModelWanted => "not ready yet", _ => "not in use" }}.",
            .. found.Camera switch
            {
                _ when !found.CameraAnswers => (string[])["Camera: doesn’t answer."],
                Permission.Allowed => ["Camera: allowed."],
                Permission.TurnedOff => ["Camera: turned off in Windows."],
                Permission.BlockedByCompany => ["Camera: blocked by your company."],
                _ => [],
            },
        ]);
        return found.AllAnswer ? each : $"{each} It starts again to fix that.";
    }

    public string BarName => Now.IsBarShown ? "Hide the bar" : "Show the bar";

    public ICommand ShowOrHideBar { get; }

    public bool IsPretend => _voice.IsPretend;

    /// <summary>Everything that can be said at this moment.</summary>
    public IReadOnlyList<SayGroup> WhatCanISay() => _voice.WhatCanISay();

    private void Refresh()
    {
        if (Now == _voice.Now) return;
        // It said how it was then. A new start is another moment.
        if (!_checking && Now.State != _voice.Now.State) _checked = "";
        Now = _voice.Now;
        // Everything here comes from it.
        Changed("");
    }
}
