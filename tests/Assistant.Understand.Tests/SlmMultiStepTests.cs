using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// Multi-step requests (field run 10 Dec 2026, second run): a request is broken into steps that
/// run one after another. A step naming another app is switched to first ("maximize chrome"); a
/// window step after a minimise goes back to that window; and when the request goes on in a window
/// that is not on screen yet, it is planned again on that window once the switch has run.
/// </summary>
public class SlmMultiStepTests
{
    /// <summary>Answers each round in turn and keeps the prompts.</summary>
    private sealed class Rounds(params SlmToolCall[][] rounds) : ILanguageAssist
    {
        private int _next;
        public List<string> Prompts { get; } = [];
        public bool IsAvailable => true;
        public string Model => "fake-qwen3";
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

    private static async Task<(Run Run, IReadOnlyList<Intent> Intents)> Say(Rounds assist, string line)
    {
        var run = new Run(assist: assist, data: Run.ToolCallsData);
        run.Screen.SetFieldFocused(false);
        var speech = new FakeSpeechSource(new ScriptedClock(10_000)).Parse(line);
        var results = await run.Pipeline.ProcessAllAsync(speech, run.Screen.Current);
        foreach (var (_, intent) in results) ContractSchema.AssertValid(intent!);
        return (run, [.. results.Select(r => r.intent!)]);
    }

    private static ScreenSnapshot WordScreen() => new FakeScreenModel(new ScriptedClock(9_500), FakeApp.Word).Current;

    // ---- Another app named ------------------------------------------------------------------

    [Fact]
    public async Task Maximize_chrome_with_another_app_in_front_switches_first()
    {
        var (_, intents) = await Say(new Rounds([Call("maximize_window", """{"app": "chrome"}""")]), "maximize chrome | 0.9");

        Assert.Equal([IntentAction.SwitchApp, IntentAction.MaximizeWindow], intents.Select(i => i.Action));
        Assert.Equal("chrome", intents[0].Args["app"]!.GetValue<string>());
        Assert.Null(intents[1].Args["app"]); // taken off: maximize_window has no app slot
        Assert.Equal("chrome", intents[1].Target!.App); // the app now in front, not Outlook
        Assert.Equal(2, intents[0].Args["plan_steps"]!.GetValue<int>()); // one question for both
    }

    [Fact]
    public async Task Naming_the_app_already_in_front_adds_no_switch()
    {
        var (_, intents) = await Say(new Rounds([Call("minimize_window", """{"app": "outlook"}""")]), "minimize outlook | 0.9");

        Assert.Equal(IntentAction.MinimizeWindow, Assert.Single(intents).Action);
    }

    [Fact]
    public async Task Close_with_a_window_argument_closes_that_app()
    {
        // Field run: close({"window": "Notepad"}) was rejected ("window" is not a parameter).
        var (_, intents) = await Say(new Rounds([Call("close", """{"window": "Notepad"}""")]), "close notepad for me | 0.9");

        Assert.Equal([IntentAction.SwitchApp, IntentAction.CloseWindow], intents.Select(i => i.Action));
        Assert.Equal("Notepad", intents[0].Args["app"]!.GetValue<string>());
    }

    [Fact]
    public async Task Minimize_then_maximize_goes_back_to_the_minimised_window()
    {
        // Field run: step 2 maximised whatever came to the front (Claude), "already maximized".
        var (_, intents) = await Say(new Rounds([Call("minimize_window"), Call("maximize_window")]), "minimize outlook then maximize it | 0.9");

        Assert.Equal([IntentAction.MinimizeWindow, IntentAction.SwitchApp, IntentAction.MaximizeWindow], intents.Select(i => i.Action));
        Assert.Equal("Outlook", intents[1].Args["app"]!.GetValue<string>());
        Assert.All(intents, i => Assert.Equal(3, i.Args["plan_steps"]!.GetValue<int>()));
    }

    [Fact]
    public async Task Close_app_is_read_as_close_window_on_that_app()
    {
        // Live check, 10 Dec: Qwen3-4B called close_app({"app": "notepad"}).
        var (_, intents) = await Say(new Rounds([Call("close_app", """{"app": "notepad"}""")]), "close notepad for me | 0.9");

        Assert.Equal([IntentAction.SwitchApp, IntentAction.CloseWindow], intents.Select(i => i.Action));
    }

    // ---- Going on in the new window ---------------------------------------------------------

