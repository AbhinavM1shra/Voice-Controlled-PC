using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// 16 Dec 2026 (SLM test, scripts/test-slm.ps1): "open a new tab and open YouTube in it". The model's right answer
/// (Chrome, Ctrl+T, Ctrl+L, type https://www.youtube.com, Enter) became two new tabs and no address, and there was no
/// step for going to a website. Now: no tab twice, a said site's address is kept, and go_to_website.
/// </summary>
public class WebsiteStepTests
{
    private static PlannedStep S(string tool, string json) => new(tool, (JsonObject)JsonNode.Parse(json)!);

    private static SlmToolCall Call(string name, string json) => SlmTools.Call(name, JsonValue.Create(json));

    private static string Steps(IEnumerable<PlannedStep> steps) => string.Join("; ", steps.Select(SlmPlanner.Describe));

    private static (SlmPlanner Planner, ScreenSnapshot Chrome) Chrome()
    {
        var run = new Run(app: FakeApp.Chrome);
        return (run.Pipeline.Escalation.Planner, run.Screen.Current);
    }

    /// <summary>KeepSaid, then AimAtApps on Chrome: what an escalation does with the model's steps.</summary>
    private static string Planned(string heard, params PlannedStep[] steps)
    {
        var (planner, chrome) = Chrome();
        return Steps(planner.AimAtApps(SlmPlanner.KeepSaid(steps, heard, out _), chrome));
    }

    [Fact]
    public void The_models_right_youtube_plan_is_run_as_it_said()
    {
        var plan = Planned("Open a new tab and open YouTube in it.",
            S("open_app", """{"app":"chrome"}"""), S("press_keys", """{"keys":"ctrl+t"}"""), S("press_keys", """{"keys":"ctrl+l"}"""),
            S("type_text", """{"text":"https://www.youtube.com"}"""), S("press_keys", """{"keys":"enter"}"""));

        // 21 Dec 2026 (the user chose): "YouTube" was said with no ending, so the name alone is typed and the browser picks.
        Assert.Equal("press Ctrl+T; press Ctrl+L; type “youtube”; press Enter", plan);
    }

    [Theory]
    // The plan presses Ctrl+T itself: open_app(chrome) is not a second new tab (Chrome is in front, so it goes).
    [InlineData("open a new tab", "open_app", """{"app":"chrome"}""", "press_keys", """{"keys":"ctrl+t"}""", "press Ctrl+T")]
    // An app called New Tab is never right.
    [InlineData("open a new tab", "open_app", """{"app":"New Tab"}""", "press_keys", """{"keys":"ctrl+t"}""", "press Ctrl+T")]
    // The plan presses Ctrl+W itself: the window is not closed as well.
    [InlineData("close this tab", "window", """{"action":"close"}""", "press_keys", """{"keys":"ctrl+w"}""", "press Ctrl+W")]
    public void A_tab_step_the_plan_has_is_not_done_twice(string heard, string tool, string args, string tool2, string args2, string expected) =>
        Assert.Equal(expected, Planned(heard, S(tool, args), S(tool2, args2)));

    [Fact]
    public void Without_its_own_tab_keys_the_plan_still_gets_them()
    {
        Assert.Equal("press Ctrl+T", Planned("open a new tab", S("open_app", """{"app":"chrome"}""")));
        Assert.Equal("press Ctrl+W", Planned("close this tab", S("window", """{"action":"close"}""")));
    }

    [Theory]
    [InlineData("open youtube", "https://www.youtube.com", true)]
    [InlineData("go to you tube", "youtube.com", true)]
    [InlineData("check my gmail", "gmail.com", true)]
    [InlineData("open a new tab", "https://www.youtube.com", false)]
    [InlineData("open youtube", "facebook.com", false)]
    public void A_typed_address_is_kept_when_its_site_was_said(string heard, string address, bool kept)
    {
        var result = SlmPlanner.KeepSaid([S("type_text", $$"""{"text":"{{address}}"}""")], heard, out var dropped);
        Assert.Equal(kept, result.Count == 1);
        Assert.Equal(kept, dropped.Count == 0);
    }

