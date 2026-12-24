using VoicePc.Feedback;
using VoicePc.Routing;
using VoicePc.Speech;
using RecognitionMode = global::VoicePc.RecognitionMode;

namespace Assistant.Voice;

/// <summary>
/// A status bar of the program's own, in place of the partner's (stage 6 of the new UI, 24 Dec 2026). It is there before the
/// engine starts and stays when the engine stops, so that hiding it or a new start keeps its history. Everything here is called from any
/// thread and must return at once: what is said and typed goes on behind it.
/// </summary>
public interface IHostBar
{
    /// <summary>The user sees it.</summary>
    bool IsShown { get; }

    /// <summary>It has given up after an error, and shows nothing any more: not that the camera is on, either.</summary>
    bool HasFailed => false;

    /// <summary>Shows it or takes it away. Hidden, it goes on getting everything, plays its sounds and speaks to screen readers.</summary>
    void Show(bool on);

    /// <summary>What happens: the partner's events, one after another and in order.</summary>
    void Post(SpeechEvent e);

    /// <summary>An engine starts, and this is what the bar's buttons do now; null: it has stopped, and they do nothing.</summary>
    void Connect(HostBarButtons? buttons);
}

/// <summary>What the controls of a program's own bar can ask of the engine. None of them waits for it.</summary>
public sealed record HostBarButtons
{
    /// <summary>The talk key as people write it: "Right Shift".</summary>
    public required string TalkKey { get; init; }

    /// <summary>The mode follows the text box that has the keyboard, and not only what the user says.</summary>
    public required bool FollowsFocus { get; init; }

    /// <summary>Hands-free on or off.</summary>
    public required Action HandsFree { get; init; }

    /// <summary>Commands, dictation, or awake again.</summary>
    public required Action<ControlAction> Mode { get; init; }

    /// <summary>What "stop" does.</summary>
    public required Action Stop { get; init; }

    /// <summary>What "scratch that" does.</summary>
    public required Action Undo { get; init; }

    /// <summary>
    /// The answer to the question with this number (<see cref="Bar.Asks.Question"/>): the same way as a spoken "yes" or "no". Nothing happens when another
    /// question is asked by now, or none.
    /// </summary>
    public required Action<int, bool> Answer { get; init; }

    /// <summary>The words that question is about are typed and not done, as with "type that".</summary>
    public required Action<int> TypeIt { get; init; }

    /// <summary>The question with this number got its yes too late: it is asked once more, about the screen as it is now.</summary>
    public required Action<int> AskAgain { get; init; }

    /// <summary>What "camera off" does.</summary>
    public required Action CameraOff { get; init; }

    /// <summary>What can be said in a mode.</summary>
    public required Func<RecognitionMode, IReadOnlyList<HelpSection>> Help { get; init; }

    /// <summary>
    /// The bar is about to play a sound this long: nothing is heard meanwhile, or it would hear itself. False: not now, because the user is just
    /// holding the talk key.
    /// </summary>
    public required Func<TimeSpan, bool> PlaysSound { get; init; }
}

/// <summary>What the engine does with its bar, whoever's it is.</summary>
internal interface IBarKeeper : IAsyncDisposable
{
    bool IsShown { get; }

    /// <summary>Done when it is on the screen.</summary>
    Task ShowAsync();

    void Hide();

    /// <summary>The sounds were turned on or off.</summary>
    void OnSounds();
}

/// <summary>
/// The same as <see cref="BarKeeper"/> with a bar of the program's own. That one stays the same, so there is nothing to remember for the next: this only
/// passes on what happens, and brings a hidden bar back when something must be seen.
/// </summary>
internal sealed class HostBarKeeper : IBarKeeper
{
    private readonly BarFeed _feed;
    private readonly IBarOwner _owner;
    private readonly IHostBar _bar;
    private volatile bool _stopped;

    public HostBarKeeper(BarFeed feed, IBarOwner owner, IHostBar bar, HostBarButtons buttons)
    {
        (_feed, _owner, _bar) = (feed, owner, bar);
        _bar.Connect(buttons);
        _feed.Published += OnEvent;
    }

    public bool IsShown => _bar.IsShown;

    public Task ShowAsync()
    {
        Show(true);
        return Task.CompletedTask;
    }

    public void Hide() => Show(false);

    // The bar belongs to the program, which has the switch for the sounds.
    public void OnSounds() { }

    private void Show(bool on)
    {
        if (_stopped || _bar.IsShown == on) return;
        _bar.Show(on);
        _owner.OnBarChanged();
    }

    // The feed waits for this. What goes wrong in the bar is not the engine's: the feed leaves it out.
    private void OnEvent(SpeechEvent e)
    {
        _bar.Post(e);
        // "What can I say" is only there on the bar.
        if (!BarKeeper.MustBeSeen(e) && e is not CommandRoute { Match.Id: CommandIds.WhatCanISay } || _bar.IsShown || _stopped || _owner.IsStopping) return;
        _bar.Show(true);
        _owner.OnBarCameBack();
    }

    public ValueTask DisposeAsync()
    {
        if (_stopped) return ValueTask.CompletedTask;
        _stopped = true;
        _feed.Published -= OnEvent;
        _bar.Connect(null);
        return ValueTask.CompletedTask;
    }
}
