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
        // Without what the feed says for our own bar, which his leaves out.
        var events = rig.Events.Where(e => e is not Assistant.Bar.BarFact).ToList();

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
    public void Numbers_and_the_grid_say_what_to_say_next()
    {
        var shown = new ActionResult
        {
            TMs = 2000, IntentId = 1, UtteranceId = 1, SnapshotId = 900, Action = IntentAction.ShowNumbers, Target = null,
            Status = ActionStatus.Done, Verified = true, Method = ExecMethod.Internal, StateBefore = null, StateAfter = null,
            Error = null, Sensitive = false, Say = new SayMessage(SayKeys.GridShown, new JsonObject()),
            Undo = null, ExecMs = 1, VerifyMs = 0,
        };

        Assert.Contains("zoom", BarFeed.OverlayHint(shown));
        Assert.Contains("hide numbers", BarFeed.OverlayHint(shown with { Say = new SayMessage(SayKeys.NumbersShown, new JsonObject { ["count"] = 9 }) }));
        Assert.Contains("Hide grid", BarFeed.OverlayHint(shown with { Action = IntentAction.ClickNumber, Say = new SayMessage(SayKeys.GridZoomed, new JsonObject { ["number"] = 5 }) }));
        Assert.Null(BarFeed.OverlayHint(shown with { Status = ActionStatus.Failed }));
        Assert.Null(BarFeed.OverlayHint(shown with { Say = null }));
    }

    /// <summary>29 Dec 2026: "what's the volume" was read, and the bar said only that it had been.</summary>
    [Theory]
    [InlineData("volume", "60%", "The volume is 60%.")]
    [InlineData("brightness", "40%", "The brightness is 40%.")]
    [InlineData("mute", "on", "The sound is off.")]
    [InlineData("mute", "off", "The sound is on.")]
    [InlineData("dark_mode", "on", "Dark mode is on.")]
    [InlineData("battery", "73%, charging", "The battery is at 73%, charging.")]
    [InlineData("battery", "charging", "The battery is charging.")]
    [InlineData("time", "7:42 AM", "It is 7:42 AM.")]
    [InlineData("date", "Tuesday, 29 December 2026", "It is Tuesday, 29 December 2026.")]
    [InlineData("media", "next", null)]
    public async Task What_was_read_is_shown(string property, string value, string? shown)
    {
        using var rig = new Rig();
        rig.Runner.Answer = _ => (ActionStatus.Done, null, new SayMessage(SayKeys.SystemValue, new JsonObject { ["property"] = property, ["value"] = value }));

        await rig.Bus.Publish(Make(IntentKind.Command, IntentAction.SystemGet)).WaitAsync(Wait);

        Assert.Equal(shown, rig.Bar().Hint?.Text);
    }

    [Fact]
    public async Task A_6b_plan_asks_once_and_says_how_many_steps_follow()
    {
        // Issue 7: the plan's question is on step 1; step 2 only waits for it (confirm.plan_step) and asks nothing.
        using var rig = new Rig();
        rig.Runner.Answer = intent => (ActionStatus.NeedsConfirm, null, intent.Action == IntentAction.CloseWindow
            ? new SayMessage(SayKeys.ConfirmAsk, new JsonObject { ["action"] = "close_window", ["name"] = "", ["reason"] = "slm", ["plan_steps"] = 2 })
            : new SayMessage(SayKeys.ConfirmPlanStep, new JsonObject { ["action"] = "scroll", ["name"] = "", ["step"] = 2, ["of"] = 2 }));

        await rig.Bus.Publish(Make(IntentKind.Command, IntentAction.CloseWindow)).WaitAsync(Wait);
        await rig.Bus.Publish(Make(IntentKind.Command, IntentAction.Scroll)).WaitAsync(Wait);

        Assert.Equal(new HintView(NoticeKind.Question, "Close window, then 1 more step? Say yes or no."), rig.Bar().Hint);
    }

    [Fact]
    public async Task A_planned_request_reads_back_every_step_in_its_one_question()
    {
        // The planner (10 Dec redesign): the first step carries the whole plan in words.
        using var rig = new Rig();
        rig.Runner.Answer = _ => (ActionStatus.NeedsConfirm, null,
            new SayMessage(SayKeys.ConfirmAsk, new JsonObject { ["action"] = "open_app", ["name"] = "notepad", ["reason"] = "slm", ["plan_steps"] = 3 }));
        var first = Make(IntentKind.Command, IntentAction.OpenApp, new JsonObject
        {
            ["app"] = "notepad",
            ["plan_readback"] = "Open notepad, type “hello”, then press Ctrl+S",
        });

        await rig.Bus.Publish(first).WaitAsync(Wait);

        Assert.Equal(new HintView(NoticeKind.Question, "Open notepad, type “hello”, then press Ctrl+S? Say yes or no."), rig.Bar().Hint);
    }

    [Fact]
    public void A_typed_plan_step_is_titled_like_a_dictation() =>
        Assert.Equal("Type “Dear Sam”", BarFeed.Title(Make(IntentKind.Command, IntentAction.TypeText, new JsonObject { ["text"] = "Dear Sam" })));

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
    public async Task Scratch_that_with_nothing_to_scratch_shows_a_hint_and_no_plan()
    {
        // Review issue 6: kind none no_dictation used to leave the bar unchanged.
        using var rig = new Rig();
        rig.Runner.Answer = _ => (ActionStatus.Dropped, null, new SayMessage(SayKeys.FailedNoDictation, new JsonObject()));

        await rig.Bus.Publish(Make(IntentKind.None, IntentAction.None,
            new JsonObject { ["heard"] = "scratch that", ["matched_phrase"] = "scratch that", ["reason"] = "no_dictation" })).WaitAsync(Wait);

        Assert.DoesNotContain(rig.Events, e => e is PlanQueued);
        Assert.Equal(new HintView(NoticeKind.Hint, BarFeed.NothingToScratch), rig.Bar().Hint);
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

    [Theory]
    [InlineData("format", "bold", "that", "Bold that")]
    [InlineData("format", "italic", "that", "Italicize that")]
    [InlineData("format", "italic", "on", "Italics on")]
    [InlineData("format", "underline", "off", "Underline off")]
    [InlineData("format", "heading_2", "paragraph", "Heading 2")]
    [InlineData("format", "normal", "paragraph", "Normal text")]
    [InlineData("list_start", "numbered", null, "Start numbered list")]
    [InlineData("list_start", "bullet", null, "Start bulleted list")]
    [InlineData("list_next", null, null, "Next item")]
    [InlineData("list_end", null, null, "End list")]
    [InlineData("indent", null, null, "Indent")]
    [InlineData("outdent", null, null, "Outdent")]
    public void Format_and_list_titles_say_what_they_do_not_the_field(string action, string? first, string? scope, string title)
    {
        var parsed = ContractEnum.Parse<IntentAction>(action);
        var args = parsed == IntentAction.Format
            ? new JsonObject { ["style"] = first, ["scope"] = scope }
            : new JsonObject { ["list_type"] = first ?? "bullet" };
        var field = new IntentTarget("c4", "Message body", "Document", "Outlook");

        Assert.Equal(title, BarFeed.Title(Make(IntentKind.Command, parsed, args, field)));
    }

    [Fact]
    public void Titles_for_the_issue_5_commands()
    {
        var keys = new JsonObject { ["keys"] = new JsonArray("ctrl", "shift", "page_down") };
        Assert.Equal("Press Ctrl+Shift+Page Down", BarFeed.Title(Make(IntentKind.Command, IntentAction.PressKeys, keys)));
        Assert.Equal("Press Alt+F4", BarFeed.Title(Make(IntentKind.Command, IntentAction.PressKeys, new JsonObject { ["keys"] = new JsonArray("alt", "f4") })));
        Assert.Equal("Click 5 (Send)", BarFeed.Title(Make(IntentKind.Command, IntentAction.ClickNumber, new JsonObject { ["number"] = 5 },
            new IntentTarget("c5", "Send", "Button", "Outlook"))));
        Assert.Equal("Show numbers", BarFeed.Title(Make(IntentKind.Command, IntentAction.ShowNumbers, new JsonObject { ["state"] = "on" })));
        Assert.Equal("Hide numbers", BarFeed.Title(Make(IntentKind.Command, IntentAction.ShowNumbers, new JsonObject { ["state"] = "off" })));
    }

    // ---- Nothing comes of it --------------------------------------------------------------------

    /// <summary>
    /// 28 Dec 2026: after a sound without words, somebody else's voice, or words heard while an answer was read aloud, the bar said "Working on it" for
    /// six seconds, because nobody told it that nothing more would come.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("It is twenty degrees in Pune.")]
    public void When_nothing_comes_of_it_his_bar_is_as_before_at_once(string heard)
    {
        using var rig = new Rig();
        var before = rig.Bar();
        Hear(rig, 7, heard);
        Assert.Equal((CaptionKind.Final, (Decision?)null), (rig.Bar().Caption.Kind, rig.Bar().Caption.Decision)); // which reads as "Working on it"

        rig.Feed.NothingCame(7);
        var bar = rig.Bar();
        Assert.Equal((before.Caption, before.Mic, before.Hint, before.Result), (bar.Caption, bar.Mic, bar.Hint, bar.Result));
        Assert.Empty(bar.History);
    }

    [Fact]
    public void The_words_of_a_newer_utterance_stay()
    {
        using var rig = new Rig();
        Hear(rig, 7, "");
        Hear(rig, 8, "Open Notepad.");
        rig.Feed.NothingCame(7);
        Assert.Equal((8L, "Open Notepad."), (rig.Bar().Caption.UtteranceId, rig.Bar().Caption.Text));
    }

    /// <summary>His own events for one utterance, from the first sound to the text.</summary>
    private static void Hear(Rig rig, long id, string words)
    {
        var segment = SpeechMappingTests.Segment(id);
        rig.Feed.Speech(new UtteranceStarted(Now, id, 1, segment.StartTime, segment.SpeechStart, segment.PauseBefore, segment.Trigger, false, segment.Mode, false));
        rig.Feed.Speech(new UtteranceEnded(Now, segment));
        rig.Feed.Speech(new TranscriptFinal(Now, segment, new Transcript { Text = words, Model = "test" }));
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

    [Fact]
    public void A_plan_whose_last_click_changed_nothing_does_not_end_on_a_bare_done()
    {
        // 23 Dec 2026 (act.check_picture).
        static SayMessage Done(bool? unchanged)
        {
            var args = new System.Text.Json.Nodes.JsonObject { ["steps"] = 2 };
            if (unchanged is { } u) args["unchanged"] = u;
            return new SayMessage(SayKeys.PlanDone, args);
        }

        Assert.Equal("Done.", BarFeed.Notice(Done(null)));
        Assert.Equal("Done.", BarFeed.Notice(Done(false)));
        Assert.Equal(BarFeed.LastClickChangedNothing, BarFeed.Notice(Done(true)));
        Assert.Equal("Clicked Send, but no change was seen on the screen.", BarFeed.ClickChangedNothing("Send"));
        Assert.Equal("Clicked it, but no change was seen on the screen.", BarFeed.ClickChangedNothing(null));
    }
}