    [Theory]
    // 21 Dec 2026 (the user chose): no ending said, so the name alone; the browser picks the site.
    [InlineData("go to youtube", "youtube.com", "press Ctrl+L; type “youtube”; press Enter")]
    [InlineData("go to youtube.com", "youtube.com", "press Ctrl+L; type “youtube.com”; press Enter")]
    // 21 Dec 2026: no ".com" added to a bare name; the browser finds it (its history, else a search).
    [InlineData("go to youtube", "youtube", "press Ctrl+L; type “youtube”; press Enter")]
    [InlineData("open the bbc news site", "https://www.bbc.co.uk/news", "press Ctrl+L; type “https://www.bbc.co.uk/news”; press Enter")]
    [InlineData("search for weather in bangalore", "weather in bangalore", "press Ctrl+L; type “weather in bangalore”; press Enter")]
    [InlineData("go to youtube", "facebook.com", "")]
    public void Go_to_website_is_the_address_bar_the_address_and_enter(string heard, string address, string expected) =>
        Assert.Equal(expected, Planned(heard, S("go_to_website", $$"""{"address":"{{address}}"}""")));

    [Theory]
    [InlineData("go_to_website", """{"address":"youtube.com"}""", "go_to_website", "youtube.com")]
    [InlineData("go_to_website", """{"url":"youtube.com"}""", "go_to_website", "youtube.com")]
    [InlineData("navigate", """{"url":"youtube.com"}""", "go_to_website", "youtube.com")]
    [InlineData("open_url", """{"website":"youtube.com"}""", "go_to_website", "youtube.com")]
    [InlineData("go_to", """{"url":"youtube.com"}""", "go_to_website", "youtube.com")]
    [InlineData("go_to", """{"name":"Address and search bar"}""", "focus_field", null)]
    public void Names_and_arguments_a_model_uses_for_it_are_read_as_go_to_website(string name, string args, string tool, string? address)
    {
        var (planner, _) = Chrome();
        var step = Assert.Single(planner.Read([Call(name, args)], out var problem)!);
        Assert.Null(problem);
        Assert.Equal(tool, step.Tool);
        if (address is not null) Assert.Equal(address, step.Text("address"));
    }

    [Fact]
    public void Go_to_website_without_an_address_is_rejected()
    {
        var (planner, _) = Chrome();
        Assert.Null(planner.Read([Call("go_to_website", "{}")], out var problem));
        Assert.Equal("go_to_website without address", problem);
    }

    [Theory]
    [InlineData("https://www.youtube.com", true)]
    [InlineData("youtube.com", true)]
    [InlineData("www.bbc.co.uk", true)]
    [InlineData("gmail.com/inbox", true)]
    [InlineData("youtube", false)]
    [InlineData("leave at 6.30", false)]
    [InlineData("2.5", false)]
    [InlineData("good morning.", false)]
    public void Web_addresses_are_told_from_text(string text, bool address) => Assert.Equal(address, SlmPlanner.IsWebAddress(text));

    [Theory]
    [InlineData("https://www.youtube.com", "youtube")]
    [InlineData("mail.google.com/inbox", "mail,google")]
    [InlineData("www.bbc.co.uk", "bbc")]
    [InlineData("my-site.org", "mysite")]
    public void Site_names_leave_out_the_scheme_www_and_endings(string address, string names) =>
        Assert.Equal(names.Split(','), SlmPlanner.SiteNames(address));

    [Fact]
    public void The_prompt_and_tools_offer_it()
    {
        var (planner, _) = Chrome();
        Assert.Contains("go_to_website(address=\"youtube.com\")", planner.System, StringComparison.Ordinal);
        Assert.Contains(planner.Tools(), t => t?["function"]?["name"]?.GetValue<string>() == "go_to_website");
    }

    /// <summary>Answers one tool request with the given calls.</summary>
    private sealed class Answer(params SlmToolCall[] calls) : ILanguageAssist
    {
        public bool IsAvailable => true;
        public string Model => "fake-qwen3";
        public bool SupportsTools => true;
        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => Task.FromResult<SlmReply?>(new SlmReply("0", 0.9));

        public Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct) =>
            Task.FromResult<SlmToolReply?>(new SlmToolReply(request.Prewarm ? [] : calls, ""));
    }

    [Fact]
    public async Task Through_the_escalation_it_is_a_plan_that_starts_with_the_new_tab()
    {
        var run = new Run(FakeApp.Chrome, assist: new Answer(
            Call("open_app", """{"app":"chrome"}"""), Call("press_keys", """{"keys":"ctrl+t"}"""), Call("go_to_website", """{"address":"youtube.com"}""")));

        var check = await run.Pipeline.Escalation.CheckPlanAsync("Open a new tab and open YouTube in it.", run.Screen.Current, run.Pipeline.State);

        Assert.Equal(PlanCheck.Plan, check.Verdict);
        Assert.Equal("press Ctrl+T; press Ctrl+L; type “youtube”; press Enter", Steps(check.Steps));
        Assert.Equal(IntentAction.PressKeys, check.FirstStep!.Action);
    }
}
