using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// 23 Dec 2026 (act.same_named, act.check_picture): several controls with one name, and one more look by the
/// model when a plan's last click changed nothing on the screen.
/// </summary>
public class SecondLookTests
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

    private static ActionResult Done(Intent intent, bool? verified) => new()
    {
        TMs = 20_000, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = intent.SnapshotId,
        Action = intent.Action, Target = intent.Target, Status = ActionStatus.Done, Verified = verified, Method = ExecMethod.UiAutomation,
        StateBefore = null, StateAfter = null, Error = null, Sensitive = false, Say = null, Undo = null, ExecMs = 1, VerifyMs = 0,
    };

    private static UnderstandData Data(PlannerVersion planner = PlannerVersion.V1) => Run.Data with
    {
        Config = Run.Data.Config with { Slm = Run.Data.Config.Slm with { GoalAgent = false, GoalLaneSecondLook = false, Planner = planner } },
    };

    private static async Task<(Run Run, Intent First)> Say(Answers assist, string line, UnderstandData? data = null)
    {
        var run = new Run(assist: assist, data: data ?? Data());
        run.Screen.SetFieldFocused(false);
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse(line), run.Screen.Current);
        var first = Assert.Single(results).intent!;
        Assert.Equal(IntentAction.Invoke, first.Action);
        return (run, first);
    }

    // ---- The second look ------------------------------------------------------------------------

    [Fact]
    public async Task A_last_click_that_changed_something_ends_the_plan_without_another_look()
    {
        var assist = new Answers([Call("click", """{"name":"Send"}""")]);
        var (run, first) = await Say(assist, "please send this on its way | 0.95");

        var next = await run.Pipeline.NextStepAsync(Done(first, verified: true), run.Screen.Current);

        Assert.Empty(next.Intents);
        Assert.Equal(SayKeys.PlanDone, next.Say!.Key);
        Assert.Null(next.Say.Args["unchanged"]);
        Assert.Single(assist.Prompts);
    }

    [Fact]
    public async Task A_last_click_that_changed_nothing_gets_one_look_and_the_ending_says_so()
    {
        var assist = new Answers([Call("click", """{"name":"Send"}""")], []);
        var (run, first) = await Say(assist, "please send this on its way | 0.95");

        var next = await run.Pipeline.NextStepAsync(Done(first, verified: false), run.Screen.Current, unchanged: true);

        Assert.Equal(2, assist.Prompts.Count);
        Assert.Contains("nothing on the screen changed", assist.Prompts[1], StringComparison.Ordinal);
        Assert.Empty(next.Intents);
        Assert.Equal(SayKeys.PlanDone, next.Say!.Key); // not a failure
        Assert.True(next.Say.Args["unchanged"]!.GetValue<bool>());
    }

    [Fact]
    public async Task What_the_second_look_finds_is_run_and_there_is_no_third()
    {
        var assist = new Answers(
            [Call("click", """{"name":"Send"}""")],
            [Call("click", """{"name":"Sent Items"}""")],
            [Call("click", """{"name":"Send"}""")]);
        var data = Data();
        data = data with { Config = data.Config with { Slm = data.Config.Slm with { RelatedClicks = false } } };
        var (run, first) = await Say(assist, "please send this on its way | 0.95", data);

        var another = Assert.Single((await run.Pipeline.NextStepAsync(Done(first, verified: false), run.Screen.Current, unchanged: true)).Intents);
        Assert.Equal("c3", another.Target!.ControlId);

        var end = await run.Pipeline.NextStepAsync(Done(another, verified: false), run.Screen.Current, unchanged: true);
        Assert.Empty(end.Intents);
        Assert.True(end.Say!.Args["unchanged"]!.GetValue<bool>());
        Assert.Equal(2, assist.Prompts.Count);
    }

    [Fact]
    public void The_short_planner_is_told_that_nothing_changed()
    {
        Assert.Contains("changed nothing on the screen", Assist.V2.ShortPlanner.Next(["click Send"], unchanged: true), StringComparison.Ordinal);
        Assert.DoesNotContain("changed nothing", Assist.V2.ShortPlanner.Next(["click Send"]), StringComparison.Ordinal);
    }

    // ---- Several controls with one name ------------------------------------------------------------

    private static ControlInfo Button(string id, string name, int y) => new(id, name, "Button", "", [500, y, 60, 30], [ControlPattern.Invoke], true);

    private static ScreenSnapshot With(ScreenSnapshot screen, params ControlInfo[] more) => screen with { Controls = [.. screen.Controls, .. more] };

    [Fact]
    public void Click_delete_with_a_delete_on_each_row_asks_which_with_all_of_them()
    {
        var run = new Run();
        var screen = With(run.Screen.Current, Button("c5", "Delete", 100), Button("c6", "Delete", 140), Button("c7", "Delete", 180));

        var (_, intent) = run.Process(new FakeSpeechSource(new ScriptedClock(10_000)).Parse("click delete | 0.95"), screen);

        Assert.Equal(IntentKind.Clarify, intent!.Kind);
        var ask = IntentArgs.Read<ClarifyArgs>(intent.Args);
        Assert.Equal("Which Delete? There are 3: say a number.", ask.Question);
        Assert.Equal(["c5", "c6", "c7"], ask.Options.Select(o => o.ControlId));
        ContractSchema.AssertValid(intent);
    }

    [Theory]
    [InlineData("click on see buying options", "See buying options", "c5")]
    [InlineData("click on the see buying options button", "See buying options", "c5")]
    [InlineData("press the save button", "Save", "c5")]
    [InlineData("go to the search box", "Search", "c5")]
    [InlineData("click on air", "On Air", "c5")]                       // its own name first
    [InlineData("click the first link", "First name", null)]           // says which one, not what it is called
    [InlineData("click the first link", "First", null)]
    [InlineData("click on this", "This", "c5")]
    [InlineData("click on the cross", "Close", "c5")]                  // Block 9 asks before it is pressed
    [InlineData("click the gear icon", "Settings", "c5")]
    [InlineData("click on the red cross", "Close", null)]
    public void The_words_around_a_name_are_not_part_of_it(string said, string name, string? clicks)
    {
        var run = new Run();
        var screen = run.Screen.Current with { Controls = [.. run.Screen.Current.Controls.Where(c => c.ControlType == "Window"), new ControlInfo("c5", name, "Button", "", [100, 100, 80, 20], [ControlPattern.Invoke], true)] };

        var (_, intent) = run.Process(new FakeSpeechSource(new ScriptedClock(10_000)).Parse(said + " | 0.95"), screen);

        Assert.Equal(clicks, intent!.Kind == IntentKind.Command ? intent.Target?.ControlId : null);
        if (clicks is not null) Assert.Equal(1.0, intent.Args["match_score"]!.GetValue<double>());
    }

    [Theory]
    [InlineData("Text", false)]      // Settings writes the name beside the list
    [InlineData("Document", false)]  // a page called like the button on it
    [InlineData("Edit", true)]       // a box can be meant as well
    public void Words_of_the_same_name_are_no_second_choice(string controlType, bool asks)
    {
        var run = new Run();
        ControlPattern[] patterns = controlType == "Text" ? [] : [ControlPattern.Value];
        var screen = With(run.Screen.Current, new ControlInfo("c5", "Orientation", controlType, "", [100, 100, 117, 19], patterns, true), Button("c6", "Orientation", 100));

        var (_, intent) = run.Process(new FakeSpeechSource(new ScriptedClock(10_000)).Parse("click orientation | 0.95"), screen);

        Assert.Equal(asks ? IntentKind.Clarify : IntentKind.Command, intent!.Kind);
        if (!asks) Assert.Equal("c6", intent.Target!.ControlId);
    }

    [Fact]
    public async Task The_models_list_of_controls_is_no_longer_for_copies()
    {
        async Task<string> Prompt(params ControlInfo[] more)
        {
            var assist = new Answers([Call("click", """{"name":"Send"}""")]);
            var run = new Run(assist: assist, data: Data());
            run.Screen.SetFieldFocused(false);
            await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse("please send this on its way | 0.95"), With(run.Screen.Current, more));
            return Assert.Single(assist.Prompts);
        }

        Assert.Equal(await Prompt(Button("c5", "Delete", 100)), await Prompt(Button("c5", "Delete", 100), Button("c6", "Delete", 140), Button("c7", "Delete", 180)));
    }

    // ---- The switches -------------------------------------------------------------------------------

    [Fact]
    public void The_three_switches_are_on_and_each_can_be_turned_off()
    {
        var on = Run.Data.Config.Act;
        Assert.Equal((true, true, true), (on.SameNamed, on.CheckPicture, on.WaitUntilStill));

        var yaml = File.ReadAllText(Path.Combine(UnderstandData.DefaultDirectory, "understand.yaml")).ReplaceLineEndings("\n");
        var off = ConfigLoader.Parse(yaml
            .Replace("  same_named: true", "  same_named: false", StringComparison.Ordinal)
            .Replace("  check_picture: true", "  check_picture: false", StringComparison.Ordinal)
            .Replace("  wait_until_still: true", "  wait_until_still: false", StringComparison.Ordinal)).Act;
        Assert.Equal((false, false, false), (off.SameNamed, off.CheckPicture, off.WaitUntilStill));
    }
}
