using System.Text.Json.Nodes;
using Assistant.Contracts;

namespace Assistant.Act.Execution;

/// <summary>One action: a handler runs it and returns an <see cref="ActOutcome"/>.</summary>
public interface IActionHandler
{
    Task<ActOutcome> ExecuteAsync(ActContext context, CancellationToken cancel);
}

/// <summary>What a handler gets for one run: the intent, the screen, notes for the log and a verify timer.</summary>
public sealed class ActContext(Intent intent, ScreenSnapshot? screen, TimeProvider time)
{
    private readonly Lock _lock = new();
    private readonly List<string> _notes = [];
    private long _verifyTicks;

    public Intent Intent { get; } = intent;

    /// <summary>The screen model's latest snapshot. Can be newer than the one the intent was made from.</summary>
    public ScreenSnapshot? Screen { get; } = screen;

    /// <summary>The latest snapshot is the one the intent was made from, so its control ids still apply.</summary>
    public bool SnapshotMatches => Screen is not null && Screen.SnapshotId == Intent.SnapshotId;

    /// <summary>The intent's own snapshot, or null once the screen model has moved on.</summary>
    public ScreenSnapshot? Snapshot => SnapshotMatches ? Screen : null;

    /// <summary>
    /// For an intent run after Block 9's question: the screen model's latest snapshot when the
    /// question was asked. A spoken "yes" starts a new screen read, so by then the intent's own
    /// snapshot is never the latest; focus_changed checks against this one instead.
    /// </summary>
    public ScreenSnapshot? AskedOn { get; init; }

    public TimeProvider Time { get; } = time;

    /// <summary>What Block 10 typed last, while nothing else has acted since: for the delete of the last dictation.</summary>
    public TypedRecord? LastTyped { get; init; }

    public IReadOnlyList<string> Notes
    {
        get { lock (_lock) return [.. _notes]; }
    }

    /// <summary>Time spent inside <see cref="Verifying"/> blocks.</summary>
    public TimeSpan VerifyElapsed => TimeSpan.FromTicks(Interlocked.Read(ref _verifyTicks));

    /// <summary>A line for the act log (never the typed text).</summary>
    public void Note(string text)
    {
        lock (_lock) _notes.Add(text);
    }

    /// <summary>Time spent until the returned scope is disposed counts as verify_ms, not exec_ms.</summary>
    public VerifyScope Verifying() => new(this, Time.GetTimestamp());

    public string? Arg(string name) =>
        Intent.Args[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    public int? IntArg(string name)
    {
        if (Intent.Args[name] is not JsonValue value) return null;
        if (value.TryGetValue<int>(out var i)) return i;
        if (value.TryGetValue<double>(out var d)) return (int)Math.Round(d);
        return value.TryGetValue<string>(out var s) && int.TryParse(s, out var parsed) ? parsed : null;
    }

    /// <summary>What to call the target when speaking: its name, else the app, else the action.</summary>
    public string TargetName =>
        Intent.Target is { Name.Length: > 0 } target ? target.Name : AppName is { Length: > 0 } app ? app : ContractEnum.ToWire(Intent.Action);

    /// <summary>The app the intent is about: the target's app, args.app, or the latest snapshot's app.</summary>
    public string AppName =>
        Intent.Target is { App.Length: > 0 } target ? target.App
        : Arg("app") is { Length: > 0 } app ? app
        : Screen?.FocusedApp.Name ?? "";

    internal void AddVerify(long ticks) => Interlocked.Add(ref _verifyTicks, ticks);

    /// <summary>See <see cref="Verifying"/>.</summary>
    public readonly struct VerifyScope(ActContext owner, long start) : IDisposable
    {
        public void Dispose() => owner.AddVerify(owner.Time.GetElapsedTime(start).Ticks);
    }
}

/// <summary>
/// The last type_text Block 10 finished, while no other action that could change the text or the
/// focus has run since. "make that a command" and "scratch that" remove exactly this: Backspace x
/// <see cref="Chars"/>.
/// </summary>
/// <param name="IntentId">The type_text intent.</param>
/// <param name="Chars">Characters typed: the length the act log keeps.</param>
/// <param name="Element">The element that had focus when typing, if UI Automation could say.</param>
/// <param name="Process">The focused app's process then, from the screen snapshot.</param>
public sealed record TypedRecord(int IntentId, int Chars, Platform.IUiElement? Element, string? Process);
