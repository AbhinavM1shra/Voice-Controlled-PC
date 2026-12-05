using Assistant.Contracts;
using Assistant.Harness;
using Assistant.Understand.Commands;

namespace Assistant.Understand.Tests;

public class ControlMatcherTests
{
    private static readonly LevenshteinControlMatcher Matcher = new(partialNameFactor: 0.72);

    [Theory]
    [InlineData("send", "send", 1.0)]
    [InlineData("sent", "send", 0.75)]        // example E
    [InlineData("sent", "sent items", 0.72)]  // example E: whole word, part of the name
    [InlineData("sand", "send", 0.75)]
    [InlineData("send", "sent items", 0.54)]  // 0.75 on "sent", x 0.72
    [InlineData("attach file", "attach file", 1.0)]
    [InlineData("banana", "send", 0.1667)]   // distance 5 over length 6
    [InlineData("", "send", 0.0)]
    public void Scores(string spoken, string name, double expected)
    {
        Assert.Equal(expected, Matcher.Score(spoken, name), 4);
    }

    [Theory]
    [InlineData("kitten", "sitting", 3)]
    [InlineData("", "abc", 3)]
    [InlineData("abc", "abc", 0)]
    public void Levenshtein_distance(string a, string b, int distance)
    {
        Assert.Equal(distance, LevenshteinControlMatcher.Distance(a, b));
    }

    [Fact]
    public void Ranks_best_first_and_ignores_case_and_punctuation()
    {
        var ranked = Matcher.Rank("REPORT DOCX, word", FakeScreenModel.Word(1, 0).Controls);
        Assert.Equal("c1", ranked[0].Control.Id);
        Assert.Equal(1.0, ranked[0].Score);
    }

    [Fact]
    public void Disabled_controls_are_not_candidates()
    {
        var controls = FakeScreenModel.Outlook(1, 0).Controls
            .Select(c => c.Id == "c1" ? c with { Enabled = false } : c).ToList();
        Assert.DoesNotContain(Matcher.Rank("send", controls), s => s.Control.Id == "c1");
    }
}
