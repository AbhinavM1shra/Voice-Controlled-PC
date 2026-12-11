using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Assist;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// Issue 6: a server that refuses logprobs on one request retries that request without them, the
/// pick counts as unknown (not sure), and later requests ask for logprobs again. Only
/// <see cref="OpenAiCompatibleAssist.LogprobsRefusalsToGiveUp"/> refusals in a row turn them off.
/// </summary>
public class LogprobsFallbackTests
{
    /// <summary>A fake OpenAI-compatible server: /models, and chat completions that refuse logprobs while Refuse says so.</summary>
    private sealed class FakeServer : HttpMessageHandler
    {
        public Func<int, bool> Refuse { get; set; } = _ => false;
        public List<bool> AskedLogprobs { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/models", StringComparison.Ordinal))
                return Json("""{"data":[{"id":"phi-4-mini"}]}""");
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!.AsObject();
            var withLogprobs = body["logprobs"]?.GetValue<bool>() == true;
            AskedLogprobs.Add(withLogprobs);
            if (withLogprobs && Refuse(AskedLogprobs.Count(a => a)))
                return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("""{"error":"logprobs not supported"}""") };
            var logprobs = withLogprobs ? ""","logprobs":{"content":[{"token":"3","logprob":-0.05}]}""" : "";
            return Json($$"""{"choices":[{"message":{"role":"assistant","content":"3"}{{logprobs}}}]}""");
        }

        private static HttpResponseMessage Json(string json) =>
            new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    private static async Task<OpenVinoAssist> Connected(FakeServer server)
    {
        var assist = new OpenVinoAssist(new SlmConfig { Enabled = true, Runtime = "openvino", Model = "phi-4-mini", OpenVinoEndpoint = "http://localhost:8000/v1" }, server);
        Assert.True(await assist.WaitForCheckAsync(TimeSpan.FromSeconds(5)));
        return assist;
    }

    private static readonly SlmRequest Pick = new("system", "user", 1, "please send", "no_match", []);

    [Fact]
    public async Task A_refused_request_is_retried_without_logprobs_and_its_confidence_is_unknown()
    {
        var server = new FakeServer { Refuse = n => n == 1 };
        using var assist = await Connected(server);

        var reply = await assist.CompleteAsync(Pick, CancellationToken.None);

        Assert.NotNull(reply);
        Assert.Equal("3", reply.Text);
        Assert.Null(reply.Probability);
        Assert.True(reply.ConfidenceUnknown);
        Assert.Equal([true, false], server.AskedLogprobs);
        Assert.True(assist.LogprobsSupported);
        Assert.Equal(1, assist.LogprobsRefusalsInARow);
    }

    [Fact]
    public async Task One_refusal_does_not_turn_logprobs_off_for_later_requests()
    {
        var server = new FakeServer { Refuse = n => n == 1 };
        using var assist = await Connected(server);

        await assist.CompleteAsync(Pick, CancellationToken.None);
        var next = await assist.CompleteAsync(Pick, CancellationToken.None);

        Assert.NotNull(next);
        Assert.False(next.ConfidenceUnknown);
        Assert.Equal(Math.Exp(-0.05), next.Probability!.Value, 6);
        Assert.Equal([true, false, true], server.AskedLogprobs);
        Assert.Equal(0, assist.LogprobsRefusalsInARow);
    }

    [Fact]
    public async Task Only_refusals_in_a_row_turn_logprobs_off_and_later_picks_stay_unknown()
    {
        var server = new FakeServer { Refuse = _ => true };
        using var assist = await Connected(server);

        for (var i = 0; i < OpenAiCompatibleAssist.LogprobsRefusalsToGiveUp; i++)
        {
            Assert.True(assist.LogprobsSupported);
            await assist.CompleteAsync(Pick, CancellationToken.None);
        }
        Assert.False(assist.LogprobsSupported);
        server.AskedLogprobs.Clear();

        var later = await assist.CompleteAsync(Pick, CancellationToken.None);

        Assert.Equal([false], server.AskedLogprobs); // no wasted refused request any more
        Assert.True(later!.ConfidenceUnknown);
        Assert.Contains("unknown confidence", assist.Describe());
    }

    [Fact]
    public async Task A_pick_with_unknown_confidence_is_not_sure_so_it_lands_in_block_9s_ask_band()
    {
        var assist = new FakeAssist(r => new SlmReply(FakeAssist.Number(r, "click Send").ToString(), null) { ConfidenceUnknown = true });
        var run = new Run(assist: assist);
        run.Screen.SetFieldFocused(false);

        var (_, intent) = await run.SayAsync("please send | 0.95");

        Assert.Equal(IntentAction.Invoke, intent!.Action);
        Assert.Equal(0.95 * SlmEscalation.UnknownAnswerConfidence, intent.Confidence, 2);
        Assert.InRange(intent.Confidence, 0.60, 0.85 - 0.0001); // asked by Block 9, not run silently, not dropped
    }
}
