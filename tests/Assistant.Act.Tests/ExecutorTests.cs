using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Act.Safety;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

public class ExecutorTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Kind_none_is_dropped_silently_without_running()
    {
        var handler = new FakeHandler();
        using var t = new TestExecutor(TestExecutor.With((IntentAction.None, handler)));

        var result = await t.Executor.Run(Intents.NoneKind());

        Assert.Equal(ActionStatus.Dropped, result.Status);
        Assert.Null(result.Say);
        Assert.Equal(ExecMethod.None, result.Method);
        Assert.Empty(handler.Calls);
    }

    [Fact]
    public async Task Low_confidence_command_is_dropped()
    {
        var handler = new FakeHandler();
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Invoke, handler)));

        var result = await t.Executor.Run(Intents.Command(IntentAction.Invoke, 0.59, Intents.Send));

        Assert.Equal(ActionStatus.Dropped, result.Status);
        Assert.Empty(handler.Calls);
    }

    [Fact]
    public async Task Confident_command_runs_its_handler()
    {
        var handler = new FakeHandler();
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Invoke, handler)));
        var intent = Intents.Command(IntentAction.Invoke, 0.93, Intents.Send);

        var result = await t.Executor.Run(intent).WaitAsync(Wait);

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.Same(intent, Assert.Single(handler.Calls));
        Assert.Equal(intent.IntentId, result.IntentId);
        Assert.Equal(intent.UtteranceId, result.UtteranceId);
        Assert.Equal(intent.SnapshotId, result.SnapshotId);
        Assert.Equal(intent.Target, result.Target);
    }

    [Fact]
    public async Task Dictation_runs_at_low_confidence()
    {
        var handler = new FakeHandler();
        using var t = new TestExecutor(TestExecutor.With((IntentAction.TypeText, handler)));

        var result = await t.Executor.Run(Intents.Dictation("hello", 0.3)).WaitAsync(Wait);

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.Single(handler.Calls);
    }

    [Theory]
    [InlineData("Bold", 0.7, "confidence")]
    [InlineData("Send", 0.7, "risky_control")]
    [InlineData("Send", 0.98, "risky_control")]
    public async Task The_question_says_why_block_9_asks(string name, double confidence, string reason)
    {
        var handler = new FakeHandler();
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Invoke, handler)),
            safety: new SafetyOptions { RiskWords = ["send"] }, time: new ManualTime());

        var asked = await t.Executor.Run(Intents.Nearest(IntentAction.Invoke, confidence, new IntentTarget("c1", name, "Button", "Outlook")));

        Assert.Equal(ActionStatus.NeedsConfirm, asked.Status);
        Assert.Equal(reason, asked.Say!.Args["reason"]!.GetValue<string>());
        Assert.Empty(handler.Calls);
        ContractSchema.AssertValid(asked);
    }

    [Fact]
    public async Task Ask_then_confirm_runs_the_intent()
    {
        var handler = new FakeHandler();
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Invoke, handler)), time: new ManualTime());
        var intent = Intents.Nearest(IntentAction.Invoke, 0.7, Intents.Send);

        var asked = await t.Executor.Run(intent);

        Assert.Equal(ActionStatus.NeedsConfirm, asked.Status);
        Assert.Equal(SayKeys.ConfirmAsk, asked.Say!.Key);
        Assert.Equal("invoke", asked.Say.Args["action"]!.GetValue<string>());
        Assert.Equal("Send", asked.Say.Args["name"]!.GetValue<string>());
        Assert.Null(asked.Verified);
        Assert.Empty(handler.Calls);
        Assert.Same(intent, t.Executor.Pending);

        var confirmed = await t.Executor.Confirm()!.WaitAsync(Wait);

        Assert.Equal(ActionStatus.Done, confirmed.Status);
        Assert.Same(intent, Assert.Single(handler.Calls));
        Assert.Null(t.Executor.Pending);
        Assert.Null(t.Executor.Confirm());
    }

    [Fact]
    public async Task Ask_then_expiry_drops_it()
    {
        var time = new ManualTime();
        var handler = new FakeHandler();
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Invoke, handler)), time: time);
        var intent = Intents.Nearest(IntentAction.Invoke, 0.7, Intents.Send);

        await t.Executor.Run(intent);
        time.Advance(TimeSpan.FromSeconds(9.9));
        Assert.Same(intent, t.Executor.Pending);

        time.Advance(TimeSpan.FromSeconds(0.2));

        Assert.Null(t.Executor.Pending);
        Assert.Null(t.Executor.Confirm());
        var expired = t.Results.Last();
        Assert.Equal(intent.IntentId, expired.IntentId);
        Assert.Equal(ActionStatus.Dropped, expired.Status);
        Assert.Null(expired.Say);
        Assert.Empty(handler.Calls);
    }

    [Fact]
    public async Task A_question_waits_while_its_answer_is_being_said()
    {
        // 28 Dec 2026: a "yes" begun in the ninth second came after its question was dropped.
        var time = new ManualTime();
        var speaking = true;
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Invoke, new FakeHandler())), options: new ExecutorOptions { Answering = () => speaking }, time: time);
        var intent = Intents.Nearest(IntentAction.Invoke, 0.7, Intents.Send);

        await t.Executor.Run(intent);
        time.Advance(TimeSpan.FromSeconds(10.1));
        Assert.Same(intent, t.Executor.Pending);
        time.Advance(TimeSpan.FromSeconds(1.5));
        Assert.Same(intent, t.Executor.Pending);

        Assert.Equal(ActionStatus.Done, (await t.Executor.Confirm()!.WaitAsync(Wait)).Status);
    }

    [Theory]
    [InlineData(false, 11.5)] // somebody spoke, and it was no answer
    [InlineData(true, 21)]    // somebody goes on and on
    public async Task It_does_not_wait_for_ever(bool goesOn, double goneAfterS)
    {
        var time = new ManualTime();
        var speaking = true;
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Invoke, new FakeHandler())), options: new ExecutorOptions { Answering = () => speaking }, time: time);

        await t.Executor.Run(Intents.Nearest(IntentAction.Invoke, 0.7, Intents.Send));
        time.Advance(TimeSpan.FromSeconds(10.1));
        speaking = goesOn;
        for (var s = 10.1; s < goneAfterS - 1.5; s += 0.5) time.Advance(TimeSpan.FromSeconds(0.5));
        if (goesOn) Assert.NotNull(t.Executor.Pending);
        for (var i = 0; i < 4; i++) time.Advance(TimeSpan.FromSeconds(0.5));

        Assert.Null(t.Executor.Pending);
        Assert.Equal(ActionStatus.Dropped, t.Results.Last().Status);
    }

    [Fact]
    public async Task Reject_drops_the_pending_intent()
    {
        var handler = new FakeHandler();
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Invoke, handler)), time: new ManualTime());
        await t.Executor.Run(Intents.Nearest(IntentAction.Invoke, 0.7, Intents.Send));

        var rejected = t.Executor.Reject();

        Assert.Equal(ActionStatus.Dropped, rejected!.Status);
        Assert.Equal(SayKeys.ConfirmRejected, rejected.Say!.Key);
        Assert.Null(t.Executor.Pending);
        Assert.Null(t.Executor.Reject());
        Assert.Empty(handler.Calls);
    }

    [Fact]
    public async Task Unsure_new_words_do_not_replace_the_pending_question()
    {
        // 14 Dec 2026 live run: one word from the room, 2 s after a question, took its place.
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Invoke, new FakeHandler())), time: new ManualTime());
        var first = Intents.Nearest(IntentAction.Invoke, 0.7, Intents.Send);
        var second = Intents.Nearest(IntentAction.Invoke, 0.65, Intents.Send);

        await t.Executor.Run(first);
        var unsure = await t.Executor.Run(second);

        Assert.Same(first, t.Executor.Pending);
        Assert.Equal(ActionStatus.Dropped, unsure.Status);
    }

    [Fact]
    public async Task A_near_match_guess_does_not_replace_the_pending_question()
    {
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Invoke, new FakeHandler())), time: new ManualTime());
        var first = Intents.Nearest(IntentAction.Invoke, 0.7, Intents.Send);
        var guess = Intents.Command(IntentAction.Invoke, 0.95, Intents.Send);
        guess.Args[SafetyGate.NearHeardArg] = "click sand";

        await t.Executor.Run(first);
        await t.Executor.Run(guess);

        Assert.Same(first, t.Executor.Pending);
    }

    [Fact]
    public async Task A_clear_new_question_replaces_the_pending_one()
    {
        using var t = new TestExecutor(TestExecutor.With((IntentAction.CloseWindow, new FakeHandler())), time: new ManualTime());
        var first = Intents.Command(IntentAction.CloseWindow, 0.7, null);
        var second = Intents.Command(IntentAction.CloseWindow, 0.95, null); // close always asks

        await t.Executor.Run(first);
        await t.Executor.Run(second);

        Assert.Same(second, t.Executor.Pending);
        Assert.Contains(t.Results, r => r.IntentId == first.IntentId && r.Status == ActionStatus.Dropped);
    }

    [Fact]
    public async Task An_unsure_command_that_would_run_leaves_the_question_waiting()
    {
        var handler = new FakeHandler();
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Invoke, handler)), time: new ManualTime());
        var asked = Intents.Nearest(IntentAction.Invoke, 0.7, Intents.Send);

        await t.Executor.Run(asked);
        var safe = Intents.Command(IntentAction.Invoke, 0.95, Intents.Send);
        safe.Args[SafetyGate.NearHeardArg] = "click sand";
        await t.Executor.Run(safe);

        Assert.Same(asked, t.Executor.Pending);
    }

    [Fact]
    public async Task A_new_command_that_runs_drops_an_older_question()
    {
        // 14 Dec 2026 live run: the yes to an older "open calculator?" landed between a plan's steps.
        var handler = new FakeHandler();
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Invoke, handler)), time: new ManualTime());
        var asked = Intents.Nearest(IntentAction.Invoke, 0.7, Intents.Send);
        var next = Intents.Command(IntentAction.Invoke, 0.95, Intents.Send);

        await t.Executor.Run(asked);
        await t.Executor.Run(next).WaitAsync(Wait);

        Assert.Null(t.Executor.Pending);
        Assert.Null(t.Executor.Confirm());
        Assert.Contains(t.Results, r => r.IntentId == asked.IntentId && r.Status == ActionStatus.Dropped);
        Assert.Same(next, Assert.Single(handler.Calls));
    }

    [Fact]
    public async Task A_later_part_of_the_same_utterance_keeps_its_question()
    {
        // "close this window and open chrome": the close asks, the open runs, the yes still closes.
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Invoke, new FakeHandler())), time: new ManualTime());
        var asked = Intents.Nearest(IntentAction.Invoke, 0.7, Intents.Send);
        var part = Intents.Command(IntentAction.Invoke, 0.95, Intents.Send) with { UtteranceId = asked.UtteranceId };

        await t.Executor.Run(asked);
        await t.Executor.Run(part).WaitAsync(Wait);

        Assert.Same(asked, t.Executor.Pending);
    }

    [Fact]
    public async Task Intents_run_one_at_a_time_in_arrival_order()
    {
        var running = 0;
        var maxRunning = 0;
        var order = new List<int>();
        var handler = new FakeHandler(async (ctx, ct) =>
        {
            var now = Interlocked.Increment(ref running);
            InterlockedMax(ref maxRunning, now);
            lock (order) order.Add(ctx.Intent.IntentId);
            await Task.Delay(20, ct);
            Interlocked.Decrement(ref running);
            return ActOutcome.Done(ExecMethod.UiAutomation, null);
        });
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Invoke, handler), (IntentAction.Toggle, handler)));
        var intents = new[]
        {
            Intents.Command(IntentAction.Invoke, target: Intents.Send),
            Intents.Command(IntentAction.Toggle, target: Intents.Send),
            Intents.Command(IntentAction.Invoke, target: Intents.Send),
        };

        var results = await Task.WhenAll(intents.Select(t.Executor.Run)).WaitAsync(Wait);

        Assert.Equal(intents.Select(i => i.IntentId), order);
        Assert.Equal(1, maxRunning);
        Assert.All(results, r => Assert.Equal(ActionStatus.Done, r.Status));
    }

    [Fact]
    public async Task Stop_cancels_the_running_action_and_clears_the_queue()
    {
        var started = new TaskCompletionSource();
        var handler = new FakeHandler(async (_, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return ActOutcome.Done(ExecMethod.UiAutomation, null);
        });
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Invoke, handler)), time: new ManualTime());
        var running = t.Executor.Run(Intents.Command(IntentAction.Invoke, target: Intents.Send));
        await started.Task.WaitAsync(Wait);
        var queued1 = t.Executor.Run(Intents.Command(IntentAction.Invoke, target: Intents.Send));
        var queued2 = t.Executor.Run(Intents.Command(IntentAction.Invoke, target: Intents.Send));

        var stop = await t.Executor.Run(Intents.Command(IntentAction.Stop));

        Assert.Equal(ActionStatus.Done, stop.Status);
        Assert.Equal(ExecMethod.Internal, stop.Method);
        Assert.Equal(SayKeys.Stopped, stop.Say!.Key);
        Assert.Equal(3, stop.Say.Args["cancelled"]!.GetValue<int>());
        foreach (var cancelled in await Task.WhenAll(running, queued1, queued2).WaitAsync(Wait))
        {
            Assert.Equal(ActionStatus.Cancelled, cancelled.Status);
        }
        Assert.Single(handler.Calls);

        // The executor still works after a stop.
        var next = await t.Executor.Run(Intents.Command(IntentAction.PauseListening)).WaitAsync(Wait);
        Assert.Equal(ActionStatus.Done, next.Status);
    }

    [Fact]
    public async Task Stop_also_cancels_a_pending_question()
    {
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Invoke, new FakeHandler())), time: new ManualTime());
        var asked = Intents.Nearest(IntentAction.Invoke, 0.7, Intents.Send);
        await t.Executor.Run(asked);

        var stop = await t.Executor.Run(Intents.Command(IntentAction.Stop));

        Assert.Equal(1, stop.Say!.Args["cancelled"]!.GetValue<int>());
        Assert.Null(t.Executor.Pending);
        Assert.Contains(t.Results, r => r.IntentId == asked.IntentId && r.Status == ActionStatus.Cancelled);
    }

    [Fact]
    public async Task An_action_without_a_handler_is_not_supported()
    {
        using var t = new TestExecutor(TestExecutor.With());

        var result = await t.Executor.Run(Intents.Command(IntentAction.ListStart)).WaitAsync(Wait);

        Assert.Equal(ActionStatus.NotSupported, result.Status);
        Assert.Equal(ActionErrors.UnknownAction, result.Error);
        Assert.Equal(SayKeys.NotSupported, result.Say!.Key);
        Assert.Equal("list_start", result.Say.Args["action"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_slow_handler_times_out_and_the_next_intent_still_runs()
    {
        var slow = new FakeHandler(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return ActOutcome.Done(ExecMethod.UiAutomation, null);
        });
        var fast = new FakeHandler();
        using var t = new TestExecutor(
            TestExecutor.With((IntentAction.Invoke, slow), (IntentAction.Toggle, fast)),
            options: new ExecutorOptions { ActionTimeout = TimeSpan.FromMilliseconds(100) });

        var timedOut = await t.Executor.Run(Intents.Command(IntentAction.Invoke, target: Intents.Send)).WaitAsync(Wait);
        var next = await t.Executor.Run(Intents.Command(IntentAction.Toggle, target: Intents.Send)).WaitAsync(Wait);

        Assert.Equal(ActionStatus.Timeout, timedOut.Status);
        Assert.Equal(ActionErrors.AppNotResponding, timedOut.Error);
        Assert.Equal(SayKeys.FailedAppNotResponding, timedOut.Say!.Key);
        Assert.Equal("Outlook", timedOut.Say.Args["app"]!.GetValue<string>());
        Assert.Equal(ActionStatus.Done, next.Status);
    }

    [Fact]
    public void Open_app_gets_the_longer_timeout()
    {
        var options = new ExecutorOptions();
        Assert.Equal(TimeSpan.FromSeconds(3), options.TimeoutFor(IntentAction.Invoke));
        Assert.Equal(TimeSpan.FromSeconds(10), options.TimeoutFor(IntentAction.OpenApp));
        Assert.Equal(TimeSpan.FromSeconds(10), options.ConfirmWindow);
    }

    /// <summary>27 Dec 2026, 16:47:39: "click this" opened set-up, the user went on with the mouse, and the result was "cancelled by stop".</summary>
    [Fact]
    public async Task What_was_done_already_is_not_called_cancelled()
    {
        var (began, acted) = (new TaskCompletionSource(), new TaskCompletionSource());
        var handler = new FakeHandler(async (context, cancel) =>
        {
            began.SetResult();
            await acted.Task;
            context.Acted = ActOutcome.Done(ExecMethod.UiAutomation, Say.Name(SayKeys.InvokeDone, "Set up again"));
            await Task.Delay(Timeout.Infinite, cancel); // it looks what came of it
            return ActOutcome.Done(ExecMethod.UiAutomation, null);
        });
        using var t = new TestExecutor(new Dictionary<IntentAction, IActionHandler> { [IntentAction.Invoke] = handler });
        var click = t.Executor.Run(Intents.Command(IntentAction.Invoke, target: Intents.Send));
        await began.Task;
        Assert.False(t.Executor.HasActed); // until then a stop still helps
        acted.SetResult();
        for (var i = 0; !t.Executor.HasActed && i < 500; i++) await Task.Delay(10);
        Assert.True(t.Executor.HasActed);
        var stop = await t.Executor.Run(Intents.Command(IntentAction.Stop));
        var result = await click.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal((ActionStatus.Done, SayKeys.InvokeDone, 0), (result.Status, result.Say!.Key, stop.Say!.Args["cancelled"]!.GetValue<int>()));
        Assert.Contains("done already", string.Join(' ', t.LogLines));
    }

    [Fact]
    public void Type_text_gets_40_ms_more_per_character()
    {
        var options = new ExecutorOptions();
        Assert.Equal(TimeSpan.FromSeconds(7), options.TimeoutFor(Intents.Dictation(new string('a', 100))));
        Assert.Equal(TimeSpan.FromSeconds(3), options.TimeoutFor(Intents.Command(IntentAction.Invoke, target: Intents.Send)));
    }

    [Fact]
    public async Task A_throwing_handler_fails_and_the_executor_keeps_going()
    {
        var throwing = new FakeHandler((_, _) => throw new InvalidOperationException("boom"));
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Invoke, throwing)));

        var failed = await t.Executor.Run(Intents.Command(IntentAction.Invoke, target: Intents.Send)).WaitAsync(Wait);
        var next = await t.Executor.Run(Intents.Command(IntentAction.PauseListening)).WaitAsync(Wait);

        Assert.Equal(ActionStatus.Failed, failed.Status);
        Assert.Equal(ActionErrors.Exception, failed.Error);
        Assert.Equal(SayKeys.FailedError, failed.Say!.Key);
        Assert.Equal(ActionStatus.Done, next.Status);
        Assert.Contains("boom", t.LogLines[0]);
    }

    [Fact]
    public async Task A_vanished_target_becomes_target_gone()
    {
        var handler = new FakeHandler((_, _) => throw ActException.TargetGone("element not available"));
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Invoke, handler)));

        var result = await t.Executor.Run(Intents.Command(IntentAction.Invoke, target: Intents.Send)).WaitAsync(Wait);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal(ActionErrors.TargetGone, result.Error);
        Assert.Equal(SayKeys.FailedTargetGone, result.Say!.Key);
        Assert.Equal("Send", result.Say.Args["name"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_throwing_listener_does_not_break_the_executor()
    {
        using var t = new TestExecutor(TestExecutor.With());
        t.Executor.ResultReady += _ => throw new InvalidOperationException("Block 11 bug");

        var result = await t.Executor.Run(Intents.Command(IntentAction.PauseListening)).WaitAsync(Wait);

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.Single(t.Results);
    }

    [Fact]
    public async Task Ask_user_says_the_question_and_option_names()
    {
        using var t = new TestExecutor(TestExecutor.With());

        var result = await t.Executor.Run(Intents.Clarify(0.2)).WaitAsync(Wait);

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.Equal(ExecMethod.Internal, result.Method);
        Assert.Equal(SayKeys.ClarifyAsk, result.Say!.Key);
        Assert.Equal("Send, or Sent Items?", result.Say.Args["question"]!.GetValue<string>());
        Assert.Equal(["Send", "Sent Items"], result.Say.Args["options"]!.AsArray().Select(n => n!.GetValue<string>()));
    }

    [Theory]
    [InlineData(IntentAction.PauseListening, """{}""", SayKeys.ListeningPaused)]
    [InlineData(IntentAction.SetMode, """{"mode":"command"}""", SayKeys.ModeChanged)]
    [InlineData(IntentAction.CaptionsToggle, """{"enabled":true}""", SayKeys.CaptionsOn)]
    [InlineData(IntentAction.CaptionsToggle, """{"enabled":false}""", SayKeys.CaptionsOff)]
    [InlineData(IntentAction.ShowChanges, """{}""", null)]
    public async Task Internal_actions_make_no_os_call(IntentAction action, string args, string? sayKey)
    {
        using var t = new TestExecutor(TestExecutor.With());

        var result = await t.Executor.Run(Intents.Command(action, args: JsonNode.Parse(args)!.AsObject())).WaitAsync(Wait);

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.Equal(ExecMethod.Internal, result.Method);
        Assert.Null(result.Verified);
        Assert.Equal(sayKey, result.Say?.Key);
    }

    [Fact]
    public async Task Set_mode_says_only_the_mode()
    {
        using var t = new TestExecutor(TestExecutor.With());
        var args = new JsonObject { ["mode"] = "dictation", ["source"] = "slm", ["model"] = "phi" };

        var result = await t.Executor.Run(Intents.Command(IntentAction.SetMode, args: args)).WaitAsync(Wait);

        Assert.Equal("""{"mode":"dictation"}""", result.Say!.Args.ToJsonString());
    }

    [Fact]
    public async Task Exec_and_verify_times_are_measured_separately()
    {
        var handler = new FakeHandler(async (ctx, ct) =>
        {
            await Task.Delay(60, ct);
            using (ctx.Verifying()) await Task.Delay(40, ct);
            return ActOutcome.Done(ExecMethod.UiAutomation, null, verified: true);
        });
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Invoke, handler)));

        var result = await t.Executor.Run(Intents.Command(IntentAction.Invoke, target: Intents.Send)).WaitAsync(Wait);

        Assert.InRange(result.ExecMs, 45, 2000);
        Assert.InRange(result.VerifyMs, 30, 2000);
    }

    [Fact]
    public async Task Log_has_one_line_per_result_and_never_the_typed_text()
    {
        const string secret = "correct horse battery";
        var typer = new FakeHandler((ctx, _) => Task.FromResult(new ActOutcome
        {
            Status = ActionStatus.Done,
            Method = ExecMethod.Keyboard,
            Sensitive = true,
            TextLength = secret.Length,
            Say = Say.Of(SayKeys.TypedPassword, ("chars", secret.Length)),
        }));
        using var t = new TestExecutor(TestExecutor.With((IntentAction.TypeText, typer)));

        await t.Executor.Run(Intents.Dictation(secret)).WaitAsync(Wait);
        await t.Executor.Run(Intents.NoneKind()).WaitAsync(Wait);

        Assert.Equal(2, t.LogLines.Count);
        var first = JsonNode.Parse(t.LogLines[0])!;
        Assert.Equal(secret.Length, first["text_length"]!.GetValue<int>());
        Assert.True(first["result"]!["sensitive"]!.GetValue<bool>());
        ContractSchema.AssertValid(first["result"]!);
        Assert.DoesNotContain("horse", File.ReadAllText(t.LogPath));
    }

    [Fact]
    public async Task Undo_journal_keeps_the_last_20_undoable_results()
    {
        var handler = new FakeHandler((_, _) => Task.FromResult(ActOutcome.Done(ExecMethod.UiAutomation, null, true) with
        {
            Undo = Undo.Of(IntentAction.Toggle, ("state", "off")),
        }));
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Toggle, handler)));
        var intents = Enumerable.Range(0, 25).Select(_ => Intents.Command(IntentAction.Toggle, target: Intents.Send)).ToList();

        foreach (var intent in intents) await t.Executor.Run(intent).WaitAsync(Wait);
        await t.Executor.Run(Intents.Command(IntentAction.PauseListening)).WaitAsync(Wait); // no undo: not kept

        var journal = t.Executor.UndoJournal;
        Assert.Equal(20, journal.Count);
        Assert.Equal(intents[5].IntentId, journal[0].IntentId);
        Assert.Equal(intents[^1].IntentId, journal[^1].IntentId);
    }

    [Fact]
    public async Task Every_kind_of_result_matches_the_schema()
    {
        var time = new ManualTime();
        var started = new TaskCompletionSource();
        var blocking = new FakeHandler(async (_, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return ActOutcome.Done(ExecMethod.UiAutomation, null);
        });
        var undoable = new FakeHandler((_, _) => Task.FromResult(new ActOutcome
        {
            Status = ActionStatus.Done,
            Method = ExecMethod.UiAutomation,
            Verified = true,
            StateBefore = "off",
            StateAfter = "on",
            Say = Say.Name(SayKeys.ToggleOn, "Bold"),
            Undo = Undo.Of(IntentAction.Toggle, ("state", "off")),
        }));
        var throwing = new FakeHandler((_, _) => throw new InvalidOperationException("boom"));
        using var t = new TestExecutor(
            TestExecutor.With((IntentAction.Toggle, undoable), (IntentAction.Invoke, blocking), (IntentAction.Copy, throwing)),
            time: time);

        await t.Executor.Run(Intents.NoneKind());                                                      // dropped
        await t.Executor.Run(Intents.Nearest(IntentAction.Toggle, 0.7, Intents.Send));                 // needs_confirm
        t.Executor.Reject();                                                                            // dropped
        await t.Executor.Run(Intents.Command(IntentAction.Toggle, target: Intents.Send)).WaitAsync(Wait); // done + undo
        await t.Executor.Run(Intents.Command(IntentAction.Copy)).WaitAsync(Wait);                      // failed
        await t.Executor.Run(Intents.Command(IntentAction.Indent)).WaitAsync(Wait);                    // not_supported
        await t.Executor.Run(Intents.Clarify()).WaitAsync(Wait);                                        // clarify
        var running = t.Executor.Run(Intents.Command(IntentAction.Invoke, target: Intents.Send));
        await started.Task.WaitAsync(Wait);
        await t.Executor.Run(Intents.Command(IntentAction.Stop));                                       // cancelled + stopped
        await running.WaitAsync(Wait);

        var statuses = t.Results.Select(r => r.Status).Distinct().ToList();
        Assert.Contains(ActionStatus.NeedsConfirm, statuses);
        Assert.Contains(ActionStatus.Cancelled, statuses);
        Assert.Contains(ActionStatus.NotSupported, statuses);
        foreach (var result in t.Results) ContractSchema.AssertValid(result);
        foreach (var line in t.LogLines) ContractSchema.AssertValid(JsonNode.Parse(line)!["result"]!);
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen)
        {
        }
    }
}
