namespace Assistant.App.Engine;

/// <summary>How voice control is doing.</summary>
internal enum VoiceState
{
    Starting,

    /// <summary>It listens.</summary>
    Ready,

    /// <summary>It runs, but gets no sound from a microphone. It listens again by itself when there is sound.</summary>
    CantHear,

    /// <summary>It only listens for "wake up".</summary>
    Paused,

    /// <summary>It did not start.</summary>
    Failed,
}

/// <summary>How it is doing at one moment.</summary>
/// <param name="TalkKey">The talk key's name: "Right Shift".</param>
/// <param name="Words">The engine's own words about it, such as why it did not start; empty when it has none.</param>
/// <param name="IsPaused">It only listens for "wake up". It can be paused and get no sound, too: then <paramref name="State"/> says that.</param>
/// <param name="IsBarShown">The status bar is on the screen.</param>
internal sealed record VoiceNow(VoiceState State, string TalkKey, string Words = "", bool IsPaused = false, bool IsBarShown = false)
{
    /// <summary>The engine has started, so that it can be paused and its bar shown or hidden.</summary>
    public bool IsRunning => State is not (VoiceState.Starting or VoiceState.Failed);
}

/// <summary>Things to say that belong together.</summary>
internal sealed record SayGroup(string Title, IReadOnlyList<SayItem> Items);

/// <summary>Something that can be said.</summary>
/// <param name="Note">What it does, when the words don't tell; otherwise empty.</param>
internal sealed record SayItem(string Words, string Note);

/// <summary>
/// All that the windows know about voice control and can do with it. <see cref="RealVoice"/> is the engine; the pretend one
/// (<see cref="Pretend.PretendVoice"/>) is for --pretend, the pictures and the tests. Everything here returns at once: the
/// engine reads our own windows, so a window that waits for it can freeze both.
/// </summary>
internal interface IVoice
{
    VoiceNow Now { get; }

    /// <summary><see cref="Now"/> is another one. Raised on any thread, which must not be made to wait.</summary>
    event Action? Changed;

    void Start();

    /// <summary>Stops the engine, also one that is still starting; done when it has stopped. Nothing starts after this.</summary>
    Task StopAsync();

    /// <summary>Starts again after a start that failed.</summary>
    void TryAgain();

    /// <summary>True: the same as saying "go to sleep". False: the same as "wake up".</summary>
    void Pause(bool on);

    /// <summary>Shows the status bar or takes it away. Without it voice still works, and a question brings it back.</summary>
    void ShowBar(bool on);

    /// <summary>Everything that can be said now, as the bar's "What can I say" lists it. Empty while the engine does not run.</summary>
    IReadOnlyList<SayGroup> WhatCanISay();

    /// <summary>There is no engine: its buttons say that they don't work.</summary>
    bool IsPretend { get; }
}
