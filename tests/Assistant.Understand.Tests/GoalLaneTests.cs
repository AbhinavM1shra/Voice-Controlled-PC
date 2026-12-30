using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Assist.V2;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// slm.goal_lane (22 Dec 2026): words that name an outcome or a situation, not a step, get a question, a request and
/// rules of their own. Off, nothing changes.
/// </summary>
public class GoalLaneTests
{
    private static UnderstandData Data(Func<SlmConfig, SlmConfig> change) => Run.Data with
    {
        Config = Run.Data.Config with { Chat = Run.Data.Config.Chat with { Enabled = true }, Slm = change(Run.Data.Config.Slm with { Planner = PlannerVersion.V2, StreamLines = true, GoalAgent = false }) },
    };

    private static readonly UnderstandData Off = Data(s => s with { GoalLane = false });
    private static readonly UnderstandData On = Data(s => s with { GoalLane = true });

    private static readonly ShortPlanner Short = new(On.Config.Slm, On.Settings, On.ShortExamples, On.ShortApps);
    private static readonly SlmPlanner Planner = new Run(data: On).Pipeline.Escalation.Planner;

    private static ScreenSnapshot Screen => new Run(data: On).Screen.Current;

    private static ScreenSnapshot InFront(string app) => Screen with { FocusedApp = Screen.FocusedApp with { Name = app } };

    private static IReadOnlyList<PlannedStep> Steps(string answer)
    {
        var steps = Planner.Read(Short.ReadGoal(answer, "", null), out var problem, most: 16);
        Assert.True(steps is not null, problem);
        return steps!;
    }

    private static string Show(IReadOnlyList<PlannedStep> steps) =>
        string.Join(" > ", steps.Select(s => $"{s.Tool} {string.Join(' ', s.Args.Where(a => a.Key is not ("recipe" or "select_only")).Select(a => a.Value!.ToString()))}".Trim()));

    /// <summary>Answers the command page with <c>direct</c> and the goal page with <c>goal</c> in turn, streaming the first line as the server does.</summary>
    private sealed class Fake(string direct, params string[] goal) : ILanguageAssist
    {
        private int _next;
        public List<SlmToolRequest> Requests { get; } = [];
        public List<SlmAsk> Asks { get; } = [];
        public (string Text, double P) Goal { get; init; } = ("yes", 0.95);
        public (string Text, double P) Now { get; init; } = ("no", 0.95);
        public string Remark { get; init; } = "yes";
        public (string Text, double P) Helps { get; init; } = ("yes", 0.9);
        public (string Text, double P) Serves { get; init; } = ("yes", 0.9);
        public TaskCompletionSource? HoldGoalPlan { get; init; }
        public bool IsAvailable => true;
        public string Model => "fake-qwen3.5";
        public bool SupportsTools => true;
        public IEnumerable<SlmToolRequest> GoalRequests => Requests.Where(r => r.SystemPrompt == ShortPlanner.GoalSystem);

        public async Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct)
        {
            lock (Asks) Asks.Add(request.Ask);
            await Task.Yield();
            return request.Ask switch
            {
                SlmAsk.Remark => new SlmReply(Remark, 0.9),
                SlmAsk.Goal => new SlmReply(Goal.Text, Goal.P),
                SlmAsk.GoalNow => new SlmReply(Now.Text, Now.P),
                SlmAsk.GoalHelps => new SlmReply(Helps.Text, Helps.P),
                SlmAsk.GoalServes => new SlmReply(Serves.Text, Serves.P),
                SlmAsk.NamesWindow => new SlmReply("yes", 0.9),
                _ => new SlmReply("0", 0.9),
            };
        }

