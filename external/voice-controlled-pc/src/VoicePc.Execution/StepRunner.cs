using VoicePc.Routing;

namespace VoicePc.Execution;

/// <summary>One action to carry out: a routing decision plus the words the status bar shows for it.</summary>
/// <param name="PlanId">The plan it belongs to.</param>
/// <param name="Index">Its position in the plan, from 0.</param>
/// <param name="Kind">Which engine runs it.</param>
/// <param name="Title">Short, human wording ("Open Chrome").</param>
/// <param name="Route">What Layer 4 decided: a <see cref="CommandRoute"/>, <see cref="DictationCommandRoute"/> or <see cref="DictationTextRoute"/>.</param>
public sealed record CommandStep(long PlanId, int Index, StepKind Kind, string Title, RouteEvent Route);

/// <summary>How a step ended.</summary>
/// <param name="Status">Succeeded, Failed, Cancelled or Previewed.</param>
/// <param name="Message">What happened, in words, for the status bar and screen readers.</param>
/// <param name="Hint">What the user could do next, when useful.</param>
public sealed record StepResult(StepStatus Status, string? Message = null, string? Hint = null)
{
    public static StepResult Success(string? message = null) => new(StepStatus.Succeeded, message);

    public static StepResult Failure(string message, string? hint = null) => new(StepStatus.Failed, message, hint);

    public static StepResult Preview(string? message = null) => new(StepStatus.Previewed, message);
}

/// <summary>
/// Carries out one step. Layer 5 (commands) and Layer 8 (dictation) will implement this on top of the
/// executor (Layer 7); the runner is called for one step at a time, never concurrently.
/// </summary>
public interface IStepRunner
{
    /// <summary>True when steps are only shown, not carried out (nothing happens on the PC).</summary>
    bool IsPreview { get; }

    /// <summary>Runs the step. Honour <paramref name="cancel"/> promptly: it is "stop" or Esc.</summary>
    Task<StepResult> RunAsync(CommandStep step, CancellationToken cancel);
}
