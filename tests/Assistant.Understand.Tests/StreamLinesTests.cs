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
/// 21 Dec 2026, two things taken from Qwen-Agent: slm.stream_lines (the short planner's answer is streamed and a safe
/// first line starts while the rest is written) and slm.step_results (a repair or goal check is told what each step
/// that ran did, not only which steps ran).
/// </summary>
public class StreamLinesTests
{
    private static readonly UnderstandData V2 = Run.Data with { Config = Run.Data.Config with { Slm = Run.Data.Config.Slm with { Planner = PlannerVersion.V2 } } };

    private static ShortPlanner Short() => new(V2.Config.Slm, V2.Settings, V2.ShortExamples, V2.ShortApps);

    /// <summary>
    /// Answers each short request in turn as the server streams it: the first whole line goes through ReadFirstLine
    /// and OnCall as OpenAiCompatibleAssist does, then the reply can be held, as a model still writing would.
    /// </summary>
    private sealed class Streams(params string[] answers) : ILanguageAssist
    {
        private int _next;
        public List<SlmToolRequest> Requests { get; } = [];
        public TaskCompletionSource? Hold { get; set; }
        public string Remark { get; init; } = "yes";
        public bool IsAvailable => true;
        public string Model => "fake-qwen3.5";
        public bool SupportsTools => true;

        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => Task.FromResult<SlmReply?>(request.Ask switch
        {
            SlmAsk.Remark => new SlmReply(Remark, 0.9),
            SlmAsk.NamesWindow => new SlmReply("yes", 0.9),
            _ => new SlmReply("0", 0.9),
        });

