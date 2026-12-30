using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// 23 Dec 2026: what a plan's steps carry when they are sent (act.check_field, act.one_step_search), and a plan that is
/// paused and goes on (act.pause_plans).
/// </summary>
public class PlanStepsTests
{
    private sealed class Answers(params SlmToolCall[][] rounds) : ILanguageAssist
    {
        /// <summary>From this round on the first call streams in, so that it starts early, and the whole answer comes when this is set.</summary>
        public (int Round, TaskCompletionSource Whole)? Streams { get; init; }
        private int _next;
        public List<string> Prompts { get; } = [];
        public bool IsAvailable => true;
        public string Model => "fake-qwen3.5";
        public bool SupportsTools => true;
        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => Task.FromResult<SlmReply?>(new SlmReply("0", 0.9));

        public Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            if (request.Prewarm) return Task.FromResult<SlmToolReply?>(new SlmToolReply([], ""));
            Prompts.Add(request.UserPrompt);
            var round = _next;
            var calls = _next < rounds.Length ? rounds[_next++] : [];
            var reply = new SlmToolReply(calls, calls.Length == 0 ? "none" : "");
            if (Streams is not { } streams || round < streams.Round || calls.Length == 0) return Task.FromResult<SlmToolReply?>(reply);
            request.OnCall?.Invoke(calls[0]);
            return Later();

