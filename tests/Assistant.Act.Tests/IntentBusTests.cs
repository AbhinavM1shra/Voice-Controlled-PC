using Assistant.Act.Execution;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>
/// Block 8 in front of the real Blocks 9 and 10: Block 10's queue stays the only work queue, so
/// "stop" through the bus still cancels the running and queued actions at once; Block 9's
/// question is answered through the bus; observers get every action.result.
/// </summary>
public class IntentBusTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    [Fact]
    public void The_executor_is_what_Block_8_hands_intents_to()
    {
        Assert.True(typeof(IIntentRunner).IsAssignableFrom(typeof(Executor)));
    }

    [Fact]
    public async Task Stop_through_Block_8_cancels_the_running_action_and_the_queue()
    {
        var started = new TaskCompletionSource();
        var handler = new FakeHandler(async (_, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return ActOutcome.Done(ExecMethod.UiAutomation, null);
        });
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Invoke, handler)), time: new ManualTime());
        using var bus = new IntentBus(t.Executor, new SystemClock());
        var running = bus.Publish(Intents.Command(IntentAction.Invoke, target: Intents.Send));
        await started.Task.WaitAsync(Wait);
        var queued = bus.Publish(Intents.Command(IntentAction.Invoke, target: Intents.Send));

        var stop = await bus.Publish(Intents.Command(IntentAction.Stop)).WaitAsync(Wait);

        Assert.Equal(SayKeys.Stopped, stop.Say!.Key);
        Assert.Equal(2, stop.Say.Args["cancelled"]!.GetValue<int>());
        foreach (var cancelled in await Task.WhenAll(running, queued).WaitAsync(Wait))
        {
            Assert.Equal(ActionStatus.Cancelled, cancelled.Status);
        }
        Assert.Single(handler.Calls);
    }

    [Fact]
    public async Task Block_9s_question_is_answered_through_Block_8()
    {
        var handler = new FakeHandler();
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Invoke, handler)), time: new ManualTime());
        using var bus = new IntentBus(t.Executor, new SystemClock());
        var asked = Intents.Command(IntentAction.Invoke, 0.7, Intents.Send);

        var question = await bus.Publish(asked).WaitAsync(Wait);
        Assert.Equal(ActionStatus.NeedsConfirm, question.Status);
        Assert.Same(asked, bus.Pending);

        var done = await bus.Confirm().WaitAsync(Wait);

        Assert.Equal(ActionStatus.Done, done!.Status);
        Assert.Equal(asked.IntentId, done.IntentId);
        Assert.Single(handler.Calls);
        Assert.Null(bus.Pending);
    }

    [Fact]
    public async Task Observers_get_every_result_and_each_matches_the_contract()
    {
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Invoke, new FakeHandler())), time: new ManualTime());
        using var bus = new IntentBus(t.Executor, new SystemClock());
        var intents = new List<int>();
        var results = new List<ActionResult>();
        bus.IntentPublished += intent => { lock (intents) intents.Add(intent.IntentId); };
        bus.ResultPublished += result => { lock (results) results.Add(result); };
        var run = Intents.Command(IntentAction.Invoke, target: Intents.Send);
        var asked = Intents.Command(IntentAction.Invoke, 0.7, Intents.Send);
        var dropped = Intents.NoneKind();

        await bus.Publish(run).WaitAsync(Wait);
        await bus.Publish(asked).WaitAsync(Wait);
        await bus.Reject().WaitAsync(Wait);
        await bus.Publish(dropped).WaitAsync(Wait);
        await bus.Publish(run).WaitAsync(Wait); // the same intent_id again

        Assert.Equal([run.IntentId, asked.IntentId, dropped.IntentId, run.IntentId], intents);
        Assert.Equal(
            [ActionStatus.Done, ActionStatus.NeedsConfirm, ActionStatus.Dropped, ActionStatus.Dropped, ActionStatus.Dropped],
            results.Select(r => r.Status));
        Assert.Equal(ActionErrors.DuplicateIntentId, results[^1].Error);
        Assert.All(results, r => ContractSchema.AssertValid(r));
        Assert.Equal(4, t.LogLines.Count); // Block 10 logs its own four; the duplicate never reached it
    }
}
