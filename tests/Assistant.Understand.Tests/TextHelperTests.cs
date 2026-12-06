using Assistant.Contracts;
using Assistant.Understand.Tests.Support;
using Assistant.Understand.Text;

namespace Assistant.Understand.Tests;

public class TextHelperTests
{
    [Theory]
    [InlineData("send", "SNT")]
    [InlineData("sand", "SNT")]
    [InlineData("sent", "SNT")]
    [InlineData("save", "SF")]
    [InlineData("safe", "SF")]
    [InlineData("phone", "FN")]
    [InlineData("knife", "NF")]
    [InlineData("attach", "ATX")]
    [InlineData("reply", "RPL")]
    [InlineData("page 2", "PJ 2")]
    public void Phonetic_keys(string word, string key)
    {
        Assert.Equal(key, PhoneticKey.Of(word));
    }

    [Theory]
    [InlineData("3", 3)]
    [InlineData("three", 3)]
    [InlineData("twenty", 20)]
    [InlineData("twenty one", 21)]
    [InlineData("nineteen", 19)]
    [InlineData("two hundred", 200)]
    [InlineData("two hundred and five", 205)]
    [InlineData("one hundred twenty three", 123)]
    public void Number_words(string spoken, int value)
    {
        Assert.Equal(value, NumberWords.TryParse(spoken.Split(' ')));
    }

    [Theory]
    [InlineData("three please")]
    [InlineData("twenty twenty")]
    [InlineData("hundred")]
    [InlineData("two hundred and")]
    [InlineData("send")]
    public void Not_numbers(string spoken)
    {
        Assert.Null(NumberWords.TryParse(spoken.Split(' ')));
    }

    [Theory]
    [InlineData("page twenty one", "page 21")]
    [InlineData("page 2", "page 2")]
    [InlineData("send", "send")]
    public void Number_words_to_digits(string input, string expected)
    {
        Assert.Equal(expected, NumberWords.ToDigits(input));
    }

    [Theory]
    [InlineData("scroll down three | 0.95", "down", 3)]
    [InlineData("scroll up 10 | 0.95", "up", 10)]
    [InlineData("scroll down twenty five | 0.95", "down", 25)]
    public void Scroll_by_a_spoken_number(string line, string direction, int amount)
    {
        var (decision, intent) = new Run().Say(line);

        Assert.Equal(Mode.Command, decision.Mode);
        Assert.Equal(IntentAction.Scroll, intent!.Action);
        Assert.Equal(direction, intent.Args["direction"]!.GetValue<string>());
        Assert.Equal(amount, intent.Args["amount"]!.GetValue<int>());
    }

    [Fact]
    public void Scroll_with_extra_words_is_not_said_alone()
    {
        var (decision, _) = new Run().Say("scroll down three now | 0.95");
        Assert.Equal(Mode.Dictation, decision.Mode);
        Assert.False(decision.Checks.SaidAlone);

        // A trailing polite word is skipped.
        var (_, intent) = new Run().Say("scroll down three please | 0.95");
        Assert.Equal(3, intent!.Args["amount"]!.GetValue<int>());
    }
}
