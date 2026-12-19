using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Assist.V2;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// The short planner (slm.planner: v2, 19 Dec 2026): a short request with solved examples as turns, one
/// line per step back, read into the same step tools as the first planner.
/// </summary>
public class ShortPlannerTests
{
    private static readonly UnderstandData V2 = Run.Data with { Config = Run.Data.Config with { Slm = Run.Data.Config.Slm with { Planner = PlannerVersion.V2 } } };

    private static ShortPlanner Short(UnderstandData? data = null) => new((data ?? V2).Config.Slm, V2.Settings, V2.ShortExamples, V2.ShortApps);

    private static SlmPlanner Planner => new Run(data: V2).Pipeline.Escalation.Planner;

    /// <summary>The answer's lines through the real checks, as "tool value ...".</summary>
    private static string Steps(string answer, string heard = "")
    {
        var calls = heard.Length == 0 ? Short().Read(answer) : Short().Read(answer, heard);
        var steps = Planner.Read(calls, out var problem);
        return steps is null ? $"refused: {problem}" : string.Join(" > ", steps.Select(s =>
            $"{s.Tool} {string.Join(' ', s.Args.Where(a => a.Key is not ("recipe" or "select_only")).Select(a => a.Value!.ToString()))}".Trim()));
    }

    private sealed class Lines(params string[] answers) : ILanguageAssist
    {
        private int _next;
        public List<SlmToolRequest> Requests { get; } = [];
        public bool IsAvailable => true;
        public string Model => "fake-qwen3.5";
        public bool SupportsTools => true;
        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => Task.FromResult<SlmReply?>(new SlmReply("0", 0.9));

