using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Commands;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// 28 Dec 2026: with the talk key held, a command heard unsurely is judged on the mean of its words
/// (thresholds.held_ask_from) and asked about when it is still unsure, instead of dropped. Hands-free, one unsure word among
/// sure ones is asked about too (hands_free_ask_from); the rest is dropped as before.
/// </summary>
public class HeldKeyTests
{
    /// <summary>A model that answers every plan request with these calls.</summary>
    private sealed class Planner(params SlmToolCall[] calls) : ILanguageAssist
    {
        public int Asked { get; private set; }

        public bool IsAvailable => true;

        public string Model => "fake-qwen3.5";

        public bool SupportsTools => true;

        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => Task.FromResult<SlmReply?>(new SlmReply("0", 0.9));

        public Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            if (request.Prewarm) return Task.FromResult<SlmToolReply?>(new SlmToolReply([], ""));
            Asked++;
            return Task.FromResult<SlmToolReply?>(new SlmToolReply(calls, ""));
        }
    }

    private static Planner Planning(string tool, string arguments) => new(SlmTools.Call(tool, JsonValue.Create(arguments)));

    private static Run CommandMode(FakeApp app = FakeApp.Outlook, ILanguageAssist? assist = null)
    {
        var run = new Run(app, assist: assist, data: Run.PlannerOnly);
        run.Screen.SetFieldFocused(false);
        return run;
    }

    private static bool Flag(Intent intent, string arg) => intent.Args[arg]?.GetValue<bool>() == true;

    private static bool AsksFirst(Intent intent) => Flag(intent, CommandEngine.AskFirstArg);

    private static string? Reason(Intent intent) => intent.Args["reason"]?.GetValue<string>();

    // ---- the grammar ---------------------------------------------------------------------------

    [Theory]
    [InlineData("undo | 0.22", IntentAction.Undo)]
    [InlineData("scroll down | 0.05", IntentAction.Scroll)]
    [InlineData("click send | 0.25", IntentAction.Invoke)]
    public void A_command_phrase_is_asked_about_however_unsure(string line, IntentAction action)
    {
        var (decision, intent) = CommandMode().Say(line);

        Assert.True(decision.Checks.Confident);
        Assert.Equal(action, intent!.Action);
        Assert.True(AsksFirst(intent));
        Assert.True(Flag(intent, CommandEngine.ExactPhraseArg));
    }

    [Theory]
    [InlineData("undo | 0.22 | hands_free")]
    [InlineData("scroll down | 0.05 | hands_free")]
    [InlineData("begin a bulleted list | 0.55 | hands_free")]
    [InlineData("scroll:0.15 down:0.05 | 0.05 | hands_free")] // from 0.10 two words are asked about on this branch (near_phrase_min_confidence)
    public void Hands_free_it_is_dropped_as_before(string line)
    {
        var (_, intent) = CommandMode(FakeApp.Word).Say(line);

        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal("not_confident", Reason(intent));
    }

    [Theory]
    [InlineData("scroll:0.95 down:0.26 | 0.26 | hands_free", IntentAction.Scroll, 0.26)]
    [InlineData("begin:0.95 a:0.2 bulleted:0.5 list:0.9 | 0.2 | hands_free", IntentAction.ListStart, 0.5)]
    public void Hands_free_one_unsure_word_among_sure_ones_is_asked_about(string line, IntentAction action, double confidence)
    {
        var (_, intent) = CommandMode(FakeApp.Word).Say(line);

        Assert.Equal(action, intent!.Action);
        Assert.True(AsksFirst(intent));
        Assert.Equal(confidence, intent.Confidence); // still its least sure word: the mean only earns it the question
    }

    [Fact]
    public void Hands_free_what_takes_effect_before_Block_9_could_ask_still_needs_to_be_heard()
    {
        var run = CommandMode();
        var (_, intent) = run.Say("dictation:0.95 mode:0.28 | 0.28 | hands_free");

        Assert.Equal("not_confident", Reason(intent!));
        Assert.Equal(RouterMode.Normal, run.Pipeline.State.Mode);
    }

    [Fact]
    public void One_unsure_word_no_longer_sinks_a_command_phrase()
    {
        var (_, intent) = CommandMode().Say("scroll:0.9 down:0.2 | 0.2");

        Assert.Equal(IntentAction.Scroll, intent!.Action);
        Assert.Equal(0.55, intent.Confidence); // the mean: enough to run
        Assert.False(AsksFirst(intent));
    }

    [Theory]
    [InlineData("begin:0.95 a:0.2 bulleted:0.4 list:0.9 | 0.2", 0.75, false)]
    [InlineData("begin:0.5 a:0.9 bulleted:0.3 list:0.6 | 0.3", 0.4667, true)]
    public void Other_wordings_run_from_060_and_are_asked_about_from_030(string line, double mean, bool asks)
    {
        var (_, intent) = CommandMode(FakeApp.Word).Say(line);

        Assert.Equal(IntentAction.ListStart, intent!.Action);
        Assert.False(Flag(intent, CommandEngine.ExactPhraseArg));
        Assert.Equal(mean, intent.Confidence);
        Assert.Equal(asks, AsksFirst(intent));
    }

    [Fact]
    public void Other_wordings_heard_below_030_are_no_command()
    {
        var (_, intent) = CommandMode(FakeApp.Word).Say("begin a bulleted list | 0.29");

        Assert.Equal("not_confident", Reason(intent!));
    }

    [Fact]
    public void A_name_that_only_sounds_alike_is_asked_about_when_it_falls_below_the_bar()
    {
        var (_, held) = CommandMode().Say("open nodepad | 0.65");
        Assert.Equal(IntentAction.OpenApp, held!.Action);
        Assert.True(held.Confidence < 0.60);
        Assert.True(AsksFirst(held));

        var (_, handsFree) = CommandMode().Say("open nodepad | 0.65 | hands_free");
        Assert.True(AsksFirst(handsFree!)); // the words were heard surely enough: only the name is a guess

        var (_, unsure) = CommandMode().Say("open nodepad | 0.5 | hands_free");
        Assert.Equal("not_confident", Reason(unsure!));
    }

    [Theory]
    [InlineData("scratch that | 0.2")]
    [InlineData("dictation mode | 0.2")]
    [InlineData("go to sleep | 0.2")]
    public void What_takes_effect_before_Block_9_could_ask_still_needs_to_be_heard(string line)
    {
        var run = CommandMode();
        var (_, intent) = run.Say(line);

        Assert.Equal("not_confident", Reason(intent!));
        Assert.Equal(RouterMode.Normal, run.Pipeline.State.Mode);
    }

    [Fact]
    public void A_sure_command_is_as_before()
    {
        var (_, intent) = CommandMode().Say("scroll:0.9 down:0.7 | 0.7");

        Assert.Equal(0.7, intent!.Confidence); // still the least sure word
        Assert.False(AsksFirst(intent));
    }

    [Fact]
    public void In_a_text_field_unsure_words_are_still_typed()
    {
        var (decision, _) = new Run(FakeApp.Word).Say("begin a bulleted list | 0.45");

        Assert.Equal(Mode.Dictation, decision.Mode);
    }

    // ---- the model -----------------------------------------------------------------------------

    [Fact]
    public async Task The_model_is_asked_and_its_plan_waits_for_a_yes()
    {
        var assist = Planning("open_app", """{"app":"Word"}""");
        var (_, intent) = await CommandMode(assist: assist).SayAsync("get:0.5 word:0.4 going:0.3 for:0.6 me:0.7 | 0.3");

        Assert.Equal(1, assist.Asked);
        Assert.Equal(IntentAction.OpenApp, intent!.Action);
        Assert.Equal(0.4, intent.Confidence); // the least sure word but one: the mean, 0.5, only lets the model be asked
        Assert.True(AsksFirst(intent));
    }

    [Theory]
    [InlineData("get:0.95 word:0.9 going:0.3 for:0.5 me:0.9 | 0.3", 0.5, true)] // the mean is 0.71
    [InlineData("get:0.95 word:0.9 going:0.3 for:0.95 me:0.9 | 0.3", 0.9, false)]
    public async Task One_unsure_word_does_not_make_a_plan_ask_and_two_do(string line, double confidence, bool asks)
    {
        var assist = Planning("open_app", """{"app":"Word"}""");
        var (_, intent) = await CommandMode(assist: assist).SayAsync(line);

        Assert.Equal(confidence, intent!.Confidence);
        Assert.Equal(asks, AsksFirst(intent));
    }

    [Fact]
    public async Task Hands_free_a_few_unsure_words_among_sure_ones_still_reach_the_model_and_its_plan_waits_for_a_yes()
    {
        var assist = Planning("open_app", """{"app":"Word"}""");
        var (_, intent) = await CommandMode(assist: assist).SayAsync("get:0.95 word:0.9 going:0.3 for:0.5 me:0.9 | 0.3 | hands_free");

        Assert.Equal(1, assist.Asked);
        Assert.Equal(IntentAction.OpenApp, intent!.Action);
        Assert.Equal(0.5, intent.Confidence); // not the mean, 0.71
        Assert.True(AsksFirst(intent));
    }

    [Theory]
    [InlineData("get:0.5 word:0.4 going:0.3 for:0.6 me:0.7 | 0.3 | hands_free")]
    [InlineData("get:0.3 word:0.2 going:0.3 for:0.2 me:0.4 | 0.2")]
    public async Task The_model_is_not_asked(string line)
    {
        var assist = Planning("open_app", """{"app":"Word"}""");
        var (_, intent) = await CommandMode(assist: assist).SayAsync(line);

        Assert.Equal(0, assist.Asked);
        Assert.Equal(IntentKind.None, intent!.Kind);
    }

    // ---- the settings --------------------------------------------------------------------------

    [Fact]
    public void The_bars_come_from_understand_yaml()
    {
        Assert.Equal(0.30, Run.Data.Config.Thresholds.HeldAskFrom);
        Assert.Equal(0.60, Run.Data.Config.Thresholds.HandsFreeAskFrom);
    }

    [Fact]
    public async Task An_utterance_without_words_does_not_throw()
    {
        var run = new Run();
        run.Screen.SetFieldFocused(false);
        var speech = new FakeSpeechSource(new ScriptedClock(10_000)).Parse("stop | 0.95") with { Text = "", Words = [] };
        Assert.DoesNotContain(await run.Pipeline.ProcessAllAsync(speech, run.Screen.Current), r => r.intent is { Kind: IntentKind.Command });
    }
}
