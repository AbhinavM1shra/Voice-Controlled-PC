using System.Threading.Channels;
using NUnit.Framework;
using VoicePc.Activation;
using VoicePc.Execution;
using VoicePc.Feedback;
using VoicePc.Routing;
using VoicePc.Routing.Grammar;
using VoicePc.Speech;

namespace VoicePc.Tests;

[TestFixture]
public class PlanRunnerTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    /// <summary>A step runner whose steps finish when the test says so.</summary>
    private sealed class ScriptedRunner : IStepRunner
    {
        private readonly Channel<(CommandStep Step, TaskCompletionSource<StepResult> Done)> started =
            Channel.CreateUnbounded<(CommandStep, TaskCompletionSource<StepResult>)>();

        public bool IsPreview => false;

        /// <summary>Steps started but not yet taken by <see cref="NextAsync"/>.</summary>
        public int Waiting => started.Reader.Count;

        public async Task<StepResult> RunAsync(CommandStep step, CancellationToken cancel)
        {
            var done = new TaskCompletionSource<StepResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            started.Writer.TryWrite((step, done));
            using (cancel.Register(() => done.TrySetCanceled(cancel)))
            {
                return await done.Task.ConfigureAwait(false);
            }
        }

        public async Task<(CommandStep Step, TaskCompletionSource<StepResult> Done)> NextAsync()
        {
            using var timeout = new CancellationTokenSource(Patience);
            return await started.Reader.ReadAsync(timeout.Token);
        }
    }

    private static CommandRoute Command(string text, string? id, long utterance = 1, bool exact = true, string? app = null)
    {
        var slots = new Dictionary<string, string>();
        if (app is not null)
        {
            slots["app"] = app;
        }
        var match = id is null ? null : new CommandMatch(id, PhraseTarget.Command, "test", slots) { Exact = exact };
        return new CommandRoute(TimeSpan.Zero, utterance, text, RecognitionMode.Command, RouteReason.CommandMode, text.ToLowerInvariant(), match, 0.9f);
    }

    private static UtteranceRouted Routed(long utterance, params RouteEvent[] routes) =>
        new(TimeSpan.Zero, utterance, string.Join(", ", routes.Select(r => r.Text)), routes);

    private static async Task<List<SpeechEvent>> ReadUntil(ChannelReader<SpeechEvent> reader, Func<List<SpeechEvent>, bool> done)
    {
        var events = new List<SpeechEvent>();
        using var timeout = new CancellationTokenSource(Patience);
        while (!done(events))
        {
            events.Add(await reader.ReadAsync(timeout.Token));
        }
        return events;
    }

    [Test]
    public async Task StepsRunOneAtATimeInSpokenOrder()
    {
        var runner = new ScriptedRunner();
        await using var plans = new PlanRunner(runner);
        plans.Start();

        plans.Observe(Routed(7, Command("Open Chrome", "app.open", 7, app: "chrome"), Command("close edge", "app.close", 7, app: "edge")));

        var first = await runner.NextAsync();
        Assert.That(first.Step.Index, Is.EqualTo(0));
        Assert.That(first.Step.Title, Is.EqualTo("Open Chrome"));
        await Task.Delay(100);
        Assert.That(runner.Waiting, Is.EqualTo(0), "the second step must wait for the first");

        first.Done.SetResult(StepResult.Success("Opened Chrome"));
        var second = await runner.NextAsync();
        Assert.That(second.Step.Index, Is.EqualTo(1));
        second.Done.SetResult(StepResult.Success());

        var events = await ReadUntil(plans.Events, l => l.OfType<PlanFinished>().Any());
        Assert.That(events.Select(e => e.GetType().Name).ToArray(), Is.EqualTo(new[]
        {
            nameof(PlanQueued), nameof(StepStarted), nameof(StepFinished), nameof(StepStarted), nameof(StepFinished), nameof(PlanFinished),
        }));
        var queued = (PlanQueued)events[0];
        Assert.That(queued.UtteranceId, Is.EqualTo(7));
        Assert.That(queued.Preview, Is.False);
        Assert.That(queued.Steps.Select(s => s.Title).ToArray(), Is.EqualTo(new[] { "Open Chrome", "close edge" }));
        Assert.That(queued.Steps.Select(s => s.CommandId).ToArray(), Is.EqualTo(new[] { "app.open", "app.close" }));
        Assert.That(((StepFinished)events[2]).Message, Is.EqualTo("Opened Chrome"));
        Assert.That(((PlanFinished)events[^1]).Outcome, Is.EqualTo(PlanOutcome.Succeeded));
    }

    [Test]
    public async Task APlanStopsAtItsFirstFailure()
    {
        var runner = new ScriptedRunner();
        await using var plans = new PlanRunner(runner);
        plans.Start();
        plans.Observe(Routed(3, Command("open note r", "app.open", 3), Command("scroll down", "scroll", 3), Command("go back", "nav.back", 3)));

        var first = await runner.NextAsync();
        first.Done.SetResult(StepResult.Failure("No app called “note r” found", "Say the app's name"));

        var events = await ReadUntil(plans.Events, l => l.OfType<PlanFinished>().Any());
        var finished = events.OfType<StepFinished>().ToList();
        Assert.That(finished.Select(f => f.Status).ToArray(), Is.EqualTo(new[] { StepStatus.Failed, StepStatus.Skipped, StepStatus.Skipped }));
        Assert.That(finished[0].Hint, Is.EqualTo("Say the app's name"));
        Assert.That(events.OfType<StepStarted>().Count(), Is.EqualTo(1));
        var plan = events.OfType<PlanFinished>().Single();
        Assert.That(plan.Outcome, Is.EqualTo(PlanOutcome.Failed));
        Assert.That(plan.Message, Is.EqualTo("No app called “note r” found"));
    }

    [Test]
    public async Task StopHaltsTheRunningStepAndDropsWhatIsQueued()
    {
        var runner = new ScriptedRunner();
        await using var plans = new PlanRunner(runner);
        plans.Start();
        plans.Observe(Routed(1, Command("Open Chrome", "app.open", 1), Command("close edge", "app.close", 1)));
        plans.Observe(Routed(2, Command("scroll down", "scroll", 2)));
        await runner.NextAsync();

        plans.Observe(new ControlRoute(TimeSpan.Zero, 0, "(Esc)", RecognitionMode.Command, RouteReason.CommandMode, ControlAction.Stop, null));

        var events = await ReadUntil(plans.Events, l => l.OfType<PlanFinished>().Count() == 2);
        var queued = events.OfType<PlanQueued>().ToDictionary(q => q.UtteranceId, q => q.PlanId);
        var finished = events.OfType<PlanFinished>().ToDictionary(f => f.PlanId);
        Assert.That(finished[queued[1]].Outcome, Is.EqualTo(PlanOutcome.Cancelled));
        Assert.That(finished[queued[2]].Outcome, Is.EqualTo(PlanOutcome.Cancelled));
        Assert.That(events.OfType<StepStarted>().Any(s => s.PlanId == queued[2]), Is.False, "the queued plan never starts");
        var steps = events.OfType<StepFinished>().Where(s => s.PlanId == queued[1]).Select(s => s.Status).ToArray();
        Assert.That(steps, Is.EqualTo(new[] { StepStatus.Cancelled, StepStatus.Cancelled }));
        await Task.Delay(100);
        Assert.That(runner.Waiting, Is.EqualTo(0));
    }

    [Test]
    public async Task OnlyCommandsDictationCommandsAndTextBecomeSteps()
    {
        await using var plans = new PlanRunner(new ScriptedRunner());
        var control = new ControlRoute(TimeSpan.Zero, 4, "dictation mode", RecognitionMode.Command, RouteReason.CommandMode, ControlAction.DictationMode, null);
        var ignored = new IgnoredRoute(TimeSpan.Zero, 4, "um", RecognitionMode.Command, RouteReason.Filler, "only filler words");
        Assert.That(plans.Enqueue(4, [control, ignored]), Is.Null);

        var text = new DictationTextRoute(TimeSpan.Zero, 5, "review the budget", RecognitionMode.Dictation, RouteReason.Dictation);
        var next = new DictationCommandRoute(TimeSpan.Zero, 5, "next item", RecognitionMode.Dictation, RouteReason.IsolatedExactPhrase,
            new CommandMatch("dictation.list_next", PhraseTarget.Dictation, "next item", new Dictionary<string, string>()));
        Assert.That(plans.Enqueue(5, [text, control, next]), Is.Not.Null);
        Assert.That(plans.Events.TryRead(out var e), Is.True);
        var queued = (PlanQueued)e!;
        Assert.That(queued.Steps.Select(s => s.Kind).ToArray(), Is.EqualTo(new[] { StepKind.Text, StepKind.DictationCommand }));
    }

    [Test]
    public async Task AStopSaidInTheSameBreathIsNotQueued()
    {
        await using var plans = new PlanRunner(new ScriptedRunner());
        plans.Start();
        var stop = new ControlRoute(TimeSpan.Zero, 6, "stop", RecognitionMode.Command, RouteReason.CommandChain, ControlAction.Stop, null);
        plans.Observe(stop);
        plans.Observe(Routed(6, Command("Open Chrome", "app.open", 6), stop));
        await Task.Delay(100);
        Assert.That(plans.Events.TryRead(out _), Is.False);
    }

    [Test]
    public async Task PreviewShowsStepsWithoutDoingThemAndReportsWhatCouldNotRun()
    {
        var preview = new PreviewStepRunner(TimeSpan.Zero, TimeSpan.Zero);
        Assert.That(preview.IsPreview, Is.True);

        var known = await preview.RunAsync(new CommandStep(1, 0, StepKind.Command, "Open Notepad", Command("Open Notepad.", "app.open", app: "notepad")), CancellationToken.None);
        Assert.That(known.Status, Is.EqualTo(StepStatus.Previewed));

        var unknown = await preview.RunAsync(new CommandStep(1, 0, StepKind.Command, "Hello", Command("Hello.", null)), CancellationToken.None);
        Assert.That(unknown.Status, Is.EqualTo(StepStatus.Failed));
        Assert.That(unknown.Message, Is.EqualTo("Not a command I know: “Hello”"));
        Assert.That(unknown.Hint, Does.Contain("what can I say"));

        var missing = await preview.RunAsync(new CommandStep(1, 0, StepKind.Command, "Open Note R", Command("Open note R.", "app.open", exact: false, app: "note r")), CancellationToken.None);
        Assert.That(missing.Status, Is.EqualTo(StepStatus.Failed));
        Assert.That(missing.Message, Is.EqualTo("No app called “note r” found"));
    }

    [Test]
    public async Task TheRoutingHostClosesEachUtterancesRoutesWithUtteranceRouted()
    {
        var input = Channel.CreateUnbounded<SpeechEvent>();
        await using var host = new RoutingHost(input.Reader, new ActivationController(), TestGrammar.Create(), new RoutingOptions { FollowFocus = false }, useEventTime: true);
        host.Router.Grammar.Slots.SetVocabulary("app", new AppNameIndex([]).Contains);
        host.Start();
        var segment = TestSpeech.Segment(RecognitionMode.Command);
        input.Writer.TryWrite(TestSpeech.Final("Open Notepad, close Notepad.", segment));
        input.Writer.Complete();

        var events = new List<SpeechEvent>();
        await foreach (var e in host.Events.ReadAllAsync())
        {
            events.Add(e);
        }
        var routes = events.OfType<CommandRoute>().ToList();
        var routed = events.OfType<UtteranceRouted>().Single();
        Assert.That(routes, Has.Count.EqualTo(2));
        Assert.That(routed.UtteranceId, Is.EqualTo(segment.Id));
        Assert.That(routed.Text, Is.EqualTo("Open Notepad, close Notepad."));
        Assert.That(routed.Routes.Count, Is.EqualTo(2)); // an array: count it directly
        Assert.That(ReferenceEquals(routed.Routes[0], routes[0]) && ReferenceEquals(routed.Routes[1], routes[1]), Is.True);
        Assert.That(events.IndexOf(routed), Is.GreaterThan(events.IndexOf(routes[1])));
    }

    [Test]
    public async Task ASpokenChainFlowsFromTheRouterThroughThePlanRunnerToTheBar()
    {
        var input = Channel.CreateUnbounded<SpeechEvent>();
        await using var host = new RoutingHost(input.Reader, new ActivationController(), TestGrammar.Create(), new RoutingOptions { FollowFocus = false }, useEventTime: true);
        host.Router.Grammar.Slots.SetVocabulary("app", new AppNameIndex([]).Contains);
        await using var plans = new PlanRunner(new PreviewStepRunner(TimeSpan.Zero, TimeSpan.Zero), describe: r => CommandText.Title(r));
        var bar = new FeedbackModel(new FeedbackOptions { Preview = true });
        var now = TimeSpan.FromSeconds(500);
        host.Start();
        plans.Start();

        var segment = TestSpeech.Segment(RecognitionMode.Command);
        input.Writer.TryWrite(new UtteranceStarted(segment.StartTime, segment.Id, 1, segment.StartTime, segment.SpeechStart, segment.PauseBefore,
            ActivationTrigger.PushToTalk, false, RecognitionMode.Command, false));
        input.Writer.TryWrite(new TranscriptPartial(segment.StartTime, segment.Id, "open notepad close", TimeSpan.FromSeconds(1)));
        input.Writer.TryWrite(new UtteranceEnded(segment.EmittedAt, segment));
        input.Writer.TryWrite(TestSpeech.Final("Open Notepad, close Notepad.", segment));
        input.Writer.Complete();
        await foreach (var e in host.Events.ReadAllAsync())
        {
            plans.Observe(e);
            bar.Apply(e, now);
        }
        var executed = await ReadUntil(plans.Events, l => l.OfType<PlanFinished>().Any());

        // Before the plan ran: the caption shows both commands and the queue shows Now / Next.
        foreach (var e in executed.TakeWhile(e => e is PlanQueued))
        {
            bar.Apply(e, now);
        }
        var queued = bar.Snapshot(now);
        Assert.That(queued.Caption.Kind, Is.EqualTo(CaptionKind.Final));
        Assert.That(queued.Caption.Parts.Select(p => p.Kind).ToArray(), Is.EqualTo(new[] { PartKind.Command, PartKind.Command }));
        Assert.That(queued.Caption.Decision!.Label, Is.EqualTo("2 commands"));
        Assert.That(queued.Now!.Title, Is.EqualTo("Open Notepad"));
        Assert.That(queued.Next!.Title, Is.EqualTo("Close Notepad"));

        foreach (var e in executed.SkipWhile(e => e is PlanQueued))
        {
            bar.Apply(e, now);
        }
        var done = bar.Snapshot(now);
        Assert.That(done.Now, Is.Null);
        Assert.That(done.Result!.Kind, Is.EqualTo(ResultKind.Preview));
        Assert.That(done.Result.Text, Is.EqualTo("Open Notepad → Close Notepad"));
        Assert.That(done.History[0].Heard, Is.EqualTo("Open Notepad, close Notepad."));
        Assert.That(done.History[0].Outcome, Is.EqualTo("Open Notepad → Close Notepad"));
        Assert.That(done.Preview, Is.True);
    }
}
