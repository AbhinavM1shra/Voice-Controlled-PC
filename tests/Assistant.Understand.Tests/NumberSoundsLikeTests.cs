using Assistant.Contracts;
using Assistant.Understand.Tests.Support;
using Assistant.Understand.Text;

namespace Assistant.Understand.Tests;

/// <summary>
/// A number slot right after a command's words takes what Block 4 writes for a spoken number
/// ("Scroll up too."), found by the field test (Assistant.Field). A bare word is never a number.
/// </summary>
public class NumberSoundsLikeTests
{
    private static Run CommandMode()
    {
        var run = new Run();
        run.Screen.SetFieldFocused(false);
        return run;
    }

    [Theory]
    [InlineData("scroll up too", "up", 2)]
    [InlineData("scroll up to", "up", 2)]
    [InlineData("scroll down for", "down", 4)]
    [InlineData("scroll down two", "down", 2)]
    public void A_scroll_takes_a_number_heard_as_a_word(string said, string direction, int amount)
    {
        var intent = CommandMode().Say($"{said} | 0.95").Intent!;

        Assert.Equal(IntentAction.Scroll, intent.Action);
        Assert.Equal(direction, intent.Args["direction"]!.GetValue<string>());
        Assert.Equal(amount, intent.Args["amount"]!.GetValue<int>());
    }

    [Fact]
    public void More_words_after_it_are_not_a_number()
    {
        var intent = CommandMode().Say("scroll up to the top | 0.95").Intent!;

        Assert.NotEqual(2, intent.Args["amount"]?.GetValue<int>());
    }

    [Theory]
    [InlineData("to")]
    [InlineData("for")]
    public void A_bare_word_is_never_a_number(string said)
    {
        var intent = CommandMode().Say($"{said} | 0.95").Intent!;

        Assert.Null(intent.Args["amount"]);
        Assert.NotEqual("click_number", intent.Args["v2_action"]?.GetValue<string>());
    }

    [Fact]
    public void Dictation_is_not_rewritten()
    {
        var intent = new Run().Say("I went to the shop for two hours | 0.95").Intent!;

        Assert.Equal(IntentAction.TypeText, intent.Action);
        Assert.Contains("to the shop for two", intent.Args["text"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("too", true, 2)]
    [InlineData("too", false, null)]
    [InlineData("two", false, 2)]
    [InlineData("won", true, 1)]
    [InlineData("ate", true, 8)]
    [InlineData("tree", true, null)]
    public void Words_that_sound_like_numbers(string word, bool afterWords, int? expected) =>
        Assert.Equal(expected, NumberWords.TryParseAfter([word], afterWords));
}