        public Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            if (request.Prewarm) return Task.FromResult<SlmToolReply?>(new SlmToolReply([], ""));
            Requests.Add(request);
            var answer = _next < answers.Length ? answers[_next++] : "none";
            return Task.FromResult<SlmToolReply?>(new SlmToolReply(request.ReadLines?.Invoke(answer) ?? [], answer));
        }
    }

    private static async Task<Intent> Say(Lines assist, string line, UnderstandData data)
    {
        var run = new Run(assist: assist, data: data);
        run.Screen.SetFieldFocused(false);
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse(line), run.Screen.Current);
        var intent = results[^1].intent!;
        ContractSchema.AssertValid(intent);
        return intent;
    }

    [Fact]
    public void Understand_yaml_uses_the_short_planner_and_the_goal_check_is_off()
    {
        var slm = UnderstandData.Load().Config.Slm;
        Assert.Equal(PlannerVersion.V2, slm.Planner);
        Assert.False(slm.GoalAgent);
        Assert.NotEmpty(V2.ShortExamples);
        Assert.Contains(V2.ShortExamples, e => e.Core);
    }

    [Theory]
    [InlineData("open notepad", "open_app notepad")]
    [InlineData("open bluetooth settings", "open bluetooth settings")]
    [InlineData("open windows update", "open windows update")]
    [InlineData("open music folder", "open music")]
    [InlineData("open downloads", "open downloads")]
    [InlineData("minimize", "window minimize")]
    [InlineData("close it", "window close")]
    [InlineData("maximize slack", "window maximize slack")]
    [InlineData("click Send (button)", "click Send")]
    [InlineData("type hello world", "type_text hello world")]
    [InlineData("keys ctrl+s", "press_keys ctrl+s")]
    [InlineData("keys tab x3", "press_keys tab 3")]
    [InlineData("win+l", "press_keys win+l")]
    [InlineData("enter", "press_keys enter")]
    [InlineData("scroll down 5", "scroll down 5")]
    [InlineData("scroll up", "scroll up")]
    [InlineData("style bold", "format bold")]
    [InlineData("style heading 1", "format heading_1")]
    [InlineData("style center", "press_keys ctrl+e")]
    [InlineData("style bigger", "click Increase Font Size")]
    [InlineData("style smaller", "click Decrease Font Size")]
    [InlineData("settings printers", "open printers")]
    [InlineData("volume 40", "system_set volume 40")]
    [InlineData("volume +20", "system_set volume +20")]
    [InlineData("brightness -10%", "system_set brightness -10")]
    [InlineData("setting volume 30", "system_set volume 30")]
    [InlineData("mute on", "system_set mute on")]
    [InlineData("unmute", "system_set mute off")]
    [InlineData("media play_pause", "system_set media play_pause")]
    [InlineData("media pause", "system_set media play_pause")]
    [InlineData("switch dark mode on", "system_set dark_mode on")]
    [InlineData("switch light mode on", "system_set dark_mode off")]
    [InlineData("switch night light on", "open night light > ui_toggle night light on")]
    [InlineData("read volume", "system_get volume")]
    [InlineData("calc 12*7", "open_app calculator > press_keys escape > type_text 12*7=")]
    [InlineData("calc programmer", "open_app calculator > press_keys alt+4")]
    [InlineData("new_folder reports", "press_keys ctrl+shift+n > type_text reports > press_keys enter")]
    [InlineData("rename draft > final", "ui_select draft > press_keys f2 > type_text final > press_keys enter")]
    [InlineData("copy this", "press_keys ctrl+c")]
    [InlineData("ask Which one?", "ask_user Which one?")]
    public void Each_step_line_is_its_step_tool(string line, string steps) => Assert.Equal(steps, Steps(line));

    [Theory]
    [InlineData("none")]
    [InlineData("None.")]
    [InlineData("")]
    [InlineData("none\nopen notepad")]
    public void None_is_no_step(string answer) => Assert.Empty(Short().Read(answer));

    [Fact]
    public void A_plan_is_one_line_per_step_and_stops_at_the_next_example()
    {
        Assert.Equal("open_app notepad > type_text hello > press_keys ctrl+s", Steps("open notepad\ntype hello\nkeys ctrl+s\nSaid: something else\nclose"));
        Assert.Equal("open_app notepad", Steps("open notepad\nopen notepad"));
        Assert.Equal("press_keys tab > press_keys tab", Steps("keys tab\nkeys tab"));
    }

    [Theory]
    [InlineData("frobnicate the thing")]
    [InlineData("keys banana")]
    [InlineData("volume loud")]
    public void A_line_that_is_no_step_is_refused_not_guessed(string line) => Assert.StartsWith("refused", Steps(line), StringComparison.Ordinal);

    [Theory]
    [InlineData("hide this window", "close word", "window minimize word")]
    [InlineData("close this window", "close word", "window close word")]
    [InlineData("open the notification settings", "settings system", "open Notifications")]
    [InlineData("please tell everyone that i said hello", "type please tell everyone that i said hello", "")]
    [InlineData("mute the laptop", "mute off", "system_set mute on")]
    [InlineData("turn mute off", "mute off", "system_set mute off")]
    [InlineData("type it in", "type it in", "ask_user What should I write?")]
    [InlineData("write the meeting is moved to friday", "type the meeting is moved to friday", "type_text the meeting is moved to friday")]
    [InlineData("delete all my photos", "keys ctrl+a\nkeys delete", "")]
    [InlineData("delete all my files", "keys ctrl+a\nkeys ctrl+backspace", "")]
    [InlineData("delete all of this text", "keys ctrl+a\nkeys delete", "press_keys ctrl+a > press_keys delete")]
    public void The_words_decide_where_they_are_plain(string heard, string answer, string steps) => Assert.Equal(steps, Steps(answer, heard));

    private static int Kept(string answer, string heard, bool whole = true) =>
        SlmPlanner.KeepSaid(Planner.Read(Short().Read(answer, heard), out _)!, heard, out _, relatedClicks: true, whole: whole).Count;

    [Fact]
    public void A_window_step_on_the_app_that_was_named_is_kept_when_it_is_the_whole_plan()
    {
        Assert.Equal(1, Kept("close calculator", "i don't need the calculator any more"));
        Assert.Equal(0, Kept("close calculator", "i don't need the calculator any more", whole: false)); // an early first step
        Assert.Equal(0, Kept("minimize outlook", "go back to chrome")); // an app nobody named
        Assert.Equal(1, Kept("minimize word\nopen chrome", "go from word to chrome")); // beside another step: as before
    }

    [Fact]
    public void A_size_step_needs_no_word_of_the_buttons_name()
    {
        Assert.Equal(1, Kept("style bigger", "i can hardly read this make it larger"));
        Assert.Equal(0, Kept("click Increase Font Size", "i can hardly read this make it larger"));
    }

    [Fact]
    public void The_request_is_short_and_its_fixed_part_is_the_same_every_time()
    {
        var run = new Run(data: V2);
        var one = run.Pipeline.Escalation.ShortRequest("turn it down a bit", run.Screen.Current, run.Pipeline.State);
        var two = run.Pipeline.Escalation.ShortRequest("open the calculator and write hello", run.Screen.Current, run.Pipeline.State);
        var core = V2.ShortExamples.Count(e => e.Core);
        Assert.Equal(one.SystemPrompt, two.SystemPrompt);
        Assert.Equal(one.Turns.Take(core), two.Turns.Take(core));
        Assert.Empty(one.Tools);
        Assert.True(one.Turns.Count <= core + V2.Config.Slm.ShortExamples);
        Assert.EndsWith("Said: turn it down a bit", one.UserPrompt, StringComparison.Ordinal);
        Assert.Contains("Send (button)", one.UserPrompt, StringComparison.Ordinal);
        // About 4 characters a token: the first planner's request is about 4,500 tokens.
        Assert.True(one.SystemPrompt.Length + one.UserPrompt.Length + one.Turns.Sum(t => t.User.Length + t.Assistant.Length) < 6000);
    }

    [Fact]
    public void The_controls_that_fit_the_words_are_kept_when_there_is_no_room_for_all()
    {
        var data = V2 with { Config = V2.Config with { Slm = V2.Config.Slm with { ShortControls = 1 } } };
        var run = new Run(data: data);
        Assert.Contains("On screen: Send (button)\n", run.Pipeline.Escalation.ShortRequest("press send", run.Screen.Current, run.Pipeline.State).UserPrompt, StringComparison.Ordinal);
    }

    [Fact]
    public void An_example_with_the_same_words_is_never_sent()
    {
        var some = V2.ShortExamples.First(e => !e.Core);
        Assert.DoesNotContain(Short().Turns(some.Say), t => t.User == $"Said: {some.Say}");
    }

    [Fact]
    public async Task One_request_makes_the_whole_plan()
    {
        var assist = new Lines("open notepad\ntype hello there");
        var intent = await Say(assist, "could you start notepad for me and put hello there in it | 0.95", V2);
        Assert.Equal(IntentAction.OpenApp, intent.Action);
        Assert.Single(assist.Requests);
        Assert.Equal(ShortPlanner.System, assist.Requests[0].SystemPrompt);
    }

    [Fact]
    public async Task An_answer_that_is_no_step_is_asked_for_once_more()
    {
        var assist = new Lines("frobnicate", "open notepad");
        var intent = await Say(assist, "could you get notepad going for me please | 0.95", V2);
        Assert.Equal(IntentAction.OpenApp, intent.Action);
        Assert.Equal(2, assist.Requests.Count);
        Assert.Contains("frobnicate", assist.Requests[1].UserPrompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task V1_still_sends_tools_and_no_turns()
    {
        var assist = new Lines();
        await Say(assist, "could you get notepad going for me please | 0.95", Run.Data);
        Assert.NotEmpty(assist.Requests);
        Assert.All(assist.Requests, r => Assert.True(r.Tools.Count > 10 && r.Turns.Count == 0 && r.ReadLines is null));
    }

    // ---- Open windows and the apps' own steps (19 Dec 2026) ------------------------------------

    private static ScreenSnapshot CalculatorInFront => new FakeScreenModel(new ScriptedClock(0), FakeApp.Calculator).Current with
    {
        OpenWindows = [new OpenWindow("Calculator", ""), new OpenWindow("Notepad", "note.txt"), new OpenWindow("Word", "Letter to landlord.docx") { Minimized = true }],
    };

    private static string Asked(string heard, ScreenSnapshot screen) => Short().User(heard, screen, new Run(data: V2).Pipeline.State);

    [Fact]
    public void The_other_open_windows_are_listed_once_after_the_one_in_front() =>
        Assert.StartsWith("In front: Calculator\nAlso open: Notepad (note.txt), Word (Letter to landlord.docx, hidden)\n", Asked("go back to my note", CalculatorInFront), StringComparison.Ordinal);

    [Fact]
    public void An_apps_own_steps_come_before_its_controls_and_hold_back_the_ones_they_cover()
    {
        var asked = Asked("what is 12 times 7", CalculatorInFront);
        Assert.Contains("Calculator steps: calc ", asked, StringComparison.Ordinal);
        Assert.DoesNotContain("Equals (", asked, StringComparison.Ordinal);
        Assert.DoesNotContain("Clear (", asked, StringComparison.Ordinal);
        Assert.Contains("Programmer (button)", asked, StringComparison.Ordinal); // no step covers it
        Assert.True(asked.IndexOf("Calculator steps:", StringComparison.Ordinal) < asked.IndexOf("On screen:", StringComparison.Ordinal));
    }

    [Fact]
    public void An_app_named_in_the_words_brings_its_steps_and_examples_and_no_other_app_does()
    {
        var outlook = new FakeScreenModel(new ScriptedClock(0)).Current;
        Assert.Contains("Calculator steps:", Asked("work it out on the calculator", outlook), StringComparison.Ordinal);
        Assert.DoesNotContain(" steps:", Asked("press send", outlook), StringComparison.Ordinal);
        Assert.Contains(Short().Turns("7 and 8 please", CalculatorInFront), t => t.User.StartsWith("In front: Calculator\n", StringComparison.Ordinal));
        Assert.DoesNotContain(Short().Turns("press send", outlook), t => t.User.StartsWith("In front:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("open note", "Notepad")]                  // the start of an open app's name
    [InlineData("open letter", "Word")]                   // in an open window's title
    [InlineData("open excel", "excel")]                   // a real app stays, open or not
    [InlineData("open word (letter)", "Word")]            // the way it is listed
    [InlineData("open zebra", "zebra")]                   // nothing open fits
    public void A_name_that_is_no_app_means_the_open_window_it_fits(string answer, string app)
    {
        var steps = Planner.AimAtApps(Planner.Read(Short().Read(answer), out _)!, CalculatorInFront);
        Assert.Equal(app, Assert.Single(steps).Text("app"));
    }

    [Fact]
    public void Every_apps_example_is_made_of_steps_the_planner_takes()
    {
        Assert.NotEmpty(V2.ShortApps);
        foreach (var example in V2.ShortApps.SelectMany(a => a.Examples))
            Assert.True(Planner.Read(Short().Read(example.Steps), out var problem) is { Count: > 0 }, $"{example.Say}: {problem}");
    }

    [Fact]
    public void A_snapshot_with_open_windows_fits_the_contract() => ContractSchema.AssertValid(CalculatorInFront);

    private sealed class Server : HttpMessageHandler
    {
        public List<JsonObject> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var json = """{"data":[{"id":"OpenVINO/Qwen3.5-4B-int4-ov"}]}""";
            if (request.Method == HttpMethod.Post)
            {
                Bodies.Add((JsonObject)JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!);
                json = """{"choices":[{"message":{"content":"open notepad\ntype hi"}}],"usage":{"prompt_tokens":812}}""";
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    [Fact]
    public async Task The_server_gets_turns_no_tools_and_thinking_off()
    {
        var server = new Server();
        using var assist = new OpenVinoAssist(V2.Config.Slm, server);
        Assert.True(await assist.WaitForCheckAsync(TimeSpan.FromSeconds(5)));
        var run = new Run(data: V2);
        var request = run.Pipeline.Escalation.ShortRequest("start notepad and write hi", run.Screen.Current, run.Pipeline.State);
        var reply = await assist.CallToolsAsync(request, CancellationToken.None);
        Assert.Equal(["open_app", "type_text"], reply!.Calls.Select(c => c.Name));
        Assert.Equal(812, reply.PromptTokens);
        var body = server.Bodies[^1];
        Assert.False(body.ContainsKey("tools"));
        Assert.False(body["chat_template_kwargs"]!["enable_thinking"]!.GetValue<bool>());
        var roles = ((JsonArray)body["messages"]!).Select(m => m!["role"]!.GetValue<string>()).ToList();
        Assert.Equal("system", roles[0]);
        Assert.Equal("user", roles[^1]);
        Assert.Equal(2 + (2 * request.Turns.Count), roles.Count);
    }
}
