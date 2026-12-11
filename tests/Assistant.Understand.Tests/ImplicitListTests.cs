using Assistant.Contracts;
using Assistant.Harness;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// Implicit lists (12 Dec 2026): a list said without list commands becomes the same steps the
/// commands give, when enough context agrees; prose that merely counts stays prose.
/// " / " in a line is a pause.
/// </summary>
public class ImplicitListTests
{
    private static string? Text(Intent? intent) => intent?.Args["text"]?.GetValue<string>();

    private static string Shape(IReadOnlyList<(ModeDecision Decision, Intent? Intent)> results) =>
        string.Join(" | ", results.Select(r => r.Intent!.Action == IntentAction.TypeText ? $"type:{Text(r.Intent)}" : ContractEnum.ToWire(r.Intent!.Action)));

    [Fact]
    public void A_cued_list_with_pauses_becomes_a_numbered_list()
    {
        var results = new Run(FakeApp.Word).SayAll("i need three things / one milk / two eggs / three bread | 0.95");
        Assert.Equal("type:I need three things: | list_start | type:Milk | list_next | type:Eggs | list_next | type:Bread", Shape(results));
        Assert.All(results.Where(r => r.Intent!.Action != IntentAction.TypeText), r => Assert.True(r.Intent!.Args["implicit_list"]!.GetValue<bool>()));
        Assert.Equal("numbered", results[1].Intent!.Args["list_type"]!.GetValue<string>());
    }

    [Fact]
    public void Punctuation_from_the_recogniser_counts_as_the_pauses()
    {
        var results = new Run(FakeApp.Word).SayAll("The agenda is as follows: First, budget review. Second, hiring plan. Third, office move. | 0.95");
        Assert.Equal("type:The agenda is as follows: | list_start | type:Budget review | list_next | type:Hiring plan | list_next | type:Office move", Shape(results));
    }

    [Fact]
    public void A_list_starting_the_utterance_has_no_lead_in()
    {
        var results = new Run(FakeApp.Word).SayAll("one / call the bank / two / email sarah / three / book flights | 0.95");
        Assert.Equal("list_start | type:Call the bank | list_next | type:Email sarah | list_next | type:Book flights", Shape(results));
    }

    [Theory]
    [InlineData("i have one cat and two dogs and three fish")]
    [InlineData("first of all i think we should go and second we should eat")]
    [InlineData("no one came and two people left")]
    [InlineData("we have two options / one is to wait and the other is to leave")]
    public void Counting_in_prose_stays_prose(string said)
    {
        var results = new Run(FakeApp.Word).SayAll(said + " | 0.95");
        Assert.All(results, r => Assert.Equal(IntentAction.TypeText, r.Intent!.Action));
    }

    [Fact]
    public void Long_enumerated_sentences_stay_paragraphs()
    {
        var results = new Run(FakeApp.Word).SayAll(
            "first / i think we should move the launch to next month because the vendor has not shipped the parts and the team is still testing the build / second / the budget needs another review | 0.95");
        Assert.All(results, r => Assert.Equal(IntentAction.TypeText, r.Intent!.Action));
    }

    [Fact]
    public void The_next_number_continues_an_open_list_and_other_words_end_it()
    {
        var run = new Run(FakeApp.Word);
        run.SayAll("shopping list / one milk / two eggs | 0.95");
        var more = run.SayAll("three bread | 0.95");
        Assert.Equal("list_next | type:Bread", Shape(more));
        var after = run.SayAll("thanks for your help | 0.95");
        Assert.Equal("list_end | type:Thanks for your help.", Shape(after));
    }

    [Fact]
    public void And_continues_the_item_instead_of_ending_the_list()
    {
        var run = new Run(FakeApp.Word);
        run.SayAll("shopping list / one milk / two eggs | 0.95");
        var more = run.SayAll("and some cheese | 0.95");
        Assert.Equal(IntentAction.TypeText, Assert.Single(more).Intent!.Action);
    }

    [Fact]
    public void Numbers_said_in_a_list_started_by_command_are_dropped()
    {
        var run = new Run(FakeApp.Word);
        run.SayAll("start numbered list | 0.95");
        Assert.Equal("type:Milk", Shape(run.SayAll("one milk | 0.95")));
        Assert.Equal("list_next | type:Eggs", Shape(run.SayAll("two eggs | 0.95")));
        // A list started by command is not ended by ordinary words.
        Assert.Equal("type:And fresh bread", Shape(run.SayAll("and fresh bread | 0.95")));
    }

    [Fact]
    public void A_first_item_typed_alone_is_turned_into_the_list_by_the_second()
    {
        var run = new Run(FakeApp.Word);
        Assert.Equal("type:One milk.", Shape(run.SayAll("one milk | 0.95")));
        var results = run.SayAll("two eggs | 0.95");
        Assert.Equal("delete | list_start | type:Milk | list_next | type:Eggs", Shape(results));
        Assert.Equal("last_dictation", results[0].Intent!.Args["scope"]!.GetValue<string>());
    }

    [Fact]
    public void Literal_keeps_the_words()
    {
        var results = new Run(FakeApp.Word).SayAll("literal one milk / two eggs / three bread | 0.95");
        Assert.All(results, r => Assert.Equal(IntentAction.TypeText, r.Intent!.Action));
    }
}
