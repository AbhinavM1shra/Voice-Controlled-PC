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

    /// <summary>
    /// The app that must be in front for this intent (PreFlight's focus_changed), chosen by the
    /// executor: the app an earlier step of the same utterance brought to the front, else the app of
    /// the snapshot the intent was made from (the screen model's recent snapshots), else the app of
    /// the screen Block 9 asked on. Null when none is known, or for a context made without the
    /// executor: PreFlight then falls back to <see cref="Snapshot"/>, then <see cref="AskedOn"/>,
    /// and skips the check (logged) if neither names an app.
    /// </summary>
    public FocusedApp? ExpectedApp { get; init; }

    /// <summary>
    /// 20 Dec 2026: the window the user spoke at (the one the intent's snapshot was read from), for
    /// type_text; 0 when not known, or when an earlier step of the utterance may have changed windows.
    /// </summary>
    public nint StartWindow { get; init; }

    /// <summary>
    /// Screen perception, Week 2: the intent's target as the snapshot it was made from lists it
    /// (found by the executor in the screen model's recent snapshots), with its rect and source. Null
    /// when there is no target control or that snapshot is forgotten.
    /// </summary>
    public ControlInfo? TargetControl { get; init; }

    /// <summary>The window's rect in the snapshot <see cref="TargetControl"/> came from (its c1), or null.</summary>
    public IReadOnlyList<int>? TargetWindowRect { get; init; }

    /// <summary>
    /// Set by open_app, switch_app, close_window and minimize_window when done (or already so): the
    /// app now in front. The next steps of the same utterance check against it ("switch to word and
    /// select all"), not against the snapshot they were made from.
    /// </summary>
    public FocusedApp? InFront { get; set; }

    public TimeProvider Time { get; } = time;

    /// <summary>What Block 10 typed last, while nothing else has acted since: for the delete of the last dictation.</summary>
    public TypedRecord? LastTyped { get; init; }

    /// <summary>
    /// Right after "scratch that": where the text before the one that was taken away ends, for the space before the next one. It can't be taken back itself. Null: not known.
    /// </summary>
    public TypedRecord? GoesOnAfter { get; init; }

    /// <summary>What Block 10 changed last, for "undo"; null: nothing, or something that can't be taken back.</summary>
    public OwnChange? LastChange { get; init; }

    /// <summary>What <see cref="LastChange"/> is afterwards: a handler has changed a text and knows how that is taken back.</summary>
    public OwnChange? Change { get; set; }

    /// <summary>
    /// Set as soon as the action has really been done, while the handler still looks what came of it: this is its result when it is stopped then. 27 Dec 2026:
    /// "click this" opened a window, the user reached for the mouse, and it was logged as cancelled.
    /// </summary>
    public ActOutcome? Acted { get => Volatile.Read(ref _acted); set => Volatile.Write(ref _acted, value); }

    private ActOutcome? _acted;

    /// <summary>Phase 4: what a handler kept while acting for its after-check (the field and its text before typing, the window opened, ...).</summary>
    public object? CheckState { get; set; }

    /// <summary>
    /// Set by a handler that acted without changing what was typed last, or that changed it in a
    /// known way (format: "bold that" keeps it, Markdown markers around it make it longer): what
    /// <see cref="LastTyped"/> is afterwards. Null after <see cref="KeepTyped"/>: nothing.
    /// </summary>
    public TypedRecord? TypedAfter { get; private set; }

    /// <summary>A handler called <see cref="KeepTyped"/>.</summary>
    public bool TypedAfterSet { get; private set; }

    /// <summary>See <see cref="TypedAfter"/>.</summary>
    public void KeepTyped(TypedRecord? typed)
    {
        TypedAfter = typed;
        TypedAfterSet = true;
    }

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
/// focus has run since. "make that a command" and "scratch that" remove exactly this, when
/// <see cref="Text"/> still stands right before the cursor.
/// </summary>
/// <param name="IntentId">The type_text intent.</param>
/// <param name="Chars">Characters typed: the length the act log keeps.</param>
/// <param name="Element">The element that had focus when typing, if UI Automation could say.</param>
/// <param name="Process">The focused app's process then, from the screen snapshot.</param>
public sealed record TypedRecord(int IntentId, int Chars, Platform.IUiElement? Element, string? Process)
{
    /// <summary>Spaces Block 10 put before the dictated words (included in <see cref="Chars"/>); "bold that" leaves them out.</summary>
    public int LeadingSpaces { get; init; }

    /// <summary>
    /// What was typed, all of it, as it is looked for before it is taken away (25 Dec 2026). In memory only: it goes into no log. Null: not known, or a password;
    /// then it can't be taken away.
    /// </summary>
    public string? Text { get; init; }

    /// <summary>The last character typed, if known.</summary>
    public char? LastChar { get; init; }

    /// <summary>The character before it, when it went on after an earlier dictation; null: it did not, or nobody knows.</summary>
    public char? CharBefore { get; init; }
}

/// <summary>
/// The last thing Block 10 changed in a text, for "undo" (25 Dec 2026). Ctrl+Z takes back whatever came last in that box, and many apps take what the user has
/// typed by hand together with it. So text of its own is taken away exactly as it is, and Ctrl+Z is only pressed when everything around the cursor is still as
/// Block 10 left it.
/// </summary>
/// <param name="Element">The box; null: UI Automation could not say, and then nothing is taken back.</param>
public sealed record OwnChange(Platform.IUiElement? Element)
{
    /// <summary>Text that was put in, and that is all.</summary>
    public TypedRecord? Typed { get; init; }

    /// <summary>Something else that was seen to change the text, such as a cut: what stood around the cursor right after it.</summary>
    public Platform.CaretPlace? After { get; init; }

    /// <summary>"Undo" took this away last: "redo" brings it back, and there is nothing more to undo.</summary>
    public TypedRecord? TookAway { get; init; }
}
