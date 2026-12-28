using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Config;
using Assistant.Understand.Text;

namespace Assistant.Understand.Assist;

/// <summary>Where a plan was held: after a step's result, or before a step that was not sent.</summary>
/// <param name="After">The result of the last step sent; null: <paramref name="Unsent"/> was not sent.</param>
/// <param name="Unsent">The step that was ready to be sent; it is bound again to the screen when the plan goes on.</param>
public sealed record PausedAt(ActionResult? After, Intent? Unsent);

/// <summary>A paused plan, for the host.</summary>
/// <param name="UtteranceId">The words the plan came from.</param>
/// <param name="Step">The step it goes on with (1-based), and <paramref name="Of"/>.</param>
public sealed record PausedPlan(int UtteranceId, int Step, int Of, long AtMs);

/// <summary>
/// act.pause_plans (23 Dec 2026, an idea from OpenSkyDrive): "pause", or the person taking the mouse, used to drop the
/// rest of a plan. Now the host hands the plan over here instead of asking for the next step, and "continue" goes on with
/// it: back to the plan's app when another one is in front, then the next step on the screen as it is now.
/// </summary>
public sealed partial class SlmEscalation
{
    private (PlanRun Run, PausedAt At, long Ms)? _paused; // under _runs

    /// <summary>The way back to the plan's app did not work this time.</summary>
    public const string StillPaused = "Your request is still paused: its app did not come to the front. Say “continue” to try again.";

    /// <summary>The way back to the plan's app was asked about, and there was no yes.</summary>
    public const string StillPausedNoYes = "Your request is still paused. Say “continue” to carry on.";

    /// <summary>Any step of a plan is out, waits for its result to be handled, or is about to be sent.</summary>
    public bool AnyQueued
    {
        get { lock (_runs) return _runs.Count > 0; }
    }

    /// <summary>The plan <paramref name="intentId"/> is a step of has steps after it (or is still being read).</summary>
    public bool HasMore(int intentId)
    {
        lock (_runs) return _runs.TryGetValue(intentId, out var run) && More(run);
    }

    /// <summary>A plan has steps after the one that is out: whoever takes the mouse after a last step stops nothing.</summary>
    public bool AnyMore
    {
        get { lock (_runs) return _runs.Values.Any(More); }
    }

    private static bool More(PlanRun run) => run.Rest is not null || run.GoingBack is not null || run.Current + run.Together < run.Steps.Count;

    /// <summary>
    /// The request has a second step for sure. While the rest of a plan that started early is still being read, that is
    /// not known, and it does not count: a paused plan is not given up for what may be a single command.
    /// </summary>
    public bool IsLong(int intentId)
    {
        lock (_runs) return _runs.TryGetValue(intentId, out var run) && (run.Current > 0 || run.Rest is null or { IsCompleted: true } && run.Current + run.Together < run.Steps.Count);
    }

