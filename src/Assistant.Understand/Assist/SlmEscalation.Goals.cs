using System.Diagnostics;
using Assistant.Contracts;
using Assistant.Understand.Assist.V2;
using Assistant.Understand.Commands;
using Assistant.Understand.Config;
using Assistant.Understand.Text;

namespace Assistant.Understand.Assist;

/// <summary>
/// Goals (slm.goal_lane, 22 Dec 2026; abstract bench: 7 of 64 goals reached on the command path). Words that name an
/// outcome or a situation ("i'm on a plane now") get a path of their own to a plan:
/// <list type="number">
/// <item>A command's plan that does something the words say, or answers them, stands (<see cref="SaysTheStep"/>: "it's
/// too bright for my eyes" is a goal by its words, and "brightness -20" is the right answer).</item>
/// <item>One that comes to nothing, or only types the sentence back, leaves the words to <see cref="GoalCheck"/>. Asked
/// only then: beside every plan it cost each command 0.25 s (regression runs, 22 Dec 2026). A goal is asked again with
/// the goal page (<see cref="ShortPlanner.GoalSystem"/>); anything else goes on as before.</item>
/// <item><see cref="GoalRules"/> takes KeepSaid's place, on the first plan and on what a repair or a second look adds.</item>
/// <item>The plan is whole and checked before its first step is sent. One with a step that cannot be taken back is
/// put to the person first, by the question Block 9 already asks for a command it is not sure of.</item>
/// </list>
/// The bench asks through <see cref="TakesGoalPathAsync"/> and <see cref="AskGoalPlanAsync"/> too, so it measures this code.
/// </summary>
public sealed partial class SlmEscalation
{
    /// <summary>
    /// The confidence a plan with a risky step carries: between Block 9's ask and run bands (0.60 and 0.85), so its first
    /// step asks and reads the whole plan back, and one yes covers it. Words heard less surely keep their own.
    /// </summary>
    public const double GoalAskConfidence = 0.7;

    /// <summary>On a goal plan's intents: it came down the goal path.</summary>
    public const string GoalArg = "slm_goal";

    /// <summary>On a goal plan's first intent: why it is put to the person before it runs.</summary>
    public const string GoalAskArg = "slm_goal_asks";

    /// <summary>A goal's plan, read and checked: what the app would run, or why it would not.</summary>
    /// <param name="Steps">The steps that would run, or null when the answer could not be used.</param>
    /// <param name="Goal">The ending the model wrote it is for.</param>
    /// <param name="Question">The model asks instead: no steps run.</param>
    /// <param name="AsksFirst">Why the person is asked before the first step, or null: it runs at once.</param>
    public sealed record GoalPlan(SlmToolReply? Reply, IReadOnlyList<PlannedStep>? Steps, string? Goal = null, string? Question = null, string? AsksFirst = null,
        string? Problem = null, bool TimedOut = false);

    private bool GoalLane => _config.GoalLane && _config.Planner == PlannerVersion.V2;

    /// <summary>
    /// Whether these words are a goal, being asked now; null when there is nothing to ask: the goal path is off, they are
    /// an order, or they name an app or what to call something, which is saying the step.
    /// </summary>
    /// <param name="remark">The remark check's answer (how sure a no), already asked beside the plan; null: asked here.</param>
    private Task<(bool Goal, bool Overruled)>? AsksForGoal(string heard, Task<double>? remark, CancellationToken ct, bool clearCut) =>
        !GoalLane || !_assist.IsAvailable || !MayBeGoal(heard) ? null
            : GoalCheck.AskAsync(_assist, heard, remark ?? AskRemarkAsync(heard, ct).No, ct, clearCut);

    /// <summary>The remark check, with how sure its "no" is for the goal check.</summary>
    public (Task<bool> Remark, Task<double> No) AskRemarkAsync(string heard, CancellationToken ct)
    {
        SlmReply? said = null;
        var remark = RemarkCheck.AskAsync(_assist, heard, ct, ChatOn, r => said = r);
        async Task<double> No()
        {
            await remark.ConfigureAwait(false);
            return said is null ? 1 : 1 - GoalCheck.Yes(said); // no answer: not known to be for the PC
        }
        return (remark, No());
    }

