using Assistant.Act.Execution;
using Assistant.Act.Safety;
using Assistant.Contracts;
using Assistant.Voice.Tests.Support;

namespace Assistant.Voice.Tests;

/// <summary>
/// Review issue 6: "stop" said while Block 10 types a long dictation used to wait on the session's
/// worker until the typing ended. Now "stop" or "cancel" alone goes to Block 8 at
/// once (the bar's stop button path) and the typing's cancel token fires. Nothing else skips the queue.
/// </summary>
public class StopAtOnceTests
{
    /// <summary>Longer than a busy PC needs for a turn. Whoever waits in vain for something waits for ever, so it can be long.</summary>
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(60);

    [Theory]
    [InlineData("stop", 0.95, true, false, true)]
    [InlineData("Cancel.", 0.90, true, false, true)]
    [InlineData("stop", 0.95, false, false, false)]   // nothing running: the normal path
    [InlineData("stop", 0.95, true, true, false)]     // a question waits: "cancel" may be its answer
    [InlineData("stop", 0.35, true, false, true)]     // the talk key is held: from 0.30 (it was 0.85 until 28 Dec 2026)
    [InlineData("stop", 0.25, true, false, false)]
    [InlineData("stop typing now", 0.95, true, false, false)]
    [InlineData("stop listening", 0.95, true, false, false)] // pause_listening, not stop
    [InlineData("type stop", 0.95, true, false, false)]
    public void Only_stop_words_alone_while_acting_skip_the_queue(string said, double confidence, bool acting, bool asking, bool expected)
    {
        var speech = Fixtures.Speech(said, confidence);
        Assert.Equal(expected, VoiceSession.StopsAtOnce(speech, acting, asking, Fixtures.Data.Commands));
    }

    [Theory]
    [InlineData(0.60, true)]
    [InlineData(0.55, false)] // it may be somebody else in the room
    public void A_hands_free_stop_has_to_be_surer(double confidence, bool expected)
    {
        var speech = Fixtures.Speech("stop", confidence) with { Activation = Activation.HandsFree };
        Assert.Equal(expected, VoiceSession.StopsAtOnce(speech, acting: true, asking: false, Fixtures.Data.Commands));
    }

    [Theory]
    [InlineData(0.30)]
    [InlineData(0.65)]
    public void An_unsure_stop_still_runs_at_once(double confidence) =>
        Assert.Equal(GateDecision.Run, new SafetyGate(new SafetyOptions()).Decide(VoiceSession.StopIntent(Fixtures.Speech("stop", confidence), snapshotId: 4, nowMs: 5000)));

    [Fact]
    public void The_stop_intent_is_spoken_valid_and_runs_without_a_question()
    {
        var stop = VoiceSession.StopIntent(Fixtures.Speech("stop", 0.93, id: 7), snapshotId: 4, nowMs: 5000);

        ContractSchema.AssertValid(stop with { IntentId = 1 }); // intent_id 0 until Block 8 gives it one
        Assert.Equal(IntentAction.Stop, stop.Action);
        Assert.Equal(IntentSource.Speech, stop.Source);
        Assert.Equal(7, stop.UtteranceId);
        Assert.Equal(0.93, stop.Confidence);
        Assert.Equal(GateDecision.Run, new SafetyGate(new SafetyOptions()).Decide(stop));
    }

    /// <summary>Types one character at a time until cancelled, like the real SendInput typing. It has no end of its own: only the stop can end it.</summary>
    private sealed class SlowTyping(TaskCompletionSource started) : IActionHandler
    {
        public Task<ActOutcome> ExecuteAsync(ActContext context, CancellationToken cancel)
        {
            started.TrySetResult();
            for (var left = System.Diagnostics.Stopwatch.StartNew(); left.Elapsed < 3 * Wait;)
            {
                if (cancel.WaitHandle.WaitOne(10)) cancel.ThrowIfCancellationRequested();
            }
            return Task.FromResult(ActOutcome.Done(ExecMethod.Keyboard, null));
        }
    }

    private sealed class OneScreen(ScreenSnapshot screen) : IScreenModel
    {
        public ScreenSnapshot Current => screen;
    }

    [Fact]
    public async Task The_spoken_stop_cancels_typing_that_is_still_running()
    {
        var started = new TaskCompletionSource();
        var screen = Fixtures.Screen("notepad", Fixtures.TextArea);
        var clock = new FixedClock();
        using var executor = new Executor(new SafetyGate(new SafetyOptions()),
            new Dictionary<IntentAction, IActionHandler> { [IntentAction.TypeText] = new SlowTyping(started) },
            new OneScreen(screen), clock,
            new ExecutorOptions { LogPath = null }); // never into logs/act-log.jsonl (practice-run gap 9, 10 Dec)
        using var bus = new IntentBus(executor, clock);
        var typing = new Intent
        {
            TMs = 1000, IntentId = 0, UtteranceId = 1, SnapshotId = screen.SnapshotId, Source = IntentSource.Speech,
            Kind = IntentKind.Dictation, Action = IntentAction.TypeText, Target = null,
            Args = new System.Text.Json.Nodes.JsonObject { ["text"] = new string('a', 1000) },
            Confidence = 0.95, TStartMs = 0, TEndMs = 900,
        };

        var running = bus.Publish(typing); // the worker waits on this
        await started.Task.WaitAsync(Wait);
        var stopped = await bus.Publish(VoiceSession.StopIntent(Fixtures.Speech("stop", 0.95, id: 2), screen.SnapshotId, 1500)).WaitAsync(Wait);

        Assert.Equal(SayKeys.Stopped, stopped.Say!.Key);
        Assert.Equal(1, stopped.Say.Args["cancelled"]!.GetValue<int>());
        Assert.Equal(ActionStatus.Cancelled, (await running.WaitAsync(Wait)).Status);
    }
}
