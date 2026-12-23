using System.Globalization;
using Assistant.Contracts;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// Phase 4 (10 Dec 2026, 22:09): words said with a text field focused. Desktop bench: "hide the
/// status bar" and "could you shut this notepad tab for me" were typed into Notepad. A command now
/// starts with a command verb (after a request form's "could you" / "please"), and ends at its
/// object: an app, a control on screen, an object word ("tab", "status bar") or "this" / "it".
/// A request form with a verb but no such object asks "Do that, or type it?". Everything else is
/// text, and must stay text.
/// </summary>
public class TextOrCommandTests
{
    private static (ModeDecision Decision, Intent? Intent) Say(string words, double confidence = 0.95)
    {
        var run = new Run();
        run.Screen.SetFieldFocused(true);
        return run.Say(string.Create(CultureInfo.InvariantCulture, $"{words} | {confidence:0.00}"));
    }

    private static bool AsksFirst(Intent? intent) =>
        intent?.Args[UnderstandPipeline.TypeOrDoArg] is { } v && v.GetValue<bool>();

    [Theory]
    [InlineData("hide the status bar")]
    [InlineData("could you shut this notepad tab for me")]
    [InlineData("can you close this tab please")]
    [InlineData("please minimize this window")]
    [InlineData("show the sidebar")]
    [InlineData("would you open notepad for me")]
    [InlineData("toggle the ribbon")]
    [InlineData("shut notepad")]
    [InlineData("close it")]
    public void Commands_said_in_a_text_field_are_commands(string words)
    {
        var (decision, intent) = Say(words);
        Assert.Equal(Mode.Command, decision.Mode);
        Assert.False(AsksFirst(intent));
    }

    /// <summary>Ordinary sentences, many with a command verb in them: all must stay text.</summary>
    [Theory]
    [InlineData("open the door to the garden")]
    [InlineData("type close notepad")]
    [InlineData("close the window before it rains")]
    [InlineData("close the deal by friday")]
    [InlineData("show this to john tomorrow")]
    [InlineData("show me how to do it")]
    [InlineData("turn left at the second light")]
    [InlineData("turn the page and keep reading")]
    [InlineData("hide and seek is my favourite game")]
    [InlineData("we should hide it from the kids")]
    [InlineData("switch the meeting to thursday afternoon")]
    [InlineData("go to the store after work")]
    [InlineData("open your heart to new ideas")]
    [InlineData("restore the old kitchen table")]
    [InlineData("shut the door when you leave")]
    [InlineData("minimize the risk of delays")]
    [InlineData("expand on the second point")]
    [InlineData("can you believe how bright it is outside")]
    [InlineData("would you like to come to dinner on saturday")]
    [InlineData("please send me the report by monday")]
    [InlineData("could you pick up milk on the way home")]
    [InlineData("dear sam thanks for the notes")]
    [InlineData("the status bar at the bottom shows the line number")]
    public void Ordinary_dictation_stays_text(string words)
    {
        var (decision, intent) = Say(words);
        Assert.Equal(Mode.Dictation, decision.Mode);
        Assert.Equal(IntentAction.TypeText, intent!.Action);
    }

    [Theory]
    [InlineData("could you open the door to the garden")]
    [InlineData("can you close the deal for me")]
    [InlineData("please hide the spoilers from the kids")]
    public void A_request_with_a_verb_but_no_object_on_screen_asks_type_or_do(string words)
    {
        var (decision, intent) = Say(words);
        Assert.Equal(Mode.Command, decision.Mode);
        Assert.True(AsksFirst(intent));
    }

    [Fact]
    public void Unclear_words_stay_text_as_before()
    {
        var (decision, _) = Say("could you shut this notepad tab for me", 0.50);
        Assert.Equal(Mode.Dictation, decision.Mode);
    }

    [Fact]
    public void A_control_on_screen_is_an_object_but_not_the_focused_field_itself()
    {
        // Outlook's fake screen has a "Send" button and the focused "Message body".
        Assert.Equal(Mode.Command, Say("show send").Decision.Mode);
        Assert.Equal(Mode.Dictation, Say("show the message body").Decision.Mode);
    }
}
