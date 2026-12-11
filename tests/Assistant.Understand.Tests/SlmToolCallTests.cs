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
/// Issue 7 (decision 5): block 6b with tool calls. The model calls one function per contract
/// action; every call is checked against its function's schema and the screen; several calls are
/// a plan, sent as one intent per step with the utterance's id. slm.mode menu, or a server without
/// the tool model, or one that refuses tools, keeps the menu.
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
        var run = new Run(app: app, assist: assist, data: data ?? Run.ToolCallsData);
        run.Screen.SetFieldFocused(false);
        return run;
    }

    private static UnderstandData With(Func<SlmConfig, SlmConfig> change) =>
        Run.ToolCallsData with { Config = Run.ToolCallsData.Config with { Slm = change(Run.ToolCallsData.Config.Slm) } };

    private static string Rejected(Intent intent) => intent.Args["slm_rejected"]!.GetValue<string>();

    private static string? Reason(Intent intent) => intent.Args["reason"]?.GetValue<string>();

    // ---- The default is tool calls --------------------------------------------------------

    [Fact]
    public void Understand_yaml_plans_with_qwen3_and_a_plan_cap_of_8()
    {
        var slm = Run.Data.Config.Slm;
        Assert.Equal(SlmModes.Planner, slm.Mode); // the 10 Dec redesign
        Assert.Contains(slm.ToolModel, new[] { "qwen3-4b", "qwen3.5:4b" }); // OVMS, or Ollama (10 Dec)
        Assert.Equal(8, slm.MaxPlanSteps);
        Assert.Equal("phi-4-mini", slm.Model); // the menu model stays
    }

    // ---- One call ---------------------------------------------------------------------------

    [Fact]
    public async Task One_call_becomes_one_command_with_unknown_confidence()
    {
        var assist = Calling(Call("invoke", """{"control":"c1"}"""));
        var (decision, intent) = await CommandMode(assist).SayAsync("hit the send button | 0.95");

        var ask = Assert.Single(assist.Asks);
        Assert.Contains("c1: Send (Button)", ask.UserPrompt);
        Assert.Contains("HEARD: \"hit the send button\"", ask.UserPrompt);
        Assert.DoesNotContain(assist.MenuCalls, c => c.Ask != SlmAsk.Prewarm);
        Assert.Equal(Mode.Command, decision.Mode);
        Assert.Equal(IntentKind.Command, intent!.Kind);
        Assert.Equal(IntentAction.Invoke, intent.Action);
        Assert.Equal("Send", intent.Target!.Name);
        Assert.Equal("slm", intent.Args["source"]!.GetValue<string>());
        Assert.Equal("tool_calls", intent.Args["slm_mode"]!.GetValue<string>());
        Assert.Equal("fake-qwen3", intent.Args["model"]!.GetValue<string>());
        Assert.Null(intent.Args["plan_id"]); // one step is not a plan
        Assert.Equal(0.95, intent.Confidence); // no logprobs with tools: how sure the words were (Block 9 asks anyway)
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
        var assist = Calling(Call("switch_app", """{"app":"Word"}"""));
        var (_, intent) = await CommandMode(assist)
            .SayAsync("switch:0.94 to:1.0 word:0.29 and:1.0 go:1.0 down:1.0 a:1.0 bit:1.0 | 0.29");

        Assert.Single(assist.Asks);
        Assert.Equal(IntentKind.Command, intent!.Kind);
        Assert.Equal(0.94, intent.Confidence); // the second least sure word
    }

    [Fact]
    public async Task Two_unsure_words_still_stop_the_model()
    {
        var assist = Calling(Call("scroll", """{"direction":"down"}"""));
        var (_, intent) = await CommandMode(assist).SayAsync("showing:0.60 for:0.32 a:0.06 star:0.54 for:0.44 that:0.63 | 0.06");

        Assert.Empty(assist.Asks);
        Assert.Equal(IntentKind.None, intent!.Kind);
    }

    [Fact]
    public void Short_utterances_keep_their_least_sure_word()
    {
        var escalation = new Run().Pipeline.Escalation;
        var speech = new FakeSpeechSource(new ScriptedClock(10_000)).Parse("close:0.44 now:0.81 | 0.44");
        Assert.Equal(0.44, escalation.SpeechConfidence(speech));
    }

    [Fact]
    public async Task Ignore_weakest_words_0_is_the_least_sure_word_as_before()
    {
        var assist = Calling(Call("switch_app", """{"app":"Word"}"""));
        var data = With(s => s with { IgnoreWeakestWords = 0 });
        var (_, intent) = await CommandMode(assist, data)
            .SayAsync("switch:0.94 to:1.0 word:0.29 and:1.0 go:1.0 down:1.0 a:1.0 bit:1.0 | 0.29");

        Assert.Empty(assist.Asks);
        Assert.Equal(IntentKind.None, intent!.Kind);
    }

    // ---- Pre-filter: app names (field run 10 Dec) ---------------------------------------------

    [Theory]
    [InlineData("hop over to word")]
    [InlineData("take me to notepad")]
    public async Task Words_naming_an_app_pass_the_pre_filter(string words)
    {
        var assist = Calling(Call("switch_app", """{"app":"Word"}"""));
        await CommandMode(assist).SayAsync($"{words} | 0.95");
        Assert.Single(assist.Asks);
    }

    // ---- Shortened function names (field run 10 Dec) ----------------------------------------

    [Fact]
    public async Task A_shortened_function_name_is_read_as_the_one_it_starts()
    {
        var (_, intent) = await CommandMode(Calling(Call("close", "{}"))).SayAsync("shut it down please | 0.95");

        Assert.Equal(IntentKind.Command, intent!.Kind);
        Assert.Equal(IntentAction.CloseWindow, intent.Action);
    }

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
    public async Task A_call_without_a_control_gets_its_target_and_fixed_args_from_commands_yaml()
    {
        var (_, intent) = await CommandMode(Calling(Call("scroll", """{"direction":"down","amount":3}"""))).SayAsync("go down a bit | 0.95");

        Assert.Equal(IntentAction.Scroll, intent!.Action);
        Assert.Equal("down", intent.Args["direction"]!.GetValue<string>());
        Assert.Equal(3, intent.Args["amount"]!.GetValue<int>());
    }

    [Fact]
    public async Task No_call_is_not_a_command()
    {
        var (_, intent) = await CommandMode(Saying("none")).SayAsync("hit the send button | 0.95");

        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(SlmEscalation.ReasonNotACommand, Reason(intent));
    }

    // ---- The functions ----------------------------------------------------------------------

    [Fact]
    public async Task The_functions_come_from_commands_yaml_and_the_screen()
    {
        var assist = Saying("none");
        await CommandMode(assist).SayAsync("hit the send button | 0.95");
        var tools = Assert.Single(assist.Asks).Tools;
        JsonNode? Fn(string name) => tools.Select(t => t!["function"]).FirstOrDefault(f => f!["name"]!.GetValue<string>() == name);

        var invoke = Fn("invoke")!;
        var controls = invoke["parameters"]!["properties"]!["control"]!["enum"]!.AsArray().Select(c => c!.GetValue<string>()).ToList();
        Assert.Contains("c1", controls); // Send has the Invoke pattern
        Assert.DoesNotContain("c3", controls); // Sent Items has not
        Assert.Equal(["control"], invoke["parameters"]!["required"]!.AsArray().Select(r => r!.GetValue<string>()));
        Assert.False(invoke["parameters"]!["additionalProperties"]!.GetValue<bool>());

        var directions = Fn("scroll")!["parameters"]!["properties"]!["direction"]!["enum"]!.AsArray().Select(d => d!.GetValue<string>()).ToList();
        Assert.Contains("down", directions);
        Assert.Contains("up", directions);
        Assert.NotNull(Fn("switch_app")!["parameters"]!["properties"]!["app"]);

        // slm.menu_exclude: press_keys, click_number, stop, the mode switches.
        Assert.Null(Fn("press_keys"));
        Assert.Null(Fn("click_number"));
        Assert.Null(Fn("stop"));
        Assert.Null(Fn("type_text"));
    }

    // ---- Plans ------------------------------------------------------------------------------

    [Fact]
    public async Task Several_calls_are_a_plan_one_intent_per_step_with_the_utterance_id()
    {
        var assist = Calling(Call("switch_app", """{"app":"Word"}"""), Call("scroll", """{"direction":"down"}"""));
        var run = CommandMode(assist);

        var speech = new FakeSpeechSource(new ScriptedClock(10_000), firstUtteranceId: 7).Parse("hop over to word and go down a bit | 0.95");
        var results = await run.Pipeline.ProcessAllAsync(speech, run.Screen.Current);
        foreach (var (decision, i) in results)
        {
            ContractSchema.AssertValid(decision);
            ContractSchema.AssertValid(i!);
        }

        Assert.Equal(2, results.Count);
        var (first, second) = (results[0].intent!, results[1].intent!);
        Assert.Equal(IntentAction.SwitchApp, first.Action);
        Assert.Equal("Word", first.Args["app"]!.GetValue<string>());
        Assert.Equal(IntentAction.Scroll, second.Action);
        Assert.All(results, r => Assert.Equal(7, r.intent!.UtteranceId));
        Assert.NotEqual(first.IntentId, second.IntentId);
        Assert.Equal(first.IntentId, second.Args["plan_id"]!.GetValue<int>());
        Assert.Equal(first.IntentId, first.Args["plan_id"]!.GetValue<int>());
        Assert.Equal([1, 2], results.Select(r => r.intent!.Args["plan_step"]!.GetValue<int>()));
        Assert.All(results, r => Assert.Equal(2, r.intent!.Args["plan_steps"]!.GetValue<int>()));
        Assert.All(results, r => Assert.Equal("slm", r.intent!.Args["source"]!.GetValue<string>()));
    }

    [Fact]
    public async Task A_plan_longer_than_max_plan_steps_is_rejected_whole()
    {
        var calls = Enumerable.Range(0, 6).Select(_ => Call("scroll", """{"direction":"down"}""")).ToArray();
        var (_, intent) = await CommandMode(Calling(calls)).SayAsync("go down a lot | 0.95");

        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(SlmEscalation.ReasonInvalid, Reason(intent));
        Assert.Contains("more than slm.max_plan_steps 5", Rejected(intent));
    }

    [Fact]
    public async Task Max_plan_steps_comes_from_understand_yaml()
    {
        var calls = Enumerable.Range(0, 3).Select(_ => Call("scroll", """{"direction":"down"}""")).ToArray();
        var (_, intent) = await CommandMode(Calling(calls), With(s => s with { MaxPlanSteps = 2 })).SayAsync("go down a lot | 0.95");

        Assert.Equal(SlmEscalation.ReasonInvalid, Reason(intent!));
    }

    [Fact]
    public async Task A_control_step_after_the_window_changed_goes_on_in_the_new_window()
    {
        // Field run 10 Dec: "switch to notepad and make it bold" was rejected whole.
        var assist = Calling(Call("switch_app", """{"app":"Word"}"""), Call("invoke", """{"control":"c1"}"""));
        var (_, intent) = await CommandMode(assist).SayAsync("hop over to word and hit send | 0.95");

        Assert.Equal(IntentKind.Command, intent!.Kind);
        Assert.Equal(IntentAction.SwitchApp, intent.Action);
        Assert.True(intent.Args["slm_continues"]!.GetValue<bool>()); // the rest is asked on the new window
        Assert.Null(intent.Args["plan_id"]); // one step left: not a plan
    }

    [Fact]
    public async Task A_plan_that_starts_on_the_old_windows_control_after_nothing_changed_is_kept_whole()
    {
        var assist = Calling(Call("invoke", """{"control":"c1"}"""), Call("switch_app", """{"app":"Word"}"""));
        var (_, intent) = await CommandMode(assist).SayAsync("hit send then switch to word | 0.95");

        Assert.Equal(2, intent!.Args["plan_steps"]!.GetValue<int>());
        Assert.Null(intent.Args["slm_continues"]);
    }

    // ---- Rejected calls ---------------------------------------------------------------------

    [Theory]
    [InlineData("launch_rockets", """{}""", "is not an action in commands.yaml")]
    [InlineData("press_keys", """{"keys":"alt+f4"}""", "is not offered")] // slm.menu_exclude
    [InlineData("invoke", """{"control":"c99"}""", "is not one of")] // no such control
    [InlineData("invoke", """{"control":"c3"}""", "is not one of")] // on screen, but no Invoke pattern
    [InlineData("invoke", """{}""", "missing \"control\"")]
    [InlineData("scroll", """{"direction":"down","speed":"fast"}""", "\"speed\" is not a parameter")]
    [InlineData("scroll", """{"direction":"sideways"}""", "is not one of")]
    [InlineData("scroll", """{"direction":"down","amount":5000}""", "out of range")]
    [InlineData("scroll", """{"direction":"down","amount":"three"}""", "is not of type integer")]
    [InlineData("switch_app", """{"app":" "}""", "is empty")]
    [InlineData("scroll", """{"direction":"down""", "not a JSON object")]
    public async Task Unknown_actions_and_schema_invalid_args_are_rejected(string name, string arguments, string why)
    {
        var (_, intent) = await CommandMode(Calling(Call(name, arguments))).SayAsync("hit the send button | 0.95");

        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(SlmEscalation.ReasonInvalid, Reason(intent));
        Assert.Contains(why, Rejected(intent));
    }

    [Fact]
    public async Task One_bad_step_rejects_the_whole_plan()
    {
        var assist = Calling(Call("scroll", """{"direction":"down"}"""), Call("invoke", """{"control":"c99"}"""));
        var (_, intent) = await CommandMode(assist).SayAsync("go down and hit that | 0.95");

        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(SlmEscalation.ReasonInvalid, Reason(intent));
    }

    // ---- Calls left in the text -------------------------------------------------------------

    [Theory]
    [InlineData("""<tool_call>{"name":"invoke","arguments":{"control":"c1"}}</tool_call>""")]
    [InlineData("""<think></think><tool_call>{"name": "invoke", "arguments": {"control": "c1"}}</tool_call>""")]
    [InlineData("""{"name":"invoke","arguments":{"control":"c1"}}""")]
    [InlineData("```json\n[{\"name\":\"invoke\",\"arguments\":\"{\\\"control\\\":\\\"c1\\\"}\"}]\n```")]
    public async Task Calls_the_server_left_in_the_content_are_read(string content)
    {
        var (_, intent) = await CommandMode(Saying(content)).SayAsync("hit the send button | 0.95");

        Assert.Equal(IntentAction.Invoke, intent!.Action);
        Assert.Equal("Send", intent.Target!.Name);
    }

    [Fact]
    public async Task Broken_json_in_the_content_is_rejected_not_ignored()
    {
        var (_, intent) = await CommandMode(Saying("""<tool_call>{"name":"invoke","arguments":{"control":</tool_call>""")).SayAsync("hit the send button | 0.95");

        Assert.Equal(SlmEscalation.ReasonInvalid, Reason(intent!));
    }

    // ---- The mode switch and the menu fallback ----------------------------------------------

    [Fact]
    public async Task Mode_menu_uses_the_menu_even_with_a_tool_model()
    {
        var assist = Calling(Call("invoke", """{"control":"c1"}"""));
        assist.Menu = request => new SlmReply(FakeAssist.Number(request, "click Send").ToString(), 0.9);

        var (_, intent) = await CommandMode(assist, With(s => s with { Mode = SlmModes.Menu })).SayAsync("please send | 0.95");

        Assert.Empty(assist.Asks);
        // Block 6b asks with the commands alone first ("click Send" is not there: 0), then the full menu.
        Assert.Equal([SlmAsk.PickCommand, SlmAsk.Pick], assist.MenuCalls.Where(c => c.Ask != SlmAsk.Prewarm).Select(c => c.Ask));
        Assert.Equal(IntentAction.Invoke, intent!.Action);
        Assert.Null(intent.Args["slm_mode"]);
        Assert.Equal(0.855, intent.Confidence); // the menu's logprobs
    }

    [Fact]
    public async Task Without_the_tool_model_on_the_server_the_menu_is_used()
    {
        var assist = Calling(Call("invoke", """{"control":"c1"}"""));
        assist.SupportsTools = false;
        assist.Menu = request => new SlmReply(FakeAssist.Number(request, "click Send").ToString(), 0.9);

        var (_, intent) = await CommandMode(assist).SayAsync("please send | 0.95");

        Assert.Empty(assist.ToolCalls);
        Assert.Equal(IntentAction.Invoke, intent!.Action);
    }

    [Fact]
    public async Task Tools_refused_falls_back_to_the_menu_for_that_utterance()
    {
        var assist = new FakeToolAssist(_ => null) { Menu = request => new SlmReply(FakeAssist.Number(request, "click Send").ToString(), 0.9) };

        var (_, intent) = await CommandMode(assist).SayAsync("please send | 0.95");

        Assert.Single(assist.Asks);
        Assert.Equal(IntentAction.Invoke, intent!.Action);
        Assert.Equal("fake-phi", intent.Args["model"]!.GetValue<string>());
    }

    [Fact]
    public async Task Existing_menu_assists_keep_working_with_mode_tool_calls()
    {
        // FakeAssist has no tools (ILanguageAssist's defaults), as Foundry Local today.
        var (_, intent) = await CommandMode(FakeAssist.Picking("click Send")).SayAsync("please send | 0.95");

        Assert.Equal(IntentAction.Invoke, intent!.Action);
    }

    [Fact]
    public async Task A_slow_tool_answer_is_slm_unavailable_not_a_menu_retry()
    {
        var slow = new SlowToolAssist();
        var (_, intent) = await CommandMode(slow, With(s => s with { ToolTimeoutMs = 100 })).SayAsync("please send | 0.95");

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

    private static async Task<OpenVinoAssist> Connected(FakeServer server, string mode = SlmModes.ToolCalls)
    {
        var config = new SlmConfig
        {
            Enabled = true, Runtime = "openvino", Model = "phi-4-mini", ToolModel = "qwen3-4b", Mode = mode,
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

    // ---- Ollama (10 Dec): same API, its own tag and its own way to turn thinking off -------------

    private static async Task<OllamaAssist> ConnectedOllama(FakeServer server)
    {
        var config = new SlmConfig
        {
            Enabled = true, Runtime = SlmRuntimes.Ollama, Model = "phi-4-mini", ToolModel = "qwen3.5:4b", Mode = SlmModes.ToolCalls,
        };
        var assist = new OllamaAssist(config, server);
        Assert.True(await assist.WaitForCheckAsync(TimeSpan.FromSeconds(5)));
        return assist;
    }

    [Fact]
    public async Task Ollama_gets_its_tag_and_reasoning_effort_none_on_tool_calls_and_menu_picks()
    {
        var server = new FakeServer { Models = """{"object":"list","data":[{"id":"qwen3.5:4b","object":"model"}]}""" };
        using var assist = await ConnectedOllama(server);

        Assert.Equal("http://127.0.0.1:11434/v1", assist.BaseUrl);
        Assert.Equal("qwen3.5:4b", assist.ToolModelId);
        Assert.Equal("qwen3.5:4b", assist.Model); // no Phi-4-mini there: the menu asks it too
        await assist.CallToolsAsync(Ask, CancellationToken.None);
        await assist.CompleteAsync(new SlmRequest("system", "menu", 1, "go down", "no_match", []), CancellationToken.None);

        Assert.Equal(2, server.Requests.Count);
        Assert.All(server.Requests, body =>
        {
            Assert.Equal("none", body["reasoning_effort"]!.GetValue<string>()); // else qwen3.5 thinks: 10 s, and an empty menu pick
            Assert.Null(body["chat_template_kwargs"]);
        });
        Assert.StartsWith("Ollama, model qwen3.5:4b, available", assist.Describe());
    }

    [Fact]
    public async Task Ovms_keeps_chat_template_kwargs_and_its_menu_request_is_unchanged()
    {
        var server = new FakeServer();
        using var assist = await Connected(server);

        await assist.CompleteAsync(new SlmRequest("system", "menu", 1, "go down", "no_match", []), CancellationToken.None);

        var menu = Assert.Single(server.Requests);
        Assert.Null(menu["reasoning_effort"]);
        Assert.Null(menu["chat_template_kwargs"]);
    }

    [Fact]
    public void Ollama_is_a_runtime_in_understand_yaml()
    {
        Assert.IsType<OllamaAssist>(LanguageAssist.Create(new SlmConfig { Enabled = true, Runtime = SlmRuntimes.Ollama }));
        var slm = UnderstandData.Load().Config.Slm;
        Assert.Contains(slm.Runtime, new[] { SlmRuntimes.Ollama, SlmRuntimes.OpenVino });
        Assert.Equal("http://127.0.0.1:11434/v1", slm.OllamaEndpoint);
    }

    [Fact]
    public async Task Mode_menu_never_asks_with_tools()
    {
        var server = new FakeServer();
        using var assist = await Connected(server, SlmModes.Menu);

        Assert.False(assist.SupportsTools);
    }

    [Fact]
    public async Task End_to_end_a_fake_ovms_plan_becomes_two_intents()
    {
        var server = new FakeServer
        {
            Reply = """
                {"role":"assistant","content":"","tool_calls":[
                  {"id":"a","type":"function","function":{"name":"scroll","arguments":"{\"direction\": \"down\"}"}},
                  {"id":"b","type":"function","function":{"name":"invoke","arguments":"{\"control\": \"c1\"}"}}]}
                """,
        };
        using var assist = await Connected(server);
        var run = CommandMode(assist);

        var speech = new FakeSpeechSource(new ScriptedClock(10_000), firstUtteranceId: 3).Parse("go down and hit send | 0.95");
        var results = await run.Pipeline.ProcessAllAsync(speech, run.Screen.Current);

        Assert.Equal([IntentAction.Scroll, IntentAction.Invoke], results.Select(r => r.intent!.Action));
        foreach (var (_, i) in results) ContractSchema.AssertValid(i!);
        var tools = server.Requests.Last(r => r["tools"] is not null && r["max_tokens"]!.GetValue<int>() > 1)["tools"]!.AsArray();
        Assert.Contains(tools, t => t!["function"]!["name"]!.GetValue<string>() == "invoke");
    }
}
