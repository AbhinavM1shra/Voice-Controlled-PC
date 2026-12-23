using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Assist.V2;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// 23 Dec 2026 (vision lane merged with main): the short planner (slm.planner: v2) had no step for a website or for
/// searching one, so go_to_website and search_page could not be reached with the default planner. Its page now has
/// "site" and "search"; both run as the first planner's steps do, with the same checks.
/// </summary>
public class ShortWebsiteTests
{
    private static readonly UnderstandData V2 = Run.Data with { Config = Run.Data.Config with { Slm = Run.Data.Config.Slm with { Planner = PlannerVersion.V2 } } };

    private static ShortPlanner Short() => new(V2.Config.Slm, V2.Settings, V2.ShortExamples, V2.ShortApps);

    private sealed class Lines(params string[] answers) : ILanguageAssist
    {
        private int _next;
        public List<SlmToolRequest> Requests { get; } = [];
        public bool IsAvailable => true;
        public string Model => "fake-qwen3";
        public bool SupportsTools => true;
        public string Remark { get; init; } = "yes";
        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => Task.FromResult<SlmReply?>(new SlmReply(Remark, 0.9));

        public Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            if (request.Prewarm) return Task.FromResult<SlmToolReply?>(new SlmToolReply([], ""));
            Requests.Add(request);
            var answer = _next < answers.Length ? answers[_next++] : "none";
            return Task.FromResult<SlmToolReply?>(new SlmToolReply(request.ReadLines?.Invoke(answer) ?? [], answer));
        }
    }

    [Theory]
    [InlineData("site youtube", "go_to_website", "address", "youtube")]
    [InlineData("site amazon.in", "go_to_website", "address", "amazon.in")]
    [InlineData("website bbc", "go_to_website", "address", "bbc")]
    [InlineData("search running shoes", "search_page", "query", "running shoes")]
    [InlineData("search for running shoes", "search_page", "query", "running shoes")]
    [InlineData("search \"usb cables\"", "search_page", "query", "usb cables")]
    public void The_website_lines_are_the_planners_own_website_steps(string line, string tool, string arg, string value)
    {
        var call = Assert.Single(Short().Read(line));
        Assert.Equal(tool, call.Name);
        Assert.Equal(value, call.Arguments![arg]!.GetValue<string>());
    }

    [Theory]
    [InlineData("keys ctrl+v\u0752", "keys ctrl+v")]
    [InlineData("keys ctrl+z\U0001D49B", "keys ctrl+z")]
    [InlineData("media next \U0001F3B5", "media next")]
    [InlineData("style bold\u23F8\uFE0F", "style bold")]
    [InlineData("volume 30\uFE62", "volume 30")]
    public void A_stray_sign_after_a_key_a_style_or_a_number_is_left_out(string line, string meant) =>
        Assert.Equal(Assert.Single(Short().Read(meant)).RawArguments, Assert.Single(Short().Read(line)).RawArguments);

    [Fact]
    public void The_persons_own_words_keep_every_sign()
    {
        Assert.Equal("caf\u00E9 \U0001F3B5", Assert.Single(Short().Read("type caf\u00E9 \U0001F3B5")).Arguments!["text"]!.GetValue<string>());
        Assert.Equal("caf\u00E9", Assert.Single(Short().Read("search caf\u00E9")).Arguments!["query"]!.GetValue<string>());
    }

    [Fact]
    public void Both_pages_name_the_website_steps()
    {
        foreach (var page in (string[])[ShortPlanner.System, ShortPlanner.ChatSystem])
        {
            Assert.Contains("\nsite NAME - ", page.Replace("\r\n", "\n"), StringComparison.Ordinal);
            Assert.Contains("\nsearch WORDS - ", page.Replace("\r\n", "\n"), StringComparison.Ordinal);
        }
        Assert.Contains("site", ShortPlanner.StepWords);
        Assert.Contains("search", ShortPlanner.StepWords);
    }

    [Theory]
    [InlineData("go to youtube", "site youtube", "press Ctrl+L; type “youtube”; press Enter")]
    [InlineData("go to amazon.in", "site amazon.com", "press Ctrl+L; type “amazon.in”; press Enter")] // the ending said, not the model's
    [InlineData("open flipkart and search for running shoes", "site flipkart\nsearch running shoes", "press Ctrl+L; type “flipkart”; press Enter; search for “running shoes”")]
    [InlineData("open a new tab and search for the weather in bangalore", "keys ctrl+t\nsearch weather in bangalore", "press Ctrl+T; press Ctrl+L; type “weather in bangalore”; press Enter")]
    [InlineData("open youtube", "site facebook", "")] // a site nobody named
    [InlineData("go to amazon", "site amazon\nsearch laptops", "press Ctrl+L; type “amazon”; press Enter")] // words nobody said
    public void They_are_checked_and_run_as_with_the_first_planner(string heard, string answer, string steps)
    {
        var run = new Run(app: FakeApp.Chrome, data: V2);
        var planner = run.Pipeline.Escalation.Planner;
        var read = planner.Read(Short().Read(answer, heard, run.Screen.Current), out var problem);
        Assert.True(read is not null, problem);
        var plan = planner.AimAtApps(SlmPlanner.KeepSaid(read, heard, out _, V2.Config.Slm.RelatedClicks, screen: run.Screen.Current), run.Screen.Current);
        Assert.Equal(steps, string.Join("; ", plan.Select(SlmPlanner.Describe)));
    }

    [Fact]
    public async Task A_website_runs_through_the_app_in_a_browser_and_not_in_another_app()
    {
        var there = await Say(FakeApp.Chrome, new Lines("site youtube"), "could you take me over to youtube please | 0.95");
        Assert.Equal(IntentAction.PressKeys, there.Action);

        var elsewhere = await Say(FakeApp.Outlook, new Lines("site youtube"), "could you take me over to youtube please | 0.95");
        Assert.Equal(IntentKind.None, elsewhere.Kind); // no address bar: the keys would go to the email
    }

    [Fact]
    public async Task After_an_app_that_is_not_installed_the_model_is_told_of_the_site_step()
    {
        var assist = new Lines("open youtube", "site youtube");
        var run = new Run(app: FakeApp.Chrome, assist: assist, data: V2);
        run.Screen.SetFieldFocused(false);
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse("could you get youtube up for me please | 0.95"), run.Screen.Current);
        var open = results[^1].intent!;
        Assert.Equal(IntentAction.OpenApp, open.Action);

        var next = await run.Pipeline.NextStepAsync(Result(open, ActionStatus.Failed, ActionErrors.AppNotFound), run.Screen.Current);

        Assert.Contains("If it is a website, the site step opens it", assist.Requests[^1].UserPrompt, StringComparison.Ordinal);
        Assert.Equal(IntentAction.PressKeys, Assert.Single(next.Intents).Action);
    }

    [Theory]
    [InlineData(FakeApp.Chrome, true)]
    [InlineData(FakeApp.Outlook, false)] // the browser did not come up: Ctrl+L and the name would go to the email
    public async Task A_website_that_the_goal_check_adds_waits_for_the_address_bar(FakeApp inFront, bool goes)
    {
        var data = V2 with { Config = V2.Config with { Slm = V2.Config.Slm with { GoalAgent = true, CoverAll = false, RelatedClicks = false } } };
        var run = new Run(app: inFront, assist: new Lines("open chrome", "site youtube"), data: data);
        run.Screen.SetFieldFocused(false);
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse("could you get youtube up in chrome for me please | 0.95"), run.Screen.Current);
        var open = results[^1].intent!;
        Assert.Equal(IntentAction.OpenApp, open.Action);

        var next = await run.Pipeline.NextStepAsync(Result(open, ActionStatus.Done), run.Screen.Current);

        if (goes) Assert.Equal(IntentAction.PressKeys, Assert.Single(next.Intents).Action);
        else
        {
            Assert.Empty(next.Intents);
            Assert.Contains("no browser in front", next.Notice, StringComparison.Ordinal);
        }
    }

    // ---- :plan and scripts/test-slm.ps1 ask as the app does -------------------------------------------------------

    private static async Task<PlanCheck> Check(string words, Lines assist, FakeApp app = FakeApp.Chrome)
    {
        var run = new Run(app: app, assist: assist, data: V2);
        return await run.Pipeline.Escalation.CheckPlanAsync(words, run.Screen.Current, run.Pipeline.State);
    }

    [Fact]
    public async Task The_plan_test_sends_the_short_planners_page_and_words()
    {
        var assist = new Lines("site flipkart\nsearch running shoes");
        var check = await Check("open flipkart and search for running shoes", assist);

        Assert.Equal(PlanCheck.Plan, check.Verdict);
        Assert.Equal(["press_keys", "type_text", "press_keys", "search_page"], check.Steps.Select(s => s.Tool));
        var request = Assert.Single(assist.Requests);
        Assert.StartsWith("In front: ", request.UserPrompt, StringComparison.Ordinal);
        Assert.EndsWith("Said: open flipkart and search for running shoes", request.UserPrompt, StringComparison.Ordinal);
        Assert.Empty(request.Tools);
        Assert.NotEmpty(request.Turns);
    }

    [Fact]
    public async Task The_plan_test_asks_once_more_for_a_part_left_out_and_for_an_answer_it_cannot_read()
    {
        var left = new Lines("site flipkart", "site flipkart\nsearch running shoes");
        Assert.Equal(4, (await Check("open flipkart and search for running shoes", left)).Steps.Count);
        Assert.Contains("You wrote only: site flipkart", left.Requests[1].UserPrompt, StringComparison.Ordinal);

        var unread = new Lines("teleport youtube", "site youtube");
        Assert.Equal(PlanCheck.Plan, (await Check("go to youtube", unread)).Verdict);
        Assert.Equal(2, unread.Requests.Count);
    }

    [Fact]
    public async Task The_plan_test_says_when_the_words_ask_for_nothing_and_when_no_browser_is_in_front()
    {
        var remark = await Check("the youtube video was far too long", new Lines("site youtube") { Remark = "no" });
        Assert.Equal(PlanCheck.NotACommand, remark.Verdict);
        Assert.Contains("remark check", remark.Problem, StringComparison.Ordinal);

        var email = await Check("go to youtube", new Lines("site youtube"), FakeApp.Outlook);
        Assert.Equal(PlanCheck.Rejected, email.Verdict);
        Assert.Contains("no browser in front", email.Problem, StringComparison.Ordinal);
    }

    private static ActionResult Result(Intent intent, ActionStatus status, string? error = null) => new()
    {
        TMs = 20_000, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = intent.SnapshotId, Action = intent.Action, Target = intent.Target,
        Status = status, Verified = status == ActionStatus.Done ? true : null, Method = ExecMethod.Keyboard, StateBefore = null, StateAfter = null, Error = error, Sensitive = false,
        Say = null, Undo = null, ExecMs = 1, VerifyMs = 0,
    };

    private static async Task<Intent> Say(FakeApp app, Lines assist, string line)
    {
        var run = new Run(app: app, assist: assist, data: V2);
        run.Screen.SetFieldFocused(false);
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse(line), run.Screen.Current);
        var intent = results[^1].intent!;
        ContractSchema.AssertValid(intent);
        return intent;
    }
}
