using Assistant.Contracts;
using Assistant.Contracts.Examples;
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

    // ---- 28 Dec 2026, live run in the Microsoft Store: "click on racing smashy" was "not on the screen" ----

    private static ControlInfo C(string id, string type, string name, params ControlPattern[] patterns) => new(id, name, type, "", [0, 0, 100, 30], patterns, true);

    private static readonly ControlInfo[] Store =
    [
        C("c1", "Window", "Microsoft Store", ControlPattern.Window),
        C("c2", "Button", "Hill Climb Racing. Average rating of 4.5 out of five stars. Installed", ControlPattern.Invoke),
        C("c3", "Button", "Racing Smashy. 179 total ratings. Average rating of 4.4 out of five stars. Free", ControlPattern.Invoke),
        C("c4", "Button", "Asphalt Legends. Included with Game Pass. Average rating of 4.7 out of five stars. Owned", ControlPattern.Invoke),
        C("c5", "Button", "Asphalt 8: Airborne. Average rating of 4.7 out of five stars. Owned", ControlPattern.Invoke),
        C("c6", "Button", "Nitro Nation Drag & Drift. 723 total ratings. Average rating of 4.0 out of five stars. Free", ControlPattern.Invoke),
        C("c7", "Button", "Games", ControlPattern.Toggle),
        C("c8", "Text", "\u201Chill climb racing\u201D"),
        C("c9", "Text", "Racing Smashy 4.4 | Gaming | Racing & flying Free"),
        C("c10", "Document", "Amazon.com. Spend less. Smile more.", ControlPattern.Value),
    ];

    [Theory]
    [InlineData("racing smashy", "c3", 1.0)]
    [InlineData("hill climb racing", "c2", 1.0)]     // and not the heading of the search
    [InlineData("asphalt eight", "c5", 1.0)]
    [InlineData("asphalt eight airborne", "c5", 1.0)]
    [InlineData("nitro nation drag drift", "c6", 1.0)]
    [InlineData("nitro nation", "c6", 0.9)]          // the first words of only one
    [InlineData("racing smashi", "c3", 0.92)]        // misheard, as with a short name
    [InlineData("games", "c7", 1.0)]
    public void The_title_of_a_long_name_is_its_name(string said, string id, double score)
    {
        var ranked = WithSound.Rank(said, Store);
        Assert.Equal((id, score), (ranked[0].Control.Id, Math.Round(ranked[0].Score, 2)));
        Assert.True(ranked[0].Score - ranked[1].Score > 0.1, $"{ranked[1].Control.Name} {ranked[1].Score}"); // no "which one?"
    }

    [Theory]
    [InlineData("asphalt")]     // two of them: a question
    [InlineData("racing")]
    [InlineData("amazon com")]  // the page itself
    [InlineData("average rating")]
    [InlineData("free")]
    public void Part_of_a_long_name_is_not_its_name(string said) => Assert.True(WithSound.Rank(said, Store)[0].Score < 0.8); // control_accept

    [Fact]
    public void A_control_called_exactly_that_comes_before_a_title()
    {
        var ranked = WithSound.Rank("send", [C("c1", "Button", "Send, later today", ControlPattern.Invoke), C("c2", "Button", "Send", ControlPattern.Invoke)]);
        Assert.Equal([("c2", 1.0), ("c1", 0.72)], ranked.Select(r => (r.Control.Id, r.Score)));
    }

    [Theory]
    [InlineData("Wi-Fi settings")]
    [InlineData("Node.js")]
    [InlineData("Sent Items")]
    public void A_name_without_a_title_has_none(string name) => Assert.Empty(ControlNames.Titles(name));

    [Theory]
    [InlineData("Racing Smashy. 179 total ratings. Average rating of 4.4 out of five stars. Free", "Racing Smashy")]
    [InlineData("Asphalt 8: Airborne. Average rating of 4.7 out of five stars. Owned", "Asphalt 8: Airborne")]
    [InlineData("Mr. John Smith, last message yesterday at ten", "Mr. John Smith")]
    [InlineData("Need for Speed Most Wanted. Included with Game Pass Ultimate, PC.", "Need for Speed Most Wanted")]
    [InlineData("Send, later today", "Send, later today")] // short enough
    [InlineData("You are encouraged to create an account and log in", "You are encouraged to create an account\u2026")]
    public void A_long_name_is_shown_by_its_title(string name, string shown) => Assert.Equal(shown, ControlNames.Short(name));

    /// <summary>"Asphalt Legends. Included with Game Pass. Average rating of ..., or Asphalt 8: Airborne. Average ...?"</summary>
    [Fact]
    public void Which_one_is_asked_with_titles()
    {
        var screen = FakeScreenModel.Outlook(1, 0) with { Controls = Store };
        var (_, intent) = new Run().Process(new FakeSpeechSource(new ScriptedClock(10_000), firstUtteranceId: 1).Parse("click on asphalt | 0.93"), screen);
        Assert.Equal(IntentKind.Clarify, intent!.Kind);
        Assert.Equal("Asphalt 8: Airborne, or Asphalt Legends?", intent.Args["question"]!.GetValue<string>());
    }

    /// <summary>The words most people use. The control looked for was called "on send".</summary>
    [Theory]
    [InlineData("click on send | 0.93")]
    [InlineData("tap on send | 0.93")]
    [InlineData("press on send | 0.93")]
    public void Click_on_is_click(string said)
    {
        var (_, intent) = new Run().Say(said);
        Assert.Equal((IntentKind.Command, "c1", 1.0), (intent!.Kind, intent.Target!.ControlId, intent.Args["match_score"]!.GetValue<double>()));
    }

    [Theory]
    [InlineData("click on 2 | 0.93")]
    [InlineData("click on number two | 0.93")]
    public void Click_on_a_number_is_that_number(string said)
    {
        var (_, intent) = new Run().Say(said);
        Assert.Equal((IntentAction.ClickNumber, "c2"), (intent!.Action, intent.Target!.ControlId));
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