        public async Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            if (request.Prewarm) return new SlmToolReply([], "");
            Requests.Add(request);
            var answer = _next < answers.Length ? answers[_next++] : "none";
            if (request.ReadFirstLine is { } first && request.OnCall is { } onCall && OpenAiCompatibleAssist.FirstWholeLine(answer) is { } line
                && first(line) is { } call)
                onCall(call);
            if (Hold is { } hold && Requests.Count == 1) await hold.Task.ConfigureAwait(false);
            var content = answer.Trim();
            return new SlmToolReply(request.ReadLines?.Invoke(content) ?? [], content);
        }
    }

    private static async Task<(Run Run, Intent Intent)> Say(Streams assist, string line, UnderstandData? data = null)
    {
        var run = new Run(assist: assist, data: data ?? V2);
        run.Screen.SetFieldFocused(false);
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse(line), run.Screen.Current);
        var intent = results[^1].intent!;
        ContractSchema.AssertValid(intent);
        return (run, intent);
    }

    private static async Task<PlanNext> Next(Run run, ActionResult result)
    {
        run.Screen.SetFieldFocused(true);
        var next = await run.Pipeline.NextStepAsync(result, run.Screen.Current);
        foreach (var i in next.Intents) ContractSchema.AssertValid(i);
        return next;
    }

    private static ActionResult Result(Intent intent, ActionStatus status, bool? verified = null, string? stateAfter = null, bool sensitive = false) => new()
    {
        TMs = 20_000, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = intent.SnapshotId,
        Action = intent.Action, Target = intent.Target, Status = status, Verified = verified, Method = ExecMethod.Keyboard,
        StateBefore = null, StateAfter = stateAfter, Error = null, Sensitive = sensitive, Say = null, Undo = null, ExecMs = 1, VerifyMs = 0,
    };

    private static ActionResult Result(ActionStatus status, bool? verified = null, string? stateAfter = null, bool sensitive = false) => new()
    {
        TMs = 20_000, IntentId = 1, UtteranceId = 1, SnapshotId = 1, Action = IntentAction.Toggle, Target = null, Status = status, Verified = verified,
        Method = ExecMethod.UiAutomation, StateBefore = null, StateAfter = stateAfter, Error = null, Sensitive = sensitive, Say = null, Undo = null, ExecMs = 1, VerifyMs = 0,
    };

    // ---- the first whole line of a streaming answer ----------------------------------------------------------

    [Theory]
    [InlineData("open notepad", null)]
    [InlineData("open notepad\n", "open notepad")]
    [InlineData("\n \nopen notepad\ntype hel", "open notepad")]
    [InlineData("", null)]
    public void The_first_line_is_read_only_once_its_end_is_written(string streamed, string? line) =>
        Assert.Equal(line, OpenAiCompatibleAssist.FirstWholeLine(streamed));

    [Fact]
    public void A_plain_first_line_is_a_step_that_may_start_early()
    {
        var call = Short().FirstLine("open notepad", "open notepad and type hello", null);
        Assert.NotNull(call);
        Assert.Equal(SlmPlanner.OpenApp, call!.Name);
    }

    [Theory]
    [InlineData("last_app")]   // which window is meant needs the screen and the words: the whole answer
    [InlineData("none")]
    [InlineData("hello there")] // not a step
    public void A_first_line_that_the_whole_answer_could_change_waits(string line) =>
        Assert.Null(Short().FirstLine(line, "go back and type hello", null));

    // ---- early start on the short planner ---------------------------------------------------------------------

    [Fact]
    public async Task A_safe_first_line_starts_while_the_rest_is_written()
    {
        var hold = new TaskCompletionSource();
        var assist = new Streams("open calculator\nmaximize") { Hold = hold };
        var (run, first) = await Say(assist, "bring up the calculator for me and make it really big | 0.95");

        Assert.Equal(IntentAction.OpenApp, first.Action);
        Assert.True(first.Args["slm_early_start"]!.GetValue<bool>());
        Assert.False(hold.Task.IsCompleted); // the model is still writing

        var waiting = Next(run, Result(first, ActionStatus.Done, verified: true, stateAfter: "open"));
        hold.SetResult();
        var second = Assert.Single((await waiting).Intents);
        Assert.Equal(IntentAction.MaximizeWindow, second.Action);
    }

    [Fact]
    public async Task No_early_start_when_the_remark_check_says_it_is_talk()
    {
        var assist = new Streams("open calculator\nmaximize") { Remark = "no" };
        var (_, first) = await Say(assist, "my brother keeps the calculator big on his screen | 0.95");
        Assert.Null(first.Args["slm_early_start"]);
    }

    [Fact]
    public async Task No_early_start_with_stream_lines_off()
    {
        var off = V2 with { Config = V2.Config with { Slm = V2.Config.Slm with { StreamLines = false } } };
        var assist = new Streams("open calculator\nmaximize");
        var (_, first) = await Say(assist, "bring up the calculator for me and make it really big | 0.95", off);
        Assert.Null(first.Args["slm_early_start"]);
        Assert.All(assist.Requests, r => Assert.Null(r.ReadFirstLine));
    }

    [Fact]
    public async Task A_plan_that_started_early_and_left_a_part_out_is_asked_for_once_more()
    {
        // Held: an answer already whole when step 1 is read goes the usual way (PlanWithAsync asks again itself).
        var hold = new TaskCompletionSource();
        var assist = new Streams("open calculator\n", "open calculator\nmaximize") { Hold = hold };
        var (run, first) = await Say(assist, "bring up the calculator for me and make it really big | 0.95");
        Assert.True(first.Args["slm_early_start"]!.GetValue<bool>());

        var waiting = Next(run, Result(first, ActionStatus.Done, verified: true));
        hold.SetResult();
        var second = Assert.Single((await waiting).Intents);
        Assert.Equal(IntentAction.MaximizeWindow, second.Action);
        Assert.Equal(2, assist.Requests.Count);
        Assert.Contains("They asked for 2 things", assist.Requests[1].UserPrompt);
    }

    // ---- what each step did ------------------------------------------------------------------------------------

    [Fact]
    public void A_step_result_says_what_was_seen()
    {
        Assert.Equal(" (now: on)", SlmEscalation.Outcome(Result(ActionStatus.Done, verified: true, stateAfter: "on")));
        Assert.Equal(" (now: in front)", SlmEscalation.Outcome(Result(ActionStatus.Done, verified: true, stateAfter: "foreground")));
        Assert.Equal(" (done, and checked)", SlmEscalation.Outcome(Result(ActionStatus.Done, verified: true)));
        Assert.Equal(" (it ran, but no change was seen)", SlmEscalation.Outcome(Result(ActionStatus.Done, verified: false)));
        Assert.Equal(" (it was already on)", SlmEscalation.Outcome(Result(ActionStatus.Already, verified: true, stateAfter: "on")));
        Assert.Equal("", SlmEscalation.Outcome(Result(ActionStatus.Done)));
    }

    [Fact]
    public void A_password_field_state_is_never_told()
    {
        var told = SlmEscalation.Outcome(Result(ActionStatus.Done, verified: true, stateAfter: "hunter2", sensitive: true));
        Assert.DoesNotContain("hunter2", told);
    }

    [Fact]
    public async Task A_repair_is_told_what_the_steps_before_it_did()
    {
        var assist = new Streams("open calculator\nmaximize\ntype 5", "none");
        var (run, first) = await Say(assist, "open the calculator then make it big then type 5 | 0.80");
        var second = Assert.Single((await Next(run, Result(first, ActionStatus.Done, verified: true, stateAfter: "open"))).Intents);
        await Next(run, Result(second, ActionStatus.Failed));
        var repair = assist.Requests[^1].UserPrompt;
        Assert.Contains("Already done: open", repair);
        Assert.Contains("(now: open)", repair);
    }
}
