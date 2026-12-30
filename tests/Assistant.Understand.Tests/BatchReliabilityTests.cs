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
/// 17 Dec 2026, "sometimes it runs everything, sometimes nothing": what the field logs of 14-17 Dec
/// showed going wrong on the language-model path, pinned so it stays fixed. A request waited 20-50 s
/// for a server that had stopped answering, with every later command queued behind it; one call the
/// planner could not read threw the whole plan away; an early-started step lost the rest of its plan
/// when the decoded plan began differently; and an exception while planning left no trace at all.
/// </summary>
public class BatchReliabilityTests
{
    /// <summary>Answers each request in turn (an empty round: "none"), or runs <see cref="Instead"/>.</summary>
    private sealed class Answers(params SlmToolCall[][] rounds) : ILanguageAssist
    {
        private int _next;
        public List<string> Prompts { get; } = [];
        public Func<SlmToolRequest, CancellationToken, Task<SlmToolReply?>>? Instead { get; init; }
        public bool IsAvailable => true;
        public string Model => "fake-qwen3";
        public bool SupportsTools => true;
        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => Task.FromResult<SlmReply?>(new SlmReply("0", 0.9));

        public Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            if (request.Prewarm) return Task.FromResult<SlmToolReply?>(new SlmToolReply([], ""));
            lock (Prompts) Prompts.Add(request.UserPrompt);
            if (Instead is { } instead) return instead(request, ct);
            var calls = _next < rounds.Length ? rounds[_next++] : [];
            return Task.FromResult<SlmToolReply?>(new SlmToolReply(calls, calls.Length == 0 ? "none" : ""));
        }
    }

    private static SlmToolCall Call(string name, string arguments = "{}") => SlmTools.Call(name, JsonValue.Create(arguments));

    private static UnderstandData With(Func<SlmConfig, SlmConfig> change) =>
        Run.Data with { Config = Run.Data.Config with { Slm = change(Run.Data.Config.Slm) } };

    private static async Task<(Run Run, Intent Intent)> Say(ILanguageAssist assist, string line, UnderstandData? data = null)
    {
        var run = new Run(app: FakeApp.Outlook, assist: assist, data: data);
        run.Screen.SetFieldFocused(false);
        var speech = new FakeSpeechSource(new ScriptedClock(10_000)).Parse(line);
        var results = await run.Pipeline.ProcessAllAsync(speech, run.Screen.Current);
        var intent = Assert.Single(results).intent!;
        ContractSchema.AssertValid(intent);
        return (run, intent);
    }

    private static string? Text(Intent intent, string key) => intent.Args[key]?.GetValue<string>();

    private static ActionResult Result(Intent intent, ActionStatus status, string? error = null) => new()
    {
        TMs = 20_000, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = intent.SnapshotId,
        Action = intent.Action, Target = intent.Target, Status = status, Verified = null, Method = ExecMethod.Keyboard,
        StateBefore = null, StateAfter = null, Error = error, Sensitive = false, Say = null, Undo = null, ExecMs = 1, VerifyMs = 0,
    };

    // ---- One unreadable call no longer throws the whole plan away ---------------------------------

    [Fact]
    public async Task An_unreadable_plan_is_asked_for_once_more_with_what_was_wrong_and_the_corrected_plan_runs()
    {
        var assist = new Answers(
            [Call("open_app", """{"app":"notepad"}"""), Call("window", """{"action":"wobble"}""")],
            [Call("open_app", """{"app":"notepad"}"""), Call("type_text", """{"text":"hello world"}""")]);

        var (_, first) = await Say(assist, "could you pop open notepad and write hello world | 0.95");

        Assert.Equal(IntentKind.Command, first.Kind);
        Assert.Equal(IntentAction.OpenApp, first.Action);
        Assert.Equal(2, first.Args[SlmEscalation.PlanStepsArg]!.GetValue<int>());
        Assert.Equal(2, assist.Prompts.Count);
        Assert.Contains("IT COULD NOT BE USED: window action \"wobble\"", assist.Prompts[1]);
        Assert.DoesNotContain("IT COULD NOT BE USED", assist.Prompts[0]);
    }

    [Fact]
    public async Task A_second_unreadable_answer_ends_in_slm_invalid_with_the_kind_logged_and_no_third_request()
    {
        var bad = new[] { Call("window", """{"action":"wobble"}""") };
        var assist = new Answers(bad, bad, bad);

        var (_, none) = await Say(assist, "please wobble the window about a bit | 0.95");

        Assert.Equal(IntentKind.None, none.Kind);
        Assert.Equal(SlmEscalation.ReasonInvalid, Text(none, "reason"));
        Assert.Equal(SlmEscalation.RejectedKind.BadCall, Text(none, SlmEscalation.RejectedKindArg));
        Assert.Equal(2, assist.Prompts.Count);
    }

    [Fact]
    public void The_correction_names_the_last_answer_and_the_problem()
    {
        var text = SlmEscalation.Correction("window({\"action\":\"wobble\"})", "window action \"wobble\"");
        Assert.Contains("YOUR LAST ANSWER: window({\"action\":\"wobble\"})", text);
        Assert.Contains("IT COULD NOT BE USED: window action \"wobble\"", text);
        Assert.EndsWith("\n", text);
    }

    [Fact]
    public async Task Steps_never_asked_for_say_so_in_the_log_kind()
    {
        // "type_text" of words never said is taken out; nothing is left.
        var assist = new Answers([Call("type_text", """{"text":"Please find attached the file."}""")]);
        var (_, none) = await Say(assist, "i want to attach a file to this | 0.95");

        Assert.Equal(IntentKind.None, none.Kind);
        Assert.Equal(SlmEscalation.RejectedKind.NotSaid, Text(none, SlmEscalation.RejectedKindArg));
    }

    // ---- A model that does not answer no longer holds everything ----------------------------------

    [Fact]
    public async Task A_model_that_never_answers_gives_up_within_the_plan_budget_with_slm_unavailable()
    {
        var hangs = new Answers
        {
            Instead = async (_, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return null;
            },
        };
        var data = With(s => s with { PlanBudgetMs = 1000, FirstCallTimeoutMs = 60000, ToolTimeoutMs = 60000, ColdToolTimeoutMs = 60000 });
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var (_, none) = await Say(hangs, "could you pop open notepad and write hello world | 0.95", data);

        Assert.InRange(watch.ElapsedMilliseconds, 0, 8000);
        Assert.Equal(IntentKind.None, none.Kind);
        Assert.Equal(SlmEscalation.ReasonUnavailable, Text(none, "reason"));
        Assert.Equal(SlmEscalation.RejectedKind.Timeout, Text(none, SlmEscalation.RejectedKindArg));
    }

    [Fact]
    public async Task The_first_call_limit_goes_with_every_planner_request()
    {
        SlmToolRequest? seen = null;
        var watching = new Answers
        {
            Instead = (request, _) =>
            {
                seen = request;
                return Task.FromResult<SlmToolReply?>(new SlmToolReply([Call("open_app", """{"app":"notepad"}""")], ""));
            },
        };
        await Say(watching, "i could do with notepad in front of me now | 0.95");

        Assert.NotNull(seen);
        Assert.Equal(Run.Data.Config.Slm.FirstCallTimeoutMs, seen!.FirstCallMs);
        Assert.True(seen.Stream);
    }

    [Fact]
    public async Task An_error_while_planning_ends_in_kind_none_with_the_error_kind_instead_of_an_exception()
    {
        var throws = new Answers { Instead = (_, _) => throw new ArgumentException("broken") };
        var (_, none) = await Say(throws, "could you pop open notepad and write hello world | 0.95");

        Assert.Equal(IntentKind.None, none.Kind);
        Assert.Equal(SlmEscalation.ReasonUnavailable, Text(none, "reason"));
        Assert.Equal(SlmEscalation.RejectedKind.Error, Text(none, SlmEscalation.RejectedKindArg));
    }

    [Fact]
    public void Understand_yaml_caps_the_first_call_and_the_whole_plan()
    {
        var slm = Run.Data.Config.Slm;
        Assert.Equal(10000, slm.FirstCallTimeoutMs);
        Assert.Equal(15000, slm.PlanBudgetMs);
        Assert.True(slm.FirstCallTimeoutMs < slm.PlanBudgetMs);
    }

    // ---- A plan's next step: an error stops it with a reason ----------------------------------

    [Fact]
    public async Task An_error_while_planning_a_repair_stops_the_plan_with_a_notice_instead_of_throwing()
    {
        var calls = 0;
        var assist = new Answers
        {
            Instead = (_, _) => ++calls == 1
                ? Task.FromResult<SlmToolReply?>(new SlmToolReply([Call("click", """{"name":"Send"}"""), Call("press_keys", """{"keys":"ctrl+s"}""")], ""))
                : throw new ArgumentException("broken"),
        };
        var (run, first) = await Say(assist, "go ahead and hit send then keep a copy of it | 0.95", Run.WholeSentences);
        Assert.Equal(IntentKind.Command, first.Kind);

        // The click fails; its repair asks the model, which throws.
        var next = await run.Pipeline.NextStepAsync(Result(first, ActionStatus.Failed, ActionErrors.TargetGone), run.Screen.Current);

        Assert.Empty(next.Intents);
        Assert.NotNull(next.Notice);
        Assert.StartsWith("Stopped", next.Notice);
    }

    // ---- An early-started step keeps the rest of its plan --------------------------------------

    private static PlannedStep Step(string tool, string args) => new(tool, JsonNode.Parse(args)!.AsObject());

    [Fact]
    public void The_rest_after_an_early_step_found_in_the_plan_is_what_follows_it()
    {
        var early = Step("open_app", """{"app":"notepad"}""");
        var rest = SlmEscalation.RestAfterEarly(early, [Step("open_app", """{"app":"notepad"}"""), Step("type_text", """{"text":"hi"}""")]);
        Assert.Equal("type_text", Assert.Single(rest!).Tool);
    }

    [Fact]
    public void The_rest_after_an_early_step_the_plan_spells_differently_skips_the_same_tool()
    {
        // Before: the args differed ("Notepad" vs "notepad") and everything after step 1 was dropped silently.
        var early = Step("open_app", """{"app":"notepad"}""");
        var rest = SlmEscalation.RestAfterEarly(early, [Step("open_app", """{"app":"Notepad"}"""), Step("type_text", """{"text":"hi"}"""), Step("press_keys", """{"keys":"ctrl+s"}""")]);
        Assert.Equal(["type_text", "press_keys"], rest!.Select(s => s.Tool));
    }

    [Fact]
    public void The_rest_after_an_early_step_the_plan_left_out_is_the_whole_plan()
    {
        // focus_field on the field already focused is skipped in a plan of several steps, not alone.
        var early = Step("focus_field", """{"name":"Search"}""");
        var rest = SlmEscalation.RestAfterEarly(early, [Step("type_text", """{"text":"hi"}"""), Step("press_keys", """{"keys":"enter"}""")]);
        Assert.Equal(["type_text", "press_keys"], rest!.Select(s => s.Tool));
    }

    [Fact]
    public void Nothing_after_the_early_step_is_null()
    {
        var early = Step("open_app", """{"app":"notepad"}""");
        Assert.Null(SlmEscalation.RestAfterEarly(early, [Step("open_app", """{"app":"notepad"}""")]));
        Assert.Null(SlmEscalation.RestAfterEarly(early, []));
    }

    // ---- Over HTTP: the first-call limit in the streamed request -----------------------------------

    /// <summary>A fake OVMS whose streamed answer sends its headers and then nothing at all.</summary>
    private sealed class SilentServer : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/models", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"data":[{"id":"OpenVINO/Qwen3-4B-int4-ov"}]}""", Encoding.UTF8, "application/json"),
                });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new NeverStream()) });
        }
    }

    /// <summary>A stream whose reads wait until cancelled.</summary>
    private sealed class NeverStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
            return 0;
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task A_streamed_request_with_no_call_by_the_first_call_limit_fails_instead_of_waiting()
    {
        var config = new SlmConfig
        {
            Enabled = true, Model = "phi-4-mini", ToolModel = "qwen3-4b",
            OpenVinoEndpoint = "http://localhost:8000/v1",
        };
        using var assist = new OpenVinoAssist(config, new SilentServer());
        Assert.True(await assist.WaitForCheckAsync(TimeSpan.FromSeconds(5)));
        var request = new SlmToolRequest("system", "user", [new JsonObject { ["type"] = "function" }], 320, "hit send") { Stream = true, FirstCallMs = 300 };
        using var outer = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var watch = System.Diagnostics.Stopwatch.StartNew();

        await Assert.ThrowsAsync<TimeoutException>(() => assist.CallToolsAsync(request, outer.Token));

        Assert.InRange(watch.ElapsedMilliseconds, 250, 5000);
        // The one-request-at-a-time gate was let go: the next request is not stuck behind it.
        var again = request with { FirstCallMs = 200 };
        await Assert.ThrowsAsync<TimeoutException>(() => assist.CallToolsAsync(again, outer.Token));
    }
}
