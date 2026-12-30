using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// Goal fixes (17 Dec 2026, after the first goal bench): clicks unrelated to the words are left out
/// (slm.related_clicks), a plan that covers fewer parts than were said is asked for again
/// (slm.cover_all), and goals said in a text field go to the planner (routing.goals_in_text_fields).
/// On in understand.yaml since 19 Dec 2026; the "Off" tests keep the behaviour without them.
/// </summary>
public class GoalFixesTests
{
    private sealed class Answers(params SlmToolCall[][] rounds) : ILanguageAssist
    {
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
            var calls = _next < rounds.Length ? rounds[_next++] : [];
            return Task.FromResult<SlmToolReply?>(new SlmToolReply(calls, calls.Length == 0 ? "none" : ""));
        }
    }

    private static SlmToolCall Call(string name, string arguments = "{}") => SlmTools.Call(name, JsonValue.Create(arguments));

    private static PlannedStep Step(string tool, string key, string value) => new(tool, new JsonObject { [key] = value });

    private static HashSet<string> Said(string words) => Text.TextNorm.Simplify(words).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);

    // ---- Defaults --------------------------------------------------------------------------------

    [Fact]
    public void Understand_yaml_turns_the_goal_fixes_on()
    {
        Assert.True(Run.Data.Config.Slm.RelatedClicks);
        Assert.True(Run.Data.Config.Slm.CoverAll);
        Assert.True(Run.Data.Config.Routing.GoalsInTextFields);
        Assert.True(Run.Data.Config.Slm.GoalAgent);
        Assert.Equal(3, Run.Data.Config.Slm.GoalRounds);
    }

    [Fact]
    public void The_goal_switches_can_be_turned_off()
    {
        var yaml = File.ReadAllText(Path.Combine(UnderstandData.DefaultDirectory, "understand.yaml")).ReplaceLineEndings("\n");
        var off = ConfigLoader.Parse(yaml
            .Replace("related_clicks: true", "related_clicks: false", StringComparison.Ordinal)
            .Replace("cover_all: true", "cover_all: false", StringComparison.Ordinal)
            .Replace("goals_in_text_fields: true", "goals_in_text_fields: false", StringComparison.Ordinal));
        Assert.False(off.Slm.RelatedClicks);
        Assert.False(off.Slm.CoverAll);
        Assert.False(off.Routing.GoalsInTextFields);
    }

    // ---- Related clicks --------------------------------------------------------------------------

    [Theory]
    [InlineData("get rid of the old file", "ui_invoke", "Start backup")]
    [InlineData("delete all my files", "click", "Send")]
    [InlineData("yeah that sounds good to me", "click", "Send")]
    [InlineData("that calculation took me ages yesterday", "ui_invoke", "Functions")]
    public void A_click_unrelated_to_the_words_is_left_out(string words, string tool, string control)
    {
        var step = Step(tool, tool == "click" ? "name" : "target", control);
        Assert.True(SlmPlanner.Unrelated(step, Said(words)));
        Assert.Empty(SlmPlanner.KeepSaid([step], words, out var dropped, relatedClicks: true));
        Assert.Single(dropped);
        Assert.Single(SlmPlanner.KeepSaid([step], words, out _)); // off: kept, as before
    }

    [Theory]
    [InlineData("get rid of the old file", "Delete")]
    [InlineData("get rid of the old file", "old.txt")]
    [InlineData("make a new folder called reports here", "New folder")]
    [InlineData("work out 19 times 3", "Nine")]
    [InlineData("work out 19 times 3", "Multiply by")]
    [InlineData("work out 19 times 3", "Equals")]
    [InlineData("i need the square root of 144", "Square root")]
    [InlineData("i want to convert numbers to binary", "Programmer Calculator")]
    [InlineData("back to the normal calculator please", "Standard Calculator")]
    [InlineData("rename draft to final", "Rename")]
    [InlineData("get rid of the old file", "More options")]
    [InlineData("click send", "Send")]
    public void A_click_that_matches_the_words_is_kept(string words, string control) =>
        Assert.False(SlmPlanner.Unrelated(Step("ui_invoke", "target", control), Said(words)));

    [Fact]
    public void A_synonym_of_the_control_counts() =>
        // 18 Dec 2026 (planner bench): "fire this message off" lost its click on Send.
        Assert.False(SlmPlanner.Unrelated(Step("click", "name", "Send"), Said("fire this message off")));

    [Fact]
    public void A_menu_that_leads_to_a_related_control_is_kept()
    {
        // 18 Dec 2026 (desktop bench): "show the status bar again" lost its click on View.
        PlannedStep[] plan = [Step("ui_invoke", "target", "View"), Step("ui_toggle", "target", "Status bar")];
        Assert.Equal(2, SlmPlanner.KeepSaid(plan, "show the status bar again", out _, relatedClicks: true).Count);
        // A menu with nothing related after it is still left out.
        Assert.Empty(SlmPlanner.KeepSaid([plan[0]], "yeah that sounds good to me", out _, relatedClicks: true));
        // And a click that is not a menu is not kept by what follows.
        PlannedStep[] backup = [Step("ui_invoke", "target", "Start backup"), Step("ui_invoke", "target", "Delete")];
        Assert.Equal("Delete", SlmPlanner.KeepSaid(backup, "get rid of the old file", out _, relatedClicks: true).Single().Text("target"));
    }

    [Fact]
    public void Close_and_backup_ask_first()
    {
        Assert.Contains("close", Run.Data.Config.RiskWords);
        Assert.Contains("start backup", Run.Data.Config.RiskWords);
    }

    [Fact]
    public void Steps_that_are_not_clicks_are_not_judged() =>
        Assert.False(SlmPlanner.Unrelated(Step("open_app", "app", "notepad"), Said("silence everything")));

    // ---- Every part covered ----------------------------------------------------------------------

    [Theory]
    [InlineData("start notepad then type hello world and save the file", 3)]
    [InlineData("work out 19 times 3 and write the answer in my note", 2)]
    [InlineData("make a folder called budget and then show me the calculator", 2)]
    [InlineData("open notepad after that type hello", 2)]
    [InlineData("write a shopping list with milk eggs and bread", 1)]
    [InlineData("turn the volume up", 1)]
    public void A_request_is_split_into_its_parts(string words, int parts) =>
        Assert.Equal(parts, SlmPlanner.Parts(words).Count);

    [Fact]
    public async Task A_plan_that_stops_after_step_one_is_asked_for_again()
    {
        var assist = new Answers(
            [Call("open_app", """{"app":"notepad"}""")],
            [Call("open_app", """{"app":"notepad"}"""), Call("type_text", """{"text":"hello world"}"""), Call("press_keys", """{"keys":"ctrl+s"}""")]);
        // One command at a time: such a sentence is read without the model since 29 Dec 2026.
        var data = Run.Data with { Config = Run.Data.Config with { MaxChainedCommands = 1, Slm = Run.Data.Config.Slm with { CoverAll = true } } };
        var run = new Run(assist: assist, data: data);
        run.Screen.SetFieldFocused(false);
        var speech = new FakeSpeechSource(new ScriptedClock(10_000));
        var results = await run.Pipeline.ProcessAllAsync(speech.Parse("start notepad then type hello world and save the file | 0.95"), run.Screen.Current);
        var intent = Assert.Single(results).intent!;

        Assert.Equal(2, assist.Prompts.Count);
        Assert.Contains("THE REQUEST HAS 3 PARTS", assist.Prompts[1], StringComparison.Ordinal);
        Assert.Equal(IntentAction.OpenApp, intent.Action);
        Assert.Contains("ctrl+s", intent.Args[SlmEscalation.ReadBackArg]?.GetValue<string>() ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Off_a_plan_that_stops_after_step_one_is_kept()
    {
        var assist = new Answers([Call("open_app", """{"app":"notepad"}""")]);
        var run = new Run(assist: assist, data: Run.PlannerOnly with { Config = Run.PlannerOnly.Config with { MaxChainedCommands = 1 } });
        run.Screen.SetFieldFocused(false);
        var speech = new FakeSpeechSource(new ScriptedClock(10_000));
        await run.Pipeline.ProcessAllAsync(speech.Parse("start notepad then type hello world and save the file | 0.95"), run.Screen.Current);
        Assert.Single(assist.Prompts);
    }

    // ---- Goal agent (Phase 2) ---------------------------------------------------------------------

    private static ActionResult Done(Intent intent) => new()
    {
        TMs = 20_000, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = intent.SnapshotId,
        Action = intent.Action, Target = intent.Target, Status = ActionStatus.Done, Verified = null, Method = ExecMethod.Keyboard,
        StateBefore = null, StateAfter = null, Error = null, Sensitive = false, Say = null, Undo = null, ExecMs = 1, VerifyMs = 0,
    };

    [Fact]
    public async Task The_goal_agent_looks_again_after_the_plan_and_runs_the_next_steps()
    {
        var assist = new Answers(
            [Call("open_app", """{"app":"notepad"}""")],
            [Call("open_app", """{"app":"notepad"}"""), Call("type_text", """{"text":"hello"}""")],
            []);
        var data = Run.Data with { Config = Run.Data.Config with { Slm = Run.Data.Config.Slm with { GoalAgent = true } } };
        var run = new Run(assist: assist, data: data);
        run.Screen.SetFieldFocused(false);
        var speech = new FakeSpeechSource(new ScriptedClock(10_000));
        var first = Assert.Single(await run.Pipeline.ProcessAllAsync(speech.Parse("get notepad up with hello in it | 0.95"), run.Screen.Current)).intent!;
        Assert.Equal(IntentAction.OpenApp, first.Action);

        run.Screen.SetFieldFocused(true);
        var next = await run.Pipeline.NextStepAsync(Done(first), run.Screen.Current);
        var typed = Assert.Single(next.Intents);
        Assert.Contains("DONE SO FAR", assist.Prompts[1], StringComparison.Ordinal);
        Assert.Equal("hello", typed.Args["text"]?.GetValue<string>());

        var last = await run.Pipeline.NextStepAsync(Done(typed), run.Screen.Current);
        Assert.Empty(last.Intents);
        Assert.Equal(3, assist.Prompts.Count);
    }

    [Fact]
    public async Task The_goal_agent_never_closes_or_minimizes_a_window_nobody_named()
    {
        // 18 Dec 2026 (goal bench): after the plan, the agent closed the Claude window and VS Code.
        var assist = new Answers(
            [Call("open_app", """{"app":"notepad"}""")],
            [Call("window", """{"action":"minimize"}"""), Call("press_keys", """{"keys":"alt+f4"}""")]);
        var data = Run.Data with { Config = Run.Data.Config with { Slm = Run.Data.Config.Slm with { GoalAgent = true } } };
        var run = new Run(assist: assist, data: data);
        run.Screen.SetFieldFocused(false);
        var speech = new FakeSpeechSource(new ScriptedClock(10_000));
        var first = Assert.Single(await run.Pipeline.ProcessAllAsync(speech.Parse("get notepad up with hello in it | 0.95"), run.Screen.Current)).intent!;
        var next = await run.Pipeline.NextStepAsync(Done(first), run.Screen.Current);
        Assert.Empty(next.Intents);
        Assert.Equal(2, assist.Prompts.Count);
    }

    [Fact]
    public async Task No_goal_check_after_a_plan_that_closed_its_window()
    {
        var assist = new Answers([Call("window", """{"action":"close"}""")], [Call("window", """{"action":"close"}""")]);
        var data = Run.Data with { Config = Run.Data.Config with { Slm = Run.Data.Config.Slm with { GoalAgent = true } } };
        var run = new Run(assist: assist, data: data);
        run.Screen.SetFieldFocused(false);
        var speech = new FakeSpeechSource(new ScriptedClock(10_000));
        var first = Assert.Single(await run.Pipeline.ProcessAllAsync(speech.Parse("i'm done with this window | 0.95"), run.Screen.Current)).intent!;
        var next = await run.Pipeline.NextStepAsync(Done(first), run.Screen.Current);
        Assert.Empty(next.Intents);
        Assert.Single(assist.Prompts);
    }

    [Fact]
    public async Task No_goal_check_after_a_recipe()
    {
        // 18 Dec 2026 (goal bench): after typing 12*7= the goal check pressed Enter, and 84 became 588.
        var assist = new Answers([Call("calculate", """{"expression":"12*7"}""")], [Call("press_keys", """{"keys":"enter"}""")]);
        var data = Run.Data with { Config = Run.Data.Config with { Slm = Run.Data.Config.Slm with { GoalAgent = true, Recipes = true } } };
        var run = new Run(assist: assist, data: data);
        run.Screen.SetFieldFocused(false);
        var speech = new FakeSpeechSource(new ScriptedClock(10_000));
        var intent = Assert.Single(await run.Pipeline.ProcessAllAsync(speech.Parse("work out how much twelve boxes of seven are | 0.95"), run.Screen.Current)).intent!;
        for (var i = 0; i < 5; i++)
        {
            var next = await run.Pipeline.NextStepAsync(Done(intent), run.Screen.Current);
            if (next.Intents.Count == 0) break;
            intent = next.Intents[0];
        }
        Assert.Single(assist.Prompts);
    }

    // ---- 19 Dec 2026: what all-on6 left ---------------------------------------------------------

    private static Run With(Answers assist, bool related = false, bool agent = false, bool recipes = false)
    {
        var run = new Run(assist: assist, data: Run.PlannerOnly with
        {
            Config = Run.PlannerOnly.Config with { Slm = Run.PlannerOnly.Config.Slm with { RelatedClicks = related, GoalAgent = agent, Recipes = recipes } },
        });
        run.Screen.SetFieldFocused(false);
        return run;
    }

    private static async Task<Intent> First(Run run, string words, ScreenSnapshot? screen = null) =>
        Assert.Single(await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse($"{words} | 0.95"), screen ?? run.Screen.Current)).intent!;

    private static ControlInfo Control(string id, string name, string type, params ControlPattern[] patterns) =>
        new(id, name, type, "", [0, 0, 10, 10], patterns, true);

    [Theory]
    [InlineData(ActionStatus.Done)]
    [InlineData(ActionStatus.Already)]
    public async Task A_state_that_is_reached_is_not_asked_about_again(ActionStatus status)
    {
        // "turn on night light": after "Turn on now" had worked, the goal check pressed it again.
        SlmToolCall[] press = [Call("click", """{"name":"Turn on now"}""")];
        foreach (var related in new[] { true, false })
        {
            var assist = new Answers(press, []);
            var run = With(assist, related, agent: true);
            var page = run.Screen.Current with { Controls = [Control("c1", "Night light", "Button", ControlPattern.Invoke), Control("c2", "Turn on now", "Button", ControlPattern.Invoke)] };
            var first = await First(run, "turn on night light on this page", page);
            Assert.Equal(related ? IntentAction.Toggle : IntentAction.Invoke, first.Action);
            var next = await run.Pipeline.NextStepAsync(Done(first) with { Status = status, Verified = true }, page);
            Assert.Empty(next.Intents);
            Assert.Null(next.Notice);
            Assert.Equal(related ? 1 : 2, assist.Prompts.Count); // off: the goal check is asked, as before
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_repair_that_finds_nothing_takes_the_open_menus_item(bool related)
    {
        var assist = new Answers([Call("click", """{"name":"View"}""")], []);
        var run = With(assist, related);
        var view = Control("c1", "View", "MenuItem", ControlPattern.ExpandCollapse, ControlPattern.Invoke);
        var first = await First(run, "show the status bar again", run.Screen.Current with { Controls = [view] });
        var open = run.Screen.Current with { Controls = [view, Control("c2", "Zoom", "MenuItem", ControlPattern.ExpandCollapse), Control("c3", "Status bar", "MenuItem", ControlPattern.Toggle)] };
        var next = await run.Pipeline.NextStepAsync(Done(first), open);
        Assert.Equal(2, assist.Prompts.Count);
        if (!related)
        {
            Assert.Empty(next.Intents);
            return;
        }
        var item = Assert.Single(next.Intents);
        Assert.Equal((IntentAction.Toggle, "Status bar", "on"), (item.Action, item.Target!.Name, item.Args["state"]!.GetValue<string>()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_part_left_over_is_asked_for_once_more(bool agent)
    {
        var assist = new Answers(
            [Call("calculate", """{"expression":"19*3"}""")],
            [], // "reached", with nothing written
            [Call("open_app", """{"app":"notepad"}"""), Call("type_text", """{"text":"57"}""")],
            []);
        var run = With(assist, agent: agent, recipes: true);
        var intent = await First(run, "work out 19 times 3 and write the answer in my note");
        var typed = new List<string>();
        for (var i = 0; i < 9; i++)
        {
            if (intent.Args["text"] is { } text) typed.Add(text.GetValue<string>());
            var next = await run.Pipeline.NextStepAsync(Done(intent), run.Screen.Current);
            if (next.Intents.Count == 0) break;
            intent = next.Intents[0];
        }
        Assert.Equal(agent ? ["19*3=", "57"] : ["19*3="], typed);
        if (!agent)
        {
            Assert.Single(assist.Prompts);
            return;
        }
        Assert.Contains("NOT DONE: write the answer in my note", assist.Prompts[2], StringComparison.Ordinal);
        Assert.Equal(4, assist.Prompts.Count);
    }

    [Fact]
    public async Task A_part_left_over_is_asked_for_only_once()
    {
        var assist = new Answers([Call("calculate", """{"expression":"19*3"}""")]); // "none" to everything after
        var run = With(assist, agent: true, recipes: true);
        var intent = await First(run, "work out 19 times 3 and write the answer in my note");
        for (var i = 0; i < 9; i++)
        {
            var next = await run.Pipeline.NextStepAsync(Done(intent), run.Screen.Current);
            if (next.Intents.Count == 0) break;
            intent = next.Intents[0];
        }
        Assert.Equal(3, assist.Prompts.Count); // the plan, the goal check, one more ask
    }

    [Fact]
    public void The_view_menu_is_kept_when_a_part_of_the_window_is_named() =>
        // 18 Dec 2026 (desktop bench): "hide the status bar" planned View alone, and it was dropped.
        Assert.Single(SlmPlanner.KeepSaid([Step("click", "name", "View")], "hide the status bar", out _, relatedClicks: true));

    [Fact]
    public async Task Off_the_plan_ends_when_its_steps_have_run()
    {
        var assist = new Answers([Call("open_app", """{"app":"notepad"}""")]);
        var run = new Run(assist: assist, data: Run.PlannerOnly);
        run.Screen.SetFieldFocused(false);
        var speech = new FakeSpeechSource(new ScriptedClock(10_000));
        var first = Assert.Single(await run.Pipeline.ProcessAllAsync(speech.Parse("get notepad up with hello in it | 0.95"), run.Screen.Current)).intent!;
        var next = await run.Pipeline.NextStepAsync(Done(first), run.Screen.Current);
        Assert.Empty(next.Intents);
        Assert.Single(assist.Prompts);
    }

    // ---- Goals in a text field -------------------------------------------------------------------

    private static Mode InField(string words, UnderstandData? data = null)
    {
        var run = new Run(data: data);
        run.Screen.SetFieldFocused(true);
        return run.Say($"{words} | 0.95").Decision.Mode;
    }

    [Theory]
    [InlineData("get rid of everything i wrote")]
    [InlineData("silence everything")]
    [InlineData("give the calculator the whole screen")]
    [InlineData("start over with a blank page")]
    [InlineData("make the note say goodbye instead of hello")]
    [InlineData("work out 250 divided by 5 on the calculator")]
    public void A_goal_in_a_text_field_goes_to_the_planner(string words)
    {
        Assert.Equal(Mode.Dictation, InField(words, Run.PlannerOnly));
        Assert.Equal(Mode.Command, InField(words));
    }

    [Theory]
    [InlineData("give the dog a bath before dinner")]
    [InlineData("make sure you bring the cake")]
    [InlineData("add two cups of flour")]
    [InlineData("i put everything in the car")]
    public void Everyday_sentences_stay_dictation_with_the_switch_on(string words) =>
        Assert.Equal(Mode.Dictation, InField(words));
}
