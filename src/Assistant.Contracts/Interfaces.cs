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

    /// <summary>
    /// A recent snapshot by id, so Block 10 can check an intent against the screen it was made from
    /// after newer reads (focus moved, the next utterance started). Null once forgotten. This
    /// default keeps no history: it knows only <see cref="Current"/>.
    /// </summary>
    ScreenSnapshot? Find(int snapshotId) => Current is { } current && current.SnapshotId == snapshotId ? current : null;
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

    /// <summary>
    /// 17 Dec 2026: the question waiting for a yes gets its whole time again (an answer was heard, but not clearly
    /// enough to take, and the user is asked to say it again). False when nothing is waiting. Optional: a runner
    /// without it keeps the question's first time limit.
    /// </summary>
    bool AskAgain() => false;

    /// <summary>
    /// 27 Dec 2026: what runs now has done its work and only looks what came of it, and nothing waits behind it: there is nothing left that a stop could
    /// stop. Optional.
    /// </summary>
    bool HasActed => false;
}

/// <summary>
/// Phase 3 (10 Dec 2026): ui_find. Searches the whole UI tree of the window in
/// front, off-screen parts included where UI Automation shows them, for controls whose names fit
/// the query, best first. Gives up after <c>budget</c> and returns what it has (maybe nothing).
/// </summary>
public interface IControlSearch
{
    Task<IReadOnlyList<ControlInfo>> FindAsync(string query, int max, TimeSpan budget, CancellationToken ct);
}