    /// <summary>Waits until a plan that started early is read to its end.</summary>
    public async Task RestReadAsync(int intentId)
    {
        Task? rest;
        lock (_runs) rest = _runs.TryGetValue(intentId, out var run) ? run.Rest : null;
        if (rest is not null) await rest.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing); // the next step says what went wrong
    }

    /// <summary>The paused plan, or null.</summary>
    public PausedPlan? Paused
    {
        get
        {
            lock (_runs)
            {
                if (_paused is not { } p) return null;
                var done = p.At.After?.Status is ActionStatus.Done or ActionStatus.Already ? p.Run.Together : 0;
                return new PausedPlan(p.Run.Grammar.UtteranceId, Math.Min(p.Run.Current + done + 1, p.Run.Steps.Count), p.Run.Steps.Count, p.Ms);
            }
        }
    }

    /// <summary>Holds the plan after a step's result, instead of <see cref="NextAsync"/>. False: the result is no plan's step.</summary>
    public bool Pause(ActionResult after, IClock clock) => Pause(after.IntentId, new PausedAt(after, null), clock);

    /// <summary>Holds the plan before a step that is not sent. False: the intent is no plan's step.</summary>
    public bool Pause(Intent unsent, IClock clock) => Pause(unsent.IntentId, new PausedAt(null, unsent), clock);

    private bool Pause(int intentId, PausedAt at, IClock clock)
    {
        lock (_runs)
        {
            if (!_act.PausePlans || !_runs.Remove(intentId, out var run)) return false;
            // Paused again while going back to its app: where it was held the first time still counts.
            if (run.GoingBack is { } before) (at, run.GoingBack) = (before, null);
            _paused = (run, at, clock.NowMs);
            Log?.Invoke($"slm plan #{run.Id}: paused at step {run.Current + 1} of {run.Steps.Count}");
            return true;
        }
    }

    /// <summary>"stop", or a new plan: the paused one is gone. False: there was none.</summary>
    public bool DropPaused()
    {
        lock (_runs)
        {
            var had = _paused is not null;
            _paused = null;
            return had;
        }
    }

    /// <summary>
    /// "continue": the paused plan's next step, bound to <paramref name="screen"/> (read now); first a switch back to its
    /// app when another one is in front. Nothing when no plan is paused.
    /// </summary>
    /// <param name="recapture">As for <see cref="NextAsync"/>.</param>
    public Task<PlanNext> ResumeAsync(ScreenSnapshot screen, PipelineState state, IClock clock, Func<int> nextIntentId, CancellationToken ct = default,
        Func<CancellationToken, Task<ScreenSnapshot>>? recapture = null)
    {
        PlanRun run;
        PausedAt at;
        lock (_runs)
        {
            if (_paused is not { } p) return Task.FromResult(PlanNext.Nothing);
            (run, at) = (p.Run, p.At);
            _paused = null;
        }
        return WithinBudgetAsync(run.Grammar.UtteranceId, $"going on with plan #{run.Id}", async token =>
        {
            if (run.Rest is { } rest)
            {
                await rest.ConfigureAwait(false);
                run.Rest = null;
            }
            run.Recapture = recapture;
            if (AppToGoBackTo(run, at, screen) is not { } app) return await GoOnAsync(run, at, screen, state, clock, nextIntentId, token).ConfigureAwait(false);
            Log?.Invoke($"slm plan #{run.Id}: going on; first back to {app}");
            var (on, together, sets, picked) = (run.On, run.Together, run.Sets, run.Picked);
            run.GoingBack = at; // also: not taken for a web search's first step
            var id = nextIntentId();
            var intent = StepIntent(run, new BoundStep(IntentAction.SwitchApp, null, new JsonObject { ["app"] = app }), id, screen.SnapshotId, 0, _assist.Model, clock);
            (run.On, run.Together, run.Sets, run.Picked) = (on, together, sets, picked); // of the step that was held
            intent.Args["slm_step"] = SlmPlanner.SwitchApp;
            intent.Args["plan_going_back"] = true;
            run.Out = id;
            lock (_runs) _runs[id] = run;
            return new PlanNext([intent]);
        }, ct, recapture is not null);
    }

    /// <summary>The held plan goes on, on a screen read after "continue".</summary>
    private async Task<PlanNext> GoOnAsync(PlanRun run, PausedAt at, ScreenSnapshot screen, PipelineState state, IClock clock, Func<int> nextIntentId, CancellationToken ct)
    {
        Log?.Invoke($"slm plan #{run.Id}: goes on in {screen.FocusedApp.Name}");
        run.TitleAtSend = null; // what the step before it changed has long been drawn
        if (at.After is { Status: not ActionStatus.Cancelled } after)
        {
            lock (_runs) _runs[after.IntentId] = run;
            return await NextCoreAsync(after, screen, state, clock, nextIntentId, unchanged: false, ct, run.Recapture).ConfigureAwait(false);
        }
        if (at.After is not null)
        {
            // Stopped part-way: done again when that is the same as doing it once, else finished, else the model says what is left.
            var step = run.Steps[run.Current];
            if (step.Tool == SlmPlanner.TypeText && run.Together == 1 && LeftToType(RawText(step), screen.FocusedField) is { } left)
            {
                Log?.Invoke($"slm plan #{run.Id}: {left.Length} characters were not typed yet");
                if (left.Trim().Length == 0)
                {
                    run.Done.Add(SlmPlanner.Describe(step));
                    run.Current++;
                    if (run.Current >= run.Steps.Count) return PlanNext.Nothing with { Say = new SayMessage(SayKeys.PlanDone, new JsonObject { ["steps"] = run.Steps.Count }) };
                }
                else run.Steps = [.. run.Steps.Take(run.Current), step with { Args = new JsonObject { ["text"] = left } }, .. run.Steps.Skip(run.Current + 1)];
            }
            else if (run.Together == 1 && !SameTwice(step))
            {
                return await RepairAsync(run, $"{SlmPlanner.Describe(step)} was stopped part-way and may have been done in part", screen, state, clock, nextIntentId, ct).ConfigureAwait(false);
            }
        }
        var next = await SendCurrentAsync(run, screen, state, clock, nextIntentId, ct).ConfigureAwait(false);
        if (at.Unsent is { } unsent && next.Intents is [var sent, ..])
        {
            // What the step would have carried: the plan's read-back for its one question, and why it asks.
            foreach (var key in (string[])[ReadBackArg, GoalArg, GoalAskArg, "slm_repair", "slm_goal_round"])
            {
                if (sent.Args[key] is null && unsent.Args[key] is { } value) sent.Args[key] = value.DeepClone();
            }
        }
        return next;
    }

    /// <summary>
    /// The app the plan was in, when another one is in front now. Null: it is in front, the next step goes to an app
    /// itself, or where the plan was is not known (the last step closed a window or opened a page).
    /// </summary>
    private static string? AppToGoBackTo(PlanRun run, PausedAt at, ScreenSnapshot screen)
    {
        var finished = at.After?.Status is ActionStatus.Done or ActionStatus.Already;
        var next = run.Current + (finished ? run.Together : 0);
        if (next >= run.Steps.Count && finished || next < run.Steps.Count && ChangesWindow(run.Steps[next].Tool)) return null;
        if (finished && (run.Together > 1 || ChangesWindow(run.Steps[run.Current].Tool)))
        {
            // The step just done brought its app up.
            return run.Steps[run.Current].Tool is SlmPlanner.OpenApp or SlmPlanner.SwitchApp && run.Steps[run.Current].Text("app") is { } opened
                && !LooseSameApp(opened, screen.FocusedApp.Name) ? opened : null;
        }
        return run.On is { Process.Length: > 0, Name.Length: > 0 } on
            && !string.Equals(DictationYaml.Process(on.Process), DictationYaml.Process(screen.FocusedApp.Process), StringComparison.OrdinalIgnoreCase) ? on.Name : null;
    }

    /// <summary>Doing this step twice leaves the same as doing it once.</summary>
    private static bool SameTwice(PlannedStep step) => step.Tool switch
    {
        SlmPlanner.OpenApp or SlmPlanner.SwitchApp or SlmPlanner.Open or SlmPlanner.FocusField or SlmPlanner.SelectAll or SlmPlanner.SystemGet
            or SlmPlanner.UiSetValue or SlmPlanner.UiSelect or SlmPlanner.UiScrollTo => true,
        SlmPlanner.SystemSet => step.Args["change"] is null && step.Text("value") is not ("up" or "down" or "next" or "previous" or "play_pause"),
        SlmPlanner.Window => step.Text("action")?.ToLowerInvariant() != "close",
        _ => false,
    };

    /// <summary>
    /// What is left of <paramref name="text"/> when typing it was stopped: the text just before the caret ends with the
    /// part that was typed. Null when that cannot be told (nothing of it is there, or the field does not say): the
    /// caret may have been moved, and typing it all again could put it there twice.
    /// </summary>
    public static string? LeftToType(string? text, FocusedField? field)
    {
        if (text is not { Length: > 0 } || field?.TextBefore is not { Length: > 0 } before) return null;
        static string Plain(string s) => s.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        (text, before) = (Plain(text), Plain(before));
        for (var typed = text.Length; typed >= Math.Min(3, text.Length); typed--) // one or two letters could be anyone's
        {
            // The field gives only the last characters: enough of them to know the place.
            var tail = Math.Min(typed, before.Length);
            if (tail < typed && tail < MinTail) continue;
            if (string.CompareOrdinal(text, typed - tail, before, before.Length - tail, tail) == 0) return text[typed..];
        }
        return null;
    }

    private const int MinTail = 40;

    private PlanNext StoppedBefore(PlanRun run, string why)
    {
        var what = SlmPlanner.Describe(run.Steps[Math.Min(run.Current, run.Steps.Count - 1)]);
        var at = Math.Min(run.Current + 1, run.Steps.Count);
        var stopped = $"Stopped at step {at} of {run.Steps.Count}: {why}.";
        Log?.Invoke($"slm plan #{run.Id}: {stopped}");
        return StopAt(run, stopped, at, what, why, "app_not_brought_back");
    }
}
