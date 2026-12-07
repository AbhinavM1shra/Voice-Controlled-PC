using System.Diagnostics;

namespace Assistant.Contracts;

/// <summary>Part 1 boundary. Part 2 only ever sees this interface, never a microphone.</summary>
public interface ISpeechSource
{
    event Action<SpeechResult> OnFinal;
    event Action<SpeechPartial> OnPartial;
}

/// <summary>Part 3 boundary. Part 2 only ever sees this interface, never UI Automation.</summary>
public interface IScreenModel
{
    ScreenSnapshot Current { get; }
}

/// <summary>The shared app clock: milliseconds since the app started (monotonic).</summary>
public interface IClock
{
    long NowMs { get; }
}

public sealed class SystemClock : IClock
{
    private readonly Stopwatch _since = Stopwatch.StartNew();

    public long NowMs => _since.ElapsedMilliseconds;
}

/// <summary>
/// What Block 8 hands intents to: Blocks 9 and 10 (the executor). Only <see cref="IntentBus"/>
/// calls it; sources publish on the bus instead.
/// </summary>
public interface IIntentRunner
{
    /// <summary>Every action.result, including needs_confirm, expiry, rejection and cancellation.</summary>
    event Action<ActionResult>? ResultReady;

    /// <summary>The intent waiting for a yes, if any.</summary>
    Intent? Pending { get; }

    /// <summary>Gate, then act. Must not wait for the action: returns once Block 9 has decided.</summary>
    Task<ActionResult> Run(Intent intent);

    /// <summary>Runs the pending intent; null when nothing is waiting.</summary>
    Task<ActionResult>? Confirm();

    /// <summary>Drops the pending intent; null when nothing is waiting.</summary>
    ActionResult? Reject();
}
