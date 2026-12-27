using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// Block 8, the intent bus, on a fake Block 9: one door, in publish order, one intent_id counter
/// for every source, duplicates dropped, yes and no in line, observers that cannot break it, and
/// Part 2's ids drawn from it.
/// </summary>
public class IntentBusTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    private static Intent Make(int id, IntentAction action = IntentAction.NewLine, IntentSource source = IntentSource.Speech) => new()
    {
        TMs = 1000,
        IntentId = id,
        UtteranceId = 1,
        SnapshotId = 900,
        Source = source,
        Kind = IntentKind.Command,
        Action = action,
        Target = null,
        Args = [],
        Confidence = 0.95,
        TStartMs = 500,
        TEndMs = 900,
    };

    /// <summary>Blocks 9 and 10 as a list of calls; results at once unless <see cref="OnRun"/> says otherwise.</summary>
    private sealed class FakeRunner : IIntentRunner
    {
        public event Action<ActionResult>? ResultReady;

        public List<string> Calls { get; } = [];

        public Intent? Pending { get; set; }

        public Func<Intent, Task<ActionResult>>? OnRun { get; set; }

        public Task<ActionResult> Run(Intent intent)
        {
            Record($"run {intent.IntentId}");
            return OnRun?.Invoke(intent) ?? Task.FromResult(Result(intent, ActionStatus.Done));
        }

        public Task<ActionResult>? Confirm()
        {
            Record("confirm");
            return Take() is { } pending ? Task.FromResult(Result(pending, ActionStatus.Done)) : null;
        }

        public ActionResult? Reject()
        {
            Record("reject");
            return Take() is { } pending ? Result(pending, ActionStatus.Dropped) : null;
        }

        public ActionResult Result(Intent intent, ActionStatus status)
        {
            var result = new ActionResult
            {
                TMs = 2000, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = intent.SnapshotId,
                Action = intent.Action, Target = null, Status = status, Verified = null, Method = ExecMethod.Keyboard,
                StateBefore = null, StateAfter = null, Error = null, Sensitive = false, Say = null, Undo = null, ExecMs = 1, VerifyMs = 0,
            };
            ResultReady?.Invoke(result);
            return result;
        }

        private Intent? Take()
        {
            var pending = Pending;
            Pending = null;
            return pending;
        }

        private void Record(string call)
        {
            lock (Calls) Calls.Add(call);
        }
    }

    private static (FakeRunner Runner, IntentBus Bus) Bus()
    {
        var runner = new FakeRunner();
        return (runner, new IntentBus(runner, new ScriptedClock(3000)));
    }

    // ---- One door, in order ----------------------------------------------------------------------

    [Fact]
    public async Task Intents_reach_Block_9_in_the_order_they_were_published()
    {
        var (runner, bus) = Bus();
        using var _ = bus;
        var ids = Enumerable.Range(1, 100).ToList();

        var results = await Task.WhenAll(ids.Select(id => bus.Publish(Make(id)))).WaitAsync(Wait);

        Assert.Equal(ids.Select(id => $"run {id}"), runner.Calls);
        Assert.Equal(ids, results.Select(r => r.IntentId));
    }

    [Fact]
    public async Task Sources_on_many_threads_get_unique_ids_that_Block_9_sees_in_order()
    {
        var (runner, bus) = Bus();
        using var _ = bus;

        var publishes = Enumerable.Range(0, 4).Select(source => Task.Run(() =>
            Enumerable.Range(0, 50).Select(_ => bus.Publish(Make(0, source: (IntentSource)source))).ToList()));
        var results = await Task.WhenAll((await Task.WhenAll(publishes)).SelectMany(t => t)).WaitAsync(Wait);

        Assert.Equal(Enumerable.Range(1, 200), results.Select(r => r.IntentId).Order());
        Assert.Equal(Enumerable.Range(1, 200).Select(id => $"run {id}"), runner.Calls);
    }

    [Fact]
    public async Task Publishing_never_waits_for_the_action_so_stop_is_not_held_behind_it()
    {
        var (runner, bus) = Bus();
        using var _ = bus;
        var longAction = new TaskCompletionSource<ActionResult>();
        runner.OnRun = intent => intent.Action == IntentAction.Stop ? Task.FromResult(runner.Result(intent, ActionStatus.Done)) : longAction.Task;

        var running = bus.Publish(Make(1, IntentAction.TypeText));
        var stop = await bus.Publish(Make(2, IntentAction.Stop)).WaitAsync(Wait);

        Assert.Equal(ActionStatus.Done, stop.Status);
        Assert.False(running.IsCompleted); // Block 10's queue, not Block 8, decides when it ends
        longAction.SetResult(runner.Result(Make(1, IntentAction.TypeText), ActionStatus.Cancelled));
        Assert.Equal(ActionStatus.Cancelled, (await running.WaitAsync(Wait)).Status);
    }

    // ---- intent_id ----------------------------------------------------------------------------

    [Fact]
    public async Task An_intent_with_no_id_gets_the_next_one_from_the_shared_counter()
    {
        var (_, bus) = Bus();
        using var __ = bus;

        Assert.Equal(1, bus.NextId());
        var stamped = await bus.Publish(Make(0, source: IntentSource.Key)).WaitAsync(Wait);
        Assert.Equal(2, stamped.IntentId);
        Assert.Equal(3, bus.NextId());
    }

    [Fact]
    public async Task The_counter_moves_past_an_id_counted_elsewhere()
    {
        var (_, bus) = Bus();
        using var __ = bus;

        await bus.Publish(Make(50)).WaitAsync(Wait);
        var next = await bus.Publish(Make(0)).WaitAsync(Wait);

        Assert.Equal(51, next.IntentId);
        Assert.Equal(52, bus.NextId());
    }

    [Fact]
    public async Task A_duplicate_id_never_reaches_Block_9()
    {
        var (runner, bus) = Bus();
        using var _ = bus;
        await bus.Publish(Make(7)).WaitAsync(Wait);

        var again = await bus.Publish(Make(7, IntentAction.Undo)).WaitAsync(Wait);

        Assert.Equal(["run 7"], runner.Calls);
        Assert.Equal(ActionStatus.Dropped, again.Status);
        Assert.Equal(ActionErrors.DuplicateIntentId, again.Error);
        Assert.Equal(ExecMethod.None, again.Method);
        Assert.Equal(IntentAction.Undo, again.Action);
        Assert.Null(again.Say);
        ContractSchema.AssertValid(again);
    }

    // ---- Yes and no ---------------------------------------------------------------------------

    [Fact]
    public async Task Yes_and_no_keep_their_place_in_line()
    {
        var (runner, bus) = Bus();
        using var _ = bus;
        runner.Pending = Make(1);

        var before = bus.Publish(Make(2));
        var yes = bus.Confirm();
        var after = bus.Publish(Make(3));
        await Task.WhenAll(before, after).WaitAsync(Wait);

        Assert.Equal(1, (await yes.WaitAsync(Wait))!.IntentId);
        Assert.Equal(["run 2", "confirm", "run 3"], runner.Calls);
    }

    [Fact]
    public async Task No_drops_the_pending_intent_and_nothing_waiting_is_null()
    {
        var (runner, bus) = Bus();
        using var _ = bus;
        runner.Pending = Make(4);
        Assert.Same(runner.Pending, bus.Pending);

        var no = await bus.Reject().WaitAsync(Wait);

        Assert.Equal(ActionStatus.Dropped, no!.Status);
        Assert.Null(bus.Pending);
        Assert.Null(await bus.Reject().WaitAsync(Wait));
        Assert.Null(await bus.Confirm().WaitAsync(Wait));
    }

    // ---- Observers ----------------------------------------------------------------------------

    [Fact]
    public async Task Observers_see_each_intent_then_its_result()
    {
        var (_, bus) = Bus();
        using var _ = bus;
        var seen = new List<string>();
        bus.IntentPublished += intent => { lock (seen) seen.Add($"intent {intent.IntentId}"); };
        bus.ResultPublished += result => { lock (seen) seen.Add($"result {result.IntentId} {ContractEnum.ToWire(result.Status)}"); };

        await bus.Publish(Make(1)).WaitAsync(Wait);
        await bus.Publish(Make(0)).WaitAsync(Wait);
        await bus.Publish(Make(1)).WaitAsync(Wait);

        Assert.Equal(["intent 1", "result 1 done", "intent 2", "result 2 done", "intent 1", "result 1 dropped"], seen);
    }

    [Fact]
    public async Task An_observer_that_throws_breaks_nothing()
    {
        var (runner, bus) = Bus();
        using var _ = bus;
        var results = 0;
        bus.IntentPublished += _ => throw new InvalidOperationException("broken trace");
        bus.ResultPublished += _ => throw new InvalidOperationException("broken bar");
        bus.ResultPublished += _ => Interlocked.Increment(ref results);

        var result = await bus.Publish(Make(1)).WaitAsync(Wait);

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.Equal(["run 1"], runner.Calls);
        Assert.Equal(1, results);
    }

    // ---- Shutting down -------------------------------------------------------------------------

    [Fact]
    public async Task Dispose_still_hands_over_what_is_in_line_then_takes_nothing_more()
    {
        var (runner, bus) = Bus();
        var inLine = Enumerable.Range(1, 50).Select(id => bus.Publish(Make(id))).ToList();

        bus.Dispose();
        var late = await bus.Publish(Make(0)).WaitAsync(Wait);

        // The results first: Dispose waits a second at most, and on a busy PC the bus may only begin after it.
        Assert.All(await Task.WhenAll(inLine).WaitAsync(Wait), r => Assert.Equal(ActionStatus.Done, r.Status));
        Assert.Equal(50, runner.Calls.Count);
        Assert.Equal(ActionStatus.Cancelled, late.Status);
        Assert.Equal(51, late.IntentId);
        ContractSchema.AssertValid(late);
        Assert.Null(await bus.Confirm().WaitAsync(Wait));
    }

    // ---- Part 2 draws its ids from Block 8 ----------------------------------------------------

    [Fact]
    public async Task Part_2_and_other_sources_share_one_counter()
    {
        var (runner, bus) = Bus();
        using var _ = bus;
        var run = new Run(intentIds: new Sequence(bus.NextId));

        var key = await bus.Publish(Make(0, IntentAction.Stop, IntentSource.Key)).WaitAsync(Wait); // a key press first
        var typed = run.Say("hello there | 0.95").Intent!;
        var scratch = Assert.Single(run.SayAll("scratch that | 0.95")).Intent!;
        await bus.Publish(typed).WaitAsync(Wait);
        await bus.Publish(scratch).WaitAsync(Wait);

        Assert.Equal(1, key.IntentId);
        Assert.Equal(2, typed.IntentId);
        Assert.Equal(3, scratch.IntentId);
        Assert.Equal(typed.IntentId, scratch.Args["intent_id"]!.GetValue<int>()); // the delete names the bus's id
        Assert.Equal(["run 1", "run 2", "run 3"], runner.Calls);
    }

    [Fact]
    public void A_sequence_without_a_source_still_counts_on_its_own()
    {
        var own = new Sequence(5);
        var shared = new Sequence(() => 42);

        Assert.Equal([5, 6], new[] { own.Next(), own.Next() });
        Assert.Equal(42, shared.Next());
    }
}
