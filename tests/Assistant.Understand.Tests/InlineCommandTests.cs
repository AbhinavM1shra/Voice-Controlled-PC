using Assistant.Contracts;
using Assistant.Harness;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// Formatting commands inside a dictation with no pause (13 Dec 2026): commands.yaml <c>inline</c>
/// patterns run wherever they are said; "type" or "literal" right before one types the words.
/// Lines without " / " have no word timings, so no pause rule can be involved.
/// </summary>
public class InlineCommandTests
{
    private static string Text(Intent? intent) => IntentArgs.Read<DictationArgs>(intent!.Args).Text;

    private static IReadOnlyList<IntentAction> Actions(IReadOnlyList<(ModeDecision Decision, Intent? Intent)> results) =>
        results.Select(r => r.Intent!.Action).ToList();

    [Fact]
    public void New_line_in_one_breath()
    {
        var results = new Run(FakeApp.Word).SayAll("dear john new line thanks for the update | 0.95");

        Assert.Equal([IntentAction.TypeText, IntentAction.NewLine, IntentAction.TypeText], Actions(results));
        Assert.Equal("Dear john", Text(results[0].Intent)); // the fake recogniser does not case names
        Assert.Equal("Thanks for the update.", Text(results[2].Intent));
    }

    [Fact]
    public void The_recognisers_punctuation_and_case_do_not_hide_a_command()
    {
        var results = new Run(FakeApp.Word).SayAll("Dear John, New line. thanks for the update. | 0.95");

        Assert.Equal([IntentAction.TypeText, IntentAction.NewLine, IntentAction.TypeText], Actions(results));
        Assert.Equal("Dear John,", Text(results[0].Intent));
        Assert.Equal("Thanks for the update.", Text(results[2].Intent));
    }

    [Fact]
    public void A_whole_list_in_one_breath()
    {
        var results = new Run(FakeApp.Word).SayAll("groceries start numbered list milk next item eggs end list | 0.95");

        Assert.Equal(
            [IntentAction.TypeText, IntentAction.ListStart, IntentAction.TypeText, IntentAction.ListNext, IntentAction.TypeText, IntentAction.ListEnd],
            Actions(results));
        Assert.Equal("Groceries", Text(results[0].Intent));
        Assert.Equal("Milk", Text(results[2].Intent));
        Assert.Equal("Eggs", Text(results[4].Intent));
    }

    [Fact]
    public void A_list_item_loses_the_recognisers_full_stop()
    {
        var results = new Run(FakeApp.Word, ListState.Bullet).SayAll("Buy milk. Next item. Buy eggs. | 0.95");

        Assert.Equal([IntentAction.TypeText, IntentAction.ListNext, IntentAction.TypeText], Actions(results));
        Assert.Equal("Buy milk", Text(results[0].Intent));
        Assert.Equal("Buy eggs", Text(results[2].Intent));
    }

    [Fact]
    public void A_command_not_valid_in_the_list_state_is_typed()
    {
        // "next item" outside a list is just words.
        var results = new Run(FakeApp.Word).SayAll("the next item on the agenda is lunch | 0.95");

        var only = Assert.Single(results);
        Assert.Equal("The next item on the agenda is lunch.", Text(only.Intent));
    }

    [Fact]
    public void New_paragraph_mid_sentence()
    {
        var results = new Run(FakeApp.Word).SayAll("that is all for today new paragraph see you tomorrow | 0.95");

        Assert.Equal([IntentAction.TypeText, IntentAction.NewParagraph, IntentAction.TypeText], Actions(results));
        Assert.Equal("See you tomorrow.", Text(results[2].Intent));
    }

    [Theory]
    [InlineData("press type new line to continue | 0.95", "Press new line to continue.")]
    [InlineData("press literal new line to continue | 0.95", "Press new line to continue.")]
    [InlineData("the word type comma is a mark | 0.95", "The word comma is a mark.")]
    public void Type_or_literal_before_a_command_or_mark_types_the_words(string line, string typed)
    {
        var only = Assert.Single(new Run(FakeApp.Word).SayAll(line));
        Assert.Equal(IntentAction.TypeText, only.Intent!.Action);
        Assert.Equal(typed, Text(only.Intent));
        Assert.Contains(IntentArgs.Read<DictationArgs>(only.Intent.Args).Removed, r => r.Kind == RemovalKind.EscapeWord);
    }

    [Fact]
    public void Type_alone_is_an_ordinary_word()
    {
        var only = Assert.Single(new Run(FakeApp.Word).SayAll("i type faster than you comma i think | 0.95"));
        Assert.Equal("I type faster than you, I think.", Text(only.Intent));
    }

    [Fact]
    public void A_leading_type_still_escapes_the_whole_utterance()
    {
        var only = Assert.Single(new Run(FakeApp.Word).SayAll("type new line | 0.95"));
        Assert.Equal(IntentAction.TypeText, only.Intent!.Action);
    }

