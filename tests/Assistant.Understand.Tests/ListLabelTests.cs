using Assistant.Contracts;
using Assistant.Harness;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// 15 Dec 2026: "start a numbered list, first item welcome, second item product demo, third item
/// questions". Spoken item labels inside a list: the first one is dropped, later ones move to the next
/// item, outside a list they are text.
/// </summary>
public class ListLabelTests
{
    private static string Steps(Run run, string said) =>
        string.Join(" | ", run.SayAll(said + " | 0.95").Select(s => s.Intent is { Action: IntentAction.TypeText } i
            ? IntentArgs.Read<DictationArgs>(i.Args).Text
            : s.Intent?.Action.ToString() ?? "-"));

    [Theory]
    [InlineData("start a numbered list first item welcome second item product demo third item questions end list",
        "ListStart | Welcome | ListNext | Product demo | ListNext | Questions | ListEnd")]
    [InlineData("Start a numbered list. First item. Welcome. Second item. Product. Demo. Third item. Questions. End list.",
        "ListStart | Welcome | ListNext | Product demo | ListNext | Questions | ListEnd")]
    [InlineData("start numbered list item one welcome item two product demo item three questions",
        "ListStart | Welcome | ListNext | Product demo | ListNext | Questions")]
    [InlineData("Start a bulleted list. First point. Welcome.", "ListStart | Welcome")]
    public void One_utterance(string said, string steps) => Assert.Equal(steps, Steps(new Run(FakeApp.Word), said));

    [Fact]
    public void An_utterance_each_as_the_owner_dictated()
    {
        var run = new Run(FakeApp.Word);
        Assert.Equal("ListStart", Steps(run, "Start a numbered list."));
        Assert.Equal("Welcome", Steps(run, "First item welcome."));
        Assert.Equal("ListNext | Product demo", Steps(run, "Second item. Product. Demo."));
        Assert.Equal("ListNext | Questions", Steps(run, "Third item. Questions."));
        Assert.Equal("ListEnd", Steps(run, "End list."));
        Assert.Equal("Thanks everyone.", Steps(run, "Thanks everyone."));
    }

    [Fact]
    public void The_label_alone_types_nothing()
    {
        var (_, intent) = new Run(FakeApp.Word, ListState.Numbered).Say("First item. | 0.95");
        Assert.Equal(IntentKind.None, intent!.Kind);
    }

    [Theory]
    [InlineData("the first item on the agenda is lunch and the second item is coffee", "The first item on the agenda is lunch and the second item is coffee.")]
    [InlineData("second item", "Second item.")]
    [InlineData("item two is missing", "Item two is missing.")]
    public void Outside_a_list_they_are_text(string said, string typed) => Assert.Equal(typed, Steps(new Run(FakeApp.Word), said));

    [Theory]
    [InlineData("First item. Welcome.", "Welcome")]
    [InlineData("first item welcome", "Welcome")]
    [InlineData("item one agenda", "Agenda")]
    [InlineData("number one welcome", "Welcome")]
    [InlineData("Welcome", "Welcome")]
    public void First_item_label_is_dropped_in_an_empty_list(string said, string typed)
    {
        var (_, intent) = new Run(FakeApp.Word, ListState.Numbered).Say(said + " | 0.95");
        Assert.Equal(typed, IntentArgs.Read<DictationArgs>(intent!.Args).Text);
    }
}
