using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// Phase 1 of "Reliable planning with Qwen3.5-4B" (17 Dec 2026): the switches that make the same
/// words give the same plan (plan cache, recent commands only when referred to, example count, tool
/// subset, sampling). Each is off in understand.yaml until a bench shows it helps; these tests turn
/// them on one at a time.
/// </summary>
public class PlanningPhase1Tests
{
    /// <summary>Answers each request in turn and counts them.</summary>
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

    private static UnderstandData With(Func<SlmConfig, SlmConfig> change) =>
        Run.Data with { Config = Run.Data.Config with { Slm = change(Run.Data.Config.Slm) } };

    private static readonly SlmToolCall[] NotepadPlan =
    [
        Call("open_app", """{"app":"notepad"}"""),
        Call("type_text", """{"text":"hello"}"""),
    ];

    private static async Task<Intent> SayAsync(Run run, FakeSpeechSource speech, string line)
    {
        run.Screen.SetFieldFocused(false);
        var results = await run.Pipeline.ProcessAllAsync(speech.Parse(line), run.Screen.Current);
        var intent = Assert.Single(results).intent!;
        ContractSchema.AssertValid(intent);
        return intent;
    }

    private static ActionResult Result(Intent intent, ActionStatus status, string? error = null) => new()
    {
        TMs = 20_000, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = intent.SnapshotId,
        Action = intent.Action, Target = intent.Target, Status = status, Verified = null, Method = ExecMethod.Keyboard,
        StateBefore = null, StateAfter = null, Error = error, Sensitive = false, Say = null, Undo = null, ExecMs = 1, VerifyMs = 0,
    };

    /// <summary>Runs the plan that <paramref name="first"/> starts to the end, every step done.</summary>
    private static async Task RunToEndAsync(Run run, Intent first)
    {
        var intent = first;
        for (var i = 0; i < 10; i++)
        {
            run.Screen.SetFieldFocused(true);
            var next = await run.Pipeline.NextStepAsync(Result(intent, ActionStatus.Done), run.Screen.Current);
            if (next.Intents.Count == 0) return;
            intent = next.Intents[0];
        }
    }

    // ---- Dictation turned off in the app (24 Dec 2026) --------------------------------------------

    /// <summary>A step that types ends the plan with the reason, wherever in the plan it comes; the steps after it don't run.</summary>
    [Fact]
    public async Task With_dictation_off_a_plan_stops_where_it_would_type()
    {
        var off = Run.Data with { Config = Run.Data.Config with { Dictation = Run.Data.Config.Dictation with { IsOff = true } } };
        var speech = new FakeSpeechSource(new ScriptedClock(10_000));
        var run = new Run(assist: new Answers(NotepadPlan), data: off);
        var first = await SayAsync(run, speech, "open notepad and write hello | 0.95");
        Assert.Equal(IntentAction.OpenApp, first.Action);
        run.Screen.SetFieldFocused(true);
        var next = await run.Pipeline.NextStepAsync(Result(first, ActionStatus.Done), run.Screen.Current);
        Assert.Empty(next.Intents);
        Assert.Equal("Dictation is off. You can turn it on in Features.", next.Notice);

        run = new Run(assist: new Answers([Call("type_text", """{"text":"hello"}"""), Call("press_keys", """{"keys":"enter"}""")]), data: off);
        first = await SayAsync(run, speech, "write hello and send it | 0.95");
        Assert.Equal((IntentKind.None, UnderstandPipeline.ReasonDictationOff), (first.Kind, first.Args["reason"]!.GetValue<string>()));
        Assert.Empty((await run.Pipeline.NextStepAsync(Result(first, ActionStatus.Dropped), run.Screen.Current)).Intents);
    }

    // ---- Defaults --------------------------------------------------------------------------------

    [Fact]
    public void Understand_yaml_leaves_every_phase_1_switch_as_before()
    {
        var slm = Run.Data.Config.Slm;
        Assert.False(slm.PlanCache);
        Assert.Equal(3, slm.ExampleCount);
        Assert.False(slm.ToolSubset);
        Assert.Equal(RecentCommandsMode.Always, slm.RecentCommands);
        Assert.Equal(new SamplingConfig(), slm.Sampling);
        Assert.False(Run.Data.Config.Act.CheckKeys);
    }

