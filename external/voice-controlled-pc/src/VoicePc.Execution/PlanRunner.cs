using System.Threading.Channels;
using VoicePc.Routing;
using VoicePc.Speech;
using VoicePc.Tracing;

namespace VoicePc.Execution;

/// <summary>Plan runner settings.</summary>
public sealed record PlanRunnerOptions
{
    /// <summary>Stop a plan at its first failed step and skip the rest (architecture doc: "stop with a report at the first failure").</summary>
    public bool StopAtFirstFailure { get; init; } = true;

    /// <summary>
    /// Most plans waiting behind the running one. Beyond this the oldest waiting plan is dropped, so a
    /// burst of speech cannot leave stale actions running long after the user moved on.
    /// </summary>
    public int MaxQueuedPlans { get; init; } = 6;
}

/// <summary>
/// Runs what the router decided, one action at a time (architecture doc, Layer 7 "one action at a
/// time" and Layer 10 "Running a plan"). Each utterance's actions become one plan whose steps run in
/// spoken order: "Open Chrome, close Edge" is a plan of two steps, so the status bar can show the step
/// running now and the one after it. A plan stops at its first failure; "stop", "cancel" or Esc halts
/// the running step and drops everything queued.
/// </summary>
/// <remarks>
/// Feed it every event from <c>RoutingHost.Events</c> with <see cref="Observe"/>; it acts on
/// <see cref="UtteranceRouted"/> (which closes each utterance's batch of routes) and on the
/// <see cref="ControlRoute"/> for <see cref="ControlAction.Stop"/>. Its own events
/// (<see cref="PlanQueued"/>, <see cref="StepStarted"/>, <see cref="StepFinished"/>,
/// <see cref="PlanFinished"/>) come out on <see cref="Events"/>. Thread-safe.
/// </remarks>
public sealed class PlanRunner : IAsyncDisposable
{
    private readonly IStepRunner runner;
    private readonly PlanRunnerOptions options;
    private readonly Func<RouteEvent, string> describe;
    private readonly Func<TimeSpan> clock;
    private readonly JsonlTrace? trace;
    private readonly Channel<SpeechEvent> output = Channel.CreateUnbounded<SpeechEvent>(new UnboundedChannelOptions { SingleReader = false, SingleWriter = false });
    private readonly object gate = new();
    private readonly LinkedList<Plan> queued = new();
    private readonly SemaphoreSlim signal = new(0);
    private CancellationTokenSource? running;
    private Task? loop;
    private bool closing;
    private long lastPlanId;

    /// <param name="runner">Carries out each step (<see cref="PreviewStepRunner"/> until Layers 5, 7 and 8 exist).</param>
    /// <param name="describe">The status bar's wording for a route ("Open Chrome"); defaults to the words as spoken.</param>
    /// <param name="clock">Time source for events (MonoClock by default).</param>
    public PlanRunner(IStepRunner runner, PlanRunnerOptions? options = null, Func<RouteEvent, string>? describe = null,
        Func<TimeSpan>? clock = null, JsonlTrace? trace = null)
    {
        this.runner = runner;
        this.options = options ?? new PlanRunnerOptions();
        this.describe = describe ?? (r => r.Text.Trim().TrimEnd('.', ',', ';', ':', '!', '?'));
        this.clock = clock ?? (() => MonoClock.Now);
        this.trace = trace;
    }

    /// <summary>Plan and step events, in the order they happened for each plan. Read it continuously.</summary>
    public ChannelReader<SpeechEvent> Events => output.Reader;

    /// <summary>True when steps are only shown, not carried out.</summary>
    public bool IsPreview => runner.IsPreview;

    public void Start()
    {
        if (loop is not null)
        {
            throw new InvalidOperationException("Already started.");
        }
        loop = Task.Run(RunAsync);
    }

    /// <summary>Looks at one event from the routing stream (any thread).</summary>
    public void Observe(SpeechEvent e)
    {
        switch (e)
        {
            case ControlRoute { Action: ControlAction.Stop }:
                Stop();
                break;
            case UtteranceRouted routed:
                // "Open Chrome and stop" means stop; its Stop route has already been handled above.
                if (!routed.Routes.Any(r => r is ControlRoute { Action: ControlAction.Stop }))
                {
                    Enqueue(routed.UtteranceId, routed.Routes);
                }
                break;
        }
    }

    /// <summary>
    /// Queues the actionable routes of one utterance as a plan (commands, dictation commands and text,
    /// in order; control, spelling and ignored routes are not steps). Returns the plan id, or null when
    /// there was nothing to run. Layer 5's LLM plans can be queued the same way.
    /// </summary>
    public long? Enqueue(long utteranceId, IReadOnlyList<RouteEvent> routes)
    {
        var actions = new List<(StepKind Kind, RouteEvent Route)>();
        foreach (var route in routes)
        {
            StepKind? kind = route switch
            {
                CommandRoute => StepKind.Command,
                DictationCommandRoute => StepKind.DictationCommand,
                DictationTextRoute => StepKind.Text,
                _ => null,
            };
            if (kind is { } k)
            {
                actions.Add((k, route));
            }
        }
        if (actions.Count == 0)
        {
            return null;
        }
        lock (gate)
        {
            if (closing)
            {
                return null;
            }
            long id = ++lastPlanId;
            var steps = actions.Select((a, i) => new CommandStep(id, i, a.Kind, describe(a.Route), a.Route)).ToArray();
            var plan = new Plan(id, utteranceId, steps);
            Emit(new PlanQueued(clock(), id, utteranceId, steps.Select(s => new PlanStepInfo(s.Index, s.Kind, s.Title, MatchId(s.Route))).ToArray(), runner.IsPreview));
            queued.AddLast(plan);
            while (queued.Count > Math.Max(1, options.MaxQueuedPlans))
            {
                var dropped = queued.First!.Value;
                queued.RemoveFirst();
                Emit(new PlanFinished(clock(), dropped.Id, PlanOutcome.Cancelled, "Dropped: too many commands waiting"));
            }
            signal.Release();
            return id;
        }
    }