            async Task<SlmToolReply?> Later()
            {
                await streams.Whole.Task.ConfigureAwait(false);
                return reply;
            }
        }
    }

    private static SlmToolCall Call(string name, string arguments = "{}") => SlmTools.Call(name, JsonValue.Create(arguments));

    private static readonly SlmToolCall[] Search =
    [
        Call("open_app", """{"app":"chrome"}"""), Call("press_keys", """{"keys":"ctrl+t"}"""),
        Call("type_text", """{"text":"cheap flights to delhi"}"""), Call("press_keys", """{"keys":"enter"}"""),
    ];

    private const string SearchLine = "open chrome then a new tab and type cheap flights to delhi and press enter | 0.95";

    private static readonly SlmToolCall[] Note =
    [
        Call("open_app", """{"app":"notepad"}"""), Call("type_text", """{"text":"buy milk and eggs"}"""), Call("press_keys", """{"keys":"ctrl+s"}"""),
    ];

    private const string NoteLine = "open notepad then type buy milk and eggs and then save it | 0.95";

    private static ActionResult Result(Intent intent, ActionStatus status = ActionStatus.Done, string? error = null, bool? verified = true) => new()
    {
        TMs = 20_000, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = intent.SnapshotId,
        Action = intent.Action, Target = intent.Target, Status = status, Verified = verified, Method = ExecMethod.UiAutomation,
        StateBefore = null, StateAfter = null, Error = error, Sensitive = false, Say = null, Undo = null, ExecMs = 1, VerifyMs = 0,
    };

    private static UnderstandData Data(Func<ActConfig, ActConfig>? act = null) => Run.Data with
    {
        Config = Run.Data.Config with
        {
            MaxChainedCommands = 1, // these are about the model's plans, and the app reads such sentences without it since 29 Dec 2026
            Slm = Run.Data.Config.Slm with { GoalAgent = false, GoalLaneSecondLook = false, Planner = PlannerVersion.V1, PlanCache = false },
            Act = (act ?? (a => a))(Run.Data.Config.Act with { OneStepSearch = true }), // off in Run.Data
        },
    };

    private static async Task<(Run Run, Intent First)> Say(Answers assist, string line, UnderstandData? data = null, ScreenSnapshot? on = null)
    {
        var run = new Run(assist: assist, data: data ?? Data());
        run.Screen.SetFieldFocused(false);
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse(line), on ?? run.Screen.Current);
        return (run, Assert.Single(results).intent!);
    }

    private static ScreenSnapshot In(Run run, string process, string name, FocusedField? field = null, params ControlInfo[] controls) =>
        run.Screen.Current with { FocusedApp = new FocusedApp(process, name, name), FocusedField = field, Controls = [.. run.Screen.Current.Controls, .. controls] };

    private static ScreenSnapshot Chrome(Run run) => In(run, "chrome.exe", "Chrome");

    private static ScreenSnapshot Notepad(Run run, string? before = null) =>
        In(run, "notepad.exe", "Notepad", new FocusedField("Text editor", "Document", FieldKind.PlainText, false) { TextBefore = before });

    private static readonly ScriptedClock At = new(20_000);

    private static string? Text(Intent intent) => intent.Args["text"]?.GetValue<string>();

    // ---- One-step web search --------------------------------------------------------------------

    [Fact]
    public async Task A_web_search_is_sent_as_one_step_and_the_plan_reads_the_same()
    {
        var (run, first) = await Say(new Answers(Search), SearchLine);

        ContractSchema.AssertValid(first);
        Assert.Equal(IntentAction.Open, first.Action);
        Assert.Equal("cheap flights to delhi", first.Args["web"]!.GetValue<string>());
        Assert.Equal("chrome", first.Args["app"]!.GetValue<string>());
        Assert.True(first.Args["new_tab"]!.GetValue<bool>());
        Assert.Equal(4, first.Args[SlmEscalation.TogetherArg]!.GetValue<int>());
        Assert.Contains("cheap flights to delhi", first.Args[SlmEscalation.ReadBackArg]!.GetValue<string>(), StringComparison.Ordinal);

        var end = await run.Pipeline.NextStepAsync(Result(first), Chrome(run));
        Assert.Empty(end.Intents);
        Assert.Equal(SayKeys.PlanDone, end.Say!.Key);
        Assert.Equal(4, end.Say.Args["steps"]!.GetValue<int>());
    }

    [Fact]
    public async Task When_the_one_step_types_nothing_the_plans_own_steps_run_without_asking_the_model()
    {
        var assist = new Answers(Search);
        var (run, first) = await Say(assist, SearchLine);

        var sent = Assert.Single((await run.Pipeline.NextStepAsync(Result(first, ActionStatus.Failed, ActionErrors.FieldNotFocused, verified: false), Chrome(run))).Intents);
        Assert.Equal(IntentAction.PressKeys, sent.Action); // the browser is in front already
        var typed = Assert.Single((await run.Pipeline.NextStepAsync(Result(sent), Chrome(run))).Intents);
        Assert.Equal("cheap flights to delhi", Text(typed));
        Assert.Single(assist.Prompts);
    }

    [Fact]
    public async Task With_the_switch_off_the_steps_go_one_by_one()
    {
        var (_, first) = await Say(new Answers(Search), SearchLine, Data(a => a with { OneStepSearch = false }));
        Assert.Equal(IntentAction.OpenApp, first.Action);
    }

    /// <summary>Ours: with the browser in front already, a search that our WebSteps gave its Enter, and a website's address.</summary>
    [Fact]
    public async Task With_a_browser_in_front_the_three_steps_are_one()
    {
        var run = new Run(assist: new Answers(Search[1..]), data: Data());
        run.Screen.SetFieldFocused(false);
        var line = new FakeSpeechSource(new ScriptedClock(10_000)).Parse("new tab type cheap flights to delhi and press enter | 0.95");
        var first = Assert.Single(await run.Pipeline.ProcessAllAsync(line, Chrome(run))).intent!;

        ContractSchema.AssertValid(first);
        Assert.Equal((IntentAction.Open, 3), (first.Action, first.Args[SlmEscalation.TogetherArg]!.GetValue<int>()));
        Assert.Null(first.Args["app"]);
        Assert.Equal(SayKeys.PlanDone, (await run.Pipeline.NextStepAsync(Result(first), Chrome(run))).Say!.Key);
    }

    /// <summary>Ours: with dictation turned off in the app nothing is typed, in one step no more than in four.</summary>
    [Fact]
    public async Task With_dictation_off_a_search_is_not_typed_in_one_step_either()
    {
        var data = Data();
        data = data with { Config = data.Config with { Dictation = data.Config.Dictation with { IsOff = true } } };
        var (run, first) = await Say(new Answers(Search), SearchLine, data);
        Assert.Equal((IntentKind.None, UnderstandPipeline.ReasonDictationOff), (first.Kind, first.Args["reason"]!.GetValue<string>()));
        Assert.False(run.Pipeline.Escalation.AnyQueued);
    }

    [Fact]
    public async Task Typing_in_another_app_is_not_a_web_search()
    {
        var (_, first) = await Say(new Answers(Note), NoteLine);
        Assert.Equal(IntentAction.OpenApp, first.Action);
        Assert.Null(first.Args[SlmEscalation.TogetherArg]);
    }

    // ---- Typing into the field that was clicked -------------------------------------------------

    private static readonly ControlInfo Subject = new("c9", "Subject", "Edit", "Subject", [200, 100, 600, 30], [ControlPattern.Value], true);

    private static async Task<(Run Run, Intent Click)> ClickSubject(UnderstandData? data = null, ControlInfo? subject = null, params SlmToolCall[] more)
    {
        var assist = new Answers([Call("click", """{"name":"Subject"}"""), .. more, Call("type_text", """{"text":"quarterly numbers"}""")]);
        var screen = new Run().Screen;
        screen.SetFieldFocused(false);
        return await Say(assist, (more.Length == 0 ? "click subject and type quarterly numbers" : "click subject then select all and type quarterly numbers") + " | 0.95", data, screen.Current with { Controls = [.. screen.Current.Controls, subject ?? Subject] });
    }

    private static ScreenSnapshot WithSubject(Run run) => run.Screen.Current with { Controls = [.. run.Screen.Current.Controls, Subject] };

    [Fact]
    public async Task Typing_after_a_click_on_a_field_names_the_field()
    {
        var (run, click) = await ClickSubject();
        Assert.Equal("c9", click.Target!.ControlId);

        var typed = Assert.Single((await run.Pipeline.NextStepAsync(Result(click), WithSubject(run))).Intents);
        ContractSchema.AssertValid(typed);
        var into = typed.Args[SlmEscalation.IntoArg]!;
        Assert.Equal("Subject", into["name"]!.GetValue<string>());
        Assert.Equal("Edit", into["control_type"]!.GetValue<string>());
        Assert.True(into["alone"]!.GetValue<bool>());
        Assert.Equal(200, into["rect"]![0]!.GetValue<int>());
    }

    [Fact]
    public async Task Selecting_all_in_between_keeps_the_field()
    {
        var (run, click) = await ClickSubject(more: Call("press_keys", """{"keys":"ctrl+a"}"""));
        var all = Assert.Single((await run.Pipeline.NextStepAsync(Result(click), WithSubject(run))).Intents);
        var typed = Assert.Single((await run.Pipeline.NextStepAsync(Result(all), WithSubject(run))).Intents);
        Assert.NotNull(typed.Args[SlmEscalation.IntoArg]);
    }

    [Fact]
    public async Task With_the_switch_off_or_for_a_button_no_field_is_named()
    {
        foreach (var (data, control) in new (UnderstandData, ControlInfo)[] { (Data(a => a with { CheckField = false }), Subject), (Data(), Subject with { ControlType = "Button" }) })
        {
            var (run, click) = await ClickSubject(data, control);
            var typed = Assert.Single((await run.Pipeline.NextStepAsync(Result(click), WithSubject(run))).Intents);
            Assert.Equal(IntentAction.TypeText, typed.Action);
            Assert.Null(typed.Args[SlmEscalation.IntoArg]);
        }
    }

    // ---- Pause and continue ---------------------------------------------------------------------

    [Fact]
    public async Task A_plan_held_after_a_step_goes_on_with_the_next_one()
    {
        var assist = new Answers(Note);
        var (run, first) = await Say(assist, NoteLine);
        var plans = run.Pipeline.Escalation;

        Assert.True(plans.HasMore(first.IntentId));
        Assert.True(plans.Pause(Result(first), At));
        Assert.False(plans.AnyQueued);
        Assert.Equal((2, 3), (plans.Paused!.Step, plans.Paused.Of));

        var typed = Assert.Single((await run.Pipeline.ResumePlanAsync(Notepad(run))).Intents);
        Assert.Equal("buy milk and eggs", Text(typed));
        Assert.Null(plans.Paused);
        Assert.Single(assist.Prompts); // no second call to the model
    }

    /// <summary>Ours: whoever takes the mouse after the last step was done stops nothing, so there is nothing to pause (27 and 28 Dec 2026).</summary>
    [Fact]
    public async Task Only_a_plan_with_steps_left_has_more()
    {
        var (run, first) = await Say(new Answers(Note), NoteLine);
        var plans = run.Pipeline.Escalation;
        Assert.True(plans.AnyMore);

        var typed = Assert.Single((await run.Pipeline.NextStepAsync(Result(first), Notepad(run))).Intents);
        Assert.True(plans.AnyMore);
        var last = Assert.Single((await run.Pipeline.NextStepAsync(Result(typed), Notepad(run))).Intents);
        Assert.False(plans.AnyMore);
        Assert.True(plans.IsQueued(last.IntentId));
    }

    [Fact]
    public async Task With_another_app_in_front_it_goes_back_first()
    {
        var (run, first) = await Say(new Answers(Note), NoteLine);
        run.Pipeline.Escalation.Pause(Result(first), At);

        var back = Assert.Single((await run.Pipeline.ResumePlanAsync(run.Screen.Current)).Intents); // Outlook
        Assert.Equal(IntentAction.SwitchApp, back.Action);
        Assert.Equal("notepad", back.Args["app"]!.GetValue<string>());

        var typed = Assert.Single((await run.Pipeline.NextStepAsync(Result(back), Notepad(run))).Intents);
        Assert.Equal("buy milk and eggs", Text(typed));
        Assert.Equal(2, typed.Args[SlmEscalation.PlanStepArg]!.GetValue<int>());
    }

    [Fact]
    public async Task When_its_app_cannot_be_brought_back_it_stops_and_says_so()
    {
        var (run, first) = await Say(new Answers(Note), NoteLine);
        run.Pipeline.Escalation.Pause(Result(first), At);
        var back = Assert.Single((await run.Pipeline.ResumePlanAsync(run.Screen.Current)).Intents);

        var end = await run.Pipeline.NextStepAsync(Result(back, ActionStatus.Failed, ActionErrors.AppNotFound), run.Screen.Current);
        Assert.Empty(end.Intents);
        Assert.NotNull(end.Notice);
        Assert.Equal(SayKeys.PlanStopped, end.Say!.Key);
    }

    [Fact]
    public async Task When_going_back_was_blocked_the_plan_stays_paused()
    {
        var (run, first) = await Say(new Answers(Note), NoteLine);
        run.Pipeline.Escalation.Pause(Result(first), At);
        var back = Assert.Single((await run.Pipeline.ResumePlanAsync(run.Screen.Current)).Intents);

        var still = await run.Pipeline.NextStepAsync(Result(back, ActionStatus.Blocked, ActionErrors.KeysHeld), run.Screen.Current);
        Assert.Empty(still.Intents);
        Assert.Equal(SlmEscalation.StillPaused, still.Notice);
        Assert.Equal(2, run.Pipeline.Escalation.Paused!.Step);

        back = Assert.Single((await run.Pipeline.ResumePlanAsync(run.Screen.Current)).Intents);
        still = await run.Pipeline.NextStepAsync(Result(back, ActionStatus.Dropped, verified: null), run.Screen.Current); // "no" to going back
        Assert.Equal(SlmEscalation.StillPausedNoYes, still.Notice);

        var typed = Assert.Single((await run.Pipeline.ResumePlanAsync(Notepad(run))).Intents);
        Assert.Equal("buy milk and eggs", Text(typed));
    }

    // ---- What a session's stops and pauses do to a plan (PlanHold) --------------------------------

    private static readonly SlmToolCall[] OneStep = [Call("open_app", """{"app":"notepad"}""")];

    /// <summary>A plan of three steps is paused; then a command of one step, also from the model, is on its way.</summary>
    private static async Task<(Run Run, PlanHold Hold, Intent Single)> OneStepWhilePaused()
    {
        var (run, first) = await Say(new Answers(Note, OneStep), NoteLine);
        run.Pipeline.Escalation.Pause(Result(first), At);
        var hold = new PlanHold(run.Pipeline.Escalation, At);
        var line = new FakeSpeechSource(new ScriptedClock(15_000)).Parse("could you get the notepad thing up for me then | 0.95");
        var single = Assert.Single(await run.Pipeline.ProcessAllAsync(line, run.Screen.Current)).intent!;
        Assert.True(run.Pipeline.Escalation.IsQueued(single.IntentId));
        Assert.False(run.Pipeline.Escalation.HasMore(single.IntentId));
        return (run, hold, single);
    }

    [Fact]
    public async Task A_said_pause_holds_the_plan_after_its_step_and_is_then_over()
    {
        var (run, first) = await Say(new Answers(Note), NoteLine);
        var hold = new PlanHold(run.Pipeline.Escalation, At);
        Assert.Equal(PauseBy.Nobody, await hold.AfterAsync(Result(first), hold.Generation));

        hold.Ask();
        Assert.Equal(PauseBy.Said, await hold.AfterAsync(Result(first), hold.Generation));
        Assert.NotNull(run.Pipeline.Escalation.Paused);
        Assert.Equal(PauseBy.Nobody, hold.Asked);
    }

    [Fact]
    public async Task Taking_over_holds_a_step_that_was_not_sent_yet()
    {
        var (run, first) = await Say(new Answers(Note), NoteLine);
        var hold = new PlanHold(run.Pipeline.Escalation, At);
        var heardIn = hold.Generation;

        hold.TakeOver(hold: true);
        Assert.True(hold.StoppedSince(heardIn));
        Assert.Equal(PauseBy.TakenOver, await hold.BeforeAsync(first, heardIn));
    }

    [Fact]
    public async Task Moving_the_mouse_after_stop_does_not_bring_the_plan_back()
    {
        var (run, first) = await Say(new Answers(Note), NoteLine);
        var hold = new PlanHold(run.Pipeline.Escalation, At);
        var heardIn = hold.Generation;

        hold.Stop(); // said while the model was thinking: the plan came after it
        hold.TakeOver(hold: true);
        Assert.Equal(PauseBy.Nobody, await hold.BeforeAsync(first, heardIn));
        Assert.Equal(PauseBy.Nobody, await hold.AfterAsync(Result(first), heardIn));
        Assert.Null(run.Pipeline.Escalation.Paused);

        // What is said after the stop can be paused again.
        Assert.Equal(PauseBy.TakenOver, await hold.BeforeAsync(first, hold.Generation));
    }

    [Theory]
    [InlineData(ActionStatus.Done)]
    [InlineData(ActionStatus.Cancelled)]
    public async Task A_command_of_one_step_never_takes_the_paused_plans_place(ActionStatus status)
    {
        var (run, hold, single) = await OneStepWhilePaused();
        hold.TakeOver(hold: true);

        Assert.Equal(PauseBy.Nobody, await hold.AfterAsync(Result(single, status), hold.Generation));
        Assert.Equal(PauseBy.Nobody, await hold.BeforeAsync(single, hold.Generation));
        Assert.False(await hold.QuestionAsync(single));
        Assert.Equal((2, 3), (run.Pipeline.Escalation.Paused!.Step, run.Pipeline.Escalation.Paused.Of));
    }

    [Fact]
    public async Task A_failed_command_is_not_tried_another_way_once_the_mouse_is_taken()
    {
        var (run, hold, single) = await OneStepWhilePaused();
        hold.TakeOver(hold: true);
        var failed = Result(single, ActionStatus.Failed, ActionErrors.AppNotFound, verified: null);

        Assert.Equal(PauseBy.Nobody, await hold.AfterAsync(failed, hold.Generation)); // its result came after the takeover
        Assert.Empty((await run.Pipeline.NextStepAsync(failed, run.Screen.Current)).Intents);
        Assert.NotNull(run.Pipeline.Escalation.Paused);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_command_that_starts_early_takes_the_paused_plans_place_only_with_a_second_step(bool more)
    {
        var whole = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        SlmToolCall[] second = more ? [.. OneStep, Call("type_text", """{"text":"call sam"}""")] : OneStep;
        var (run, first) = await Say(new Answers(Note, second) { Streams = (1, whole) }, NoteLine);
        var plans = run.Pipeline.Escalation;
        plans.Pause(Result(first), At);
        var hold = new PlanHold(plans, At);

        var said = more ? "could you pop open notepad write call sam | 0.95" : "could you get the notepad thing up for me then | 0.95";
        var early = Assert.Single(await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(15_000)).Parse(said), run.Screen.Current)).intent!;
        Assert.True(early.Args["slm_early_start"]!.GetValue<bool>());
        Assert.False(plans.IsLong(early.IntentId)); // not known yet, so the paused plan is kept

        hold.TakeOver(hold: true);
        var holding = hold.AfterAsync(Result(early), hold.Generation);
        Assert.False(holding.IsCompleted);
        whole.SetResult();

        Assert.Equal(more ? PauseBy.TakenOver : PauseBy.Nobody, await holding);
        Assert.Equal((2, more ? 2 : 3), (plans.Paused!.Step, plans.Paused.Of));
    }

    [Fact]
    public async Task A_pause_that_found_no_plan_does_not_hold_the_next_one()
    {
        var (run, first) = await Say(new Answers(Note), NoteLine);
        var hold = new PlanHold(run.Pipeline.Escalation, At);
        hold.Ask();
        hold.ClearIfIdle(asking: false);
        Assert.Equal(PauseBy.Said, hold.Asked); // the plan still runs

        run.Pipeline.Forget(first.IntentId); // it was not sent
        hold.ClearIfIdle(asking: false);
        Assert.Equal(PauseBy.Nobody, hold.Asked);
    }

    [Fact]
    public async Task A_plans_question_that_is_paused_is_asked_again()
    {
        var (run, first) = await Say(new Answers(Note), NoteLine);
        var hold = new PlanHold(run.Pipeline.Escalation, At);
        Assert.True(await hold.QuestionAsync(first));
        Assert.False(run.Pipeline.Escalation.IsQueued(first.IntentId)); // so the question's own end does not end the plan

        var again = Assert.Single((await run.Pipeline.ResumePlanAsync(run.Screen.Current)).Intents);
        Assert.Equal(first.Action, again.Action);
    }

    [Fact]
    public async Task Typing_stopped_part_way_goes_on_where_it_was()
    {
        var assist = new Answers(Note);
        var (run, first) = await Say(assist, NoteLine);
        var typed = Assert.Single((await run.Pipeline.NextStepAsync(Result(first), Notepad(run))).Intents);
        run.Pipeline.Escalation.Pause(Result(typed, ActionStatus.Cancelled, verified: null), At);

        var rest = Assert.Single((await run.Pipeline.ResumePlanAsync(Notepad(run, before: "buy milk"))).Intents);
        Assert.Equal(" and eggs", Text(rest));
        Assert.Single(assist.Prompts);
    }

    [Fact]
    public async Task A_step_stopped_part_way_that_is_not_safe_to_repeat_goes_to_the_model()
    {
        var assist = new Answers(Note, [Call("press_keys", """{"keys":"ctrl+s"}""")]);
        var (run, first) = await Say(assist, NoteLine);
        var typed = Assert.Single((await run.Pipeline.NextStepAsync(Result(first), Notepad(run))).Intents);
        run.Pipeline.Escalation.Pause(Result(typed, ActionStatus.Cancelled, verified: null), At);

        var next = Assert.Single((await run.Pipeline.ResumePlanAsync(Notepad(run))).Intents); // the field does not say what is in it
        Assert.Equal(IntentAction.PressKeys, next.Action);
        Assert.Contains("stopped part-way", assist.Prompts[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_first_step_held_before_it_was_sent_keeps_the_plans_read_back()
    {
        var (run, first) = await Say(new Answers(Note), NoteLine);
        Assert.True(run.Pipeline.Escalation.Pause(first, At));

        var again = Assert.Single((await run.Pipeline.ResumePlanAsync(run.Screen.Current)).Intents);
        Assert.Equal(IntentAction.OpenApp, again.Action);
        Assert.NotEqual(first.IntentId, again.IntentId);
        Assert.Equal(first.Args[SlmEscalation.ReadBackArg]!.GetValue<string>(), again.Args[SlmEscalation.ReadBackArg]!.GetValue<string>());
    }

    [Fact]
    public async Task Dropped_or_switched_off_there_is_nothing_to_go_on_with()
    {
        var (run, first) = await Say(new Answers(Note), NoteLine);
        run.Pipeline.Escalation.Pause(Result(first), At);
        Assert.True(run.Pipeline.Escalation.DropPaused());
        Assert.Empty((await run.Pipeline.ResumePlanAsync(Notepad(run))).Intents);

        var (off, one) = await Say(new Answers(Note), NoteLine, Data(a => a with { PausePlans = false }));
        Assert.False(off.Pipeline.Escalation.Pause(Result(one), At));
        Assert.True(off.Pipeline.Escalation.IsQueued(one.IntentId));
    }

    [Theory]
    [InlineData("buy milk and eggs", "buy milk", " and eggs")]
    [InlineData("buy milk and eggs", "Dear Sam,\rbuy mi", "lk and eggs")]
    [InlineData("buy milk and eggs", "buy milk and eggs", "")]
    [InlineData("buy milk and eggs", "something else", null)]
    [InlineData("buy milk and eggs", "tub", null)] // one letter could be anyone's
    [InlineData("buy milk and eggs", null, null)]
    public void What_is_left_to_type_is_read_from_the_field(string text, string? before, string? left) =>
        Assert.Equal(left, SlmEscalation.LeftToType(text, new FocusedField("Text editor", "Document", FieldKind.PlainText, false) { TextBefore = before }));
}