    [Fact]
    public void Side_by_side_speech_decodes_are_on_unless_switched_off()
    {
        var yaml = File.ReadAllText(Path.Combine(UnderstandData.DefaultDirectory, "understand.yaml")).ReplaceLineEndings("\n");
        const string Section = "speech:\n";
        var at = yaml.IndexOf("\n" + Section, StringComparison.Ordinal) + 1;
        Assert.True(at > 0);
        Assert.True(ConfigLoader.Parse(yaml).Speech.RecheckSideBySide);
        Assert.False(ConfigLoader.Parse(yaml.Replace("recheck_side_by_side: true", "recheck_side_by_side: false", StringComparison.Ordinal)).Speech.RecheckSideBySide);
        var without = yaml[..at] + yaml[(yaml.IndexOf("\ndictation:\n", at, StringComparison.Ordinal) + 1)..];
        Assert.DoesNotContain("recheck_side_by_side", without, StringComparison.Ordinal);
        Assert.True(ConfigLoader.Parse(without).Speech.RecheckSideBySide);
    }

    [Fact]
    public void The_switches_are_read_and_bad_values_are_refused()
    {
        var yaml = File.ReadAllText(Path.Combine(UnderstandData.DefaultDirectory, "understand.yaml")).ReplaceLineEndings("\n"); // CRLF in the working copy
        var on = ConfigLoader.Parse(yaml
            .Replace("plan_cache: false", "plan_cache: true", StringComparison.Ordinal)
            .Replace("example_count: 3", "example_count: 5", StringComparison.Ordinal)
            .Replace("tool_subset: false", "tool_subset: true", StringComparison.Ordinal)
            .Replace("recent_commands: always", "recent_commands: when_referenced", StringComparison.Ordinal)
            .Replace("    temperature: 0\n", "    temperature: 0.7\n    top_p: 0.8\n    top_k: 20\n    presence_penalty: 1.5\n", StringComparison.Ordinal)
            .Replace("check_keys: false", "check_keys: true", StringComparison.Ordinal));
        Assert.True(on.Slm.PlanCache);
        Assert.Equal(5, on.Slm.ExampleCount);
        Assert.True(on.Slm.ToolSubset);
        Assert.Equal(RecentCommandsMode.WhenReferenced, on.Slm.RecentCommands);
        Assert.Equal(new SamplingConfig { Temperature = 0.7, TopP = 0.8, TopK = 20, PresencePenalty = 1.5 }, on.Slm.Sampling);
        Assert.True(on.Act.CheckKeys);

        Assert.Throws<InvalidDataException>(() => ConfigLoader.Parse(yaml.Replace("example_count: 3", "example_count: 9", StringComparison.Ordinal)));
        Assert.Throws<InvalidDataException>(() => ConfigLoader.Parse(yaml.Replace("recent_commands: always", "recent_commands: sometimes", StringComparison.Ordinal)));
        Assert.Throws<InvalidDataException>(() => ConfigLoader.Parse(yaml.Replace("    temperature: 0\n", "    temperature: 3\n", StringComparison.Ordinal)));
    }

    // ---- Plan cache ------------------------------------------------------------------------------

    [Fact]
    public async Task A_plan_that_ran_to_the_end_is_used_again_with_no_model_call()
    {
        var assist = new Answers(NotepadPlan);
        var run = new Run(assist: assist, data: With(s => s with { PlanCache = true, GoalAgent = false }));
        var speech = new FakeSpeechSource(new ScriptedClock(10_000));

        var first = await SayAsync(run, speech, "bring notepad up and type hello | 0.95");
        await RunToEndAsync(run, first);
        var again = await SayAsync(run, speech, "bring notepad up and type hello | 0.95");

        Assert.Single(assist.Prompts);
        Assert.Equal(1, run.Pipeline.Escalation.Plans.Count);
        Assert.Equal(IntentAction.OpenApp, again.Action);
        Assert.Equal("notepad", again.Args["app"]?.GetValue<string>());
        Assert.True(again.Args["slm_cached"]?.GetValue<bool>());
        Assert.Equal(first.Args[SlmEscalation.ReadBackArg]?.GetValue<string>(), again.Args[SlmEscalation.ReadBackArg]?.GetValue<string>());
    }

