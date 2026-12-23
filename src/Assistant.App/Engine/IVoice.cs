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
internal sealed record VoiceNow(VoiceState State, string TalkKey, string Words = "");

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
}
