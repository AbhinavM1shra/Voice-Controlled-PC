using Assistant.Contracts;
using Assistant.Harness;
using Assistant.Contracts.Examples;
using Assistant.Understand.Commands;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>29 Dec 2026: "open the first video" pressed YouTube's "Videos" filter. The sizes and places are those of the real pages, the names are made up.</summary>
public class PageItemsTests
{
    private static ControlInfo Link(string id, string name, int x, int y, int w, int h, string type = "Hyperlink", string landmark = "content") =>
        new(id, name, type, "", [x, y, w, h], [type == "TabItem" ? ControlPattern.SelectionItem : ControlPattern.Invoke], true) { Landmark = landmark };

    private static ScreenSnapshot Page(params ControlInfo[] controls) => new Run(app: FakeApp.Chrome).Screen.Current with { Controls = controls };

    private static readonly ScreenSnapshot Videos = Page(
        [.. Enumerable.Range(0, 10).Select(i => Link($"m{i}", $"Some channel {i}", 58, 400 + 84 * i, 374, 80)),
        Link("f1", "Videos", 990, 322, 140, 66, "TabItem"),
        Link("a2", "Go to channel History of the World", 1560, 1103, 64, 54), Link("a1", "Go to channel Great Buildings", 1560, 510, 64, 53),
        Link("v2", "Secrets of the marble palace, a long film about it 51 minutes", 1560, 991, 983, 53),
        Link("v1", "The marble palace from the air, and how it was built 47 minutes", 1560, 398, 741, 52),
        Link("v3", "Five things that nobody tells you about the palace 12 minutes", 1560, 1584, 1143, 53)]);

    private static readonly ScreenSnapshot Questions = Page(
        [.. Enumerable.Range(0, 5).Select(i => Link($"t{i}", $"show questions tagged 'thing{i}'", 771, 640 + 248 * i, 127 + i, 49)),
        Link("q1", "Taking things out of a graph unless they connect things of a kind that I care about", 771, 584, 1095, 87),
        Link("q2", "A finder for its purpose [closed]", 771, 878, 462, 42),
        Link("q3", "How can I make an application for a phone and connect it to a message service?", 771, 1126, 1116, 42)]);

    private static readonly ScreenSnapshot Results = Page(
        Link("s1", "Directions, traffic and more", 327, 921, 478, 44), Link("s2", "Your guide to anywhere", 327, 1072, 419, 44),
        Link("r1", "Some maps Some maps https://maps.example.com", 325, 510, 342, 142), Link("more", "More results from example.com »", 325, 1521, 394, 48),
        Link("r2", "Some maps, the app for it Example Play https://play.example.com › store › apps", 325, 1629, 722, 142));

    private static readonly ScreenSnapshot Shop = Page(
        [.. Enumerable.Range(0, 8).Select(i => Link($"p{i}", $"Chess game number {i}. 4.5 stars. Free", 870 + 185 * (i % 4), 620 + 170 * (i / 4), 172, 158, "Button"))]);

    [Fact]
    public void What_the_page_is_there_for_is_told_from_menus_filters_and_tags()
    {
        Assert.Equal(["v1", "v2", "v3"], PageItems.Of(Videos).Select(c => c.Id));
        Assert.Equal(["q1", "q2", "q3"], PageItems.Of(Questions).Select(c => c.Id));
        Assert.Equal(["r1", "r2"], PageItems.Of(Results).Select(c => c.Id));
        Assert.Equal(["p0", "p1", "p2", "p3", "p4", "p5", "p6", "p7"], PageItems.Of(Shop).Select(c => c.Id)); // row by row
        Assert.Empty(PageItems.Of(Page(Link("c1", "Home", 10, 10, 60, 30), Link("c2", "About us", 80, 10, 90, 30))));
    }

    /// <summary>YouTube with one video and its large picture on the screen, next to a menu of twelve (29 Dec 2026: the first of the menu was pressed).</summary>
    [Fact]
    public void One_alone_next_to_a_long_menu()
    {
        var page = Page([Link("w", "a window", 0, 0, 2880, 1700, "Document"),
            .. Enumerable.Range(0, 12).Select(i => Link($"m{i}", $"Some channel {i}. New content available.", 58, 400 + 84 * i, 374, 80)),
            Link("a1", "Go to channel Great Buildings", 1560, 510, 64, 53), Link("n1", "Great Buildings", 1624, 518, 217, 37), Link("v1", "The marble palace from the air 47 minutes", 1560, 398, 741, 52)]);
        Assert.Equal(["v1"], PageItems.Of(page).Select(c => c.Id));
    }

