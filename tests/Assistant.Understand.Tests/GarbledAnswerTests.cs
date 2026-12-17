using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Assist.Context;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// 16 Dec 2026 (SLM measure, scripts/test-slm.ps1 -Repeat 10): what Qwen3-4B int4 sent, as recorded from OVMS's stream.
/// Steps hidden after a call's arguments (a garbled &lt;/tool_call&gt;), errors in the stream, and empty answers.
/// </summary>
public class GarbledAnswerTests
{
    private static SlmToolCall Call(string name, string arguments) => SlmTools.Call(name, System.Text.Json.Nodes.JsonValue.Create(arguments));

    private static readonly System.Text.Json.JsonSerializerOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string Shown(IEnumerable<SlmToolCall> calls) => string.Join("; ", calls.Select(c => $"{c.Name}{c.Arguments?.ToJsonString(Plain) ?? c.RawArguments}"));

    [Fact]
    public void A_step_written_after_the_arguments_is_read()
    {
        var call = Call("press_keys", "{\"keys\": \"alt+left\"}}\n latter, press_keys(keys=\"f5\")");
        Assert.Equal("alt+left", call.Arguments!["keys"]!.GetValue<string>());
        Assert.Equal("latter, press_keys(keys=\"f5\")", call.After);

        var calls = SlmTools.Calls(new SlmToolReply([call], ""));
        Assert.Equal("""press_keys{"keys":"alt+left"}; press_keys{"keys":"f5"}""", Shown(calls));
    }

    [Fact]
    public void A_whole_call_object_after_the_arguments_is_read()
    {
        var call = Call("system_set", "{\"property\": \"dark_mode\", \"value\": \"on\"}}\nolley\n{\"name\": \"system_set\", \"arguments\": {\"property\": \"brightness\", \"change\": \"down\"}}\nolley");
        var calls = SlmTools.Calls(new SlmToolReply([call], ""));
        Assert.Equal("""system_set{"property":"dark_mode","value":"on"}; system_set{"property":"brightness","change":"down"}""", Shown(calls));
    }

    [Fact]
    public void A_step_the_model_also_makes_properly_is_not_added_twice()
    {
        // "open a new tab": the model's reasoning names ctrl+t, then it calls it.
        var calls = SlmTools.Calls(new SlmToolReply(
        [
            Call("open_app", "{\"app\": \"chrome\"}}\n latter, press_keys(keys=\"ctrl+t\") to open a"),
            Call("press_keys", "{\"keys\": \"ctrl+t\"}}"),
        ], ""));
        Assert.Equal("""open_app{"app":"chrome"}; press_keys{"keys":"ctrl+t"}""", Shown(calls));

        // Named again after the call it is in: not a second call.
        var again = SlmTools.Calls(new SlmToolReply([Call("open_app", "{\"app\": \"outlook\"}} open_app(app=\"outlook\")")], ""));
        Assert.Equal("""open_app{"app":"outlook"}""", Shown(again));
    }

    [Theory]
    [InlineData("{\"text\": \"hello world\"}}\nッシュ")]
    [InlineData("{\"app\": \"outlook\"}}\n latter, the user said \"click Send.\" So, I need to click the \"Send\" button (in Outlook).")]
    [InlineData("{\"keys\": \"ctrl+t\"}}")]
    public void Stray_words_and_reasoning_after_the_arguments_add_nothing(string arguments)
    {
        var call = Call("type_text", arguments);
        Assert.Single(SlmTools.Calls(new SlmToolReply([call], "")));
    }

    [Fact]
    public void Numbers_and_flags_in_the_call_syntax_keep_their_type()
    {
        var calls = SlmTools.Calls(new SlmToolReply([Call("system_set", "{\"property\": \"volume\", \"value\": 20}} system_set(property='mute', value=true) press_keys(keys=\"volume_down\", times=3)")], ""));
        Assert.Equal("""system_set{"property":"volume","value":20}; system_set{"property":"mute","value":true}; press_keys{"keys":"volume_down","times":3}""", Shown(calls));
    }

    [Fact]
    public void In_the_text_alone_a_whole_call_object_is_a_call_but_the_call_syntax_is_not()
    {
        var garbled = SlmTools.Calls(new SlmToolReply([], "</tool_call>\n{\"name\": \"click\", \"arguments\": {\"name\": \"Bookmark this tab\"}}\n jdbcTemplate</tool_call>"));
        Assert.Equal("""click{"name":"Bookmark this tab"}""", Shown(garbled));

        // The model thinking aloud (16 Dec 2026, the first answer after a start): not a plan.
        Assert.Empty(SlmTools.Calls(new SlmToolReply([], "So, the function calls would be: - press_keys(keys=\"ctrl+t\") to open a new tab. - press_keys(keys=\"ctrl+t\") again.")));
    }

