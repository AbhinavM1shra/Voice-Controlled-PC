using System.Globalization;
using Assistant.Contracts;
using Assistant.Harness;
using Assistant.Understand.Commands;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// 15 Dec 2026 (soft speech): commands whispered in an open office were heard right but scored low.
/// A command phrase said on its own word for word is confident from thresholds.exact_command_confident
/// (0.30) and marked args.exact_phrase for Block 9; glue words, polite words and fillers no longer
/// lower the confidence a command is judged on.
/// </summary>
public class SoftSpeechTests
{
    private static bool Exact(Intent intent) => intent.Args[CommandEngine.ExactPhraseArg]?.GetValue<bool>() == true;

    private static Run CommandMode(FakeApp app = FakeApp.Outlook)
    {
        var run = new Run(app);
        run.Screen.SetFieldFocused(false);
        return run;
    }

    // ---- exact phrases -------------------------------------------------------------------------

    [Theory]
    [InlineData(0.45)]
    [InlineData(0.55)]
    [InlineData(0.30)]
    public void An_exact_two_word_command_said_softly_is_a_command(double confidence)
    {
        var (decision, intent) = new Run().Say(string.Create(CultureInfo.InvariantCulture, $"select all | {confidence:0.00}"));

        Assert.Equal(Mode.Command, decision.Mode);
        Assert.True(decision.Checks.Confident);
        Assert.Equal(IntentAction.Select, intent!.Action);
        Assert.True(Exact(intent));
        Assert.Equal(confidence, intent.Confidence);
    }

    [Theory]
    [InlineData("undo | 0.29 | hands_free")]        // one word: a noise lands on it more easily
    [InlineData("select all | 0.09 | hands_free")] // with the talk key held it is asked about (HeldKeyTests)
    public void Under_the_bar_it_is_not_confident(string line)
    {
        var (decision, intent) = CommandMode().Say(line);

        Assert.False(decision.Checks.Confident);
        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal("not_confident", intent.Args["reason"]!.GetValue<string>());
    }

    /// <summary>28 Dec 2026: heard right in Krish's recordings at these confidences and thrown away. Block 9 asks about them.</summary>
    [Theory]
    [InlineData("open notepad | 0.21", IntentAction.OpenApp)]
    [InlineData("make that bold | 0.14", IntentAction.Format)]
    [InlineData("select all | 0.10", IntentAction.Select)]
    public void Two_words_or_more_that_are_a_command_word_for_word_are_one_from_010(string line, IntentAction action)
    {
        var (_, intent) = CommandMode().Say(line);

        Assert.Equal((IntentKind.Command, action), (intent!.Kind, intent.Action));
        Assert.True(Exact(intent));
        Assert.InRange(intent.Confidence, 0.09, 0.22);
        Assert.Null(intent.Args[UnderstandPipeline.LearnPhraseArg]);
    }

    [Fact]
    public void While_dictating_unclear_words_are_no_command() =>
        Assert.Equal(Mode.Dictation, new Run().Say("select all | 0.20").Decision.Mode);

    [Fact]
    public void Keys_said_word_for_word_are_marked_but_not_as_an_exact_phrase()
    {
        var (_, intent) = CommandMode().Say("press control s | 0.38");

        Assert.Equal(IntentAction.PressKeys, intent!.Action);
        Assert.False(Exact(intent));
        Assert.True(intent.Args["exact_keys"]!.GetValue<bool>());
    }

    [Fact]
    public void A_control_matched_as_named_is_exact()
    {
        var (decision, intent) = new Run().Say("click send | 0.45");

        Assert.Equal(Mode.Command, decision.Mode);
        Assert.Equal("Send", intent!.Target!.Name);
        Assert.True(Exact(intent)); // Block 9 still asks: Send is a risk word
    }

    [Theory]
    [InlineData(0.55, Mode.Dictation)]
    [InlineData(0.60, Mode.Command)]
    public void The_same_command_in_other_words_still_needs_060(double confidence, Mode mode)
    {
        // Tolerant matching (layer 1) is not an exact phrase: thresholds.confident as before.
        var (decision, intent) = new Run(FakeApp.Word).Say(string.Create(CultureInfo.InvariantCulture, $"begin a bulleted list | {confidence:0.00}"));

        Assert.Equal(mode, decision.Mode);
        if (mode == Mode.Command)
        {
            Assert.Equal(IntentAction.ListStart, intent!.Action);
            Assert.False(Exact(intent));
        }
    }

