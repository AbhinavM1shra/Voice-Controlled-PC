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
        VoiceState.Ready => "Everything’s working",
        VoiceState.CantHear => "It can’t hear you",
        VoiceState.Paused => "Paused",
        VoiceState.Broken => $"{AppInfo.Name} has stopped",
        _ => $"{AppInfo.Name} didn’t start",
    };

    public string Text => Now switch
    {
        { Words.Length: > 0 } => Now.Words,
        { State: VoiceState.Starting } => "This takes a few seconds.",
        { State: VoiceState.Ready, HandsFree: true } => $"Just say what you need. You don’t have to hold {Now.TalkKey}.",
        { State: VoiceState.Ready } => $"Hold {Now.TalkKey} and say what you need.",
        { State: VoiceState.Paused } => "Say “wake up” or press Resume.",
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

    public string BarName => Now.IsBarShown ? "Hide the bar" : "Show the bar";

    public ICommand ShowOrHideBar { get; }

    public bool IsPretend => _voice.IsPretend;

    /// <summary>Everything that can be said at this moment.</summary>
    public IReadOnlyList<SayGroup> WhatCanISay() => _voice.WhatCanISay();

    private void Refresh()
    {
        if (Now == _voice.Now) return;
        Now = _voice.Now;
        // Everything here comes from it.
        Changed("");
    }
}
