using System.Text.Json.Nodes;
using Assistant.Act.Safety;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>
/// Issue 7: Block 9 and a 6b plan (several tool calls, one intent per step, same utterance id,
/// args plan_id / plan_step / plan_steps). Heard unsurely (args.ask_first), the plan asks once, on its first step;
/// the later steps wait for that answer. The yes covers them too; after a no, no answer, a newer question or stop,
/// none of them runs.
/// </summary>
public class SlmPlanTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    /// <summary>The steps of one plan: 6b's args, the first step's id as plan_id, one utterance id.</summary>
    private static List<Intent> Plan(params (IntentAction Action, IntentTarget? Target)[] steps)
    {
        var intents = steps.Select(s => Intents.Command(s.Action, 0.45, s.Target)).ToList();
        var first = intents[0];
        return [.. intents.Select((intent, i) =>
        {
            var args = new JsonObject
            {
                ["source"] = "slm", ["model"] = "fake-qwen3", ["slm_mode"] = "planner", ["slm_latency_ms"] = 120,
                ["plan_id"] = first.IntentId, ["plan_step"] = i + 1, ["plan_steps"] = intents.Count,
                [SafetyGate.AskFirstArg] = true,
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
        Assert.Equal(GateReasons.Confidence, results[0].Say!.Args["reason"]!.GetValue<string>());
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
    public async Task A_plan_heard_at_070_scrolls_at_once_and_asks_before_its_click()
    {
        // 28 Dec 2026: only the step that matters is a question.
        var scroll = new FakeHandler();
        var invoke = new FakeHandler();
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Scroll, scroll), (IntentAction.Invoke, invoke)), time: new ManualTime());
        var plan = Plan((IntentAction.Scroll, null), (IntentAction.Invoke, new IntentTarget("c2", "Attach File", "Button", "Outlook")))
            .Select(i => i with { Confidence = 0.7 }).ToList();
        foreach (var step in plan) step.Args.Remove(SafetyGate.AskFirstArg);

        var results = await RunAll(t, plan);

        Assert.Equal([ActionStatus.Done, ActionStatus.NeedsConfirm], results.Select(r => r.Status));
        Assert.Single(scroll.Calls);
        Assert.Empty(invoke.Calls);
        await t.Executor.Confirm()!.WaitAsync(Wait);
        Assert.Single(invoke.Calls);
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
    public async Task An_unclear_answer_gives_the_question_its_whole_time_again()
    {
        var time = new ManualTime();
        var scroll = new FakeHandler();
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Scroll, scroll)), time: time);
        var plan = Plan((IntentAction.Scroll, null), (IntentAction.Scroll, null));
        await RunAll(t, plan);
        time.Advance(TimeSpan.FromSeconds(8));

        Assert.True(t.Executor.AskAgain()); // 17 Dec 2026 live run: a yes 8 s in, too unclear to take
        time.Advance(TimeSpan.FromSeconds(8));

        Assert.Same(plan[0], t.Executor.Pending); // 16 s after the question, it still waits
        time.Advance(TimeSpan.FromSeconds(2.1));
        Assert.Null(t.Executor.Pending);
        Assert.False(t.Executor.AskAgain());
        Assert.Empty(scroll.Calls);
    }

    [Fact]
    public async Task A_newer_question_drops_the_whole_plan()
    {
        var scroll = new FakeHandler();
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Scroll, scroll), (IntentAction.CloseWindow, new FakeHandler())), time: new ManualTime());
        var plan = Plan((IntentAction.Scroll, null), (IntentAction.Scroll, null));
        await RunAll(t, plan);

        // A clear new command that asks (close always does); unsure words would leave the plan's question.
        var newer = Intents.Command(IntentAction.CloseWindow, 0.95, null);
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
    public async Task A_repaired_first_step_of_a_plan_said_yes_to_is_not_asked_again()
    {
        // 17 Dec 2026 live run: open_app failed after the yes, its repair came as step 1 again and asked a second time.
        var scroll = new FakeHandler();
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Scroll, scroll)), time: new ManualTime());
        var plan = Plan((IntentAction.Scroll, null), (IntentAction.Scroll, null));
        await t.Executor.Run(plan[0]);
        await t.Executor.Confirm()!.WaitAsync(Wait);
        var repair = Intents.Command(IntentAction.Scroll, 0.71) with { UtteranceId = plan[0].UtteranceId, Args = (JsonObject)plan[0].Args.DeepClone() };

        var result = await t.Executor.Run(repair).WaitAsync(Wait);

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.Null(t.Executor.Pending);
        Assert.Equal(2, scroll.Calls.Count);
    }

    [Fact]
    public void The_plans_yes_covers_every_later_step_but_not_words_heard_too_badly()
    {
        var gate = new SafetyGate(new SafetyOptions { RiskWords = ["send"] });
        JsonObject Slm() => new() { ["source"] = "slm" };

        Assert.Equal(GateDecision.Run, gate.JudgeApprovedStep(Intents.Command(IntentAction.Scroll, 0.71, args: Slm())).Decision);
        Assert.Equal(GateDecision.Run, gate.JudgeApprovedStep(Intents.Command(IntentAction.Invoke, 0.99, Intents.Send, Slm())).Decision);
        Assert.Equal(GateDecision.Drop, gate.JudgeApprovedStep(Intents.Command(IntentAction.Scroll, 0.3, args: Slm())).Decision);
    }

    // ---- deletes (22 Dec 2026) ---------------------------------------------------------------------------------

    private static List<Intent> TwoDeletes(bool added = false)
    {
        var file = new IntentTarget("c1", "old.txt", "ListItem", "File Explorer");
        var plan = Plan((IntentAction.Invoke, file), (IntentAction.PressKeys, null), (IntentAction.Invoke, file with { Name = "plan.txt" }), (IntentAction.PressKeys, null));
        foreach (var i in plan.Where(i => i.Action == IntentAction.PressKeys)) i.Args["keys"] = new JsonArray("delete");
        foreach (var i in plan) i.Args.Remove(SafetyGate.AskFirstArg); // heard well: only the risk asks
        if (added) plan[3].Args[SafetyGate.AddedStepArg] = true;
        return [.. plan.Select(i => i with { Confidence = 0.95 })];
    }

    [Fact]
    public async Task Several_deletes_are_asked_about_once_at_the_first_Delete_key_and_the_file_is_only_selected_before()
    {
        var (invoke, keys) = (new FakeHandler(), new FakeHandler());
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Invoke, invoke), (IntentAction.PressKeys, keys)), time: new ManualTime());
        var plan = TwoDeletes();
        Assert.Equal(ActionStatus.Done, (await t.Executor.Run(plan[0]).WaitAsync(Wait)).Status);
        var asked = await t.Executor.Run(plan[1]).WaitAsync(Wait);
        Assert.Equal(ActionStatus.NeedsConfirm, asked.Status);
        Assert.Equal(GateReasons.RiskyKeys, asked.Say!.Args["reason"]!.GetValue<string>());
        Assert.Empty(keys.Calls);
        await t.Executor.Confirm()!.WaitAsync(Wait);
        foreach (var later in plan.Skip(2)) Assert.Equal(ActionStatus.Done, (await t.Executor.Run(later).WaitAsync(Wait)).Status); // the one yes covers them
        Assert.Equal(2, keys.Calls.Count);
    }

    [Fact]
    public async Task A_delete_added_after_the_yes_is_asked_about_again()
    {
        var keys = new FakeHandler();
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Invoke, new FakeHandler()), (IntentAction.PressKeys, keys)), time: new ManualTime());
        var plan = TwoDeletes(added: true);
        await t.Executor.Run(plan[0]).WaitAsync(Wait);
        await t.Executor.Run(plan[1]).WaitAsync(Wait);
        await t.Executor.Confirm()!.WaitAsync(Wait);
        await t.Executor.Run(plan[2]).WaitAsync(Wait);
        Assert.Equal(ActionStatus.NeedsConfirm, (await t.Executor.Run(plan[3]).WaitAsync(Wait)).Status);
        Assert.Single(keys.Calls);
    }
}