    [Fact]
    public async Task A_cached_plan_whose_step_fails_is_forgotten()
    {
        var assist = new Answers(NotepadPlan);
        var run = new Run(assist: assist, data: With(s => s with { PlanCache = true }));
        var speech = new FakeSpeechSource(new ScriptedClock(10_000));
        await RunToEndAsync(run, await SayAsync(run, speech, "bring notepad up and type hello | 0.95"));

        var again = await SayAsync(run, speech, "bring notepad up and type hello | 0.95");
        await run.Pipeline.NextStepAsync(Result(again, ActionStatus.Failed, "app_not_found"), run.Screen.Current);

        Assert.Equal(0, run.Pipeline.Escalation.Plans.Count);
    }

    [Fact]
    public async Task With_the_cache_off_every_request_asks_the_model()
    {
        var assist = new Answers(NotepadPlan, NotepadPlan);
        var run = new Run(assist: assist, data: With(s => s with { GoalAgent = false }));
        var speech = new FakeSpeechSource(new ScriptedClock(10_000));
        await RunToEndAsync(run, await SayAsync(run, speech, "bring notepad up and type hello | 0.95"));
        await SayAsync(run, speech, "bring notepad up and type hello | 0.95");

        Assert.Equal(2, assist.Prompts.Count);
        Assert.Equal(0, run.Pipeline.Escalation.Plans.Count);
    }

    [Fact]
    public void Plans_that_point_into_a_picture_or_ask_are_never_kept()
    {
        var cache = new PlanCache();
        cache.Keep("a", [new PlannedStep(SlmPlanner.ClickMark, new JsonObject { ["mark"] = 4 })]);
        cache.Keep("b", [new PlannedStep(SlmPlanner.AskUser, new JsonObject { ["question"] = "which one?" })]);
        cache.Keep("c", [new PlannedStep(SlmPlanner.OpenApp, new JsonObject { ["app"] = "notepad" })]);

        Assert.Null(cache.Find("a"));
        Assert.Null(cache.Find("b"));
        Assert.Equal(SlmPlanner.OpenApp, Assert.Single(cache.Find("c")!).Tool);
    }

    [Fact]
    public void The_cache_key_is_the_words_the_app_and_the_field_kind()
    {
        var screen = new FakeScreenModel(new ScriptedClock(9_000));
        screen.SetFieldFocused(false);
        var key = PlanCache.Key("Open Notepad, and type hello!", screen.Current);

        Assert.StartsWith("open notepad and type hello|", key);
        Assert.EndsWith("|none", key);
        Assert.Equal(key, PlanCache.Key("open notepad and type hello", screen.Current));
    }

