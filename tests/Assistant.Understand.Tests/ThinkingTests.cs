using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Assistant.Understand.Assist;
using Assistant.Understand.Assist.Chat;
using Assistant.Understand.Config;
using Assistant.Understand.Text;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>slm.think (21 Dec 2026): the short planner may think first, capped or not, for talk only or for everything.</summary>
public class ThinkingTests
{
    private static UnderstandData With(ThinkMode think, bool forAll = false, int tokens = 160) => Run.Data with
    {
        Config = Run.Data.Config with { Slm = Run.Data.Config.Slm with { Planner = PlannerVersion.V2, Think = think, ThinkForAll = forAll, ThinkTokens = tokens } },
    };

    /// <summary>Answers each planner request with the next of <paramref name="answers"/> (content, finish_reason).</summary>
    private sealed class Server(params (string Content, string Finish)[] answers) : HttpMessageHandler
    {
        private int _next;
        public List<JsonObject> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var json = """{"data":[{"id":"OpenVINO/Qwen3.5-4B-int4-ov"}]}""";
            if (request.Method == HttpMethod.Post)
            {
                Bodies.Add((JsonObject)JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!);
                var (content, finish) = answers[Math.Min(_next++, answers.Length - 1)];
                json = new JsonObject
                {
                    ["choices"] = new JsonArray(new JsonObject { ["finish_reason"] = finish, ["message"] = new JsonObject { ["content"] = content } }),
                    ["usage"] = new JsonObject { ["prompt_tokens"] = 900, ["completion_tokens"] = 50 },
                }.ToJsonString();
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    private static async Task<(SlmToolReply? Reply, Server Server)> PlanAsync(UnderstandData data, string heard, params (string, string)[] answers)
    {
        var server = new Server(answers);
        using var assist = new OpenVinoAssist(data.Config.Slm, server);
        Assert.True(await assist.WaitForCheckAsync(TimeSpan.FromSeconds(5)));
        var run = new Run(data: data);
        var request = run.Pipeline.Escalation.ShortRequest(heard, run.Screen.Current, run.Pipeline.State);
        return (await assist.CallToolsAsync(request, CancellationToken.None), server);
    }

    [Fact]
    public void Understand_yaml_leaves_thinking_off_and_the_chat_rules_off()
    {
        var file = UnderstandData.Load().Config;
        Assert.Equal(ThinkMode.Off, file.Slm.Think);
        Assert.Equal(160, file.Slm.ThinkTokens);
        Assert.False(file.Slm.ThinkForAll);
        Assert.False(file.Chat.Repairs);
    }

    [Theory]
    [InlineData("open notepad and write a thank you note", true)]
    [InlineData("can you tell me something about brown bears", true)]
    [InlineData("open calculator and tell me a riddle", true)]
    [InlineData("good morning", true)]
    [InlineData("open chrome and search for youtube", false)]
    [InlineData("minimize this window", false)]
    public void Talk_is_told_from_plain_commands(string heard, bool talk) =>
        Assert.Equal(talk, ChatPrompts.LooksLikeTalk(TextNorm.Parts(TextNorm.Simplify(heard)), ["computer"]));

    [Fact]
    public void Only_talk_thinks_unless_think_for_is_all()
    {
        var talk = new Run(data: With(ThinkMode.Capped)).Pipeline.Escalation;
        Assert.Equal(160, talk.ThinkFor("what are polar bears"));
        Assert.Null(talk.ThinkFor("minimize this window"));
        Assert.Equal(0, new Run(data: With(ThinkMode.Full, forAll: true)).Pipeline.Escalation.ThinkFor("minimize this window"));
        Assert.Null(new Run(data: With(ThinkMode.Off, forAll: true)).Pipeline.Escalation.ThinkFor("what are polar bears"));
    }

    [Fact]
    public async Task Thinking_that_ends_in_time_gives_the_steps_after_it()
    {
        var (reply, server) = await PlanAsync(With(ThinkMode.Capped), "what are polar bears",
            ("They ask a question about an animal, so reply.\n</think>\n\nreply what are polar bears", "stop"));
        Assert.Equal(["reply"], reply!.Calls.Select(c => c.Name));
        Assert.True(reply.Thought);
        Assert.False(reply.ThinkCut);
        var body = Assert.Single(server.Bodies, b => b["messages"] is not null);
        Assert.True(body["chat_template_kwargs"]!["enable_thinking"]!.GetValue<bool>());
        Assert.Equal(160, body["max_tokens"]!.GetValue<int>());
        Assert.False(body.ContainsKey("stream"));
    }

    [Fact]
    public async Task Thinking_cut_at_the_cap_goes_with_a_second_request_that_does_not_think()
    {
        var (reply, server) = await PlanAsync(With(ThinkMode.Capped), "can you please write me an essay on polar bears",
            ("They want text made up for them, an essay, which is compose, not", "length"),
            ("compose an essay on polar bears", "stop"));
        Assert.Equal(["compose"], reply!.Calls.Select(c => c.Name));
        Assert.True(reply.ThinkCut);
        Assert.Equal(100, reply.CompletionTokens);
        var second = server.Bodies.Where(b => b["messages"] is not null).ToList()[1];
        Assert.False(second["chat_template_kwargs"]!["enable_thinking"]!.GetValue<bool>());
        Assert.Contains("Your notes so far: They want text made up for them", second["messages"]!.AsArray()[^1]!["content"]!.GetValue<string>());
    }

    [Fact]
    public async Task Full_thinking_has_room_and_a_plain_command_is_not_made_to_think()
    {
        var (_, server) = await PlanAsync(With(ThinkMode.Full), "write a packing list for a beach holiday", ("</think>\ncompose packing list for a beach holiday", "stop"));
        Assert.True(server.Bodies.Last(b => b["messages"] is not null)["max_tokens"]!.GetValue<int>() > 4096);

        var (plain, quiet) = await PlanAsync(With(ThinkMode.Full), "minimize this window", ("minimize", "stop"));
        Assert.False(plain!.Thought);
        Assert.False(quiet.Bodies.Last(b => b["messages"] is not null)["chat_template_kwargs"]!["enable_thinking"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("<think>a</think>\nreply hi", false, "a", "reply hi", true)]
    [InlineData("a\n</think>\n\nreply hi", false, "a\n", "reply hi", true)]
    [InlineData("still thinking about it", true, "still thinking about it", "", false)]
    [InlineData("reply hi", false, "", "reply hi", true)]
    public void A_thinking_answer_is_split_into_notes_and_steps(string content, bool cut, string thoughts, string answer, bool closed) =>
        Assert.Equal((thoughts, answer, closed), OpenAiCompatibleAssist.SplitThinking(new JsonObject { ["content"] = content }, cut));

    [Fact]
    public void A_server_that_splits_reasoning_off_is_read_too() =>
        Assert.Equal(("why", "reply hi", true), OpenAiCompatibleAssist.SplitThinking(new JsonObject { ["content"] = "reply hi", ["reasoning_content"] = "why" }, false));
}
