using VoicePc.Routing;

namespace VoicePc.Execution;

/// <summary>
/// Stands in for Layers 5, 7 and 8 until they exist: every step is shown in the status bar for a
/// moment and reported as <see cref="StepStatus.Previewed"/>, and nothing happens on the PC. Steps the
/// real engines could not carry out either are reported as failures, with the wording they will use:
/// a phrase that is no command ("Not a command I know") and an app that is not installed.
/// </summary>
public sealed class PreviewStepRunner(TimeSpan? commandTime = null, TimeSpan? dictationTime = null) : IStepRunner
{
    /// <summary>How long a command stays "running" (long enough to read "Now … Next …").</summary>
    public TimeSpan CommandTime { get; } = commandTime ?? TimeSpan.FromMilliseconds(700);

    /// <summary>How long a dictation command or text insertion stays "running".</summary>
    public TimeSpan DictationTime { get; } = dictationTime ?? TimeSpan.FromMilliseconds(150);

    public bool IsPreview => true;

    public async Task<StepResult> RunAsync(CommandStep step, CancellationToken cancel)
    {
        var (delay, result) = Preview(step);
        if (delay > TimeSpan.Zero)
        {
            await Task.Delay(delay, cancel).ConfigureAwait(false);
        }
        return result;
    }

    internal (TimeSpan Delay, StepResult Result) Preview(CommandStep step)
    {
        TimeSpan quick = TimeSpan.FromTicks(Math.Min(DictationTime.Ticks, TimeSpan.FromMilliseconds(200).Ticks));
        return step.Route switch
        {
            CommandRoute { Match: null } c => (quick, StepResult.Failure(
                $"Not a command I know: “{Spoken(c.Text)}”", "Say “what can I say” to see the commands")),
            CommandRoute { Match: { Exact: false } m } when m.Slot("app") is { } app => (quick, StepResult.Failure(
                $"No app called “{app}” found", "Say the app's name as the Start menu shows it")),
            CommandRoute => (CommandTime, StepResult.Preview()),
            _ => (DictationTime, StepResult.Preview()),
        };
    }

    private static string Spoken(string text) => text.Trim().TrimEnd('.', ',', ';', ':', '!', '?');
}
