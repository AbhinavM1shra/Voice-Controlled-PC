using VoicePc.Speech;

namespace VoicePc.Execution;

/// <summary>
/// Which engine carries out a step. Commands belong to the command engine (Layer 5), structure and
/// style commands and text to the dictation engine (Layer 8); both act through the executor (Layer 7),
/// which runs one action at a time (architecture doc, Layer 10 process model).
/// </summary>
public enum StepKind
{
    /// <summary>PC control: "open Chrome", "scroll down" (Layer 5).</summary>
    Command,

    /// <summary>A dictation command: "new line", "bold that" (Layer 8).</summary>
    DictationCommand,

    /// <summary>Text to insert (Layer 8).</summary>
    Text,
}

/// <summary>Where a step stands.</summary>
public enum StepStatus
{
    Pending,
    Running,
    Succeeded,
    Failed,

    /// <summary>"Stop", "cancel" or Esc halted it.</summary>
    Cancelled,

    /// <summary>Not run because an earlier step of its plan failed.</summary>
    Skipped,

    /// <summary>Shown but not carried out: the engine that would run it is not built yet.</summary>
    Previewed,
}

/// <summary>How a plan ended.</summary>
public enum PlanOutcome
{
    Succeeded,
    Failed,
    Cancelled,

    /// <summary>Every step was only previewed.</summary>
    Previewed,
}

/// <summary>One step of a plan, as the status bar shows it.</summary>
/// <param name="Index">Position in the plan, from 0.</param>
/// <param name="Kind">Which engine runs it.</param>
/// <param name="Title">Short, human wording: "Open Chrome", "New line", "Type “review the budget”".</param>
/// <param name="CommandId">Registry id ("app.open"), when the step matched one.</param>
public sealed record PlanStepInfo(int Index, StepKind Kind, string Title, string? CommandId);

/// <summary>
/// The actions of one utterance (or, later, one LLM plan), queued to run one at a time and in spoken
/// order. "Open Chrome, close Edge" is one plan of two steps.
/// </summary>
/// <param name="Preview">True when the steps will only be shown, not carried out.</param>
public sealed record PlanQueued(TimeSpan Time, long PlanId, long UtteranceId, IReadOnlyList<PlanStepInfo> Steps, bool Preview) : SpeechEvent(Time);

/// <summary>A step began.</summary>
public sealed record StepStarted(TimeSpan Time, long PlanId, int Index) : SpeechEvent(Time);

/// <summary>A step ended.</summary>
/// <param name="Message">What happened, in words ("Opened Notepad", "No app called “note r” is installed").</param>
/// <param name="Hint">What the user could do next, when useful ("Say “what can I say” to see the commands").</param>
public sealed record StepFinished(TimeSpan Time, long PlanId, int Index, StepStatus Status, string? Message, string? Hint = null) : SpeechEvent(Time);

/// <summary>A plan ended (after its last step, at the first failure, or when stopped).</summary>
public sealed record PlanFinished(TimeSpan Time, long PlanId, PlanOutcome Outcome, string? Message) : SpeechEvent(Time);

/// <summary>What kind of message a <see cref="UserNotice"/> is.</summary>
public enum NoticeKind
{
    Info,

    /// <summary>A suggestion ("Did you mean “close Word”?").</summary>
    Hint,

    Warning,

    Error,

    /// <summary>The assistant is waiting for an answer ("Say “confirm” to close without saving").</summary>
    Question,
}

/// <summary>
/// A message any layer wants the user to see in the status bar (architecture doc, Layer 9: "hints
/// (“Did you mean 'close Word'?”)"): start-up problems, warnings, confirmations, suggestions.
/// </summary>
public sealed record UserNotice(TimeSpan Time, NoticeKind Kind, string Text) : SpeechEvent(Time)
{
    /// <summary>The utterance it is about, when there is one.</summary>
    public long? UtteranceId { get; init; }

    /// <summary>How long to show it; null for the bar's default for <see cref="Kind"/>.</summary>
    public TimeSpan? Duration { get; init; }
}
