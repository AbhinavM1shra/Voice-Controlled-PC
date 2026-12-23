using System.Windows.Input;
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
        _ => $"{AppInfo.Name} didn’t start",
    };

    public string Text => Now switch
    {
        { Words.Length: > 0 } => Now.Words,
        { State: VoiceState.Starting } => "This takes a few seconds.",
        { State: VoiceState.Ready } => $"Hold {Now.TalkKey} and say what you need.",
        { State: VoiceState.Paused } => "Say “wake up” or press Resume.",
        _ => "",
    };

    public bool HasFailed => Now.State == VoiceState.Failed;

    public ICommand TryAgain { get; }

    private void Refresh()
    {
        if (Now == _voice.Now) return;
        Now = _voice.Now;
        // Everything here comes from it.
        Changed("");
    }
}