    [Fact]
    public void An_error_in_the_stream_leaves_out_the_call_it_broke()
    {
        string[] lines =
        [
            """data: {"choices":[{"index":0,"delta":{"tool_calls":[{"id":"a","type":"function","index":0,"function":{"name":"open_app"}}]},"finish_reason":null}]}""",
            """data: {"choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"function":{"arguments":"{\"app\": \"chrome\"}"}}]},"finish_reason":null}]}""",
            """data: {"choices":[{"index":0,"delta":{"tool_calls":[{"id":"b","type":"function","index":1,"function":{"name":"open"}}]},"finish_reason":null}]}""",
            """data: {"choices":[{"index":0,"delta":{"tool_calls":[{"index":1,"function":{"arguments":"{\"target\": \"bl"}}]},"finish_reason":null}]}""",
            """data: {"error":{"message":"Generated tool call structure is not valid","type":"server_error","code":500}}""",
            "data: [DONE]",
        ];
        var stream = new ToolCallStream();
        foreach (var line in lines) stream.Feed(line);

        Assert.Equal("Generated tool call structure is not valid", stream.Error);
        Assert.Equal("""open_app{"app":"chrome"}""", Shown(stream.Completed));
    }

    /// <summary>Gives the replies in turn, then the last one again.</summary>
    private sealed class Replies(params SlmToolReply[] replies) : ILanguageAssist
    {
        public int Asked { get; private set; }
        public bool IsAvailable => true;
        public string Model => "fake-qwen3";
        public bool SupportsTools => true;
        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => Task.FromResult<SlmReply?>(new SlmReply("0", 0.9));

        public Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            if (request.Prewarm) return Task.FromResult<SlmToolReply?>(new SlmToolReply([], ""));
            return Task.FromResult<SlmToolReply?>(replies[Math.Min(Asked++, replies.Length - 1)]);
        }
    }

    private static async Task<(PlanCheck Check, Replies Assist)> Check(string heard, params SlmToolReply[] replies)
    {
        var assist = new Replies(replies);
        var run = new Run(FakeApp.Chrome, assist: assist);
        return (await run.Pipeline.Escalation.CheckPlanAsync(heard, run.Screen.Current, run.Pipeline.State), assist);
    }

    [Fact]
    public async Task An_empty_answer_is_asked_once_more()
    {
        var (check, assist) = await Check("open notepad and type hello world",
            new SlmToolReply([], ""), new SlmToolReply([Call("open_app", """{"app":"notepad"}"""), Call("type_text", """{"text":"hello world"}""")], ""));

        Assert.Equal(2, assist.Asked);
        Assert.Equal(PlanCheck.Plan, check.Verdict);
        Assert.True(check.Reply!.Retried);
        Assert.Contains("asked once more", string.Join("\n", PlanReport.Lines(check, "Google Chrome")));
    }

    [Fact]
    public async Task Only_once_and_only_when_the_answer_is_empty()
    {
        var (twice, assist) = await Check("I'll call you back after lunch", new SlmToolReply([], ""));
        Assert.Equal(2, assist.Asked);
        Assert.Equal(PlanCheck.NotACommand, twice.Verdict);

        var (text, textAssist) = await Check("I'll call you back after lunch", new SlmToolReply([], "That is not a command."));
        Assert.Equal(1, textAssist.Asked);
        Assert.Equal(PlanCheck.NotACommand, text.Verdict);
    }

    [Fact]
    public async Task A_server_error_with_no_whole_call_is_no_answer_not_a_non_command()
    {
        var (check, assist) = await Check("open bluetooth settings", new SlmToolReply([], "") { Error = "Generated tool call structure is not valid" });
        Assert.Equal(1, assist.Asked);
        Assert.Equal(PlanCheck.NoAnswer, check.Verdict);
        Assert.Contains("Generated tool call structure is not valid", check.Problem);
    }

    [Fact]
    public async Task The_report_shows_the_text_after_the_arguments_and_the_calls_read_from_it()
    {
        var (check, _) = await Check("go back and reload the page",
            new SlmToolReply([Call("press_keys", "{\"keys\": \"alt+left\"}}\n latter, press_keys(keys=\"f5\")")], ""));
        var report = string.Join("\n", PlanReport.Lines(check, "Google Chrome"));

        Assert.Equal(PlanCheck.Plan, check.Verdict);
        Assert.Equal(2, check.Steps.Count);
        Assert.Contains("then, in the same arguments: latter, press_keys(keys=\"f5\")", report);
        Assert.Contains("read 1 more call out of the text after a call's arguments", report);
    }
}