    /// <summary>Halts the running step and drops every queued plan ("stop", "cancel", Esc, the bar's stop button).</summary>
    public void Stop(string reason = "Stopped")
    {
        CancellationTokenSource? current;
        lock (gate)
        {
            CancelQueued(reason);
            current = running;
        }
        try
        {
            current?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The plan finished in the meantime.
        }
    }

    public async ValueTask DisposeAsync()
    {
        CancellationTokenSource? current;
        lock (gate)
        {
            if (closing)
            {
                return;
            }
            closing = true;
            CancelQueued("Shutting down");
            current = running;
        }
        try
        {
            current?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        signal.Release();
        if (loop is not null)
        {
            await loop.ConfigureAwait(false);
        }
        else
        {
            output.Writer.TryComplete();
        }
    }

    private async Task RunAsync()
    {
        try
        {
            while (true)
            {
                await signal.WaitAsync().ConfigureAwait(false);
                Plan plan;
                CancellationTokenSource cancel;
                lock (gate)
                {
                    if (queued.Count == 0)
                    {
                        if (closing)
                        {
                            break;
                        }
                        continue; // a stop emptied the queue after this plan was signalled
                    }
                    plan = queued.First!.Value;
                    queued.RemoveFirst();
                    cancel = new CancellationTokenSource();
                    running = cancel;
                }
                try
                {
                    await RunPlanAsync(plan, cancel.Token).ConfigureAwait(false);
                }
                finally
                {
                    lock (gate)
                    {
                        running = null;
                    }
                    cancel.Dispose();
                }
            }
        }
        finally
        {
            output.Writer.TryComplete();
        }
    }

    private async Task RunPlanAsync(Plan plan, CancellationToken cancel)
    {
        int count = plan.Steps.Count;
        bool allPreviewed = true;
        bool anyFailed = false;
        string? firstFailure = null;
        string? lastMessage = null;
        for (int i = 0; i < count; i++)
        {
            if (cancel.IsCancellationRequested)
            {
                FinishRest(plan, i, StepStatus.Cancelled);
                Emit(new PlanFinished(clock(), plan.Id, PlanOutcome.Cancelled, "Stopped"));
                return;
            }
            var step = plan.Steps[i];
            Emit(new StepStarted(clock(), plan.Id, i));
            StepResult result;
            try
            {
                result = await runner.RunAsync(step, cancel).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                result = new StepResult(StepStatus.Cancelled, "Stopped");
            }
            catch (Exception ex)
            {
                result = StepResult.Failure($"{step.Title}: {ex.Message}");
            }
            if (result.Status is StepStatus.Pending or StepStatus.Running or StepStatus.Skipped)
            {
                result = result with { Status = StepStatus.Succeeded }; // a runner that returned has finished
            }
            Emit(new StepFinished(clock(), plan.Id, i, result.Status, result.Message, result.Hint));
            lastMessage = result.Message;
            switch (result.Status)
            {
                case StepStatus.Cancelled:
                    FinishRest(plan, i + 1, StepStatus.Cancelled);
                    Emit(new PlanFinished(clock(), plan.Id, PlanOutcome.Cancelled, result.Message ?? "Stopped"));
                    return;
                case StepStatus.Failed when options.StopAtFirstFailure:
                    FinishRest(plan, i + 1, StepStatus.Skipped);
                    Emit(new PlanFinished(clock(), plan.Id, PlanOutcome.Failed, result.Message ?? $"{step.Title} failed"));
                    return;
                case StepStatus.Failed:
                    anyFailed = true;
                    firstFailure ??= result.Message ?? $"{step.Title} failed";
                    allPreviewed = false;
                    break;
                case StepStatus.Succeeded:
                    allPreviewed = false;
                    break;
            }
        }
        var outcome = anyFailed ? PlanOutcome.Failed : allPreviewed ? PlanOutcome.Previewed : PlanOutcome.Succeeded;
        Emit(new PlanFinished(clock(), plan.Id, outcome, anyFailed ? firstFailure : count == 1 ? lastMessage : null));
    }

    private void FinishRest(Plan plan, int from, StepStatus status)
    {
        for (int j = from; j < plan.Steps.Count; j++)
        {
            Emit(new StepFinished(clock(), plan.Id, j, status, null));
        }
    }

    /// <summary>Caller holds the lock.</summary>
    private void CancelQueued(string reason)
    {
        foreach (var plan in queued)
        {
            Emit(new PlanFinished(clock(), plan.Id, PlanOutcome.Cancelled, reason));
        }
        queued.Clear();
    }

    private void Emit(SpeechEvent e)
    {
        output.Writer.TryWrite(e);
        trace?.Write(e);
    }

    private static string? MatchId(RouteEvent route) => route switch
    {
        CommandRoute c => c.Match?.Id,
        DictationCommandRoute d => d.Match.Id,
        _ => null,
    };

    private sealed record Plan(long Id, long UtteranceId, IReadOnlyList<CommandStep> Steps);
}