    /// <summary>
    /// A command's plan with a step the words say (SlmPlanner.KeepSaid) that does something, or answers them. Typing, or writing the whole
    /// sentence back, is not one: that is what the command page does with words it has no step for.
    /// </summary>
    public bool SaysTheStep(IReadOnlyList<SlmToolCall> calls, string heard, ScreenSnapshot screen)
    {
        if (calls.Count == 0 || _planner.Read(calls, out _) is not { } read) return false;
        var said = TextNorm.Parts(TextNorm.Simplify(heard));
        return SlmPlanner.KeepSaid(read, heard, out _, _config.RelatedClicks, screen: screen).Any(s => s.Tool switch
        {
            SlmPlanner.TypeText or SlmPlanner.AskUser or SlmPlanner.Say => false,
            SlmPlanner.Compose => !said.All(TextNorm.Parts(TextNorm.Simplify(string.Join(' ', s.Args.Select(a => a.Value?.ToString())))).Contains),
            SlmPlanner.PressKeys => s.Text("keys") is not "enter",
            _ => true,
        });
    }

    /// <summary>The choice between the two paths, once the command's plan is written and before any step of it runs: true when the goal path takes the words.</summary>
    /// <param name="remark">The remark check's answer (how sure a no), asked beside the plan; null for an order.</param>
    public async Task<bool> TakesGoalPathAsync(Task<double>? remark, IReadOnlyList<SlmToolCall> calls, string heard, ScreenSnapshot screen, CancellationToken ct) =>
        GoalLane && remark is not null && (!SaysTheStep(calls, heard, screen) ? await IsGoalAsync(heard, remark, ct).ConfigureAwait(false)
            : _planner.Read(calls, out _) is { } read && OpensUnsaid(read, heard) && await IsGoalAsync(heard, remark, ct, clearCut: true).ConfigureAwait(false));

    /// <summary>
    /// A plan that opens or presses something the words do not name ("battery saver" for "help me focus"): it stands only
    /// while the goal check is not clear about the words. Of 27 such and other plans that stood in the open set, 6 were good.
    /// </summary>
    private bool OpensUnsaid(IReadOnlyList<PlannedStep> steps, string heard)
    {
        if (!GoalLane || !MayBeGoal(heard)) return false;
        static HashSet<string> Stems(string text) => [.. TextNorm.Parts(TextNorm.Simplify(text)).Where(w => w.Length > 2).Select(w => w[..Math.Min(4, w.Length)])];
        var said = Stems(heard);
        return steps.Any(s => s.Tool is SlmPlanner.Open or SlmPlanner.OpenApp or SlmPlanner.SwitchApp or SlmPlanner.Click or SlmPlanner.UiToggle or SlmPlanner.UiSelect
            && !Stems(string.Join(' ', s.Args.Where(a => a.Key is not ("recipe" or "select_only" or "state")).Select(a => a.Value?.ToString()))).Overlaps(said));
    }

    /// <summary>The goal check's answer; one that takes too long is no.</summary>
    public async Task<bool> IsGoalAsync(string heard, Task<double>? remark, CancellationToken ct, bool clearCut = false)
    {
        if (AsksForGoal(heard, remark, ct, clearCut) is not { } asked || await Task.WhenAny(asked, Task.Delay(GoalCheck.WaitMs, ct)).ConfigureAwait(false) != asked) return false;
        var (goal, overruled) = await asked.ConfigureAwait(false);
        _overruled = goal && overruled ? heard : null;
        return goal;
    }

    /// <summary>The words last taken for a goal against the remark check: their plan gets one more look (<see cref="GoalCheck.ServesAsync"/>).</summary>
    private volatile string? _overruled;

    private bool MayBeGoal(string heard)
    {
        var words = TextNorm.Parts(TextNorm.Simplify(heard));
        return words.Count >= 2 && !ShortPlanner.IsOrder(heard, _goalVerbs) && !words.Any(w => w is "called" or "named") && !_knownApps.Any(app => ContainsPhrase(words, app.Split(' ')));
    }

    /// <summary>Words the pre-filter holds back, which the goal check may still let through ("i'm freezing").</summary>
    public bool OnlyAsGoal(string heard, ScreenSnapshot screen) => GoalLane && UsesPlanner && MayBeGoal(heard) && !PassesPreFilter(heard, screen);

    /// <summary>The goal path's request for these words on this screen.</summary>
    private SlmToolRequest GoalRequest(string heard, string user, ScreenSnapshot? screen) =>
        new(ShortPlanner.GoalSystem, user, [], ShortPlanner.GoalTokens, heard)
        {
            Turns = ShortPlanner.GoalTurns, ReadLines = answer => _short.ReadGoal(answer, heard, screen), StopWhen = ShortPlanner.GoalWritten,
            Sample = true, Think = ThinkFor(heard), Beside = _thinkingHard.Value,
        };