    [Fact]
    public void Close_window_is_exact_and_Block_9_still_asks()
    {
        var (decision, intent) = CommandMode().Say("close window | 0.45");

        Assert.Equal(Mode.Command, decision.Mode);
        Assert.Equal(IntentAction.CloseWindow, intent!.Action);
        Assert.True(Exact(intent)); // SafetyGate: close_window asks at any confidence (SafetyGateTests)
    }

    [Fact]
    public void A_sound_alike_app_is_not_exact()
    {
        var (_, intent) = CommandMode().Say("open nodepad | 0.45 | hands_free");

        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal("not_confident", intent.Args["reason"]!.GetValue<string>());
    }

    [Fact]
    public void An_app_named_as_heard_is_exact()
    {
        var (_, intent) = CommandMode().Say("open notepad | 0.45");

        Assert.Equal(IntentAction.OpenApp, intent!.Action);
        Assert.True(Exact(intent));
    }

    [Fact]
    public void Leftover_words_are_still_typed()
    {
        var (decision, _) = new Run().Say("select all of them | 0.45");

        Assert.Equal(Mode.Dictation, decision.Mode);
    }

    [Fact]
    public void A_high_confidence_command_is_unchanged()
    {
        var (_, intent) = new Run().Say("select all | 0.95");

        Assert.Equal(0.95, intent!.Confidence);
        Assert.True(Exact(intent));
    }

    [Fact]
    public void The_bar_comes_from_understand_yaml()
    {
        Assert.Equal(0.30, Run.Data.Config.Thresholds.ExactCommandConfident);
        Assert.Equal(0.60, Run.Data.Config.Thresholds.Confident);
    }

    // ---- glue words ---------------------------------------------------------------------------

    [Fact]
    public void A_mumbled_glue_word_no_longer_sinks_the_command()
    {
        var (decision, intent) = new Run(FakeApp.Word, ListState.Numbered).Say("end:0.8 the:0.2 list:0.85 | 0.2");

        Assert.Equal(Mode.Command, decision.Mode);
        Assert.Equal(IntentAction.ListEnd, intent!.Action);
        Assert.Equal(0.8, intent.Confidence); // the weakest word that carries meaning
    }

    [Fact]
    public void A_mumbled_please_no_longer_sinks_the_command()
    {
        var (decision, intent) = CommandMode().Say("scroll:0.9 down:0.85 please:0.2 | 0.2");

        Assert.Equal(Mode.Command, decision.Mode);
        Assert.Equal(IntentAction.Scroll, intent!.Action);
        Assert.Equal(0.85, intent.Confidence);
    }

    [Fact]
    public void Glue_words_skipped_help_other_wordings_too()
    {
        var (decision, intent) = new Run(FakeApp.Word).Say("begin:0.9 a:0.2 bulleted:0.85 list:0.9 | 0.2");

        Assert.Equal(Mode.Command, decision.Mode);
        Assert.Equal(IntentAction.ListStart, intent!.Action);
        Assert.False(Exact(intent));
    }

    [Fact]
    public void A_weak_word_that_carries_meaning_still_counts()
    {
        var (decision, _) = new Run(FakeApp.Word, ListState.Numbered).Say("end:0.2 the:0.9 list:0.9 | 0.2");

        Assert.False(decision.Checks.Confident);
        Assert.Equal(Mode.Dictation, decision.Mode);
    }

    [Fact]
    public void Without_word_confidences_it_is_the_speech_confidence()
    {
        var (_, intent) = CommandMode().Say("scroll down please | 0.45");

        Assert.Equal(0.45, intent!.Confidence);
    }

    [Fact]
    public void Dictation_keeps_the_speech_confidence()
    {
        var (decision, intent) = new Run().Say("thanks:0.9 for:0.9 the:0.2 update:0.9 | 0.2");

        Assert.Equal(Mode.Dictation, decision.Mode);
        Assert.Equal(0.2, intent!.Confidence);
    }
}
