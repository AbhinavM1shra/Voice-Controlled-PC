using Assistant.Understand.Text;

namespace Assistant.Understand.Tests;

public class NormalizerTests
{
    private static readonly Normalizer Normalizer = new(maxRepeatWordLength: 4, maxFragmentLength: 3);

    [Theory]
    [InlineData("c c close this", "close this", true)]
    [InlineData("th-th-the report", "the report", true)]
    [InlineData("c-close this", "close this", true)]
    [InlineData("c c c-close", "close", true)]
    [InlineData("the the cat", "the cat", true)]
    [InlineData("I I I think", "i think", true)]
    [InlineData("Click Send!", "click send", false)]
    [InlineData("Don't stop.", "dont stop", false)]
    [InlineData("move it to tomorrow", "move it to tomorrow", false)] // single "to" is not a fragment of "tomorrow"
    [InlineData("a apple", "a apple", false)]
    [InlineData("go go back", "go back", true)]
    [InlineData("close close this", "close close this", false)] // longer than max_repeat_word_length: kept
    [InlineData("", "", false)]
    public void Normalises(string input, string expected, bool droppedStammer)
    {
        var result = Normalizer.Normalize(input.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal(expected, result.Text);
        Assert.Equal(droppedStammer, result.DroppedStammer);
    }

    [Fact]
    public void Tokens_remember_their_source_word()
    {
        var result = Normalizer.Normalize(["c", "c", "close", "this"]);
        Assert.Equal([2, 3], result.Tokens.Select(t => t.WordIndex));
    }

    [Fact]
    public void Hyphen_split_parts_share_a_word_index()
    {
        var result = Normalizer.Normalize(["say", "th-th-the", "word"]);
        Assert.Equal([("say", 0), ("the", 1), ("word", 2)], result.Tokens.Select(t => (t.Text, t.WordIndex)));
    }
}