    /// <summary>Next to the results of a search engine stand cards of the same size; only what it found has an address (29 Dec 2026).</summary>
    [Fact]
    public void What_a_search_engine_found_comes_before_the_cards_next_to_it()
    {
        var page = Page(Link("k1", "Creamy tomato pasta, an easy recipe with red sauce", 2100, 300, 560, 180), Link("k2", "Super easy pasta recipe with quick tomato sauce", 2100, 500, 560, 180),
            Link("r1", "Easy tomato pasta recipe Example Kitchen https://kitchen.example.net › Recipes", 325, 760, 900, 142));
        Assert.Equal(["r1"], PageItems.Of(page).Select(c => c.Id));
    }

    /// <summary>Google's own answer fills the screen, and what it found stands below (29 Dec 2026). Wikipedia's list of results is one.</summary>
    /// <summary>30 Dec 2026: "open the first one" pressed "Increase Font Size" in Word.</summary>
    [Fact]
    public void The_buttons_of_a_program_are_no_things_of_a_page()
    {
        var word = PlainWordsTests.Places["word"];
        Assert.Contains(word.Controls, c => c.Name == "Increase Font Size");
        Assert.Null(PageItems.Nth(word, 1));
        Assert.NotNull(PageItems.Nth(word with { FocusedApp = PlainWordsTests.Places["page"].FocusedApp }, 1));
    }

    [Fact]
    public void A_link_in_the_answer_of_a_search_engine_is_no_result()
    {
        ControlInfo[] links = [Link("k1", "Jaipur (Pink City): known for its palaces", 327, 760, 400, 44), Link("k2", "Udaipur (City of Lakes): great for a slower pace", 327, 860, 400, 44)];
        ScreenSnapshot At(string title) => Page(links) is var p ? p with { FocusedApp = p.FocusedApp with { WindowTitle = title } } : p;
        Assert.Empty(PageItems.Of(At("best places to visit - Google Search - Google Chrome")));
        Assert.Equal(2, PageItems.Of(At("best places - Search results - Wikipedia - Google Chrome")).Count);
    }

    /// <summary>"Pause it" was taken for "paste it" (29 Dec 2026), and "paste" pastes what is on the clipboard.</summary>
    [Fact]
    public async Task A_word_that_the_program_knows_is_no_slip_for_another()
    {
        var run = new Run(app: FakeApp.Chrome);
        var intent = Assert.Single(await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse("pause it | 0.95"), Videos)).intent!;
        Assert.NotEqual(IntentAction.Paste, intent.Action);
    }

    [Theory]
    [InlineData("open the first video", 1)]
    [InlineData("play the second one please", 2)]
    [InlineData("click on the third search result", 3)]
    [InlineData("the first link", 1)]
    [InlineData("show me the last article", -1)]
    [InlineData("open the top result", 1)]
    [InlineData("go to the first page", 0)]
    [InlineData("open the first tab", 0)]
    [InlineData("select the first line", 0)]
    [InlineData("go to the top", 0)]
    [InlineData("open the first video and pause it", 0)]
    [InlineData("the first time i saw it", 0)]
    [InlineData("open chrome first", 0)]
    public void Which_one_was_asked_for(string said, int place) => Assert.Equal(place, PageItems.Asked(said));

    [Theory]
    [InlineData("open the first video", "v1")]
    [InlineData("play the second one", "v2")]
    [InlineData("open the last video", "v3")]
    public async Task It_is_pressed_without_the_model(string said, string id)
    {
        var run = new Run(app: FakeApp.Chrome);
        var intent = Assert.Single(await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse(said + " | 0.95"), Videos)).intent!;
        Assert.Equal((IntentKind.Command, IntentAction.Invoke, id), (intent.Kind, intent.Action, intent.Target?.ControlId));
    }
}