    /// <summary>
    /// The goal page asked, and its answer read and checked. Nothing here runs a step. An answer that cannot be read is
    /// asked for once more, as a command's is.
    /// </summary>
    public async Task<GoalPlan> AskGoalPlanAsync(string heard, ScreenSnapshot screen, PipelineState state, Stopwatch watch, CancellationToken ct, string? correction = null)
    {
        var asked = await AskPlannerAsync(_short.GoalUser(heard, screen, state, correction), heard, watch, ct, screen: screen, goal: true).ConfigureAwait(false);
        if (asked.Reply is not { } reply) return new GoalPlan(null, null, Problem: "no answer", TimedOut: asked.TimedOut);
        var goal = ShortPlanner.GoalOf(reply.Content);
        if (reply.Calls.Count == 0) return reply.Cut ? new GoalPlan(reply, null, goal, Problem: "the answer was cut off") : new GoalPlan(reply, [], goal);
        var copied = ShortPlanner.CopiesExample(reply.Content, heard) || ShortPlanner.CopiesThePage(reply.Content);
        if (_planner.Read(reply.Calls, out var problem, most: ShortPlanner.GoalLines * 2) is not { } read || copied)
        {
            problem ??= "it wrote the words of an example";
            if (correction is null && CanCorrect(watch, ct))
            {
                Log?.Invoke($"slm goal: \"{heard}\" -> unreadable ({problem}): {Short(reply.Content)}; asking once more");
                return await AskGoalPlanAsync(heard, screen, state, watch, ct, ShortPlanner.Correction(reply.Content)).ConfigureAwait(false);
            }
            return new GoalPlan(reply, null, goal, Problem: problem);
        }
        if (read.FirstOrDefault(s => s.Tool == SlmPlanner.AskUser)?.Text("question") is { } question) return new GoalPlan(reply, read, goal, Question: question);
        read = DeleteRules.OneWay(read, heard);
        if (DeleteRules.Unasked(read, heard, screen) is { } deletes)
        {
            // "Clean up" is folders and moves, never a delete nobody asked for: said once, then the plan is dropped.
            if (correction is not null || !CanCorrect(watch, ct)) return new GoalPlan(reply, null, goal, Problem: deletes);
            Log?.Invoke($"slm goal: \"{heard}\" -> {deletes}: {Short(reply.Content)}; asking once more");
            return await AskGoalPlanAsync(heard, screen, state, watch, ct, ShortPlanner.NothingDeleted).ConfigureAwait(false);
        }
        var steps = GoalRules.OnlyLooks(GoalRules.InNewDocument(read, heard, screen), heard);
        if (!await GoalCheck.ServesAsync(_assist, heard, ShortPlanner.GoalSteps(reply.Content), _overruled == heard, ct).ConfigureAwait(false))
        {
            Log?.Invoke($"slm goal: \"{heard}\" -> its plan does nothing about what was said: {Short(reply.Content)}");
            return new GoalPlan(reply, [], goal);
        }
        return new GoalPlan(reply, _planner.AimAtApps(steps, screen), goal, AsksFirst: GoalRules.WhyAsk(steps, heard, screen));
    }

    /// <summary>
    /// The steps a repair or a second look may add to a goal's plan: only ones that can be taken back. The person's yes,
    /// if there was one, was to the plan that was read to them.
    /// </summary>
    private IReadOnlyList<PlannedStep> KeptFor(PlanRun run, IReadOnlyList<PlannedStep> read, string heard, ScreenSnapshot screen)
    {
        if (!run.Goal) return SlmPlanner.KeepSaid(read, heard, out _, _config.RelatedClicks, screen: screen);
        var steps = GoalRules.OnlyLooks(GoalRules.InNewDocument(DeleteRules.OneWay(read, heard), heard, screen), heard);
        if ((DeleteRules.Unasked(steps, heard, screen) ?? GoalRules.WhyAsk(steps, heard, screen)) is not { } why) return steps;
        Log?.Invoke($"slm goal #{run.Id}: what was left to do {why}; not done on a guess");
        return [];
    }

