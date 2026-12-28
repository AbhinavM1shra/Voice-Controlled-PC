using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// 23 Dec 2026: what a plan's steps carry when they are sent (act.check_field).
/// </summary>
public class PlanStepsTests
{
    private sealed class Answers(params SlmToolCall[][] rounds) : ILanguageAssist
    {
        /// <summary>From this round on the first call streams in, so that it starts early, and the whole answer comes when this is set.</summary>
        public (int Round, TaskCompletionSource Whole)? Streams { get; init; }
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
            var round = _next;
            var calls = _next < rounds.Length ? rounds[_next++] : [];
            var reply = new SlmToolReply(calls, calls.Length == 0 ? "none" : "");
            if (Streams is not { } streams || round < streams.Round || calls.Length == 0) return Task.FromResult<SlmToolReply?>(reply);
            request.OnCall?.Invoke(calls[0]);
            return Later();

            async Task<SlmToolReply?> Later()
            {
                await streams.Whole.Task.ConfigureAwait(false);
                return reply;
            }
        }
    }

    private static SlmToolCall Call(string name, string arguments = "{}") => SlmTools.Call(name, JsonValue.Create(arguments));

    private static ActionResult Result(Intent intent, ActionStatus status = ActionStatus.Done, string? error = null, bool? verified = true) => new()
    {
        TMs = 20_000, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = intent.SnapshotId,
        Action = intent.Action, Target = intent.Target, Status = status, Verified = verified, Method = ExecMethod.UiAutomation,
        StateBefore = null, StateAfter = null, Error = error, Sensitive = false, Say = null, Undo = null, ExecMs = 1, VerifyMs = 0,
    };

    private static UnderstandData Data(Func<ActConfig, ActConfig>? act = null) => Run.Data with
    {
        Config = Run.Data.Config with
        {
            Slm = Run.Data.Config.Slm with { GoalAgent = false, GoalLaneSecondLook = false, Planner = PlannerVersion.V1, PlanCache = false },
            Act = (act ?? (a => a))(Run.Data.Config.Act),
        },
    };

    private static async Task<(Run Run, Intent First)> Say(Answers assist, string line, UnderstandData? data = null, ScreenSnapshot? on = null)
    {
        var run = new Run(assist: assist, data: data ?? Data());
        run.Screen.SetFieldFocused(false);
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse(line), on ?? run.Screen.Current);
        return (run, Assert.Single(results).intent!);
    }

    // ---- Typing into the field that was clicked -------------------------------------------------

    private static readonly ControlInfo Subject = new("c9", "Subject", "Edit", "Subject", [200, 100, 600, 30], [ControlPattern.Value], true);

    private static async Task<(Run Run, Intent Click)> ClickSubject(UnderstandData? data = null, ControlInfo? subject = null, params SlmToolCall[] more)
    {
        var assist = new Answers([Call("click", """{"name":"Subject"}"""), .. more, Call("type_text", """{"text":"quarterly numbers"}""")]);
        var screen = new Run().Screen;
        screen.SetFieldFocused(false);
        return await Say(assist, (more.Length == 0 ? "click subject and type quarterly numbers" : "click subject then select all and type quarterly numbers") + " | 0.95", data, screen.Current with { Controls = [.. screen.Current.Controls, subject ?? Subject] });
    }

    private static ScreenSnapshot WithSubject(Run run) => run.Screen.Current with { Controls = [.. run.Screen.Current.Controls, Subject] };

    [Fact]
    public async Task Typing_after_a_click_on_a_field_names_the_field()
    {
        var (run, click) = await ClickSubject();
        Assert.Equal("c9", click.Target!.ControlId);

        var typed = Assert.Single((await run.Pipeline.NextStepAsync(Result(click), WithSubject(run))).Intents);
        ContractSchema.AssertValid(typed);
        var into = typed.Args[SlmEscalation.IntoArg]!;
        Assert.Equal("Subject", into["name"]!.GetValue<string>());
        Assert.Equal("Edit", into["control_type"]!.GetValue<string>());
        Assert.True(into["alone"]!.GetValue<bool>());
        Assert.Equal(200, into["rect"]![0]!.GetValue<int>());
    }

    [Fact]
    public async Task Selecting_all_in_between_keeps_the_field()
    {
        var (run, click) = await ClickSubject(more: Call("press_keys", """{"keys":"ctrl+a"}"""));
        var all = Assert.Single((await run.Pipeline.NextStepAsync(Result(click), WithSubject(run))).Intents);
        var typed = Assert.Single((await run.Pipeline.NextStepAsync(Result(all), WithSubject(run))).Intents);
        Assert.NotNull(typed.Args[SlmEscalation.IntoArg]);
    }

    [Fact]
    public async Task With_the_switch_off_or_for_a_button_no_field_is_named()
    {
        foreach (var (data, control) in new (UnderstandData, ControlInfo)[] { (Data(a => a with { CheckField = false }), Subject), (Data(), Subject with { ControlType = "Button" }) })
        {
            var (run, click) = await ClickSubject(data, control);
            var typed = Assert.Single((await run.Pipeline.NextStepAsync(Result(click), WithSubject(run))).Intents);
            Assert.Equal(IntentAction.TypeText, typed.Action);
            Assert.Null(typed.Args[SlmEscalation.IntoArg]);
        }
    }
}
