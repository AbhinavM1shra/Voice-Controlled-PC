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
    [InlineData("Could you please close voice control?")]
    [InlineData("Can you quit voice control")]
    [InlineData("I want to close voice control.")]
    [InlineData("I'd like to exit the assistant please")]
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
    [InlineData("Could you close this window?")]
    [InlineData("Could you?")]
    [InlineData("Voice control.")]
    [InlineData("")]
    public void And_no_others_do(string said) => Assert.False(HostWords.AsksToQuit(said, "Voice control"));

    /// <summary>28 Dec 2026: "quit voice control" was heard as a word like it. Then the language model closed the window, and the app listened on.</summary>
    [Theory]
    [InlineData("Quite voice control.")]
    [InlineData("Quiet voice control.")]
    [InlineData("Quick voice control.")]
    [InlineData("Quits the assistant.")]
    [InlineData("Closed voice control.")]
    [InlineData("Clothes voice control app.")]
    [InlineData("Exist voice control.")]
    public void Words_that_sound_like_it_ask_too(string said)
    {
        Assert.False(HostWords.AsksToQuit(said, "Voice control"));
        Assert.True(HostWords.MayAskToQuit(said, "Voice control"));
    }

    [Theory]
    [InlineData("Open voice control.")]
    [InlineData("Switch to voice control.")]
    [InlineData("Click voice control.")]
    [InlineData("Edit voice control.")]
    [InlineData("Clear voice control.")]
    [InlineData("Show voice control.")]
    [InlineData("Voice control.")]
    [InlineData("Quiet, voice control is on.")]
    [InlineData("Quite good.")]
    [InlineData("")]
    public void And_other_words_with_its_name_do_not(string said) => Assert.False(HostWords.MayAskToQuit(said, "Voice control"));

    /// <summary>However it was understood that a window is to be closed: with the program's name the program is meant.</summary>
    [Theory]
    [InlineData("i would like to close voice control", true)]
    [InlineData("let us leave voice control now please", false)]
    [InlineData("let us leave voice control please", true)]
    [InlineData("shut down the assistant", true)]
    [InlineData("close this window", false)]
    [InlineData("close the voice control window", false)]
    [InlineData("close notepad", false)]
    public void To_close_it_by_its_name_is_to_quit(string said, bool quits)
    {
        var close = HostWords.Quit(Said(0.9), "Voice control", 12, 3, 10_100) with { Args = [] };
        Assert.Equal(quits, HostWords.MeansToQuit(said, "Voice control", [close]));
        // Nothing that does something else, and nothing with more parts.
        Assert.False(HostWords.MeansToQuit(said, "Voice control", [close with { Action = IntentAction.SwitchApp }]));
        Assert.False(HostWords.MeansToQuit(said, "Voice control", [close, close]));
        Assert.False(HostWords.MeansToQuit(said, "Voice control", [null]));
        Assert.False(HostWords.MeansToQuit(said, "Voice control", []));
    }

    /// <summary>They would never come to a command that is called that, so there must be none.</summary>
    [Fact]
    public void No_command_is_called_that()
    {
        var commands = UnderstandData.Load().Commands.Commands.SelectMany(c => c.Patterns).Select(p => VisionPhrases.Normalize(p.Text)).ToList();
        Assert.DoesNotContain(commands, c => HostWords.AsksToQuit(c, "Voice control") || HostWords.MayAskToQuit(c, "Voice control"));
    }

    private static SpeechResult Said(double confidence) => new()
    {
        TMs = 10_000, UtteranceId = 7, Text = "Quit voice control.", Confidence = confidence, Words = [], Activation = Activation.HandsFree, EndReason = EndReason.Silence, Profile = Profile.Default,
        AudioMs = 900, LatencyMs = 300, Model = "test",
    };

    /// <summary>30 Dec 2026: the app is called Cue, and it is still quit with the words it always was. The question has its name.</summary>
    [Fact]
    public void With_its_new_name_the_words_are_the_same()
    {
        Assert.True(HostWords.AsksToQuit("Quit voice control.", HostWords.SaidName));
        Assert.True(HostWords.MayAskToQuit("Quite voice control.", HostWords.SaidName));
        foreach (var said in (string[])["Close the queue.", "Close the print queue.", "Quit Q."]) Assert.False(HostWords.AsksToQuit(said, HostWords.SaidName) || HostWords.MayAskToQuit(said, HostWords.SaidName));
        Assert.Equal("Quit Cue", BarFeed.Title(HostWords.Quit(Said(0.9), "Cue", 12, 3, 10_100)));
    }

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