    [Fact]
    public void The_cache_keeps_its_newest_plans_and_reads_its_file_back()
    {
        var path = Path.Combine(Path.GetTempPath(), $"plan-cache-test-{Guid.NewGuid():N}.json");
        try
        {
            var cache = new PlanCache(path, capacity: 2);
            foreach (var app in new[] { "notepad", "word", "excel" })
                cache.Keep(app, [new PlannedStep(SlmPlanner.OpenApp, new JsonObject { ["app"] = app })]);

            var read = new PlanCache(path, capacity: 2);
            Assert.Equal(2, read.Count);
            Assert.Null(read.Find("notepad"));
            Assert.Equal("excel", read.Find("excel")![0].Text("app"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    // ---- Recent commands, examples, tools ----------------------------------------------------------

    [Fact]
    public void Recent_commands_go_only_when_the_words_point_back()
    {
        var run = new Run(data: With(s => s with { RecentCommands = RecentCommandsMode.WhenReferenced }));
        var planner = run.Pipeline.Escalation.Planner;

        Assert.DoesNotContain("RECENT COMMANDS", planner.User("open notepad", run.Screen.Current, run.Pipeline.State));
        Assert.Contains("RECENT COMMANDS", planner.User("do that again", run.Screen.Current, run.Pipeline.State));
        Assert.Contains("RECENT COMMANDS", new Run().Pipeline.Escalation.Planner.User("open notepad", run.Screen.Current, run.Pipeline.State));
        Assert.True(SlmPlanner.PointsBack("undo it"));
        Assert.False(SlmPlanner.PointsBack("open the calculator"));
    }

    [Fact]
    public void Example_count_sets_how_many_examples_go_with_a_request()
    {
        const string heard = "open notepad and write buy eggs then save it";
        var some = new Run().Pipeline.Escalation.Planner.User(heard, new Run().Screen.Current, new Run().Pipeline.State);
        var none = new Run(data: With(s => s with { ExampleCount = 0 })).Pipeline.Escalation.Planner;

        Assert.Contains("EXAMPLES", some);
        Assert.DoesNotContain("EXAMPLES", none.User(heard, new Run().Screen.Current, new Run().Pipeline.State));
        Assert.Single(none.Retrieval.Nearest(heard, 1));
    }

    [Fact]
    public void Tool_subset_drops_the_control_tools_on_a_screen_with_no_controls()
    {
        var run = new Run(data: With(s => s with { ToolSubset = true }));
        var planner = run.Pipeline.Escalation.Planner;
        var bare = run.Screen.Current with { Controls = [] };
        static List<string> Names(JsonArray tools) => [.. tools.Select(t => t!["function"]!["name"]!.GetValue<string>())];

        Assert.Equal(Names(planner.Tools()), Names(planner.Subset(planner.Tools(), run.Screen.Current)));
        var subset = Names(planner.Subset(planner.Tools(), bare));
        Assert.DoesNotContain(SlmPlanner.UiInvoke, subset);
        Assert.DoesNotContain(SlmPlanner.UiToggle, subset);
        Assert.Contains(SlmPlanner.UiFind, subset);
        Assert.Contains(SlmPlanner.OpenApp, subset);
        Assert.Equal(Names(planner.Tools()), Names(new Run().Pipeline.Escalation.Planner.Subset(planner.Tools(), bare)));
    }

    // ---- Sampling ----------------------------------------------------------------------------------

    private sealed class FakeServer : HttpMessageHandler
    {
        public List<JsonObject> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/models", StringComparison.Ordinal))
                return Json("""{"data":[{"id":"OpenVINO/Qwen3.5-4B-int4-ov"}]}""");
            Requests.Add(JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!.AsObject());
            return Json("""{"choices":[{"message":{"role":"assistant","content":"none"},"finish_reason":"stop"}]}""");
        }

        private static HttpResponseMessage Json(string json) =>
            new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    [Fact]
    public async Task Planner_requests_carry_slm_sampling_and_others_stay_greedy()
    {
        var server = new FakeServer();
        var config = new SlmConfig
        {
            Enabled = true, Model = "qwen3.5-4b", ToolModel = "qwen3.5-4b", OpenVinoEndpoint = "http://localhost:8000/v1",
            Sampling = new SamplingConfig { Temperature = 0.7, TopP = 0.8, TopK = 20, PresencePenalty = 1.5 },
        };
        using var assist = new OpenVinoAssist(config, server);
        Assert.True(await assist.WaitForCheckAsync(TimeSpan.FromSeconds(5)));
        JsonArray tools = [new JsonObject { ["type"] = "function" }];

        await assist.CallToolsAsync(new SlmToolRequest("system", "user", tools, 320, "open notepad") { Sample = true }, CancellationToken.None);
        await assist.CallToolsAsync(new SlmToolRequest("system", "user", tools, 100, "aim"), CancellationToken.None);

        var planned = server.Requests[0];
        Assert.Equal(0.7, planned["temperature"]!.GetValue<double>());
        Assert.Equal(0.8, planned["top_p"]!.GetValue<double>());
        Assert.Equal(20, planned["top_k"]!.GetValue<int>());
        Assert.Equal(1.5, planned["presence_penalty"]!.GetValue<double>());
        var aimed = server.Requests[1];
        Assert.Equal(0, aimed["temperature"]!.GetValue<double>());
        Assert.Null(aimed["top_p"]);
    }
}
