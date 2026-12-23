using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Act.Safety;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>
/// 17 Dec 2026 (field logs 15-17 Dec): a command heard in the ask band was asked about, the person
/// said it again (as people do when nothing seems to happen), the repeat asked again and replaced the
/// first question, and the second question lapsed too: nothing ran. The same request heard twice in
/// a row now counts as the yes, when the question was only about unsure words. A risky one (close,
/// Send, Alt+F4) still needs a yes.
/// </summary>
public class RepeatConfirmsTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    private static Intent Scroll(string direction, double confidence = 0.71) =>
        Intents.Command(IntentAction.Scroll, confidence, args: new JsonObject { ["direction"] = direction });

    [Fact]
    public async Task The_same_unsure_command_said_twice_runs_once_and_the_first_question_goes()
    {
        var scroll = new FakeHandler();
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Scroll, scroll)), time: new ManualTime());
        var first = Scroll("down");
        var asked = await t.Executor.Run(first).WaitAsync(Wait);
        Assert.Equal(ActionStatus.NeedsConfirm, asked.Status);

        var again = Scroll("down");
        var ran = await t.Executor.Run(again).WaitAsync(Wait);

        Assert.Equal(ActionStatus.Done, ran.Status);
        Assert.Same(again, Assert.Single(scroll.Calls));
        Assert.Null(t.Executor.Pending);
        var dropped = t.Results.Last(r => r.IntentId == first.IntentId);
        Assert.Equal(ActionStatus.Dropped, dropped.Status);
        ContractSchema.AssertValid(ran);
        ContractSchema.AssertValid(dropped);
    }

    [Fact]
    public async Task A_different_command_still_replaces_the_question()
    {
        var scroll = new FakeHandler();
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Scroll, scroll)), time: new ManualTime());
        await t.Executor.Run(Scroll("down")).WaitAsync(Wait);

        var other = Scroll("up");
        var asked = await t.Executor.Run(other).WaitAsync(Wait);

        Assert.Equal(ActionStatus.NeedsConfirm, asked.Status);
        Assert.Same(other, t.Executor.Pending);
        Assert.Empty(scroll.Calls);
    }

    [Fact]
    public async Task A_risky_command_said_twice_still_waits_for_a_yes()
    {
        var close = new FakeHandler();
        using var t = new TestExecutor(TestExecutor.With((IntentAction.CloseWindow, close)), time: new ManualTime());
        var window = new IntentTarget("c0", "Untitled - Notepad", "Window", "Notepad");
        var first = Intents.Command(IntentAction.CloseWindow, 0.9, window);
        var asked = await t.Executor.Run(first).WaitAsync(Wait);
        Assert.Equal(GateReasons.CloseWindow, asked.Say!.Args["reason"]!.GetValue<string>());

        var again = Intents.Command(IntentAction.CloseWindow, 0.9, window);
        var stillAsked = await t.Executor.Run(again).WaitAsync(Wait);

        Assert.Equal(ActionStatus.NeedsConfirm, stillAsked.Status);
        Assert.Same(again, t.Executor.Pending);
        Assert.Empty(close.Calls);
    }

    [Fact]
    public async Task A_plan_said_twice_runs_with_its_later_steps()
    {
        var scroll = new FakeHandler();
        var invoke = new FakeHandler();
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Scroll, scroll), (IntentAction.Invoke, invoke)), time: new ManualTime());
        var attach = new IntentTarget("c2", "Attach File", "Button", "Outlook");
        List<Intent> Plan()
        {
            var steps = new[] { Intents.Command(IntentAction.Scroll, 0.71), Intents.Command(IntentAction.Invoke, 0.71, attach) };
            return [.. steps.Select((s, i) => s with
            {
                UtteranceId = steps[0].UtteranceId,
                Args = new JsonObject
                {
                    ["source"] = "slm", ["slm_mode"] = "planner", ["direction"] = i == 0 ? "down" : null,
                    ["plan_id"] = steps[0].IntentId, ["plan_step"] = i + 1, ["plan_steps"] = 2, ["plan_readback"] = "Scroll down, then click Attach File",
                },
            })];
        }
        var first = Plan();
        Assert.Equal(ActionStatus.NeedsConfirm, (await t.Executor.Run(first[0]).WaitAsync(Wait)).Status);

        var second = Plan();
        var ran = await t.Executor.Run(second[0]).WaitAsync(Wait);
        var later = await t.Executor.Run(second[1]).WaitAsync(Wait);

        Assert.Equal(ActionStatus.Done, ran.Status);
        Assert.Equal(ActionStatus.Done, later.Status);
        Assert.Same(second[0], Assert.Single(scroll.Calls));
        Assert.Same(second[1], Assert.Single(invoke.Calls));
    }

    [Fact]
    public void Same_request_compares_action_target_and_what_the_command_does()
    {
        var a = Intents.Command(IntentAction.OpenApp, 0.7, args: new JsonObject { ["app"] = "notepad", ["heard"] = "open notepad" });
        var b = Intents.Command(IntentAction.OpenApp, 0.75, args: new JsonObject { ["app"] = "Notepad", ["heard"] = "open notepad please" });
        var c = Intents.Command(IntentAction.OpenApp, 0.75, args: new JsonObject { ["app"] = "word" });
        Assert.True(Executor.SameRequest(a, b));
        Assert.False(Executor.SameRequest(a, c));
        Assert.False(Executor.SameRequest(a, Intents.Command(IntentAction.SwitchApp, 0.7, args: new JsonObject { ["app"] = "notepad" })));
        Assert.False(Executor.SameRequest(Intents.Dictation("hi"), Intents.Dictation("hi")));
    }
}
