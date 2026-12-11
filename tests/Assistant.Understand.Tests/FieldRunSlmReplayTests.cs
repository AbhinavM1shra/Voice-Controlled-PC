using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// The field run of 10 Dec 2026 (demo/output/console-run.txt, Qwen3-4B on OVMS): the SLM answered
/// every request in 0.6-1.4 s, but most answers were lost before they reached the user. Each case
/// is the words and word confidences as logged, with the model's logged answer scripted. Before the
/// fix none of them reached Block 9's ask band (0.60); now each becomes a command Block 9 asks about.
/// </summary>
public class FieldRunSlmReplayTests
{
    private sealed class Scripted(params SlmToolCall[] calls) : ILanguageAssist
    {
        public int Asked { get; private set; }
        public bool IsAvailable => true;
        public string Model => "OpenVINO/Qwen3-4B-int4-ov";
        public bool SupportsTools => true;
        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => Task.FromResult<SlmReply?>(new SlmReply("0", 0.9));

        public Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            if (request.Prewarm) return Task.FromResult<SlmToolReply?>(new SlmToolReply([], ""));
            Asked++;
            return Task.FromResult<SlmToolReply?>(new SlmToolReply(calls, ""));
        }
    }

    private static SlmToolCall Call(string name, string arguments) => SlmTools.Call(name, JsonValue.Create(arguments));

    /// <summary>Block 9's ask threshold (SafetyOptions.AskAt): below it a command is dropped as "Didn't catch that".</summary>
    private const double AskAt = 0.60;

    private static async Task<(Scripted Assist, Intent Intent)> Replay(string line, SlmToolCall[] answer, string? focusedApp = null)
    {
        var assist = new Scripted(answer);
        var run = new Run(assist: assist, data: Run.ToolCallsData);
        run.Screen.SetFieldFocused(false);
        var speech = new FakeSpeechSource(new ScriptedClock(10_000)).Parse(line);
        var screen = run.Screen.Current;
        if (focusedApp is not null) screen = screen with { FocusedApp = new FocusedApp(focusedApp.ToLowerInvariant(), focusedApp, $"Untitled - {focusedApp}") };
        var results = await run.Pipeline.ProcessAllAsync(speech, screen);
        return (assist, results[^1].intent!);
    }

    [Fact]
    public async Task Utterance_145_and_go_down_a_bit_scrolls_after_a_question()
    {
        // Logged: scroll down, confidence 0.48, dropped ("Didn't catch that").
        var (assist, intent) = await Replay("and:0.64 go:1.0 down:1.0 a:1.0 bit:1.0 | 0.64",
            [Call("scroll", """{"direction": "down", "amount": 1}""")]);

        Assert.Equal(1, assist.Asked);
        Assert.Equal(IntentAction.Scroll, intent.Action);
        Assert.True(intent.Confidence >= AskAt);
    }

    [Fact]
    public async Task Utterance_164_just_go_back_reaches_the_question()
    {
        // Logged: go_back, confidence 0.49, dropped.
        var (_, intent) = await Replay("just:0.65 go:1.0 back:1.0 to:1.0 sleep:0.98 | 0.65", [Call("go_back", "{}")]);

        Assert.Equal(IntentAction.GoBack, intent.Action);
        Assert.True(intent.Confidence >= AskAt);
    }

    [Fact]
    public async Task Utterance_147_switch_to_word_with_one_unsure_word_is_sent()
    {
        // Logged: not asked, "speech confidence 0.29 is below slm.min_confidence 0.60" ("Word" alone at 0.29).
        var (assist, intent) = await Replay("switch:0.94 to:1.0 word:0.29 and:1.0 go:1.0 down:1.0 a:1.0 bit:1.0 | 0.29",
            [Call("switch_app", """{"app": "Word"}""")]);

        Assert.Equal(1, assist.Asked);
        Assert.Equal(IntentAction.SwitchApp, intent.Action);
        Assert.True(intent.Confidence >= AskAt);
    }

    [Fact]
    public async Task Utterance_144_hop_over_to_word_passes_the_pre_filter()
    {
        // Logged: not asked, "no action word and no on-screen control name in the words".
        var (assist, intent) = await Replay("hop:0.95 over:1.0 to:0.99 word:0.80 | 0.80", [Call("switch_app", """{"app": "Word"}""")]);

        Assert.Equal(1, assist.Asked);
        Assert.Equal(IntentAction.SwitchApp, intent.Action);
    }

    [Fact]
    public async Task Utterance_13_close_notepad_in_notepad_is_close_window()
    {
        // Logged: rejected, "close" is not an action in commands.yaml. Notepad was in front.
        var (_, intent) = await Replay("close:0.96 notepad:0.84 | 0.84", [Call("close", "{}")], focusedApp: "Notepad");

        Assert.Equal(IntentKind.Command, intent.Kind);
        Assert.Equal(IntentAction.CloseWindow, intent.Action);
        Assert.True(intent.Confidence >= AskAt);
    }

    [Fact]
    public async Task Utterance_174_switch_to_notepad_and_make_it_bold_switches_then_goes_on()
    {
        // Logged: rejected whole, "invoke: control c7 is from the old window".
        var (_, intent) = await Replay("switch:0.99 to:1.0 notepad:0.89 and:1.0 make:0.99 it:1.0 mold:0.84 | 0.84",
            [Call("switch_app", """{"app": "notepad"}"""), Call("invoke", """{"control": "c1"}""")]);

        Assert.Equal(IntentAction.SwitchApp, intent.Action);
        Assert.True(intent.Args["slm_continues"]!.GetValue<bool>()); // the rest is asked on the new window
        Assert.True(intent.Confidence >= AskAt);
    }

    [Fact]
    public async Task Noise_heard_at_low_confidence_is_still_not_sent()
    {
        // Logged #173: "Showing for a star for that." 0.06; two or more unsure words stay out.
        var (assist, intent) = await Replay("showing:0.60 for:0.32 a:0.06 star:0.54 for:0.44 that:0.63 | 0.06", [Call("scroll", """{"direction": "down"}""")]);

        Assert.Equal(0, assist.Asked);
        Assert.Equal(IntentKind.None, intent.Kind);
    }
}
