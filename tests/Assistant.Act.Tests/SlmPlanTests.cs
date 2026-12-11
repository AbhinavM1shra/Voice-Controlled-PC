using System.Text.Json.Nodes;
using Assistant.Act.Safety;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>
/// Issue 7: Block 9 and a 6b plan (several tool calls, one intent per step, same utterance id,
/// args plan_id / plan_step / plan_steps). The plan asks once, on its first step (6b always asks);
/// the later steps wait for that answer. After a yes each later step still goes through every
/// other risk rule and asks again if one applies; after a no, no answer, a newer question or stop,
/// none of them runs.
/// </summary>
public class SlmPlanTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    /// <summary>The steps of one plan: 6b's args, the first step's id as plan_id, one utterance id.</summary>
    private static List<Intent> Plan(params (IntentAction Action, IntentTarget? Target)[] steps)
    {
        var intents = steps.Select(s => Intents.Command(s.Action, 0.71, s.Target)).ToList();
        var first = intents[0];
        return [.. intents.Select((intent, i) =>
        {
            var args = new JsonObject
            {
                ["source"] = "slm", ["model"] = "fake-qwen3", ["slm_mode"] = "tool_calls", ["slm_latency_ms"] = 120,
                ["plan_id"] = first.IntentId, ["plan_step"] = i + 1, ["plan_steps"] = intents.Count,
            };
            if (intent.Action == IntentAction.Scroll) args["direction"] = "down";
            return intent with { UtteranceId = first.UtteranceId, SnapshotId = first.SnapshotId, Args = args };
        })];
    }

    private static async Task<List<ActionResult>> RunAll(TestExecutor t, IEnumerable<Intent> plan)
    {
        var results = new List<ActionResult>();
        foreach (var step in plan)
        {
            var result = await t.Executor.Run(step).WaitAsync(Wait);
            ContractSchema.AssertValid(result);
            results.Add(result);
        }
        return results;
    }

    private static async Task Settled(TestExecutor t, Intent intent)
    {
        var until = DateTime.UtcNow + Wait;
        while (!t.Results.Any(r => r.IntentId == intent.IntentId && r.Status != ActionStatus.NeedsConfirm))
        {
            if (DateTime.UtcNow > until) throw new TimeoutException($"no result for intent {intent.IntentId}");
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task A_plan_asks_once_and_the_later_steps_wait_for_that_answer()
    {
        var scroll = new FakeHandler();
        var invoke = new FakeHandler();
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Scroll, scroll), (IntentAction.Invoke, invoke)), time: new ManualTime());
        var plan = Plan((IntentAction.Scroll, null), (IntentAction.Invoke, new IntentTarget("c2", "Attach File", "Button", "Outlook")));

        var results = await RunAll(t, plan);

        Assert.All(results, r => Assert.Equal(ActionStatus.NeedsConfirm, r.Status));
        Assert.Equal(SayKeys.ConfirmAsk, results[0].Say!.Key);
        Assert.Equal(GateReasons.Slm, results[0].Say!.Args["reason"]!.GetValue<string>());
        Assert.Equal(2, results[0].Say!.Args["plan_steps"]!.GetValue<int>());
        Assert.Equal(SayKeys.ConfirmPlanStep, results[1].Say!.Key);
        Assert.Equal(2, results[1].Say!.Args["step"]!.GetValue<int>());
        Assert.Same(plan[0], t.Executor.Pending); // the second step did not replace the plan's question
        Assert.Empty(scroll.Calls);
        Assert.Empty(invoke.Calls);

        var first = await t.Executor.Confirm()!.WaitAsync(Wait);
        await Settled(t, plan[1]);

        Assert.Equal(ActionStatus.Done, first.Status);
        Assert.Same(plan[0], Assert.Single(scroll.Calls));
        Assert.Same(plan[1], Assert.Single(invoke.Calls));
        Assert.Null(t.Executor.Pending);
    }

    [Fact]
    public async Task No_drops_every_step()
    {
        var scroll = new FakeHandler();
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Scroll, scroll)), time: new ManualTime());
        var plan = Plan((IntentAction.Scroll, null), (IntentAction.Scroll, null), (IntentAction.Scroll, null));
        await RunAll(t, plan);

        var rejected = t.Executor.Reject();

        Assert.Equal(SayKeys.ConfirmRejected, rejected!.Say!.Key);
        foreach (var later in plan.Skip(1))
        {
            var skipped = t.Results.Last(r => r.IntentId == later.IntentId);
            Assert.Equal(ActionStatus.Dropped, skipped.Status);
            Assert.Equal(SayKeys.PlanStepSkipped, skipped.Say!.Key);
            ContractSchema.AssertValid(skipped);
        }
        Assert.Empty(scroll.Calls);
    }

    [Fact]
    public async Task No_answer_drops_every_step()
    {
        var time = new ManualTime();
        var scroll = new FakeHandler();
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Scroll, scroll)), time: time);
        var plan = Plan((IntentAction.Scroll, null), (IntentAction.Scroll, null));
        await RunAll(t, plan);

        time.Advance(TimeSpan.FromSeconds(10.1));

        Assert.Null(t.Executor.Pending);
        Assert.Equal(ActionStatus.Dropped, t.Results.Last(r => r.IntentId == plan[1].IntentId).Status);
        Assert.Empty(scroll.Calls);
    }

    [Fact]
    public async Task A_risky_later_step_asks_again_after_the_yes_and_the_rest_wait_behind_it()
    {
        var scroll = new FakeHandler();
        var invoke = new FakeHandler();
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Scroll, scroll), (IntentAction.Invoke, invoke)),
            safety: new SafetyOptions { RiskWords = ["send"] }, time: new ManualTime());
        var plan = Plan((IntentAction.Scroll, null), (IntentAction.Invoke, Intents.Send), (IntentAction.Scroll, null));
        await RunAll(t, plan);

        await t.Executor.Confirm()!.WaitAsync(Wait);

        Assert.Same(plan[1], t.Executor.Pending); // "Send" is a risky control: its own question
        var asked = t.Results.Last(r => r.IntentId == plan[1].IntentId);
        Assert.Equal(GateReasons.RiskyControl, asked.Say!.Args["reason"]!.GetValue<string>());
        Assert.Empty(invoke.Calls);
        Assert.Single(scroll.Calls); // step 3 waits for that answer

        await t.Executor.Confirm()!.WaitAsync(Wait);
        await Settled(t, plan[2]);

        Assert.Single(invoke.Calls);
        Assert.Equal(2, scroll.Calls.Count);
    }

    [Fact]
    public async Task No_to_a_risky_later_step_drops_the_steps_after_it()
    {
        var scroll = new FakeHandler();
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Scroll, scroll), (IntentAction.Invoke, new FakeHandler())),
            safety: new SafetyOptions { RiskWords = ["send"] }, time: new ManualTime());
        var plan = Plan((IntentAction.Scroll, null), (IntentAction.Invoke, Intents.Send), (IntentAction.Scroll, null));
        await RunAll(t, plan);
        await t.Executor.Confirm()!.WaitAsync(Wait);

        t.Executor.Reject();

        Assert.Equal(SayKeys.PlanStepSkipped, t.Results.Last(r => r.IntentId == plan[2].IntentId).Say!.Key);
        Assert.Single(scroll.Calls);
    }

    [Fact]
    public async Task Close_window_in_a_plan_asks_again_after_the_yes()
    {
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Scroll, new FakeHandler()), (IntentAction.CloseWindow, new FakeHandler())),
            time: new ManualTime());
        var plan = Plan((IntentAction.Scroll, null), (IntentAction.CloseWindow, null));
        await RunAll(t, plan);

        await t.Executor.Confirm()!.WaitAsync(Wait);

        Assert.Same(plan[1], t.Executor.Pending);
        Assert.Equal(GateReasons.CloseWindow, t.Results.Last(r => r.IntentId == plan[1].IntentId).Say!.Args["reason"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_newer_question_drops_the_whole_plan()
    {
        var scroll = new FakeHandler();
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Scroll, scroll), (IntentAction.Invoke, new FakeHandler())), time: new ManualTime());
        var plan = Plan((IntentAction.Scroll, null), (IntentAction.Scroll, null));
        await RunAll(t, plan);

        var newer = Intents.Command(IntentAction.Invoke, 0.7, Intents.Send);
        await t.Executor.Run(newer);

        Assert.Same(newer, t.Executor.Pending);

        Assert.Equal(ActionStatus.Dropped, t.Results.First(r => r.IntentId == plan[1].IntentId && r.Status != ActionStatus.NeedsConfirm).Status);
    }

    [Fact]
    public async Task Stop_cancels_the_waiting_steps_too()
    {
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Scroll, new FakeHandler())), time: new ManualTime());
        var plan = Plan((IntentAction.Scroll, null), (IntentAction.Scroll, null));
        await RunAll(t, plan);

        var stopped = await t.Executor.Run(Intents.Command(IntentAction.Stop, 0.95)).WaitAsync(Wait);

        Assert.Equal(2, stopped.Say!.Args["cancelled"]!.GetValue<int>());
        Assert.Equal(ActionStatus.Cancelled, t.Results.Last(r => r.IntentId == plan[1].IntentId).Status);
        Assert.Null(t.Executor.Pending);
    }

    [Fact]
    public async Task A_later_step_with_no_question_waiting_and_no_yes_is_not_run()
    {
        var scroll = new FakeHandler();
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Scroll, scroll)), time: new ManualTime());
        var plan = Plan((IntentAction.Scroll, null), (IntentAction.Scroll, null));

        var result = await t.Executor.Run(plan[1]).WaitAsync(Wait); // step 1 never came

        Assert.Equal(ActionStatus.Dropped, result.Status);
        Assert.Equal(SayKeys.PlanStepSkipped, result.Say!.Key);
        Assert.Empty(scroll.Calls);
    }

    [Fact]
    public async Task A_later_step_that_arrives_after_the_yes_runs_through_the_approved_step_rules()
    {
        var scroll = new FakeHandler();
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Scroll, scroll)), time: new ManualTime());
        var plan = Plan((IntentAction.Scroll, null), (IntentAction.Scroll, null));
        await t.Executor.Run(plan[0]);
        await t.Executor.Confirm()!.WaitAsync(Wait);

        var late = await t.Executor.Run(plan[1]).WaitAsync(Wait);

        Assert.Equal(ActionStatus.Done, late.Status);
        Assert.Equal(2, scroll.Calls.Count);
    }

    [Fact]
    public void The_approved_step_rules_skip_only_the_6b_rule()
    {
        var gate = new SafetyGate(new SafetyOptions { RiskWords = ["send"] });
        var slm = new JsonObject { ["source"] = "slm" };

        Assert.Equal(GateDecision.Ask, gate.Judge(Intents.Command(IntentAction.Scroll, 0.99, args: slm)).Decision);
        Assert.Equal(GateDecision.Run, gate.JudgeApprovedStep(Intents.Command(IntentAction.Scroll, 0.71, args: (JsonObject)slm.DeepClone())).Decision);
        Assert.Equal(new GateVerdict(GateDecision.Ask, GateReasons.RiskyControl),
            gate.JudgeApprovedStep(Intents.Command(IntentAction.Invoke, 0.99, Intents.Send, (JsonObject)slm.DeepClone())));
        Assert.Equal(new GateVerdict(GateDecision.Ask, GateReasons.CloseWindow),
            gate.JudgeApprovedStep(Intents.Command(IntentAction.CloseWindow, 0.99, args: (JsonObject)slm.DeepClone())));
        Assert.Equal(GateDecision.Drop, gate.JudgeApprovedStep(Intents.Command(IntentAction.Scroll, 0.3, args: (JsonObject)slm.DeepClone())).Decision);
    }
}
