using System.Text.Json.Nodes;
using Assistant.Contracts;

namespace Assistant.Act.Execution;

/// <summary>What a handler did. The executor adds the ids, the clock, the timings and the log.</summary>
public sealed record ActOutcome
{
    public required ActionStatus Status { get; init; }
    public ExecMethod Method { get; init; } = ExecMethod.None;
    /// <summary>True: the change was seen. False: acted, but no change was seen. Null: nothing to check.</summary>
    public bool? Verified { get; init; }
    public string? StateBefore { get; init; }
    public string? StateAfter { get; init; }
    /// <summary>One of <see cref="ActionErrors"/>, or null.</summary>
    public string? Error { get; init; }
    public bool Sensitive { get; init; }
    public SayMessage? Say { get; init; }
    public UndoStep? Undo { get; init; }
    /// <summary>type_text only: how many characters were typed. The log keeps this; never the text.</summary>
    public int? TextLength { get; init; }
    /// <summary>type_text only: what was typed, for the check before it is taken away. In memory only, never in a result or a log; null for a password.</summary>
    public string? TypedText { get; init; }
    /// <summary>type_text only: the element that had focus when typing, if UI Automation could say.</summary>
    public Platform.IUiElement? TypedInto { get; init; }
    /// <summary>type_text only: spaces Block 10 put before the text (a dictation right after its own); part of <see cref="TextLength"/>.</summary>
    public int LeadingSpaces { get; init; }

    /// <summary>The character before what was typed, when it went on after an earlier dictation; null: it did not, or nobody knows.</summary>
    public char? CharBefore { get; init; }
    /// <summary>type_text only: the last character typed, so the next dictation knows whether it needs a space.</summary>
    public char? LastChar { get; init; }

    public static ActOutcome Done(ExecMethod method, SayMessage? say, bool? verified = null) =>
        new() { Status = ActionStatus.Done, Method = method, Say = say, Verified = verified };

    public static ActOutcome Already(ExecMethod method, SayMessage? say, string? state = null) =>
        new() { Status = ActionStatus.Already, Method = method, Say = say, Verified = true, StateBefore = state, StateAfter = state };

    public static ActOutcome Failed(string error, SayMessage? say, ExecMethod method = ExecMethod.None, bool? verified = null) =>
        new() { Status = ActionStatus.Failed, Error = error, Say = say, Method = method, Verified = verified };

    /// <summary>A pre-flight check stopped it; no OS call was made.</summary>
    public static ActOutcome Blocked(string error, SayMessage? say) =>
        new() { Status = ActionStatus.Blocked, Error = error, Say = say };

    public static ActOutcome NotSupported(IntentAction action) => new()
    {
        Status = ActionStatus.NotSupported,
        Error = ActionErrors.UnknownAction,
        Say = Execution.Say.Of(SayKeys.NotSupported, ("action", ContractEnum.ToWire(action))),
    };

    public static ActOutcome Dropped(SayMessage? say = null) => new() { Status = ActionStatus.Dropped, Say = say };

    public static ActOutcome Cancelled() => new() { Status = ActionStatus.Cancelled };
}

/// <summary>Builds <see cref="SayMessage"/>s.</summary>
public static class Say
{
    public static SayMessage Of(string key, params (string Name, JsonNode? Value)[] args)
    {
        var obj = new JsonObject();
        foreach (var (name, value) in args) obj[name] = value;
        return new SayMessage(key, obj);
    }

    public static SayMessage Name(string key, string? name) => Of(key, ("name", name ?? ""));

    public static SayMessage App(string key, string? app) => Of(key, ("app", app ?? ""));
}

/// <summary>Builds <see cref="UndoStep"/>s.</summary>
public static class Undo
{
    public static UndoStep Of(IntentAction action, params (string Name, JsonNode? Value)[] args)
    {
        var obj = new JsonObject();
        foreach (var (name, value) in args) obj[name] = value;
        return new UndoStep(action, obj);
    }
}

/// <summary>
/// Thrown below a handler (usually by the platform layer) to end the action with this status
/// and error, for example target_gone when the element vanished mid-action.
/// </summary>
public sealed class ActException(ActionStatus status, string error, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public ActionStatus Status { get; } = status;
    public string Error { get; } = error;

    public static ActException TargetGone(string message, Exception? inner = null) =>
        new(ActionStatus.Failed, ActionErrors.TargetGone, message, inner);

    public static ActException NotResponding(string message, Exception? inner = null) =>
        new(ActionStatus.Timeout, ActionErrors.AppNotResponding, message, inner);
}