    /// <summary>A goal's plan as intents: the first step, or a question, or why nothing runs.</summary>
    private async Task<IReadOnlyList<Intent>> PlanGoalAsync(Intent grammar, double heardConfidence, string heard, ScreenSnapshot screen, PipelineState state,
        IClock clock, Stopwatch watch, CancellationToken ct)
    {
        var plan = await AskGoalPlanAsync(heard, screen, state, watch, ct).ConfigureAwait(false);
        var latency = watch.ElapsedMilliseconds;
        var model = plan.Reply is { Model.Length: > 0 } reply ? reply.Model : _assist.Model;
        var said = plan.Reply is null ? "" : $"\"{Short(plan.Reply.Content)}\"";
        IReadOnlyList<Intent> Nothing(Intent none)
        {
            none.Args[GoalArg] = plan.Goal ?? "";
            return [none];
        }
        if (plan.Steps is null)
        {
            Log?.Invoke($"slm goal: \"{heard}\" -> rejected ({plan.Problem}) in {latency} ms: {said}");
            if (plan.Reply is not null) return Nothing(Invalid(grammar, latency, model, plan.Problem, plan.Reply.Cut ? RejectedKind.CutOff : RejectedKind.BadCall, clock));
            var failed = Fallback(grammar, ReasonUnavailable, latency, model, null, clock);
            failed.Args[RejectedKindArg] = plan.TimedOut ? RejectedKind.Timeout : RejectedKind.Error;
            return Nothing(failed);
        }
        if (plan.Question is { } question)
        {
            Log?.Invoke($"slm goal: \"{heard}\" -> asks \"{question}\" in {latency} ms");
            var none = Fallback(grammar, ReasonAsks, latency, model, null, clock);
            none.Args["slm_question"] = question;
            Asked?.Invoke(grammar.UtteranceId, question);
            return Nothing(none);
        }
        var aimed = StartChat(plan.Steps, heard, grammar.UtteranceId, screen);
        if (aimed.Count == 0)
        {
            Log?.Invoke($"slm goal: \"{heard}\" -> nothing to do in {latency} ms: {said}");
            return Nothing(Fallback(grammar, ReasonNotACommand, latency, model, null, clock));
        }
        if (aimed.Count > _planner.PlanLimit) return Nothing(Invalid(grammar, latency, model, $"{aimed.Count} steps, more than slm.max_plan_steps {_config.MaxPlanSteps}", RejectedKind.TooLong, clock, "too_many_steps"));
        if (Startable(aimed, screen, out var problem, out var cannotStart) is not { } startable)
        {
            Log?.Invoke($"slm goal: \"{heard}\" -> rejected ({problem}): {said}");
            return Nothing(Invalid(grammar, latency, model, problem, RejectedKind.NotOnScreen, clock, cannotStart));
        }
        aimed = startable;
        BoundStep? first;
        if (IsChatStep(aimed[0])) (first, problem) = await BindChatAsync(aimed[0], screen, heard, grammar.UtteranceId, ct).ConfigureAwait(false);
        else first = _planner.Bind(aimed[0], screen, out problem);
        if (first is null)
        {
            Log?.Invoke($"slm goal: \"{heard}\" -> rejected (step 1: {problem}): {said}");
            return Nothing(Invalid(grammar, latency, model, $"step 1: {problem}", IsChatStep(aimed[0]) ? RejectedKind.Timeout : RejectedKind.NotOnScreen, clock));
        }
        var readBack = DeleteRules.ReadBack(aimed, screen: screen);
        Log?.Invoke($"slm goal: \"{heard}\" -> \"{plan.Goal}\", {aimed.Count} step{(aimed.Count == 1 ? "" : "s")} in {latency} ms{(plan.AsksFirst is { } why ? $", asks first ({why})" : "")}: {readBack}");
        var run = new PlanRun(grammar.IntentId, grammar, plan.AsksFirst is null ? heardConfidence : Math.Min(heardConfidence, GoalAskConfidence), aimed)
        {
            Out = grammar.IntentId,
            Goal = true,
            TitleAtSend = screen.FocusedApp.WindowTitle,
        };
        if (AskWhich(run, first, screen, grammar.IntentId, clock) is { } which) return [which];
        var intent = StepIntent(run, first, grammar.IntentId, grammar.SnapshotId, latency, model, clock, screen);
        intent.Args[ReadBackArg] = readBack;
        intent.Args[GoalArg] = plan.Goal ?? "";
        if (plan.AsksFirst is { } asks)
        {
            intent.Args[GoalAskArg] = asks;
            intent.Args[CommandEngine.AskFirstArg] = true; // also when the first step is one that a plan may run unasked
        }
        Wrote(intent, screen);
        lock (_runs) _runs[intent.IntentId] = run;
        return [intent];
    }
}
