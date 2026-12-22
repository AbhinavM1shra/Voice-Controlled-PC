using System.Diagnostics;
using System.Net;
using System.Text;
using Assistant.Understand;
using Assistant.Understand.Assist;
using Assistant.Understand.Config;

namespace Assistant.Voice.Tests;

/// <summary>
/// Block 6b in the voice console: the server it starts (and stops), the test question that says
/// the model really answers, --slm, and the typed commands (":slm", ";slm", "slm").
/// </summary>
public class SlmConsoleTests
{
    private static readonly SlmConfig Slm = UnderstandData.Load().Config.Slm;

    [Theory]
    [InlineData("slm", "slm", "")]
    [InlineData(":slm status", "slm", "status")]
    [InlineData(";slm off", "slm", "off")] // ':' typed with Right Shift, the talk key, which is swallowed
    [InlineData("  :Apps  Microsoft Teams ", "apps", "Microsoft Teams")]
    public void Typed_commands_need_no_colon(string line, string command, string arg) =>
        Assert.Equal((command, arg), ConsoleCommand.Parse(line));

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(":")]
    public void An_empty_line_is_no_command(string line) => Assert.Null(ConsoleCommand.Parse(line));

    [Theory]
    [InlineData("http://127.0.0.1:8000/v1", 8000)]
    [InlineData("http://localhost:9001/v1", 9001)]
    [InlineData("http://10.0.0.5:8000/v1", null)]
    [InlineData("auto", null)]
    [InlineData(null, null)]
    public void Only_a_server_on_this_machine_is_started(string? endpoint, int? port) =>
        Assert.Equal(port, SlmServer.LocalPort(endpoint));

    [Fact]
    public void Slm_options()
    {
        Assert.True(VoiceOptions.Parse([]).StartSlm);
        Assert.False(VoiceOptions.Parse([]).CheckSlm);
        Assert.True(VoiceOptions.Parse(["--slm"]).CheckSlm);
        Assert.False(VoiceOptions.Parse(["--no-slm-start"]).StartSlm);
        // 16 Dec 2026, screen perception: OCR alongside each utterance is for measuring, off by default.
        Assert.False(VoiceOptions.Parse([]).OcrMeasure);
        Assert.True(VoiceOptions.Parse(["--ocr-measure"]).OcrMeasure);
    }

    [Fact]
    public void Nothing_is_started_when_6b_is_off_or_for_a_remote_server()
    {
        Assert.Null(SlmServer.TryStart(NullAssist.Instance, Slm, out var why));
        Assert.Contains("6b is off", why);

        using var remote = new OpenVinoAssist(Slm with { OpenVinoEndpoint = "http://10.0.0.5:8000/v1" }, new FakeServer());
        Assert.Null(SlmServer.TryStart(remote, Slm with { OpenVinoEndpoint = "http://10.0.0.5:8000/v1" }, out why));
        Assert.Contains("not on this machine", why);
    }

    [Fact]
    public async Task The_test_question_says_what_the_model_answered()
    {
        using var assist = new OpenVinoAssist(Slm, new FakeServer());
        await using var watch = new SlmWatch(assist, _ => { });

        Assert.True(await watch.FirstCheckAsync(TimeSpan.FromSeconds(5)));
        var (answered, line) = await watch.TestAsync(TimeSpan.FromSeconds(5));

        Assert.True(answered);
        Assert.Contains($"\"{SlmWatch.TestQuestion}\" answered \"5\"", line);
    }

    [Fact]
    public async Task After_the_test_question_a_long_warm_up_question_is_sent()
    {
        var server = new FakeServer();
        using var assist = new OpenVinoAssist(Slm, server);
        await using var watch = new SlmWatch(assist, _ => { });

        Assert.True(await watch.FirstCheckAsync(TimeSpan.FromSeconds(5)));
        var (answered, line) = await watch.TestAsync(TimeSpan.FromSeconds(5));

        Assert.True(answered);
        Assert.Contains("warm-up with a full screen's menu in", line);
        Assert.Equal([SlmWatch.TestQuestion, SlmWatch.WarmUpQuestion], server.Questions);
        // As long as a full screen's menu (Word's 143 items gave the longest real prompt, about 1130 tokens).
        Assert.Equal(SlmWatch.WarmUpItems, SlmWatch.WarmUpQuestion.Split('\n').Count(l => l.Length > 0 && char.IsAsciiDigit(l[0])));
        Assert.True(SlmWatch.WarmUpItems >= 140);
        Assert.Contains($"\n{SlmWatch.WarmUpItems}. click ", SlmWatch.WarmUpQuestion);

        // Asked again (the slm command), the text is the same, so the server answers it from its prefix cache.
        await watch.TestAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(server.Questions[1], server.Questions[3]);
    }

    [Fact]
    public async Task A_warm_up_with_no_answer_still_counts_the_model_as_answering()
    {
        var server = new FakeServer { FailWarmUp = true };
        using var assist = new OpenVinoAssist(Slm, server);
        await using var watch = new SlmWatch(assist, _ => { });

        Assert.True(await watch.FirstCheckAsync(TimeSpan.FromSeconds(5)));
        var (answered, line) = await watch.TestAsync(TimeSpan.FromSeconds(5));

        Assert.True(answered);
        Assert.Contains("answered \"5\"", line);
        Assert.Contains("the warm-up got no answer", line);
        Assert.True(assist.Usage.Totals.Requests > 0, "the test question was not counted"); // for logs/cache
    }

    [Fact]
    public async Task A_model_still_loading_is_waited_for()
    {
        var server = new FakeServer { LoadingFor = 2 };
        using var assist = new OpenVinoAssist(Slm, server);
        await using var watch = new SlmWatch(assist, _ => { });

        Assert.False(await watch.FirstCheckAsync(TimeSpan.FromSeconds(5)));
        Assert.True(await watch.WaitUntilUpAsync(TimeSpan.FromMilliseconds(20), TimeSpan.FromSeconds(10)));
        Assert.True((await watch.TestAsync(TimeSpan.FromSeconds(5))).Answered);
    }

    [Fact]
    public async Task A_server_that_fails_to_start_says_why()
    {
        var script = Script("Write-Host 'Block 6b: starting'; throw 'No graph.pbtxt in C:\\models (pass -ModelPath).'");
        try
        {
            using var server = SlmServer.Start(script);
            var ended = await server.Ended.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Contains("No graph.pbtxt", ended);
        }
        finally
        {
            File.Delete(script);
        }
    }

    [Fact]
    public async Task Disposing_stops_the_server_and_what_it_started()
    {
        // The script starts a child, as ovms-gpu.ps1 starts ovms.exe, and prints its id.
        var script = Script("$c = Start-Process powershell -ArgumentList '-NoProfile','-Command','Start-Sleep 60' -PassThru -NoNewWindow; Write-Host \"child $($c.Id)\"; Start-Sleep 60");
        try
        {
            var server = SlmServer.Start(script);
            var child = await ChildIdAsync(server);
            Assert.False(server.HasExited);

            server.Dispose();

            Assert.False(server.Ended.IsCompleted); // stopped on purpose: not reported as a failure
            Assert.True(Gone(child), "the server's child is still running");
        }
        finally
        {
            File.Delete(script);
        }
    }

    private static async Task<int> ChildIdAsync(SlmServer server)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(30))
        {
            if (server.Why() is var line && line.StartsWith("child ", StringComparison.Ordinal)) return int.Parse(line[6..], System.Globalization.CultureInfo.InvariantCulture);
            await Task.Delay(50);
        }
        throw new TimeoutException("the script never printed its child");
    }

    private static bool Gone(int id)
    {
        for (var i = 0; i < 50; i++)
        {
            try
            {
                using var p = Process.GetProcessById(id);
                if (p.HasExited) return true;
            }
            catch (ArgumentException)
            {
                return true;
            }
            Thread.Sleep(100);
        }
        return false;
    }

    private static string Script(string body)
    {
        var path = Path.Combine(Path.GetTempPath(), $"slm-server-test-{Guid.NewGuid():N}.ps1");
        File.WriteAllText(path, body);
        return path;
    }

    /// <summary>OVMS's two endpoints: /models (empty while loading) and /chat/completions ("5").</summary>
    private sealed class FakeServer : HttpMessageHandler
    {
        public int LoadingFor { get; init; }
        public bool FailWarmUp { get; init; }
        public List<string> Questions { get; } = [];
        private int _modelCalls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Content is not null)
            {
                var question = System.Text.Json.Nodes.JsonNode.Parse(request.Content.ReadAsStringAsync(cancellationToken).Result)!["messages"]![1]!["content"]!.GetValue<string>();
                lock (Questions) Questions.Add(question);
                if (FailWarmUp && question == SlmWatch.WarmUpQuestion) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            }
            var json = request.RequestUri!.AbsolutePath.EndsWith("/models", StringComparison.Ordinal)
                ? Interlocked.Increment(ref _modelCalls) <= LoadingFor
                    ? """{"data":[],"object":"list"}"""
                    : """{"data":[{"id":"OpenVINO/Phi-4-mini-instruct-int4-ov"}],"object":"list"}"""
                : """{"choices":[{"message":{"role":"assistant","content":"5"}}]}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }
}
