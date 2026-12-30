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
/// Block 6b's tool calls: which words reach the model, reading the calls, talking to OpenVINO Model
/// Server, and the menu when the server has no tool model or refuses tools.
/// </summary>
public class SlmToolCallTests
{
    /// <summary>A scripted tool-calling SLM; the menu answer is used only when 6b falls back to the menu.</summary>
    private sealed class FakeToolAssist(Func<SlmToolRequest, SlmToolReply?> answer) : ILanguageAssist
    {
        public bool IsAvailable => true;

        public string Model => "fake-qwen3";

        public bool SupportsTools { get; set; } = true;

        public Func<SlmRequest, SlmReply?> Menu { get; set; } = _ => new SlmReply("0", 0.9);

        public List<SlmToolRequest> ToolCalls { get; } = [];

        public List<SlmRequest> MenuCalls { get; } = [];

        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct)
        {
            lock (MenuCalls) MenuCalls.Add(request);
            return Task.FromResult(request.Ask == SlmAsk.Prewarm ? new SlmReply("", null) : Menu(request) is { } r ? r with { Model = "fake-phi" } : null);
        }

        public Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            lock (ToolCalls) ToolCalls.Add(request);
            if (request.Prewarm) return Task.FromResult<SlmToolReply?>(new SlmToolReply([], ""));
            return Task.FromResult(answer(request) is { } a ? a with { Model = "fake-qwen3", LatencyMs = 120 } : null);
        }

        public IReadOnlyList<SlmToolRequest> Asks => [.. ToolCalls.Where(c => !c.Prewarm)];
    }

    private static SlmToolCall Call(string name, string arguments) => SlmTools.Call(name, JsonValue.Create(arguments));

    private static FakeToolAssist Calling(params SlmToolCall[] calls) => new(_ => new SlmToolReply(calls, ""));

    private static FakeToolAssist Saying(string content) => new(_ => new SlmToolReply([], content));

    private static Run CommandMode(ILanguageAssist assist, UnderstandData? data = null, FakeApp app = FakeApp.Outlook)
    {
        var run = new Run(app: app, assist: assist, data: data ?? Run.Data);
        run.Screen.SetFieldFocused(false);
        return run;
    }

    private static UnderstandData With(Func<SlmConfig, SlmConfig> change) =>
        Run.Data with { Config = Run.Data.Config with { Slm = change(Run.Data.Config.Slm) } };

    private static string Rejected(Intent intent) => intent.Args["slm_rejected"]!.GetValue<string>();

    private static string? Reason(Intent intent) => intent.Args["reason"]?.GetValue<string>();

    // ---- The default --------------------------------------------------------

    [Fact]
    public void Understand_yaml_plans_with_qwen3_and_a_plan_cap_of_10()
    {
        var slm = Run.Data.Config.Slm;
        Assert.Equal(["qwen3.5-4b", "qwen3-4b"], slm.ToolModels); // one model by default (17 Dec 2026: two models measured mixed)
        Assert.Equal(10, slm.MaxPlanSteps);
        Assert.Equal("phi-4-mini", slm.Model); // the menu model stays
    }

    [Theory]
    [InlineData("and go down a bit | 0.64", 0.64)] // field run 10 Dec: was 0.48, dropped as "Didn't catch that"
    [InlineData("just go back to sleep | 0.65", 0.65)]
    public async Task A_pick_heard_between_0_60_and_0_80_stays_in_Block_9s_ask_band(string line, double expected)
    {
        var (_, intent) = await CommandMode(Calling(Call("scroll", """{"direction":"down"}"""))).SayAsync(line);

        Assert.Equal(IntentKind.Command, intent!.Kind);
        Assert.Equal(expected, intent.Confidence);
        Assert.True(intent.Confidence >= 0.60); // Block 9 (AskAt 0.60) asks instead of dropping
    }

    // ---- One unsure word (field run 10 Dec) ---------------------------------------------------

    [Fact]
    public async Task One_unsure_word_no_longer_keeps_a_clear_sentence_from_the_model()
    {
        var assist = Calling(Call("open_app", """{"app":"Word"}"""));
        var (_, intent) = await CommandMode(assist, Run.PlannerOnly)
            .SayAsync("switch:0.94 to:1.0 word:0.29 and:1.0 take:1.0 it:1.0 from:1.0 there:1.0 | 0.29");

        Assert.Single(assist.Asks);
        Assert.Equal(IntentKind.Command, intent!.Kind);
        Assert.Equal(0.94, intent.Confidence); // the second least sure word
    }

    [Fact]
    public async Task Two_unsure_words_still_stop_the_model()
    {
        var assist = Calling(Call("scroll", """{"direction":"down"}"""));
        var (_, intent) = await CommandMode(assist).SayAsync("showing:0.60 for:0.32 a:0.06 star:0.54 for:0.44 that:0.63 | 0.06 | hands_free");

        Assert.Empty(assist.Asks);
        Assert.Equal(IntentKind.None, intent!.Kind);
    }

    [Fact]
    public void Short_utterances_keep_their_least_sure_word()
    {
        var escalation = new Run().Pipeline.Escalation;
        var speech = new FakeSpeechSource(new ScriptedClock(10_000)).Parse("close:0.44 now:0.81 | 0.44 | hands_free");
        Assert.Equal(0.44, escalation.SpeechConfidence(speech));
    }

    [Fact]
    public async Task Ignore_weakest_words_0_is_the_least_sure_word_as_before()
    {
        var assist = Calling(Call("open_app", """{"app":"Word"}"""));
        var data = With(s => s with { IgnoreWeakestWords = 0 });
        data = data with { Config = data.Config with { Thresholds = data.Config.Thresholds with { HandsFreeAskFrom = 1 } } }; // or the mean of the words would do
        var (_, intent) = await CommandMode(assist, data)
            .SayAsync("switch:0.94 to:1.0 word:0.29 and:1.0 go:1.0 down:1.0 a:1.0 bit:1.0 | 0.29 | hands_free");

        Assert.Empty(assist.Asks);
        Assert.Equal(IntentKind.None, intent!.Kind);
    }

    // ---- Pre-filter: app names (field run 10 Dec) ---------------------------------------------

    [Theory]
    [InlineData("word is where i want to be")] // "hop over to Word" needs no model any more
    [InlineData("it is time for notepad again")]
    public async Task Words_naming_an_app_pass_the_pre_filter(string words)
    {
        var assist = Calling(Call("open_app", """{"app":"Word"}"""));
        await CommandMode(assist).SayAsync($"{words} | 0.95");
        Assert.Single(assist.Asks);
    }

    // ---- Reading the calls -------------------------------------------------------------------

    [Fact]
    public void A_shortened_name_that_starts_two_functions_is_left_alone()
    {
        var tools = new JsonArray(
            new JsonObject { ["function"] = new JsonObject { ["name"] = "list_start" } },
            new JsonObject { ["function"] = new JsonObject { ["name"] = "list_end" } });
        Assert.Equal("list", SlmTools.Resolve(Call("list", "{}"), tools).Name);
        Assert.Equal("list_end", SlmTools.Resolve(Call("list end", "{}"), tools).Name);
    }

    [Fact]
    public async Task No_call_is_not_a_command()
    {
        var (_, intent) = await CommandMode(Saying("none")).SayAsync("please send this on its way | 0.95");

        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(SlmEscalation.ReasonNotACommand, Reason(intent));
    }

    // ---- Plans ------------------------------------------------------------------------------

    [Fact]
    public async Task Max_plan_steps_comes_from_understand_yaml()
    {
        var calls = Enumerable.Range(0, 3).Select(_ => Call("scroll", """{"direction":"down"}""")).ToArray();
        var (_, intent) = await CommandMode(Calling(calls), With(s => s with { MaxPlanSteps = 2 })).SayAsync("show me what is lower down | 0.95");

        Assert.Equal(SlmEscalation.ReasonInvalid, Reason(intent!));
    }

    // ---- Calls left in the text -------------------------------------------------------------

    [Theory]
    [InlineData("""<tool_call>{"name":"click","arguments":{"name":"Send"}}</tool_call>""")]
    [InlineData("""<think></think><tool_call>{"name": "click", "arguments": {"name": "Send"}}</tool_call>""")]
    [InlineData("""{"name":"click","arguments":{"name":"Send"}}""")]
    [InlineData("```json\n[{\"name\":\"click\",\"arguments\":\"{\\\"name\\\":\\\"Send\\\"}\"}]\n```")]
    public async Task Calls_the_server_left_in_the_content_are_read(string content)
    {
        var (_, intent) = await CommandMode(Saying(content)).SayAsync("please send this on its way | 0.95");

        Assert.Equal(IntentAction.Invoke, intent!.Action);
        Assert.Equal("Send", intent.Target!.Name);
    }

    [Fact]
    public async Task Broken_json_in_the_content_is_rejected_not_ignored()
    {
        var (_, intent) = await CommandMode(Saying("""<tool_call>{"name":"click","arguments":{"name":</tool_call>""")).SayAsync("please send this on its way | 0.95");

        Assert.Equal(SlmEscalation.ReasonInvalid, Reason(intent!));
    }

    // ---- The menu fallback ----------------------------------------------

    [Fact]
    public async Task Without_the_tool_model_on_the_server_the_menu_is_used()
    {
        var assist = Calling(Call("click", """{"name":"Send"}"""));
        assist.SupportsTools = false;
        assist.Menu = request => new SlmReply(FakeAssist.Number(request, "click Send").ToString(), 0.9);

        var (_, intent) = await CommandMode(assist).SayAsync("please send this on its way | 0.95");

        Assert.Empty(assist.ToolCalls);
        Assert.Equal(IntentAction.Invoke, intent!.Action);
    }

    [Fact]
    public async Task Tools_refused_falls_back_to_the_menu_for_that_utterance()
    {
        var assist = new FakeToolAssist(_ => null) { Menu = request => new SlmReply(FakeAssist.Number(request, "click Send").ToString(), 0.9) };

        var (_, intent) = await CommandMode(assist).SayAsync("please send this on its way | 0.95");

        Assert.Single(assist.Asks);
        Assert.Equal(IntentAction.Invoke, intent!.Action);
        Assert.Equal("fake-phi", intent.Args["model"]!.GetValue<string>());
    }

    [Fact]
    public async Task Menu_only_assists_keep_working()
    {
        // FakeAssist has no tools (ILanguageAssist's defaults).
        var (_, intent) = await CommandMode(FakeAssist.Picking("click Send")).SayAsync("please send this on its way | 0.95");

        Assert.Equal(IntentAction.Invoke, intent!.Action);
    }

    [Fact]
    public async Task A_slow_tool_answer_is_slm_unavailable_not_a_menu_retry()
    {
        var slow = new SlowToolAssist();
        var (_, intent) = await CommandMode(slow, With(s => s with { ToolTimeoutMs = 100, ColdToolTimeoutMs = 100, StepBudgetMs = 200, MaxPlanSteps = 1 })).SayAsync("please send this on its way | 0.95");

        Assert.Equal(SlmEscalation.ReasonUnavailable, Reason(intent!));
        Assert.Equal(0, slow.MenuCalls);
    }

    private sealed class SlowToolAssist : ILanguageAssist
    {
        public int MenuCalls;

        public bool IsAvailable => true;

        public string Model => "slow";

        public bool SupportsTools => true;

        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct)
        {
            if (request.Ask != SlmAsk.Prewarm) Interlocked.Increment(ref MenuCalls);
            return Task.FromResult<SlmReply?>(null);
        }

        public async Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            await Task.Delay(TimeSpan.FromSeconds(5), CancellationToken.None);
            return new SlmToolReply([], "none");
        }
    }

    // ---- Over HTTP (OpenVinoAssist and a fake OVMS) -----------------------------------------

    /// <summary>A fake OVMS: /models lists <see cref="Models"/>; chat completions answer with <see cref="Reply"/> or refuse tools.</summary>
    private sealed class FakeServer : HttpMessageHandler
    {
        public string Models { get; set; } = """{"data":[{"id":"OpenVINO/Qwen3-4B-int4-ov"}]}""";
        public bool RefuseTools { get; set; }
        public string Reply { get; set; } = """{"role":"assistant","content":"none"}""";
        public List<JsonObject> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/models", StringComparison.Ordinal)) return Json(Models);
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!.AsObject();
            Requests.Add(body);
            if (body["tools"] is not null && RefuseTools)
                return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("""{"error":"tools not supported"}""") };
            if (body["tools"] is null) return Json("""{"choices":[{"message":{"role":"assistant","content":"0"}}]}""");
            return Json($$"""{"choices":[{"message":{{Reply}},"finish_reason":"tool_calls"}]}""");
        }

        private static HttpResponseMessage Json(string json) =>
            new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    private static async Task<OpenVinoAssist> Connected(FakeServer server)
    {
        var config = new SlmConfig
        {
            Enabled = true, Model = "phi-4-mini", ToolModel = "qwen3-4b",
            OpenVinoEndpoint = "http://localhost:8000/v1",
        };
        var assist = new OpenVinoAssist(config, server);
        Assert.True(await assist.WaitForCheckAsync(TimeSpan.FromSeconds(5)));
        return assist;
    }

    private static readonly SlmToolRequest Ask = new("system", "user", [new JsonObject { ["type"] = "function" }], 320, "hit send");

    [Fact]
    public async Task The_request_has_the_tools_the_tool_model_and_thinking_off()
    {
        var server = new FakeServer();
        using var assist = await Connected(server);

        Assert.True(assist.SupportsTools);
        Assert.Equal("OpenVINO/Qwen3-4B-int4-ov", assist.ToolModelId);
        await assist.CallToolsAsync(Ask, CancellationToken.None);

        var body = Assert.Single(server.Requests);
        Assert.Equal("OpenVINO/Qwen3-4B-int4-ov", body["model"]!.GetValue<string>());
        Assert.Equal("auto", body["tool_choice"]!.GetValue<string>());
        Assert.Single(body["tools"]!.AsArray());
        Assert.False(body["chat_template_kwargs"]!["enable_thinking"]!.GetValue<bool>());
        Assert.Null(body["logprobs"]);
        Assert.Equal(320, body["max_tokens"]!.GetValue<int>());
    }

    [Fact]
    public async Task Tool_calls_are_read_with_arguments_as_a_json_string()
    {
        var server = new FakeServer
        {
            Reply = """
                {"role":"assistant","content":"","tool_calls":[
                  {"id":"a","type":"function","function":{"name":"switch_app","arguments":"{\"app\": \"Word\"}"}},
                  {"id":"b","type":"function","function":{"name":"scroll","arguments":"{\"direction\": \"down\"}"}}]}
                """,
        };
        using var assist = await Connected(server);

        var reply = await assist.CallToolsAsync(Ask, CancellationToken.None);

        Assert.NotNull(reply);
        Assert.Equal(["switch_app", "scroll"], reply.Calls.Select(c => c.Name));
        Assert.Equal("Word", reply.Calls[0].Arguments!["app"]!.GetValue<string>());
        Assert.Equal("OpenVINO/Qwen3-4B-int4-ov", reply.Model);
    }

    [Fact]
    public async Task Refused_tools_give_no_reply_so_6b_uses_the_menu()
    {
        var server = new FakeServer { RefuseTools = true };
        using var assist = await Connected(server);

        Assert.Null(await assist.CallToolsAsync(Ask, CancellationToken.None));
        Assert.True(assist.IsAvailable); // the server is still there for the menu
        Assert.Contains("tools refused (400)", assist.Describe());
    }

    [Fact]
    public async Task Only_qwen3_served_the_menu_asks_it_too()
    {
        var server = new FakeServer();
        using var assist = await Connected(server);

        Assert.Equal("OpenVINO/Qwen3-4B-int4-ov", assist.Model);
    }

    [Fact]
    public async Task Only_phi_served_no_tools_and_the_menu_uses_phi()
    {
        var server = new FakeServer { Models = """{"data":[{"id":"OpenVINO/Phi-4-mini-instruct-int4-ov"}]}""" };
        using var assist = await Connected(server);

        Assert.False(assist.SupportsTools);
        Assert.Equal("OpenVINO/Phi-4-mini-instruct-int4-ov", assist.Model);
        Assert.Contains("qwen3-4b is not served: the menu is used", assist.Describe());
        Assert.Null(await assist.CallToolsAsync(Ask, CancellationToken.None));
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task The_menu_request_turns_thinking_off_as_the_tool_path_does()
    {
        // 17 Dec 2026: Qwen3.5-4B thinks by default, so a menu pick (and the start-up test question)
        // came back "" when only the tool path turned thinking off. A template with no thinking (Phi-4-mini) ignores it.
        var server = new FakeServer();
        using var assist = await Connected(server);

        await assist.CompleteAsync(new SlmRequest("system", "menu", 1, "go down", "no_match", []), CancellationToken.None);
        await assist.CallToolsAsync(Ask, CancellationToken.None);

        Assert.Equal(2, server.Requests.Count);
        var (menu, tools) = (server.Requests[0], server.Requests[1]);
        Assert.Null(menu["reasoning_effort"]);
        Assert.False(menu["chat_template_kwargs"]!["enable_thinking"]!.GetValue<bool>());
        Assert.Equal(tools["chat_template_kwargs"]!.ToJsonString(), menu["chat_template_kwargs"]!.ToJsonString());
    }

    // ---- Two models (17 Dec 2026): Qwen3-4B plans from text, Qwen3.5-4B reads the window ------

    private const string BothServed = """{"data":[{"id":"OpenVINO/Qwen3-4B-int4-ov"},{"id":"OpenVINO/Qwen3.5-4B-int4-ov"}]}""";

    private static async Task<OpenVinoAssist> ConnectedTwoModels(FakeServer server)
    {
        var shipped = Run.Data.Config.Slm with { OpenVinoEndpoint = "http://localhost:8000/v1", ToolModel = "qwen3-4b, qwen3.5-4b" };
        var assist = new OpenVinoAssist(shipped, server);
        Assert.True(await assist.WaitForCheckAsync(TimeSpan.FromSeconds(5)));
        return assist;
    }

    private static readonly SlmImage Picture = new([1, 2, 3], 640, 400, [0, 0, 1280, 800], 0.5, 1);

    private static JsonNode? UserContentOf(JsonObject body) => body["messages"]![1]!["content"];

    [Fact]
    public async Task With_both_served_text_goes_to_qwen3_and_a_picture_to_qwen35()
    {
        var server = new FakeServer { Models = BothServed };
        using var assist = await ConnectedTwoModels(server);

        Assert.Equal("OpenVINO/Qwen3-4B-int4-ov", assist.ToolModelId);
        Assert.Equal("OpenVINO/Qwen3.5-4B-int4-ov", assist.VisionModelId);
        Assert.True(assist.SupportsVision);
        await assist.CallToolsAsync(Ask, CancellationToken.None);
        await assist.CallToolsAsync(Ask with { Image = Picture }, CancellationToken.None);
        await assist.CallToolsAsync(Ask with { Image = Picture with { Jpeg = [] } }, CancellationToken.None); // OCR words only: text

        Assert.Equal("OpenVINO/Qwen3-4B-int4-ov", server.Requests[0]["model"]!.GetValue<string>());
        Assert.IsType<JsonValue>(UserContentOf(server.Requests[0]), exactMatch: false);
        Assert.Equal("OpenVINO/Qwen3.5-4B-int4-ov", server.Requests[1]["model"]!.GetValue<string>());
        Assert.IsType<JsonArray>(UserContentOf(server.Requests[1]));
        Assert.Equal("OpenVINO/Qwen3-4B-int4-ov", server.Requests[2]["model"]!.GetValue<string>());
    }

    [Fact]
    public async Task With_only_qwen3_served_there_is_no_vision_and_nothing_carries_a_picture()
    {
        var server = new FakeServer();
        using var assist = await ConnectedTwoModels(server);

        Assert.Equal("OpenVINO/Qwen3-4B-int4-ov", assist.ToolModelId);
        Assert.Null(assist.VisionModelId);
        Assert.False(assist.SupportsVision);
        await assist.CallToolsAsync(Ask with { Image = Picture }, CancellationToken.None);
        var body = Assert.Single(server.Requests);
        Assert.Equal("OpenVINO/Qwen3-4B-int4-ov", body["model"]!.GetValue<string>());
        Assert.IsType<JsonValue>(UserContentOf(body), exactMatch: false);
    }

    [Fact]
    public async Task With_only_qwen35_served_it_plans_and_sees_as_one_model()
    {
        var server = new FakeServer { Models = """{"data":[{"id":"OpenVINO/Qwen3.5-4B-int4-ov"}]}""" };
        using var assist = await ConnectedTwoModels(server);

        Assert.Equal("OpenVINO/Qwen3.5-4B-int4-ov", assist.ToolModelId);
        Assert.Equal("OpenVINO/Qwen3.5-4B-int4-ov", assist.VisionModelId);
        await assist.CallToolsAsync(Ask, CancellationToken.None);
        await assist.CallToolsAsync(Ask with { Image = Picture }, CancellationToken.None);
        Assert.All(server.Requests, b => Assert.Equal("OpenVINO/Qwen3.5-4B-int4-ov", b["model"]!.GetValue<string>()));
    }

    [Fact]
    public async Task The_shipped_config_is_one_model_even_with_both_served()
    {
        // Shipped tool_model: qwen3.5-4b, qwen3-4b with both served: everything on Qwen3.5-4B.
        var server = new FakeServer { Models = BothServed };
        var single = Run.Data.Config.Slm with { OpenVinoEndpoint = "http://localhost:8000/v1" };
        using var assist = new OpenVinoAssist(single, server);
        Assert.True(await assist.WaitForCheckAsync(TimeSpan.FromSeconds(5)));

        Assert.Equal("OpenVINO/Qwen3.5-4B-int4-ov", assist.ToolModelId);
        Assert.Equal("OpenVINO/Qwen3.5-4B-int4-ov", assist.VisionModelId);
    }

    [Fact]
    public async Task A_vision_model_that_reads_no_images_is_not_used()
    {
        var server = new FakeServer { Models = BothServed };
        var wrong = Run.Data.Config.Slm with
        {
            OpenVinoEndpoint = "http://localhost:8000/v1",
            Vision = Run.Data.Config.Slm.Vision with { Model = "qwen3-4b" },
        };
        using var assist = new OpenVinoAssist(wrong, server);
        Assert.True(await assist.WaitForCheckAsync(TimeSpan.FromSeconds(5)));
        Assert.False(assist.SupportsVision);
    }

    [Fact]
    public async Task Qwen3_asked_the_menu_has_thinking_off()
    {
        // With thinking on, Qwen3's one-token answer is the start of a think block: live on
        // 2026-12-14, "What is 2 + 3?" got "ência"; with thinking off, "5".
        var server = new FakeServer();
        using var assist = await Connected(server);

        await assist.CompleteAsync(new SlmRequest("system", "menu", 1, "go down", "no_match", []), CancellationToken.None);

        var menu = Assert.Single(server.Requests);
        Assert.Null(menu["reasoning_effort"]);
        Assert.False(menu["chat_template_kwargs"]!["enable_thinking"]!.GetValue<bool>());
    }
}
