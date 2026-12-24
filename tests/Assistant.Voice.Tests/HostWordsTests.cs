using Assistant.Act.Safety;
using Assistant.Bar;
using Assistant.Contracts;
using Assistant.Understand;
using Assistant.Vision;

namespace Assistant.Voice.Tests;

/// <summary>Fixes 1, step 5 (24 Dec 2026): the words that end this program, the question, and what becomes of the camera.</summary>
public sealed class HostWordsTests
{
    [Theory]
    [InlineData("Close voice control.")]
    [InlineData("Quit voice control.")]
    [InlineData("Exit voice control")]
    [InlineData("Close the assistant.")]
    [InlineData("Close assistant app.")]
    [InlineData("Quit the assistant, please.")]
    public void These_words_ask_it_to_quit(string said) => Assert.True(HostWords.AsksToQuit(said, "Voice control"));

    [Theory]
    [InlineData("Close.")]
    [InlineData("Close this window.")]
    [InlineData("Close the app.")]
    [InlineData("Quit.")]
    [InlineData("Open voice control.")]
    [InlineData("Close voice control settings.")]
    [InlineData("Please tell them to close voice control.")]
    [InlineData("Close Google Assistant.")]
    [InlineData("Voice control.")]
    [InlineData("")]
    public void And_no_others_do(string said) => Assert.False(HostWords.AsksToQuit(said, "Voice control"));

    /// <summary>They would never come to a command that is called that, so there must be none.</summary>
    [Fact]
    public void No_command_is_called_that()
    {
        var commands = UnderstandData.Load().Commands.Commands.SelectMany(c => c.Patterns).Select(p => VisionPhrases.Normalize(p.Text)).ToList();
        Assert.DoesNotContain(commands, c => HostWords.AsksToQuit(c, "Voice control"));
    }

    private static SpeechResult Said(double confidence) => new()
    {
        TMs = 10_000, UtteranceId = 7, Text = "Quit voice control.", Confidence = confidence, Words = [], Activation = Activation.HandsFree, EndReason = EndReason.Silence, Profile = Profile.Default,
        AudioMs = 900, LatencyMs = 300, Model = "test",
    };

    /// <summary>However unsure the words are: the question comes, and only a clear yes ends it.</summary>
    [Theory]
    [InlineData(0.05)]
    [InlineData(0.5)]
    [InlineData(0.99)]
    public void It_asks_at_any_confidence_and_a_thumb_is_no_answer(double confidence)
    {
        var quit = HostWords.Quit(Said(confidence), "Voice control", 12, 0, 10_100);
        Assert.Equal(new GateVerdict(GateDecision.Ask, GateReasons.QuitHost), new SafetyGate().Judge(quit));
        Assert.False(VoiceSession.ThumbsUpAnswers(GateReasons.QuitHost));
        Assert.Equal((12, 7, 1), (quit.IntentId, quit.UtteranceId, quit.SnapshotId));
        ContractJson.Serialize(quit, false);
    }

    [Fact]
    public void The_question_says_what_goes_off()
    {
        var quit = HostWords.Quit(Said(0.9), "Voice control", 12, 3, 10_100);
        Assert.Equal("Quit Voice control", BarFeed.Title(quit));
        Assert.Equal("Quit Voice control", ActivityWords.Asked(quit));
    }
}