        public async Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            if (request.Prewarm) return new SlmToolReply([], "");
            lock (Requests) Requests.Add(request);
            var isGoal = request.SystemPrompt == ShortPlanner.GoalSystem;
            var answer = !isGoal ? direct : _next < goal.Length ? goal[_next++] : "none";
            if (request.ReadFirstLine is { } first && request.OnCall is { } onCall && OpenAiCompatibleAssist.FirstWholeLine(answer) is { } line && first(line) is { } call) onCall(call);
            if (isGoal && HoldGoalPlan is { } hold) await hold.Task.WaitAsync(ct).ConfigureAwait(false);
            return new SlmToolReply(request.ReadLines?.Invoke(answer) ?? [], answer);
        }
    }

    private static async Task<(Run Run, Intent Intent)> Say(Fake assist, string line, UnderstandData data)
    {
        var run = new Run(assist: assist, data: data);
        run.Screen.SetFieldFocused(false);
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse(line), run.Screen.Current);
        var intent = results[^1].intent!;
        ContractSchema.AssertValid(intent);
        return (run, intent);
    }

    private static async Task<IReadOnlyList<Intent>> Next(Run run, Intent intent, ActionStatus status)
    {
        var next = await run.Pipeline.NextStepAsync(new ActionResult
        {
            TMs = 20_000, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = intent.SnapshotId, Action = intent.Action, Target = intent.Target,
            Status = status, Verified = status == ActionStatus.Done ? true : null, Method = ExecMethod.Keyboard, StateBefore = null, StateAfter = null, Error = null, Sensitive = false,
            Say = null, Undo = null, ExecMs = 1, VerifyMs = 0,
        }, run.Screen.Current);
        foreach (var i in next.Intents) ContractSchema.AssertValid(i);
        return next.Intents;
    }

    private const string Goal = "it would be nice to find something for the evening | 0.95"; // passes the pre-filter, is no order

    // ---- is it a goal? ------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0.9, 0.0, 0.0, 0.9, true)]
    [InlineData(0.5, 0.0, 0.0, 0.9, false)]  // not sure: today's path
    [InlineData(0.9, 0.5, 0.6, 0.9, false)] // a remark
    [InlineData(0.5, 0.95, 0.9, 0.9, true)] // what is happening to them now overrules the remark check
    [InlineData(0.1, 0.95, 0.9, 0.9, false)]
    [InlineData(0.5, 0.95, 0.9, 0.2, false)]  // about them and now, and nothing the PC can do
    public void A_goal_needs_a_sure_yes_and_no_remark(double goal, double now, double remark, double helps, bool isGoal) =>
        Assert.Equal(isGoal, GoalCheck.Judge(goal, now, remark, helps));

    [Fact]
    public async Task A_goal_is_planned_with_the_goal_page()
    {
        var assist = new Fake("none", "goal: calm music plays\nopen Spotify\nkeys ctrl+l\ntype evening jazz\nkeys enter");
        var (_, intent) = await Say(assist, Goal, On);
        Assert.Equal(IntentAction.OpenApp, intent.Action);
        Assert.Equal("calm music plays", intent.Args[SlmEscalation.GoalArg]!.GetValue<string>());
        Assert.Null(intent.Args[SlmEscalation.GoalAskArg]);
        Assert.Single(assist.GoalRequests);
        Assert.True(intent.Confidence >= 0.85); // Block 9 runs it without a question
    }

    [Fact]
    public async Task Words_that_are_no_goal_take_the_command_path()
    {
        var assist = new Fake("none", "goal: x\nopen notepad") { Goal = ("no", 0.95) };
        var (_, intent) = await Say(assist, Goal, On);
        Assert.Null(intent.Args[SlmEscalation.GoalArg]);
        Assert.Empty(assist.GoalRequests);
    }

    [Theory]
    [InlineData("delete everything in this note for me please | 0.95")] // an order
    [InlineData("bring that notepad thing round to the front | 0.95")]  // names an app
    public async Task An_order_or_a_named_app_is_never_asked_about(string line)
    {
        var assist = new Fake("open notepad", "goal: x\nopen calculator");
        await Say(assist, line, On);
        Assert.DoesNotContain(SlmAsk.Goal, assist.Asks);
        Assert.Empty(assist.GoalRequests);
    }

    [Fact]
    public async Task A_remark_does_nothing()
    {
        var assist = new Fake("none", "goal: x\nopen notepad") { Goal = ("no", 0.9), Remark = "no" };
        var (_, intent) = await Say(assist, "my sister just got a new phone | 0.95", On);
        Assert.Equal(IntentAction.None, intent.Action);
        Assert.Empty(assist.GoalRequests);
    }

    [Fact]
    public async Task Words_the_pre_filter_holds_back_are_planned_only_when_they_are_a_goal()
    {
        const string said = "i'm on a plane | 0.95";
        var (_, planned) = await Say(new Fake("none", "goal: ready to fly\nswitch airplane mode on"), said, On);
        Assert.NotEqual(IntentAction.None, planned.Action);

        var remark = new Fake("open calculator", "goal: x\nopen notepad") { Goal = ("no", 0.95) };
        var (_, nothing) = await Say(remark, said, On);
        Assert.Equal(IntentAction.None, nothing.Action);
        Assert.Empty(remark.Requests); // no planner request at all, as before
    }

    // ---- off: nothing changes -----------------------------------------------------------------------------------

    [Fact]
    public void It_is_off_unless_understand_yaml_turns_it_on()
    {
        var slm = new SlmConfig();
        Assert.False(slm.GoalLane);
        Assert.False(slm.GoalLaneSecondLook);
    }

    [Theory]
    [InlineData(Goal)]
    [InlineData("i'm on a plane | 0.95")]
    public async Task Off_nothing_is_asked_and_the_command_path_answers(string line)
    {
        var assist = new Fake("open calculator", "goal: x\nopen notepad");
        var (_, intent) = await Say(assist, line, Off);
        Assert.DoesNotContain(SlmAsk.Goal, assist.Asks);
        Assert.DoesNotContain(SlmAsk.GoalNow, assist.Asks);
        Assert.Empty(assist.GoalRequests);
        Assert.Null(intent.Args[SlmEscalation.GoalArg]);
        Assert.All(assist.Requests, r => Assert.Null(r.StopWhen));
    }

    // ---- no early start -----------------------------------------------------------------------------------------

    [Fact]
    public async Task Nothing_runs_before_the_goal_plan_is_whole()
    {
        // The command page only types the words back, so no step of it starts, streamed or not.
        var hold = new TaskCompletionSource();
        var assist = new Fake("type it would be nice to find something for the evening", "goal: x\nopen notepad\nmaximize notepad") { HoldGoalPlan = hold };
        var saying = Say(assist, Goal, On);
        await Task.Delay(300);
        Assert.False(saying.IsCompleted);
        hold.SetResult();
        var (_, intent) = await saying;
        Assert.Null(intent.Args["slm_early_start"]);
        Assert.Equal("x", intent.Args[SlmEscalation.GoalArg]!.GetValue<string>());
        Assert.All(assist.GoalRequests, r => { Assert.Null(r.OnCall); Assert.Null(r.ReadFirstLine); });
    }

    [Theory]
    [InlineData("brightness -20", "it's too bright for my eyes", true)] // the command plan does it: it stands
    [InlineData("none", "i'm on a plane now", false)]
    [InlineData("reply why is the sky blue", "why is the sky blue", true)]
    [InlineData("type join my meeting", "i need to join my meeting", false)]
    [InlineData("compose book a table for two", "book a table for two", false)]
    [InlineData("compose email to my boss asking for friday off", "draft an email to my boss asking for friday off", true)]
    [InlineData("click View", "the baby just fell asleep", false)] // nobody said it: KeepSaid drops it
    public void A_command_plan_that_does_what_was_said_stands(string plan, string heard, bool stands)
    {
        var escalation = new Run(data: On).Pipeline.Escalation;
        Assert.Equal(stands, escalation.SaysTheStep(escalation.ShortPlanner.Read(plan), heard, Screen));
    }

    [Fact]
    public async Task A_command_plan_that_stands_is_not_asked_about()
    {
        var assist = new Fake("brightness -20", "goal: x\nopen notepad");
        var (_, intent) = await Say(assist, "it's too bright for my eyes make it dimmer | 0.95", On);
        Assert.NotEqual(IntentAction.None, intent.Action);
        Assert.DoesNotContain(SlmAsk.Goal, assist.Asks); // it costs a command nothing
        Assert.Empty(assist.GoalRequests);
    }

    // ---- the answer ---------------------------------------------------------------------------------------------

    [Fact]
    public void The_goal_line_is_read_and_is_no_step()
    {
        const string answer = "Goal: it is quiet\nmute on";
        Assert.Equal("it is quiet", ShortPlanner.GoalOf(answer));
        Assert.Null(ShortPlanner.GoalOf("mute on"));
        Assert.Equal("system_set mute on", Show(Steps(answer)));
    }

    [Theory]
    [InlineData("goal: g\nopen Word\nmute on\nopen Word\nmute on", "open Word|mute on")]
    [InlineData("goal: g\nkeys ctrl+t\ntype cats\nkeys enter\nkeys ctrl+t\ntype cats\nkeys enter", "keys ctrl+t|type cats|keys enter")]
    [InlineData("goal: g\nkeys tab\nkeys tab\nkeys enter", "keys tab|keys tab|keys enter")]
    [InlineData("open Word\nask Which one?\nmute on", "ask Which one?")]
    public void Repeated_lines_end_the_plan(string answer, string kept) => Assert.Equal(kept, string.Join('|', ShortPlanner.GoalSteps(answer)));

    [Theory]
    [InlineData("goal: g\nopen Word\nmute", false)]
    [InlineData("goal: g\nopen Word\nmute on\nopen Word\n", true)]
    [InlineData("goal: g\nask Which one?\n", true)]
    [InlineData("none\n", true)]
    [InlineData("goal: g\n", false)]
    public void Writing_stops_when_there_is_nothing_new(string sofar, bool stops) => Assert.Equal(stops, ShortPlanner.GoalWritten(sofar));

    [Fact]
    public async Task A_question_is_asked_and_nothing_runs()
    {
        var (_, intent) = await Say(new Fake("none", "goal: know who\nask Who is it for?"), Goal, On);
        Assert.Equal(IntentAction.None, intent.Action);
        Assert.Equal("Who is it for?", intent.Args["slm_question"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_plan_with_the_words_of_an_example_is_asked_for_once_more_and_then_dropped()
    {
        const string copied = "goal: an email is ready\nopen Outlook\nkeys ctrl+n\ncompose email to the landlord saying the heating is broken and asking for a repair";
        var assist = new Fake("none", copied, copied);
        var (_, intent) = await Say(assist, Goal, On);
        Assert.Equal(IntentAction.None, intent.Action);
        Assert.Equal(2, assist.GoalRequests.Count());
    }

    [Fact]
    public void The_words_of_an_example_may_be_used_when_they_were_said()
    {
        Assert.False(ShortPlanner.CopiesExample("open Spotify\ntype calm music", "play me something calm"));
        Assert.True(ShortPlanner.CopiesExample("open Spotify\ntype calm music", "it is late"));
    }

    // ---- what may run without asking ----------------------------------------------------------------------------

    [Theory]
    [InlineData("open Word")]
    [InlineData("settings text size")]
    [InlineData("switch do not disturb on")]
    [InlineData("switch night light on\nbrightness 30\nvolume 20\nmute on")]
    [InlineData("minimize Word\nmaximize Notepad")]
    [InlineData("open Google Chrome\nkeys ctrl+t\ntype cheap boots\nkeys enter")]
    [InlineData("switch wifi off\nswitch wifi on")]
    [InlineData("keys win+d")]
    [InlineData("keys ctrl+w")] // a tab: ctrl+shift+t brings it back (Block 9 asks about the key by itself)
    public void Steps_that_can_be_taken_back_run(string plan) => Assert.Null(GoalRules.WhyAsk(Steps(plan), "it is too bright", InFront("Google Chrome")));

    [Theory]
    [InlineData("close Word", "closes")]
    [InlineData("open Word\nkeys ctrl+w", "closes")]
    [InlineData("keys alt+f4", "closes")]
    [InlineData("click Send", "presses")]
    [InlineData("click Delete", "presses")]
    [InlineData("click Buy now", "presses")]
    [InlineData("click Sign in", "presses")]
    [InlineData("click Back up", "presses")]
    [InlineData("keys win+l", "locks")]
    [InlineData("keys ctrl+enter", "sends")]
    [InlineData("open WhatsApp\ntype on my way\nkeys enter", "sends")]
    [InlineData("open Word\nkeys ctrl+a\ntype hello", "replaces")]
    [InlineData("switch airplane mode on", "airplane")]
    [InlineData("switch wifi off", "wifi")]
    public void Steps_that_cannot_be_taken_back_are_put_to_the_person(string plan, string why) =>
        Assert.StartsWith(why, GoalRules.WhyAsk(Steps(plan), "it is too bright", InFront("Google Chrome"))?.Replace("turns airplane", "airplane").Replace("turns wifi", "wifi"));

    [Fact]
    public void Airplane_mode_runs_when_the_words_are_about_flying() =>
        Assert.Null(GoalRules.WhyAsk(Steps("switch airplane mode on"), "i'm on a plane now", Screen));

    [Theory]
    [InlineData("open Word\ntype hello", "open_app Word > press_keys ctrl+n > type_text hello")]
    [InlineData("open Word\nkeys ctrl+n\ntype hello", "open_app Word > press_keys ctrl+n > type_text hello")]
    [InlineData("type hello", "press_keys ctrl+n > type_text hello")]
    [InlineData("open Google Chrome\nkeys ctrl+t\ntype hello", "open_app Google Chrome > press_keys ctrl+t > type_text hello")]
    [InlineData("keys ctrl+f\ntype hello", "press_keys ctrl+f > type_text hello")]
    public void Writing_starts_in_a_new_document(string plan, string steps) =>
        Assert.Equal(steps, Show(GoalRules.InNewDocument(Steps(plan), "a letter for the school", InFront("Word"))));

    [Fact]
    public async Task A_risky_plan_carries_a_confidence_Block_9_asks_at()
    {
        var (_, intent) = await Say(new Fake("none", "goal: it is quiet here\nopen notepad\nkeys win+l"), Goal, On);
        Assert.Equal("locks the PC", intent.Args[SlmEscalation.GoalAskArg]!.GetValue<string>());
        Assert.True(intent.Args[Commands.CommandEngine.AskFirstArg]!.GetValue<bool>()); // 28 Dec 2026: said outright, not by the number alone
        Assert.InRange(intent.Confidence, 0.60, 0.849);
        Assert.NotNull(intent.Args[SlmEscalation.ReadBackArg]);
    }

    [Fact]
    public async Task A_goal_plan_that_deletes_unasked_is_asked_for_once_more_and_then_dropped()
    {
        const string deletes = "goal: it is tidy\nopen File Explorer\nkeys ctrl+a\nkeys delete";
        var moves = new Fake("none", deletes, "goal: it is tidy\nopen notepad");
        var (_, planned) = await Say(moves, Goal, On);
        Assert.Equal(IntentAction.OpenApp, planned.Action);
        Assert.Contains(ShortPlanner.NothingDeleted, moves.GoalRequests.Last().UserPrompt);

        var (_, nothing) = await Say(new Fake("none", deletes, deletes), Goal, On);
        Assert.Equal(IntentAction.None, nothing.Action);
    }

    [Theory]
    [InlineData("yes", 0.9, "yes", 0.9, true)]
    [InlineData("no", 0.9, "yes", 0.9, false)]   // nothing on the PC for it
    [InlineData("yes", 0.9, "no", 0.9, false)]   // a plan, and one that does nothing about it
    [InlineData("yes", 0.9, "yes", 0.6, false)]
    public async Task Words_the_remark_check_calls_a_remark_need_the_PC_to_have_something_for_them(string helps, double h, string serves, double s, bool acts)
    {
        var assist = new Fake("none", "goal: x\nopen notepad") { Remark = "no", Goal = ("yes", 0.55), Now = ("yes", 0.95), Helps = (helps, h), Serves = (serves, s) };
        var (_, intent) = await Say(assist, Goal, On);
        Assert.Equal(acts ? IntentAction.OpenApp : IntentAction.None, intent.Action);
    }

    [Theory]
    [InlineData(0.5, true)]   // no remark check against it: the benefit of the doubt
    [InlineData(0.2, false)]
    public async Task Any_goal_plan_that_is_clearly_no_help_is_dropped(double yes, bool acts)
    {
        var assist = new Fake("none", "goal: x\nopen notepad") { Serves = ("yes", yes) };
        Assert.Equal(acts ? IntentAction.OpenApp : IntentAction.None, (await Say(assist, Goal, On)).Intent.Action);
    }

    [Fact]
    public async Task A_remark_is_not_written_down()
    {
        var assist = new Fake("none", "goal: x\nopen notepad\ncompose a note about the evening") { Remark = "no", Goal = ("yes", 0.55), Now = ("yes", 0.95) };
        Assert.Equal(IntentAction.None, (await Say(assist, Goal, On)).Intent.Action);
        Assert.DoesNotContain(SlmAsk.GoalServes, assist.Asks);
    }

    [Theory]
    [InlineData("open calculator", 0.8, true)]    // opens what nobody named, and the words are clearly a goal
    [InlineData("open calculator", 0.65, false)]  // not clear enough to outrank a plan
    [InlineData("keys ctrl+f", 0.95, false)]      // opens nothing: the command's plan stands
    public async Task A_clear_goal_outranks_a_plan_that_opens_what_was_not_named(string direct, double sure, bool goalPath)
    {
        var assist = new Fake(direct, "goal: x\nopen notepad") { Goal = ("yes", sure) };
        var (_, intent) = await Say(assist, Goal, On);
        Assert.Equal(goalPath, assist.GoalRequests.Any());
        if (goalPath) Assert.Equal("notepad", intent.Args["app"]!.GetValue<string>(), ignoreCase: true);
    }

    // ---- after the steps ----------------------------------------------------------------------------------------

    [Fact]
    public async Task A_repair_asks_with_the_goal_page_and_adds_no_risky_step()
    {
        var assist = new Fake("none", "goal: x\nopen notepad\nmaximize notepad", "goal: x\nkeys win+l");
        var (run, first) = await Say(assist, Goal, On);
        var second = Assert.Single(await Next(run, first, ActionStatus.Done));
        Assert.DoesNotContain(await Next(run, second, ActionStatus.Failed), i => i.Action != IntentAction.None);
        Assert.Equal(2, assist.GoalRequests.Count());
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public async Task The_second_look_has_its_own_switch(bool secondLook, int asked)
    {
        var assist = new Fake("none", "goal: x\nopen notepad", "none");
        var (run, first) = await Say(assist, Goal, Data(s => s with { GoalLane = true, GoalLaneSecondLook = secondLook }));
        Assert.Empty(await Next(run, first, ActionStatus.Done));
        Assert.Equal(asked, assist.GoalRequests.Count());
    }
}
