using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Speech.VoicePc;
using VoicePc.Execution;
using VoicePc.Feedback;
using VoicePc.Routing;
using VoicePc.Speech;

namespace Assistant.Voice.Tests;

/// <summary>
/// Block 11's feed for the partner's status bar, checked through his own FeedbackModel: what the
/// bar would show for our intents, results and Part 2 decisions. No window needed.
/// </summary>
public class BarFeedTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Now = TimeSpan.FromSeconds(100);

    private static Intent Make(IntentKind kind, IntentAction action, JsonObject? args = null, IntentTarget? target = null, int id = 0, int utterance = 1) => new()
    {
        TMs = 1000, IntentId = id, UtteranceId = utterance, SnapshotId = 900, Source = IntentSource.Speech, Kind = kind, Action = action,
        Target = target, Args = args ?? [], Confidence = 0.9, TStartMs = 500, TEndMs = 900,
    };

    private static Intent OpenApp(string app = "notepad", int id = 0) =>
        Make(IntentKind.Command, IntentAction.OpenApp, new JsonObject { ["matched_phrase"] = "open <app>", ["app"] = app }, id: id);

    private static ModeDecision Decision(Mode mode, string words, bool known = true, bool alone = true, bool confident = true, int utterance = 1) => new()
    {
        TMs = 1000, UtteranceId = utterance, SnapshotId = 900, Mode = mode, NormalizedText = words,
        Checks = new ModeChecks(known, ValidInState: true, alone, confident), DictationStyle = DictationStyle.Clean,
    };

    private static SpeechResult Heard(string text, int utterance = 1) => new()
    {
        TMs = 1000, UtteranceId = utterance, Text = text, Confidence = 0.9, Words = [], Activation = Activation.PushToTalk,
        EndReason = EndReason.KeyReleased, Profile = Profile.Default, AudioMs = 800, LatencyMs = 100, Model = "parakeet",
    };

    /// <summary>Blocks 9 and 10 that answer with whatever the test says.</summary>
    private sealed class FakeRunner : IIntentRunner
    {
        public event Action<ActionResult>? ResultReady;

        public Intent? Pending { get; private set; }

        public Func<Intent, (ActionStatus Status, string? Error, SayMessage? Say)> Answer { get; set; } = _ => (ActionStatus.Done, null, null);

        public Task<ActionResult> Run(Intent intent)
        {
            var (status, error, say) = Answer(intent);
            if (status == ActionStatus.NeedsConfirm) Pending = intent;
            return Task.FromResult(Result(intent, status, error, say));
        }

        public Task<ActionResult>? Confirm()
        {
            if (Pending is not { } pending) return null;
            Pending = null;
            return Task.FromResult(Result(pending, ActionStatus.Done, null, null));
        }

        public ActionResult? Reject() => null;

        private ActionResult Result(Intent intent, ActionStatus status, string? error, SayMessage? say)
        {
            var result = new ActionResult
            {
                TMs = 2000, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = intent.SnapshotId, Action = intent.Action,
                Target = intent.Target, Status = status, Verified = null, Method = ExecMethod.Shell, StateBefore = null, StateAfter = null,
                Error = error, Sensitive = false, Say = say, Undo = null, ExecMs = 1, VerifyMs = 0,
            };
            ResultReady?.Invoke(result);
            return result;
        }
    }

    /// <summary>A bus with the feed on it, and his bar model reading the feed.</summary>
    private sealed class Rig : IDisposable
    {
        private readonly List<SpeechEvent> _events = [];

        public Rig()
        {
            Bus = new IntentBus(Runner, new SystemClock());
            Feed = new BarFeed(new AppClock(TimeSpan.FromSeconds(50)));
            Feed.Published += e => { lock (_events) _events.Add(e); };
            Feed.Watch(Bus);
        }

        public FakeRunner Runner { get; } = new();

        public IntentBus Bus { get; }

        public BarFeed Feed { get; }

        public FeedbackModel Model { get; } = new();

        public IReadOnlyList<SpeechEvent> Events
        {
            get { lock (_events) return [.. _events]; }
        }

        /// <summary>Everything the feed sent so far, through his model, then what the bar shows.</summary>
        public BarState Bar()
        {
            List<SpeechEvent> pending;
            lock (_events)
            {
                pending = [.. _events];
                _events.Clear();
            }
            foreach (var e in pending) Model.Apply(e, Now);
            return Model.Snapshot(Now);
        }

        public void Dispose() => Bus.Dispose();
    }

    // ---- Results ----------------------------------------------------------------------------

    [Fact]
    public async Task A_command_that_ran_shows_its_title_and_is_never_a_preview()
    {
        using var rig = new Rig();

        await rig.Bus.Publish(OpenApp()).WaitAsync(Wait);
        var bar = rig.Bar();

        Assert.Equal(new ResultView(ResultKind.Success, "Open Notepad"), bar.Result);
        Assert.False(bar.Preview);
        Assert.Null(bar.Now); // finished: nothing left in the Now / Next area
    }

    [Fact]
    public async Task Each_intent_is_one_plan_of_one_step()
    {
        using var rig = new Rig();

        await rig.Bus.Publish(OpenApp()).WaitAsync(Wait);
        var events = rig.Events;

        Assert.Collection(events,
            e => Assert.False(Assert.IsType<PlanQueued>(e).Preview),
            e => Assert.IsType<StepStarted>(e),
            e => Assert.Equal(StepStatus.Succeeded, Assert.IsType<StepFinished>(e).Status),
            e => Assert.Equal(PlanOutcome.Succeeded, Assert.IsType<PlanFinished>(e).Outcome));
        var plan = (PlanQueued)events[0];
        Assert.Equal(new PlanStepInfo(0, StepKind.Command, "Open Notepad", "open_app"), Assert.Single(plan.Steps));
    }

    [Fact]
    public async Task A_failure_says_what_went_wrong()
    {
        using var rig = new Rig();
        rig.Runner.Answer = _ => (ActionStatus.Failed, ActionErrors.AppNotFound, null);

        await rig.Bus.Publish(OpenApp("world")).WaitAsync(Wait);

        Assert.Equal(new ResultView(ResultKind.Failure, "Open World: app not found"), rig.Bar().Result);
    }

    [Fact]
    public async Task Stop_shows_stopped()
    {
        using var rig = new Rig();
        rig.Runner.Answer = _ => (ActionStatus.Cancelled, null, null);

        await rig.Bus.Publish(Make(IntentKind.Command, IntentAction.TypeText)).WaitAsync(Wait);

        Assert.Equal(new ResultView(ResultKind.Cancelled, "Stopped"), rig.Bar().Result);
    }

    [Fact]
    public async Task Block_9s_question_shows_until_it_is_answered()
    {
        using var rig = new Rig();
        rig.Runner.Answer = _ => (ActionStatus.NeedsConfirm, null, null);
        var close = Make(IntentKind.Command, IntentAction.CloseWindow);

        await rig.Bus.Publish(close).WaitAsync(Wait);
        var asking = rig.Bar();

        Assert.Equal(new HintView(NoticeKind.Question, "Close window? Say yes or no."), asking.Hint);
        Assert.Null(asking.Result);

        await rig.Bus.Confirm().WaitAsync(Wait);

        Assert.Equal(new ResultView(ResultKind.Success, "Close window"), rig.Bar().Result);
    }

    [Fact]
    public async Task A_close_that_opened_a_save_prompt_says_how_to_answer_it()
    {
        using var rig = new Rig();
        rig.Runner.Answer = _ => (ActionStatus.Done, null, new SayMessage(SayKeys.CloseDialogShown, new JsonObject { ["app"] = "Word" }));

        await rig.Bus.Publish(Make(IntentKind.Command, IntentAction.CloseWindow)).WaitAsync(Wait);
        var bar = rig.Bar();

        Assert.Equal(new ResultView(ResultKind.Success, "Close window"), bar.Result);
        Assert.Equal(new HintView(NoticeKind.Hint,
            "Word wants an answer before it closes. Say “click save”, “click don't save” or “click cancel”."), bar.Hint);
    }

    [Fact]
    public async Task Close_again_on_that_prompt_is_left_for_an_answer_and_says_so()
    {
        using var rig = new Rig();
        rig.Runner.Answer = _ => (ActionStatus.Blocked, ActionErrors.DialogWaiting,
            new SayMessage(SayKeys.CloseAnswerDialog, new JsonObject { ["app"] = "Word" }));

        await rig.Bus.Publish(Make(IntentKind.Command, IntentAction.CloseWindow)).WaitAsync(Wait);
        var bar = rig.Bar();

        Assert.Equal(new ResultView(ResultKind.Failure, "Close window: waiting for your answer"), bar.Result);
        Assert.Equal(new HintView(NoticeKind.Hint,
            "Word is still waiting for an answer. Say “click save”, “click don't save” or “click cancel”."), bar.Hint);
    }

    [Fact]
    public void Other_results_get_no_dialog_hint()
    {
        var closed = new ActionResult
        {
            TMs = 2000, IntentId = 1, UtteranceId = 1, SnapshotId = 900, Action = IntentAction.CloseWindow, Target = null,
            Status = ActionStatus.Done, Verified = true, Method = ExecMethod.UiAutomation, StateBefore = "open", StateAfter = "closed",
            Error = null, Sensitive = false, Say = new SayMessage(SayKeys.WindowClosed, new JsonObject { ["app"] = "Word" }),
            Undo = null, ExecMs = 1, VerifyMs = 0,
        };

        Assert.Null(BarFeed.DialogHint(closed));
        Assert.Null(BarFeed.DialogHint(closed with { Say = null }));
    }

    [Fact]
    public async Task Not_a_command_shows_Block_11s_type_that_hint_and_no_plan()
    {
        using var rig = new Rig();
        rig.Runner.Answer = _ => (ActionStatus.Dropped, null,
            new SayMessage(SayKeys.HeardTypeThat, new JsonObject { ["heard"] = "open world" }));

        await rig.Bus.Publish(Make(IntentKind.None, IntentAction.None, new JsonObject { ["heard"] = "open world", ["reason"] = "no_match" })).WaitAsync(Wait);

        Assert.DoesNotContain(rig.Events, e => e is PlanQueued);
        Assert.Equal(new HintView(NoticeKind.Hint, "Heard “open world”. Say “type that” to type it."), rig.Bar().Hint);
    }

    [Fact]
    public async Task Dictation_is_a_text_step_with_no_result_line()
    {
        using var rig = new Rig();

        await rig.Bus.Publish(Make(IntentKind.Dictation, IntentAction.TypeText, new JsonObject { ["text"] = "Hello there." })).WaitAsync(Wait);

        Assert.Equal(StepKind.Text, Assert.Single(rig.Events.OfType<PlanQueued>().Single().Steps).Kind);
        Assert.Null(rig.Bar().Result); // the caption already shows the text
    }

    [Fact]
    public async Task A_duplicate_id_does_not_end_the_first_plan()
    {
        using var rig = new Rig();

        await rig.Bus.Publish(OpenApp(id: 7)).WaitAsync(Wait);
        await rig.Bus.Publish(OpenApp("word", id: 7)).WaitAsync(Wait);

        Assert.Single(rig.Events.OfType<PlanQueued>());
        Assert.Single(rig.Events.OfType<PlanFinished>());
        Assert.Equal("Open Notepad", rig.Bar().Result!.Text);
    }

    // ---- Part 2's decisions -------------------------------------------------------------------

    [Fact]
    public void Part_2s_decisions_label_the_utterance_as_his_router_would()
    {
        var feed = new BarFeed(new AppClock(TimeSpan.FromSeconds(50)));
        var model = new FeedbackModel();
        feed.Published += e => model.Apply(e, Now);

        feed.Routed(Heard("Open Notepad.", 1), [(Decision(Mode.Command, "open notepad"), OpenApp())]);
        feed.Routed(Heard("Hello there.", 2), [(Decision(Mode.Dictation, "hello there", known: false, utterance: 2),
            Make(IntentKind.Dictation, IntentAction.TypeText, new JsonObject { ["text"] = "Hello there." }, utterance: 2))]);
        feed.Routed(Heard("Open world.", 3), [(Decision(Mode.Command, "open world", known: false, utterance: 3),
            Make(IntentKind.None, IntentAction.None, new JsonObject { ["heard"] = "open world", ["reason"] = "no_match" }, utterance: 3))]);

        Assert.Equal(["Not a known command", "Text", "Command"], model.Snapshot(Now).History.Select(h => h.Outcome));
    }

    [Fact]
    public void A_command_heard_without_confidence_in_a_text_field_gets_his_say_it_again_hint()
    {
        // The real-voice case: "Open Notepad." at 0.787 with Notepad's text field focused.
        var feed = new BarFeed(new AppClock(TimeSpan.FromSeconds(50)));
        var model = new FeedbackModel();
        feed.Published += e => model.Apply(e, Now);

        feed.Routed(Heard("Open Notepad."), [(Decision(Mode.Dictation, "open notepad", confident: false),
            Make(IntentKind.Dictation, IntentAction.TypeText, new JsonObject { ["text"] = "Open Notepad." }))]);

        Assert.Equal(new HintView(NoticeKind.Hint, "Typed as text: it sounded like a command, but not clearly. Say it again on its own."),
            model.Snapshot(Now).Hint);
    }

    [Fact]
    public void Routes_map_kind_by_kind()
    {
        var time = TimeSpan.FromSeconds(1);

        var command = Assert.IsType<CommandRoute>(BarFeed.Route(time, 1, Decision(Mode.Command, "open notepad"), OpenApp()));
        Assert.Equal(("open_app", "open <app>", "notepad"), (command.Match!.Id, command.Match.Template, command.Match.Slot("app")));
        Assert.Equal(RouteReason.CommandMode, command.Reason);

        var text = Assert.IsType<DictationTextRoute>(BarFeed.Route(time, 1, Decision(Mode.Dictation, "open notepad", alone: false),
            Make(IntentKind.Dictation, IntentAction.TypeText, new JsonObject { ["text"] = "Open notepad" })));
        Assert.Equal(RouteReason.NotIsolated, text.Reason);

        Assert.Null(Assert.IsType<CommandRoute>(BarFeed.Route(time, 1, Decision(Mode.Command, "open world"),
            Make(IntentKind.None, IntentAction.None, new JsonObject { ["heard"] = "open world" }))).Match);
        Assert.Equal(RouteReason.Filler, Assert.IsType<IgnoredRoute>(BarFeed.Route(time, 1, Decision(Mode.Dictation, "um uh"),
            Make(IntentKind.None, IntentAction.None, new JsonObject { ["text"] = "", ["verbatim"] = "um uh" }))).Reason);
        Assert.IsType<IgnoredRoute>(BarFeed.Route(time, 1, Decision(Mode.Ignore, ""), null));
    }

    [Theory]
    [InlineData("open_app", "Open Notepad")]
    [InlineData("new_line", "New line")]
    [InlineData("undo", "Undo")]
    public void Titles_are_short_words(string action, string title)
    {
        var intent = Make(IntentKind.Command, ContractEnum.Parse<IntentAction>(action),
            action == "open_app" ? new JsonObject { ["app"] = "notepad" } : null);

        Assert.Equal(title, BarFeed.Title(intent));
    }

    [Fact]
    public void Titles_name_the_control_or_the_words()
    {
        Assert.Equal("Click Send", BarFeed.Title(Make(IntentKind.Command, IntentAction.Invoke, target: new IntentTarget("c1", "Send", "Button", "Outlook"))));
        Assert.Equal("Type “Hello there.”", BarFeed.Title(Make(IntentKind.Dictation, IntentAction.TypeText, new JsonObject { ["text"] = "Hello there." })));
    }

    // ---- Blocks 1-4 ---------------------------------------------------------------------------

    [Fact]
    public void His_speech_events_pass_through_but_never_the_audio()
    {
        var feed = new BarFeed(new AppClock(TimeSpan.FromSeconds(50)));
        var seen = new List<SpeechEvent>();
        feed.Published += seen.Add;
        var partial = new TranscriptPartial(Now, 4, "open note", TimeSpan.FromMilliseconds(400));

        feed.Speech(new UtteranceAudio(Now, 4, 0, new float[16]));
        feed.Speech(partial);

        Assert.Same(partial, Assert.Single(seen));
    }

    [Fact]
    public async Task A_bar_that_throws_breaks_nothing()
    {
        using var rig = new Rig();
        rig.Feed.Published += _ => throw new InvalidOperationException("broken bar");

        var result = await rig.Bus.Publish(OpenApp()).WaitAsync(Wait);

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.Equal("Open Notepad", rig.Bar().Result!.Text);
    }
}
