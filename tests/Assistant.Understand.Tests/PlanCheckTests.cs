using Assistant.Contracts;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// 15 Dec 2026: CheckPlanAsync and the harness's :plan (scripts/test-slm.ps1): the words straight to the planner, the
/// model's answer read with the escalation's own checks, and nothing run.
/// </summary>
public class PlanCheckTests
{
    // The arguments as the server sends them: a JSON string.
    private static SlmToolCall Call(string name, string json) => SlmTools.Call(name, System.Text.Json.Nodes.JsonValue.Create(json));

    /// <summary>Answers one request with the given calls (or text), and keeps it.</summary>
    private sealed class Answer(SlmToolCall[] calls, string content = "", bool tools = true) : ILanguageAssist
    {
        public List<SlmToolRequest> Requests { get; } = [];
        public bool IsAvailable => true;
        public string Model => "fake-qwen3";
        public bool SupportsTools => tools;
        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => Task.FromResult<SlmReply?>(new SlmReply("0", 0.9));

        public Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            if (!request.Prewarm) Requests.Add(request);
            return Task.FromResult<SlmToolReply?>(new SlmToolReply(request.Prewarm ? [] : calls, request.Prewarm ? "" : content));
        }
    }

    private static async Task<(PlanCheck Check, Answer Assist)> Check(string words, Answer assist, FakeApp app = FakeApp.Chrome)
    {
        var run = new Run(app, assist: assist);
        var check = await run.Pipeline.Escalation.CheckPlanAsync(words, run.Screen.Current, run.Pipeline.State);
        return (check, assist);
    }

    [Fact]
    public async Task A_multi_step_plan_is_read_and_step_1_bound_to_the_screen()
    {
        var (check, assist) = await Check("open a new tab and search for weather",
            new Answer([Call("press_keys", """{"keys":"ctrl+t"}"""), Call("type_text", """{"text":"weather"}"""), Call("press_keys", """{"keys":"enter"}""")]));

        Assert.Equal(PlanCheck.Plan, check.Verdict);
        Assert.Equal(["press_keys", "type_text", "press_keys"], check.Steps.Select(s => s.Tool));
        Assert.Equal(IntentAction.PressKeys, check.FirstStep!.Action);
        Assert.Equal("fake-qwen3", check.Model);
        // The same request an escalation sends: the planner's prompt, tools and the words.
        var request = Assert.Single(assist.Requests);
        Assert.Contains("HEARD: \"open a new tab and search for weather\"", request.UserPrompt, StringComparison.Ordinal);
        Assert.Contains("Google Chrome", request.UserPrompt, StringComparison.Ordinal);
        Assert.Contains(request.Tools, t => t?["function"]?["name"]?.GetValue<string>() == "open_app");
    }

    [Fact]
    public async Task Calls_the_checks_refuse_are_rejected_with_the_reason()
    {
        var (check, _) = await Check("go to gmail.com", new Answer([Call("press_keys", """{"keys":"gmail.com"}""")]));

        Assert.Equal(PlanCheck.Rejected, check.Verdict);
        Assert.Contains("gmail.com", check.Problem, StringComparison.Ordinal);
        Assert.Single(check.Calls);
        Assert.Empty(check.Steps);
    }

    [Fact]
    public async Task No_tool_call_is_not_a_command()
    {
        var (check, _) = await Check("thanks, that was great", new Answer([], "none"));

        Assert.Equal(PlanCheck.NotACommand, check.Verdict);
        Assert.Equal("none", check.Reply!.Content);
    }

    [Fact]
    public async Task More_steps_than_max_plan_steps_are_rejected()
    {
        var calls = Enumerable.Range(0, 11).Select(_ => Call("press_keys", """{"keys":"ctrl+t"}""")).ToArray();
        var (check, _) = await Check("open lots of tabs", new Answer(calls));

        Assert.Equal(PlanCheck.Rejected, check.Verdict);
        Assert.Contains("max_plan_steps", check.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Typing_words_never_said_is_left_out()
    {
        var (check, _) = await Check("open notepad",
            new Answer([Call("open_app", """{"app":"notepad"}"""), Call("type_text", """{"text":"Dear Sir, please find attached"}""")]));

        Assert.Equal(PlanCheck.Plan, check.Verdict);
        Assert.Equal(["open_app"], check.Steps.Select(s => s.Tool));
        Assert.Single(check.LeftOut);
    }

    [Fact]
    public async Task Ask_user_is_reported_as_the_question()
    {
        var (check, _) = await Check("open that", new Answer([Call("ask_user", """{"question":"Which app should I open?"}""")]));

        Assert.Equal((PlanCheck.Asks, "Which app should I open?"), (check.Verdict, check.Problem));
    }

    [Fact]
    public async Task Without_a_tool_model_nothing_is_asked()
    {
        var (check, assist) = await Check("open a new tab", new Answer([], tools: false));

        Assert.Equal(PlanCheck.NoToolModel, check.Verdict);
        Assert.Empty(assist.Requests);
    }

    [Fact]
    public async Task The_report_shows_the_json_the_steps_and_the_verdict()
    {
        var (check, _) = await Check("open a new tab and close it",
            new Answer([Call("press_keys", """{"keys":"ctrl+t"}"""), Call("press_keys", """{"keys":"ctrl+w"}""")]));

        var lines = PlanReport.Lines(check, "Google Chrome").ToList();
        Assert.Contains("  model's JSON (2 tool calls):", lines);
        Assert.Contains("    {\"name\": \"press_keys\", \"arguments\": {\"keys\":\"ctrl+t\"}}", lines);
        Assert.Contains("    1. press_keys {\"keys\":\"ctrl+t\"}", lines);
        Assert.Contains("  verdict: OK, a plan of 2 steps the app would run", lines);
        Assert.Contains(lines, l => l.StartsWith("  step 1 goes to Block 10 as: press_keys", StringComparison.Ordinal));

        var summary = PlanReport.Summary([check, check with { Verdict = PlanCheck.Rejected, Steps = [] }]).ToList();
        Assert.Contains("  1 plan, 1 rejected; average 0 ms", summary.Select(l => System.Text.RegularExpressions.Regex.Replace(l, @"average \d+ ms", "average 0 ms")));
    }

    [Fact]
    public void The_chrome_screen_is_a_valid_snapshot()
    {
        var screen = FakeScreenModel.Chrome(1, 10);
        ContractSchema.AssertValid(screen);
        Assert.Null(screen.FocusedField);
        Assert.Contains(screen.Controls, c => c.Name == "Address and search bar");
    }
}