    [Fact]
    public void Bold_on_continues_the_sentence()
    {
        var results = new Run(FakeApp.Word).SayAll("this is bold on very important bold off for everyone | 0.95");

        Assert.Equal(
            [IntentAction.TypeText, IntentAction.Format, IntentAction.TypeText, IntentAction.Format, IntentAction.TypeText],
            Actions(results));
        Assert.Equal("This is", Text(results[0].Intent));
        Assert.Equal("very important", Text(results[2].Intent));
        Assert.Equal("for everyone.", Text(results[4].Intent));
    }

    [Fact]
    public void A_heading_at_the_start_then_a_paragraph()
    {
        var results = new Run(FakeApp.Word).SayAll("heading one introduction new paragraph this report covers sales | 0.95");

        Assert.Equal([IntentAction.Format, IntentAction.TypeText, IntentAction.NewParagraph, IntentAction.TypeText], Actions(results));
        Assert.Equal("Introduction", Text(results[1].Intent));
        Assert.Equal("This report covers sales.", Text(results[3].Intent));
    }

    [Fact]
    public void A_heading_command_in_the_middle_is_typed()
    {
        var only = Assert.Single(new Run(FakeApp.Word).SayAll("chapter two heading one is short | 0.95"));
        Assert.Equal(IntentAction.TypeText, only.Intent!.Action);
    }

    [Fact]
    public void Bold_that_at_the_end()
    {
        var results = new Run(FakeApp.Word).SayAll("the deadline is friday bold that | 0.95");

        Assert.Equal([IntentAction.TypeText, IntentAction.Format], Actions(results));
        Assert.Equal("The deadline is Friday", Text(results[0].Intent));
    }

    [Fact]
    public void Bold_that_in_the_middle_is_typed()
    {
        var only = Assert.Single(new Run(FakeApp.Word).SayAll("please bold that word for me | 0.95"));
        Assert.Equal(IntentAction.TypeText, only.Intent!.Action);
    }

    [Fact]
    public void Removed_word_indices_point_into_the_whole_utterance()
    {
        var results = new Run(FakeApp.Word).SayAll("hello there new line um see you | 0.95");

        var removed = Assert.Single(IntentArgs.Read<DictationArgs>(results[2].Intent!.Args).Removed);
        Assert.Equal("um", removed.Text);
        Assert.Equal([4, 4], removed.WordIndex);
    }

    [Fact]
    public void With_timings_inline_and_the_pause_rule_work_together()
    {
        // "new line" without a pause; "next item" between pauses was always a command.
        var results = new Run(FakeApp.Word, ListState.Bullet).SayAll("milk new line still milk / next item / eggs | 0.95");

        Assert.Equal(
            [IntentAction.TypeText, IntentAction.NewLine, IntentAction.TypeText, IntentAction.ListNext, IntentAction.TypeText],
            Actions(results));
    }

    // 15 Dec 2026: "Start a numbered list." was typed, not run. The recogniser's full stop was
    // never the problem (punctuation is stripped before matching); the "a" was not in any pattern.
    [Theory]
    [InlineData("Start a numbered list. | 0.95")]
    [InlineData("Start a list. | 0.95")]
    [InlineData("Start a bulleted list. | 0.95")]
    [InlineData("start a bullet list | 0.95")]
    [InlineData("Start numbered list. | 0.95")]
    public void Start_a_list_said_alone_starts_a_list(string line)
    {
        var only = Assert.Single(new Run(FakeApp.Word).SayAll(line));

        Assert.Equal(Mode.Command, only.Decision.Mode);
        Assert.Equal(IntentAction.ListStart, only.Intent!.Action);
    }

    [Fact]
    public void Start_a_numbered_list_mid_sentence()
    {
        var results = new Run(FakeApp.Word).SayAll("groceries start a numbered list milk | 0.95");

        Assert.Equal([IntentAction.TypeText, IntentAction.ListStart, IntentAction.TypeText], Actions(results));
    }

    // Only "start ..." forms are inline; "a numbered list" / "bulleted list" in prose stay words.
    [Theory]
    [InlineData("lets start a list of ideas | 0.95")]
    [InlineData("I made a numbered list yesterday. | 0.95")]
    [InlineData("a bulleted list is easier to read | 0.95")]
    [InlineData("send me the numbered list please | 0.95")]
    public void List_words_inside_a_sentence_are_typed(string line)
    {
        var only = Assert.Single(new Run(FakeApp.Word).SayAll(line));

        Assert.Equal(IntentAction.TypeText, only.Intent!.Action);
    }

    [Fact]
    public void End_the_list_ends_it()
    {
        var results = new Run(FakeApp.Word, ListState.Numbered).SayAll("eggs end the list | 0.95");

        Assert.Equal([IntentAction.TypeText, IntentAction.ListEnd], Actions(results));
    }
}
