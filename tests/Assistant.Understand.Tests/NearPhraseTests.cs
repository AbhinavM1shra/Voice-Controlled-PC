using Assistant.Contracts;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// Block 5's near-command match (14 Dec 2026, recorded test of 74 lines): in command mode, words
/// that match no phrase as heard stand for the one valid phrase spelled closest, if it is close
/// enough and clearly ahead of every other command. The lines are what Parakeet wrote in that test,
/// at about the confidence it gave them; each was dropped before.
/// </summary>
public class NearPhraseTests
{
    private static Run CommandMode(UnderstandData? data = null)
    {
        var run = new Run(data: data);
        run.Screen.SetFieldFocused(false);
        return run;
    }

    [Theory]
    [InlineData("he stored the window | 0.40", IntentAction.RestoreWindow, "restore window")]
    [InlineData("make that world | 0.40", IntentAction.Format, "make that bold")]
    [InlineData("we go back | 0.50", IntentAction.GoBack, "go back")]
    [InlineData("open loadpad | 0.78", IntentAction.OpenApp, "open notepad")]
    [InlineData("paste tag | 0.63", IntentAction.Paste, "paste that")] // 28 Dec 2026: "paste it again" (0.67) is no rival
    public void Words_spelled_close_to_one_command_are_that_command(string line, IntentAction action, string phrase)
    {
        var (decision, intent) = CommandMode().Say(line);

        Assert.Equal(Mode.Command, decision.Mode);
        Assert.Equal(IntentKind.Command, intent!.Kind);
        Assert.Equal(action, intent.Action);
        Assert.Equal(line.Split(" | ")[0], intent.Args[UnderstandPipeline.NearHeardArg]!.GetValue<string>());
        if (action != IntentAction.Paste) Assert.Contains(phrase.Split(' ')[^1], intent.Args.ToJsonString()); // e.g. "notepad", "bold"
    }

    [Fact]
    public void A_near_match_is_scored_by_how_close_it_is_and_asks_in_Block_9()
    {
        var (_, intent) = CommandMode().Say("make that world | 0.40");

        var score = intent!.Args["near_score"]!.GetValue<double>();
        Assert.InRange(score, Run.Data.Config.Thresholds.NearPhraseAccept, 1.0);
        Assert.Equal(score, intent.Confidence, 4);
    }

    [Theory]
    [InlineData("they do | 0.88")]
    [InlineData("i do | 0.90")]
    [InlineData("and so | 0.89")]
    [InlineData("okay | 0.90")]
    [InlineData("open on that | 0.60")]
    [InlineData("grace all afore | 0.44")]
    public void Room_talk_and_words_far_from_any_command_stay_no_command(string line)
    {
        var (_, intent) = CommandMode().Say(line);

        Assert.NotEqual(IntentKind.Command, intent!.Kind);
        Assert.Null(intent.Args[UnderstandPipeline.NearHeardArg]);
    }

    [Theory]
    [InlineData("close calculator | 0.81")]   // 14 Dec 2026 live run: became "open calculator"
    [InlineData("shut notepad | 0.81")]
    public void A_different_command_verb_is_no_mishearing(string line)
    {
        var (_, intent) = CommandMode().Say(line);

        Assert.Null(intent!.Args[UnderstandPipeline.NearHeardArg]);
        Assert.NotEqual(IntentAction.OpenApp, intent.Action);
    }

    [Fact]
    public void A_word_naming_a_different_thing_is_no_mishearing()
    {
        // "tab" is two letters from "app", but a tab is not the app (close_window).
        var (_, intent) = CommandMode().Say("close this tab | 0.90");

        Assert.Null(intent!.Args[UnderstandPipeline.NearHeardArg]);
    }

    [Fact]
    public void The_right_words_with_words_more_are_left_to_the_other_checks()
    {
        var (_, intent) = CommandMode().Say("open notepad for me now | 0.90");

        Assert.Null(intent!.Args[UnderstandPipeline.NearHeardArg]);
    }

    [Fact]
    public void Below_near_phrase_min_confidence_the_words_are_too_unsure_to_guess_from()
    {
        var (_, intent) = CommandMode().Say("make that world | 0.05");

        Assert.Equal(IntentKind.None, intent!.Kind);
    }

    [Fact]
    public void Two_commands_about_as_close_give_no_guess()
    {
        // "do" is one letter from both undo and redo.
        var (_, intent) = CommandMode().Say("ree do it | 0.90");

        Assert.Null(intent!.Args[UnderstandPipeline.NearHeardArg]);
    }

    [Fact]
    public void Words_heard_as_a_command_are_not_changed()
    {
        var (_, intent) = CommandMode().Say("make that bold | 0.90");

        Assert.Equal(IntentAction.Format, intent!.Action);
        Assert.Null(intent.Args[UnderstandPipeline.NearHeardArg]);
    }

    [Fact]
    public void While_dictating_the_words_are_typed()
    {
        var (decision, intent) = new Run().Say("make that world | 0.90");

        Assert.Equal(Mode.Dictation, decision.Mode);
        Assert.Equal(IntentKind.Dictation, intent!.Kind);
    }

    [Fact]
    public void Near_phrase_accept_zero_turns_it_off()
    {
        var off = Run.Data with { Config = Run.Data.Config with { Thresholds = Run.Data.Config.Thresholds with { NearPhraseAccept = 0 } } };

        var (_, intent) = CommandMode(off).Say("make that world | 0.90");

        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Null(intent.Args[UnderstandPipeline.NearHeardArg]);
    }
}
