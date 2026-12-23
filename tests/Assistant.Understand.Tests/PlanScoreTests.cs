using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>scripts/test-slm.ps1 -Repeat: answers scored against the plan after "=>" on a request's line.</summary>
public class PlanScoreTests
{
    private static SlmToolCall Call(string name, string json) => SlmTools.Call(name, System.Text.Json.Nodes.JsonValue.Create(json));

    /// <summary>Answers every tool request with the given calls and text.</summary>
    private sealed class Answer(SlmToolCall[] calls, string content = "") : ILanguageAssist
    {
        public bool IsAvailable => true;
        public string Model => "fake-qwen3";
        public bool SupportsTools => true;
        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => Task.FromResult<SlmReply?>(new SlmReply("0", 0.9));
        public Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct) =>
            Task.FromResult<SlmToolReply?>(new SlmToolReply(request.Prewarm ? [] : calls, content));
    }

    private static async Task<bool> Right(string line, params SlmToolCall[] calls) => await Right(line, "", calls);

    private static async Task<bool> Right(string line, string content, params SlmToolCall[] calls)
    {
        var (heard, expected) = PlanScore.Parse(line);
        var run = new Run(FakeApp.Chrome, assist: new Answer(calls, content));
        var check = await run.Pipeline.Escalation.CheckPlanAsync(heard, run.Screen.Current, run.Pipeline.State);
        return PlanScore.IsRight(check, expected!);
    }

    [Fact]
    public void A_line_is_the_words_and_the_plans()
    {
        var (heard, expected) = PlanScore.Parse("Go back and reload. => keys alt+left | click back; keys F5 || keys alt+left; keys ctrl+r");
        Assert.Equal("Go back and reload.", heard);
        Assert.Equal(2, expected!.Plans.Count);
        Assert.Equal(2, expected.Plans[0].Count);
        Assert.Equal(["keys alt+left", "click back"], expected.Plans[0][0].Select(s => s.ToString()));
        Assert.Equal("keys f5", expected.Plans[0][1][0].ToString());

        Assert.Equal(("open notepad", null), PlanScore.Parse("open notepad"));
        Assert.Throws<FormatException>(() => PlanScore.Parse("open notepad => launch notepad"));
    }

    [Fact]
    public async Task The_youtube_plan_is_right_whichever_way_the_address_is_written()
    {
        const string line = "Open a new tab and open YouTube in it. => keys ctrl+t; go youtube";
        Assert.True(await Right(line, Call("press_keys", """{"keys":"ctrl+t"}"""), Call("go_to_website", """{"address":"youtube.com"}""")));
        Assert.True(await Right(line, Call("open_app", """{"app":"chrome"}"""), Call("press_keys", """{"keys":"Ctrl + T"}"""),
            Call("press_keys", """{"keys":"ctrl+l"}"""), Call("type_text", """{"text":"https://www.youtube.com"}"""), Call("press_keys", """{"keys":"enter"}""")));
        Assert.True(await Right(line, Call("press_keys", """{"keys":"ctrl+t"}"""), Call("go_to_website", """{"address":"youtube"}""")));
    }

    [Fact]
    public async Task A_plan_with_a_step_missing_or_added_is_wrong()
    {
        const string line = "Open a new tab and open YouTube in it. => keys ctrl+t; go youtube";
        Assert.False(await Right(line, Call("open_app", """{"app":"chrome"}"""), Call("press_keys", """{"keys":"ctrl+t"}""")));
        Assert.False(await Right(line, Call("press_keys", """{"keys":"ctrl+t"}"""), Call("press_keys", """{"keys":"ctrl+w"}"""), Call("go_to_website", """{"address":"youtube.com"}""")));
        Assert.False(await Right(line, Call("press_keys", """{"keys":"ctrl+t"}"""), Call("go_to_website", """{"address":"vimeo.com"}""")));
        Assert.False(await Right(line, "I would open a tab."));
    }

    [Theory]
    [InlineData("Open Notepad and type hello world. => open notepad; type hello world", "open_app", """{"app":"Notepad"}""", "type_text", """{"text":"Hello world."}""", true)]
    [InlineData("Switch to Word and make it bold. => open word; format bold", "open_app", """{"app":"Microsoft Word"}""", "format", """{"style":"bold","scope":"on"}""", true)]
    [InlineData("Switch to Word and make it bold. => open word; format bold off", "open_app", """{"app":"word"}""", "format", """{"style":"bold","scope":"on"}""", false)]
    [InlineData("Turn the volume down to 20 and mute it. => set volume 20; set mute on", "system_set", """{"property":"volume","value":20}""", "system_set", """{"property":"mute","value":true}""", true)]
    [InlineData("Turn the volume down to 20 and mute it. => set volume 20; set mute on", "system_set", """{"property":"volume","value":30}""", "system_set", """{"property":"mute","value":true}""", false)]
    [InlineData("Go dark and make the screen dimmer. => set dark_mode on; set brightness -", "system_set", """{"property":"dark_mode","value":"on"}""", "system_set", """{"property":"brightness","change":-10}""", true)]
    [InlineData("Go dark and make the screen dimmer. => set dark_mode on; set brightness -", "system_set", """{"property":"dark_mode","value":"on"}""", "system_set", """{"property":"brightness","change":10}""", false)]
    [InlineData("Go dark and make the screen dimmer. => set dark_mode on; set brightness -", "system_set", """{"property":"dark_mode","value":"on"}""", "system_set", """{"property":"brightness","change":"down"}""", true)]
    [InlineData("Go dark and make the screen dimmer. => set dark_mode on; set brightness -", "system_set", """{"property":"dark_mode","value":"on"}""", "system_set", """{"property":"brightness","change":"up"}""", false)]
    [InlineData("Go back and reload the page. => keys alt+left | click back; keys f5 | keys ctrl+r", "press_keys", """{"keys":"alt+left"}""", "press_keys", """{"keys":"ctrl+r"}""", true)]
    [InlineData("Bookmark this tab and then close it. => click bookmark this tab | keys ctrl+d; keys ctrl+w", "click", """{"name":"Bookmark this tab"}""", "press_keys", """{"keys":"ctrl+w"}""", true)]
    public async Task Two_step_plans_are_scored_step_by_step(string line, string tool1, string args1, string tool2, string args2, bool right) =>
        Assert.Equal(right, await Right(line, Call(tool1, args1), Call(tool2, args2)));

    [Fact]
    public async Task None_is_right_when_nothing_would_run()
    {
        Assert.True(await Right("I'll call you back after lunch. => none", "Sure, talk later."));
        // Every step left out (never said): nothing runs.
        Assert.True(await Right("Can you hear me okay? => none", Call("system_get", """{"property":"brightness"}""")));
        Assert.False(await Right("I'll call you back after lunch. => none", Call("press_keys", """{"keys":"ctrl+w"}""")));
    }

    [Fact]
    public void Lines_and_the_summary_say_how_often_each_request_was_right()
    {
        var (heard, expected) = PlanScore.Parse("Open Wikipedia in a new tab. => keys ctrl+t; go wikipedia");
        var item = new PlanScore.Item(heard, expected, FakeApp.Chrome);
        PlanCheck Check(string verdict, params PlannedStep[] steps) =>
            new(heard, verdict, verdict == PlanCheck.NotACommand ? null : "x", 1500, "fake-qwen3", null, "", null, [], steps, [], null, null);
        var keys = new PlannedStep("press_keys", new System.Text.Json.Nodes.JsonObject { ["keys"] = "ctrl+t" });
        PlannedStep[] good = [keys, new("press_keys", new() { ["keys"] = "ctrl+l" }), new("type_text", new() { ["text"] = "wikipedia.org" }), new("press_keys", new() { ["keys"] = "enter" })];
        var tries = new List<PlanScore.Try>
        {
            new(item, 1, Check(PlanCheck.Plan, good), true),
            new(item, 2, Check(PlanCheck.Plan, keys), false),
            new(item, 3, Check(PlanCheck.NotACommand), false),
            new(item, 4, Check(PlanCheck.Plan, keys), false),
        };

        Assert.Equal("keys ctrl+t; go wikipedia.org", PlanScore.Answer(tries[0].Check));
        Assert.Contains("RIGHT", PlanScore.Line(tries[0]));
        Assert.Contains("(right: keys ctrl+t; go wikipedia)", PlanScore.Line(tries[1]));

        var summary = string.Join("\n", PlanScore.Summary(tries, "fake-qwen3"));
        Assert.Contains(" 1/4 ", summary);
        Assert.Contains("wrong: keys ctrl+t x2  |  nothing: no tool call x1", summary);
        Assert.Contains("Right: 1/4 (25%); always right: 0 of 1 requests", summary);
    }

    [Fact]
    public void The_sample_file_parses()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "Assistant.slnx"))) root = Path.GetDirectoryName(root)!;
        var lines = File.ReadAllLines(Path.Combine(root, "scripts", "slm-test-sentences.txt"))
            .Where(l => l.Trim().Length > 0 && !l.TrimStart().StartsWith('#')).ToList();
        Assert.NotEmpty(lines);
        Assert.All(lines, l => Assert.NotNull(PlanScore.Parse(l).Expected));
    }
}