    [Fact]
    public async Task Switch_then_a_control_of_the_new_app_runs_in_two_rounds()
    {
        var assist = new Rounds(
            [Call("switch_app", """{"app": "Word"}"""), Call(SlmTools.ContinueTool)],
            [Call("toggle", """{"control": "c2"}""")]);
        var (run, first) = await Say(assist, "switch to word and press the bold button | 0.9");

        var switched = Assert.Single(first);
        Assert.Equal(IntentAction.SwitchApp, switched.Action);
        Assert.True(switched.Args[SlmEscalation.ContinuesArg]!.GetValue<bool>());
        Assert.True(run.Pipeline.Escalation.Continues(switched.IntentId));

        // The switch ran: Word is in front now.
        var next = await run.Pipeline.ContinueAsync(switched.IntentId, WordScreen());

        var bold = Assert.Single(next);
        ContractSchema.AssertValid(bold);
        Assert.Equal(IntentAction.Toggle, bold.Action);
        Assert.Equal("Bold", bold.Target!.Name);
        Assert.Equal(switched.UtteranceId, bold.UtteranceId);
        Assert.NotEqual(switched.IntentId, bold.IntentId);
        Assert.Equal(2, assist.Prompts.Count);
        Assert.Contains("ALREADY DONE: switch_app{\"app\":\"Word\"}", assist.Prompts[1]);
        Assert.Contains("c2: Bold (Button)", assist.Prompts[1]);
        Assert.False(run.Pipeline.Escalation.Continues(switched.IntentId)); // once only
    }

    [Fact]
    public async Task A_control_after_the_switch_without_the_marker_also_goes_on()
    {
        // Field run: "switch to notepad and make it mold" -> switch_app; invoke c7 (Claude's control).
        var assist = new Rounds([Call("switch_app", """{"app": "Word"}"""), Call("invoke", """{"control": "c1"}""")], [Call("toggle", """{"control": "c2"}""")]);
        var (run, first) = await Say(assist, "switch to word and make it bold | 0.9");

        var switched = Assert.Single(first);
        var next = await run.Pipeline.ContinueAsync(switched.IntentId, WordScreen());
        Assert.Equal("Bold", Assert.Single(next).Target!.Name);
    }

    [Fact]
    public async Task Nothing_left_in_the_new_window_gives_no_step()
    {
        var assist = new Rounds([Call("switch_app", """{"app": "Word"}"""), Call(SlmTools.ContinueTool)], []);
        var (run, first) = await Say(assist, "switch to word and then whatever | 0.9");

        Assert.Empty(await run.Pipeline.ContinueAsync(first[0].IntentId, WordScreen()));
    }

    [Fact]
    public async Task A_declined_step_forgets_the_rest()
    {
        var assist = new Rounds([Call("switch_app", """{"app": "Word"}"""), Call(SlmTools.ContinueTool)], [Call("toggle", """{"control": "c2"}""")]);
        var (run, first) = await Say(assist, "switch to word and press bold | 0.9");

        run.Pipeline.Forget(first[0].IntentId);
        Assert.Empty(await run.Pipeline.ContinueAsync(first[0].IntentId, WordScreen()));
        Assert.Single(assist.Prompts);
    }

    [Fact]
    public async Task The_marker_without_a_window_change_is_ignored()
    {
        var (run, intents) = await Say(new Rounds([Call("scroll", """{"direction": "down"}"""), Call(SlmTools.ContinueTool)]), "go down a bit | 0.9");

        var scroll = Assert.Single(intents);
        Assert.Null(scroll.Args[SlmEscalation.ContinuesArg]);
        Assert.False(run.Pipeline.Escalation.Continues(scroll.IntentId));
    }

    [Fact]
    public async Task Rounds_stop_at_the_cap()
    {
        SlmToolCall[] again = [Call("switch_app", """{"app": "Word"}"""), Call(SlmTools.ContinueTool)];
        var assist = new Rounds(again, again, again, again);
        var (run, first) = await Say(assist, "switch to word and keep going | 0.9");

        var id = first[0].IntentId;
        for (var round = 2; round <= SlmEscalation.MaxRounds; round++)
        {
            var next = await run.Pipeline.ContinueAsync(id, WordScreen());
            id = next[^1].IntentId;
            Assert.Equal(round < SlmEscalation.MaxRounds, next[^1].Args[SlmEscalation.ContinuesArg] is not null);
        }
        Assert.False(run.Pipeline.Escalation.Continues(id));
    }
}
