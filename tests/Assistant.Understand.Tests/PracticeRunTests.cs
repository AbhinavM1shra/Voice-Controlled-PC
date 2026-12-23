using Assistant.Contracts;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Dictation;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// The practice run of 10 Dec 2026, Part 2's side: noise typed as one- or two-word dictations
/// (gap 4), and "vs code" not opening anything (gap 6).
/// </summary>
public class PracticeRunTests
{
    [Theory]
    [InlineData("bus | 0.2")]
    [InlineData("the end | 0.29")]
    public void One_or_two_faint_words_are_dropped_as_noise(string line)
    {
        var (decision, intent) = new Run(FakeApp.Word).Say(line);

        Assert.Equal(Mode.Dictation, decision.Mode);
        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(IntentAction.None, intent.Action);
        Assert.Equal(DictationEngine.ReasonNoise, intent.Args["reason"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("hello | 0.30")]                     // at the threshold: typed
    [InlineData("see you there | 0.40")]             // three words above unsure_dictation_below: typed
    [InlineData("literal bus | 0.2")]                // "literal" always types
    public void Longer_or_clearer_dictation_is_still_typed(string line)
    {
        var (_, intent) = new Run(FakeApp.Word).Say(line);

        Assert.Equal(IntentKind.Dictation, intent!.Kind);
        Assert.Null(intent.Args["reason"]);
    }

    [Theory]
    [InlineData("press control said | 0.29")]        // 14 Dec live run: a command heard as four unsure words
    [InlineData("see you there | 0.2")]
    public void Three_or_more_very_unsure_words_are_held_not_typed(string line)
    {
        var (decision, intent) = new Run(FakeApp.Word).Say(line);

        Assert.Equal(Mode.Dictation, decision.Mode);
        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(DictationEngine.ReasonUnsure, intent.Args["reason"]!.GetValue<string>());
        Assert.Equal(line.Split(" | ")[0], intent.Args["heard"]!.GetValue<string>());
    }

    private static readonly UnderstandData TypingWouldDrop =
        Run.Data with { Config = Run.Data.Config with { Thresholds = Run.Data.Config.Thresholds with { TypeWouldDrop = true } } };

    [Theory]
    [InlineData("bus | 0.2", DictationEngine.ReasonNoise)]
    [InlineData("see you there | 0.2", DictationEngine.ReasonUnsure)]
    [InlineData("press control said | 0.29", DictationEngine.ReasonUnsure)]
    public void With_type_would_drop_such_dictation_is_typed_and_tagged(string line, string reason)
    {
        // Feedback round 2, step 2 (--feedback sets TypeWouldDrop): typed, with the rule that would have stopped it.
        var (_, intent) = new Run(FakeApp.Word, data: TypingWouldDrop).Say(line);

        Assert.Equal((IntentKind.Dictation, IntentAction.TypeText), (intent!.Kind, intent.Action));
        Assert.Equal(reason, intent.Args[DictationEngine.ArgWouldDrop]!.GetValue<string>());
        Assert.Null(intent.Args["reason"]);
    }

    [Theory]
    [InlineData("hello there | 0.9")]
    [InlineData("literal bus | 0.2")]
    public void With_type_would_drop_other_dictation_is_not_tagged(string line)
    {
        var (_, intent) = new Run(FakeApp.Word, data: TypingWouldDrop).Say(line);

        Assert.Equal(IntentKind.Dictation, intent!.Kind);
        Assert.Null(intent.Args[DictationEngine.ArgWouldDrop]);
    }

    [Fact]
    public void Without_type_would_drop_nothing_is_tagged()
    {
        Assert.False(Run.Data.Config.Thresholds.TypeWouldDrop);
        foreach (var line in new[] { "bus | 0.2", "see you there | 0.2", "hello there | 0.9" })
        {
            var (_, intent) = new Run(FakeApp.Word).Say(line);
            Assert.Null(intent!.Args[DictationEngine.ArgWouldDrop]);
        }
    }

    [Fact]
    public void Type_that_types_a_held_dictation()
    {
        var run = new Run(FakeApp.Word);
        run.Say("see you there | 0.2");

        var (_, intent) = run.Say("type that | 0.95");

        Assert.Equal(IntentKind.Dictation, intent!.Kind);
        Assert.Contains("see you there", intent.Args["text"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Unsure_dictation_below_set_to_zero_turns_the_hold_off()
    {
        var off = Run.Data with { Config = Run.Data.Config with { Thresholds = Run.Data.Config.Thresholds with { UnsureDictationBelow = 0 } } };
        var (_, intent) = new Run(FakeApp.Word, data: off).Say("see you there | 0.2");
        Assert.Equal(IntentKind.Dictation, intent!.Kind);
    }

    [Fact]
    public void The_noise_thresholds_come_from_understand_yaml()
    {
        Assert.Equal(0.30, Run.Data.Config.Thresholds.NoiseBelow);
        Assert.Equal(2, Run.Data.Config.Thresholds.NoiseMaxWords);
        var off = Run.Data with { Config = Run.Data.Config with { Thresholds = Run.Data.Config.Thresholds with { NoiseMaxWords = 0 } } };
        var (_, intent) = new Run(FakeApp.Word, data: off).Say("bus | 0.1");
        Assert.Equal(IntentKind.Dictation, intent!.Kind);
    }

    [Theory]
    [InlineData("open vs code | 0.9", IntentAction.OpenApp)]
    [InlineData("open code | 0.9", IntentAction.OpenApp)]
    [InlineData("switch to vs code | 0.9", IntentAction.SwitchApp)]
    public void Vs_code_and_code_name_visual_studio_code(string line, IntentAction action)
    {
        var run = new Run();
        run.Screen.SetFieldFocused(false);
        var (_, intent) = run.Say(line);

        Assert.Equal(IntentKind.Command, intent!.Kind);
        Assert.Equal(action, intent.Action);
        Assert.Equal("Visual Studio Code", intent.Args["app"]!.GetValue<string>());
        Assert.Null(intent.Args["heard_app"]); // an exact name: Block 9 does not ask in the 0.60-0.85 band
    }

    [Fact]
    public void App_aliases_are_data_and_not_known_apps()
    {
        Assert.Equal("Visual Studio Code", Run.Data.Config.AppAliases["vs code"]);
        Assert.Equal("Visual Studio Code", Run.Data.Config.AppAliases["code"]);
        Assert.DoesNotContain("code", Run.Data.Config.KnownApps); // 6b's other-app check is unchanged
    }

    [Fact]
    public void The_shipped_planning_model_is_qwen3_on_ovms()
    {
        var slm = Run.Data.Config.Slm;
        Assert.True(slm.Enabled);
        Assert.Equal(["qwen3.5-4b", "qwen3-4b"], slm.ToolModels); // one model by default (17 Dec 2026: two models measured mixed)
        Assert.IsType<OpenVinoAssist>(LanguageAssist.Create(slm));
        Assert.IsType<NullAssist>(LanguageAssist.Create(slm with { Enabled = false }));
    }
}
