using Assistant.Contracts;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// Commands in text fields (10 Dec 2026). Desktop bench: with
/// Notepad's editor in front, "close notepad", "go to calculator" and "restore the window" were
/// typed. They are commands, as with no text field in front; ordinary
/// sentences are still typed.
/// </summary>
public class CommandsInTextFieldsTests
{
    private static ModeDecision Say(string words)
    {
        var run = new Run();
        run.Screen.SetFieldFocused(true);
        return run.Say($"{words} | 0.95").Decision;
    }

    [Theory]
    [InlineData("close notepad")]
    [InlineData("minimize notepad")]
    [InlineData("maximize notepad")]
    [InlineData("restore the window")]
    [InlineData("go to calculator")]
    [InlineData("open calculator and maximize it")]
    [InlineData("please switch to word")]
    [InlineData("umm close the window")]
    public void A_verb_and_an_app_or_the_window_is_a_command(string words) => Assert.Equal(Mode.Command, Say(words).Mode);

    [Theory]
    [InlineData("hello world this is a test")]
    [InlineData("open the door to the garden")]
    [InlineData("we should go to the park tomorrow")]
    [InlineData("close to the river")]
    [InlineData("go")]
    [InlineData("close notepad because i have finished writing my whole long letter")]
    [InlineData("type close notepad")]
    public void Sentences_are_still_typed(string words) => Assert.Equal(Mode.Dictation, Say(words).Mode);

    [Fact]
    public void A_command_in_a_text_field_that_the_grammar_does_not_know_is_kind_none_for_block_6b()
    {
        var run = new Run();
        run.Screen.SetFieldFocused(true);
        var (decision, intent) = run.Say("close notepad | 0.95");
        Assert.Equal(Mode.Command, decision.Mode);
        Assert.Equal(IntentKind.None, intent!.Kind);
    }
}
