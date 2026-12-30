using Assistant.Contracts;
using Assistant.Harness;
using Assistant.Understand.Commands;
using Assistant.Understand.Tests.Support;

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

    private static readonly LevenshteinControlMatcher WithSound = new(partialNameFactor: 0.72, phoneticScore: 0.85);

    /// <summary>29 Dec 2026: "click decrease font size" pressed "Increase Font Size", the only one there: 16 letters of 18 are the same.</summary>
    [Theory]
    [InlineData("decrease font size", "Increase Font Size")]
    [InlineData("unsubscribe", "Subscribe")]
    [InlineData("select all", "Deselect all")]
    [InlineData("mark as read", "Mark as unread")]
    [InlineData("turn off captions", "Turn on captions")]
    [InlineData("restart now", "Start now")]
    [InlineData("page two", "Page 3")]
    [InlineData("budget 2025", "budget 2026.xlsx")]
    [InlineData("chapter four", "Chapter 14")]
    public void A_name_that_means_the_contrary_or_has_another_number_is_no_match(string spoken, string name)
    {
        ControlInfo[] controls = [new("c1", name, "Button", "", [0, 0, 10, 10], [ControlPattern.Invoke], true)];
        Assert.True(WithSound.Rank(spoken, controls)[0].Score < 0.6, $"{WithSound.Rank(spoken, controls)[0].Score}");
    }

    [Theory]
    [InlineData("decrease font size", "Decrease Font Size")]
    [InlineData("budget twenty twenty six", "budget 2026")]
    [InlineData("budget 2026", "budget 2026.xlsx")]
    [InlineData("mark as red", "Mark as read")]
    [InlineData("unsubscribed", "Unsubscribe")]
    [InlineData("inbox", "Inbox 3 unread")]
    [InlineData("item two", "Item 2 of 5")]
    public void Its_own_name_still_is_one(string spoken, string name)
    {
        ControlInfo[] controls = [new("c1", name, "Button", "", [0, 0, 10, 10], [ControlPattern.Invoke], true)];
        Assert.True(WithSound.Rank(spoken, controls)[0].Score >= 0.72, $"{WithSound.Rank(spoken, controls)[0].Score}");
    }

    [Fact]
    public void A_sound_alike_finds_the_control()
    {
        var ranked = WithSound.Rank("sand", FakeScreenModel.Outlook(1, 0).Controls);
        Assert.Equal("c1", ranked[0].Control.Id); // Send
        Assert.Equal(0.85, ranked[0].Score);
        Assert.Equal(0.75, Matcher.Rank("sand", FakeScreenModel.Outlook(1, 0).Controls)[0].Score); // spelling alone
    }

    [Fact]
    public void Sound_alikes_do_not_override_words_said_exactly()
    {
        // "sent" is literally a word of "Sent Items", so Send gets no sound bonus: example E still asks.
        var ranked = WithSound.Rank("sent", FakeScreenModel.Outlook(1, 0).Controls);
        Assert.Equal([("c1", 0.75), ("c3", 0.72)], ranked.Take(2).Select(r => (r.Control.Id, r.Score)));
    }

    [Fact]
    public void A_sound_alike_of_part_of_a_name_is_scaled()
    {
        var ranked = WithSound.Rank("atach", FakeScreenModel.Outlook(1, 0).Controls);
        Assert.Equal("c2", ranked[0].Control.Id);
        Assert.Equal(Math.Round(0.85 * 0.72, 4), ranked[0].Score, 4);
    }

    [Fact]
    public void Number_words_match_digits_in_names()
    {
        var ranked = Matcher.Rank("page one content", FakeScreenModel.Word(1, 0).Controls);
        Assert.Equal("c3", ranked[0].Control.Id); // "Page 1 content"
        Assert.Equal(1.0, ranked[0].Score);
    }

    [Theory]
    [InlineData("privacy and security", "Privacy & security")]
    [InlineData("Privacy security", "Privacy & security")]
    [InlineData("q and a", "Q&A")]
    [InlineData("file", "&File")] // the key to press, not a word
    public void An_ampersand_is_said_as_and_or_not_at_all(string spoken, string name)
    {
        var control = FakeScreenModel.Word(1, 0).Controls[0] with { Name = name, Enabled = true };
        Assert.Equal(1.0, Matcher.Rank(spoken, [control])[0].Score);
    }

    [Fact]
    public void Click_sand_now_clicks_send()
    {
        var (_, intent) = new Run().Say("click sand | 0.93");
        Assert.Equal(IntentKind.Command, intent!.Kind);
        Assert.Equal("c1", intent.Target!.ControlId);
        Assert.Equal(0.85, intent.Args["match_score"]!.GetValue<double>());
        Assert.Equal(0.7905, intent.Confidence, 4);
    }

    [Fact]
    public void Disabled_controls_are_not_candidates()
    {
        var controls = FakeScreenModel.Outlook(1, 0).Controls
            .Select(c => c.Id == "c1" ? c with { Enabled = false } : c).ToList();
        Assert.DoesNotContain(Matcher.Rank("send", controls), s => s.Control.Id == "c1");
    }
}
