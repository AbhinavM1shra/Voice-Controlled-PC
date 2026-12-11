using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Dictation;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// Review issue 4 (2026-12-09), Part 2's side: the list it started is kept across utterances
/// (the live screen model always reports list_state none), the list args Block 10 cannot work out
/// itself (item_empty, erase_chars, level, indent, already), the format commands' args, and
/// spoken punctuation.
/// </summary>
public class FormattingTests
{
    // ---- Lists kept across utterances ---------------------------------------------------------

    [Fact]
    public void Next_item_after_start_list_is_a_command_although_the_screen_still_says_none()
    {
        var run = new Run(FakeApp.Word);
        var (_, start) = run.Say("start bullet list | 0.95");
        Assert.Equal(IntentAction.ListStart, start!.Action);

        Assert.Equal(ListState.None, run.Screen.Current.ListState); // as the live screen model reports it
        var (_, next) = run.Say("next item | 0.95");

        Assert.Equal(IntentKind.Command, next!.Kind);
        Assert.Equal(IntentAction.ListNext, next.Action);
        Assert.Equal("", next.Args["marker"]!.GetValue<string>()); // Word continues the list on Enter
    }

    [Fact]
    public void Indent_and_exit_list_are_commands_inside_the_tracked_list_and_text_after_it()
    {
        var run = new Run(FakeApp.Word);
        run.Say("start bullet list | 0.95");
        Assert.Equal(IntentAction.Indent, run.Say("indent | 0.95").Intent!.Action);
        Assert.Equal(IntentAction.ListEnd, run.Say("exit list | 0.95").Intent!.Action);

        var (_, after) = run.Say("next item | 0.95"); // no list any more: typed
        Assert.Equal(IntentKind.Dictation, after!.Kind);
    }

    [Fact]
    public void Exit_list_right_after_next_item_says_the_item_is_empty()
    {
        var run = new Run(FakeApp.Word);
        run.Say("start bullet list | 0.95");
        run.Say("milk | 0.9");
        run.Say("next item | 0.95");

        var (_, end) = run.Say("exit list | 0.95");

        Assert.Equal(IntentAction.ListEnd, end!.Action);
        Assert.True(end.Args["item_empty"]!.GetValue<bool>());
        Assert.Equal(0, end.Args["erase_chars"]!.GetValue<int>()); // rich text typed no marker for this item
    }

    [Fact]
    public void Exit_list_after_dictating_into_the_item_says_it_is_not_empty()
    {
        var run = new Run(FakeApp.Word);
        run.Say("start bullet list | 0.95");
        run.Say("milk | 0.9");

        var (_, end) = run.Say("exit list | 0.95");

        Assert.False(end!.Args["item_empty"]!.GetValue<bool>());
        Assert.Equal(0, end.Args["erase_chars"]!.GetValue<int>());
    }

    [Fact]
    public void The_list_is_forgotten_when_focus_moves_to_another_app()
    {
        var run = new Run(FakeApp.Word);
        run.Say("start bullet list | 0.95");

        var speech = new FakeSpeechSource(new ScriptedClock(10_000), firstUtteranceId: 50);
        var (_, next) = run.Process(speech.Parse("next item | 0.95"), FakeScreenModel.Outlook(2, 9_500));

        Assert.NotEqual(IntentAction.ListNext, next!.Action);
    }

    // ---- Plain text: markers, indents, what exit list erases ------------------------------------

    private sealed class Plain
    {
        private readonly FakeSpeechSource _speech = new(new ScriptedClock(10_000), firstUtteranceId: 1);
        private readonly Run _run = new(FakeApp.Word);
        private readonly ScreenSnapshot _screen;

        public Plain() => _screen = _run.Screen.Current with
        {
            FocusedField = new FocusedField("Text editor", "Document", FieldKind.PlainText, false),
        };

        public Intent Say(string line) => _run.Process(_speech.Parse(line), _screen).Intent!;
    }

    [Fact]
    public void Plain_text_exit_list_on_an_empty_item_erases_its_marker()
    {
        var plain = new Plain();
        Assert.Equal("* ", plain.Say("start bullet list | 0.95").Args["marker"]!.GetValue<string>());
        plain.Say("eggs | 0.9");
        Assert.Equal("* ", plain.Say("next item | 0.95").Args["marker"]!.GetValue<string>());

        var end = plain.Say("exit list | 0.95");

        Assert.True(end.Args["item_empty"]!.GetValue<bool>());
        Assert.Equal(2, end.Args["erase_chars"]!.GetValue<int>());
    }

    [Fact]
    public void Plain_text_indent_and_outdent_carry_level_and_spaces()
    {
        var plain = new Plain();
        plain.Say("start bullet list | 0.95");
        plain.Say("fruit | 0.9");
        plain.Say("next item | 0.95");

        var indent = plain.Say("indent | 0.95");
        Assert.Equal(1, indent.Args["level"]!.GetValue<int>());
        Assert.Equal("  ", indent.Args["indent"]!.GetValue<string>()); // two spaces under "* "

        var end = plain.Say("exit list | 0.95"); // the item is still empty: erase "  * "
        Assert.Equal(4, end.Args["erase_chars"]!.GetValue<int>());
    }

    [Fact]
    public void Outdent_at_the_top_level_is_already_done()
    {
        var plain = new Plain();
        plain.Say("start bullet list | 0.95");
        plain.Say("indent | 0.95");

        var first = plain.Say("outdent | 0.95");
        Assert.Equal(0, first.Args["level"]!.GetValue<int>());
        Assert.Null(first.Args["already"]);

        var second = plain.Say("outdent | 0.95");
        Assert.True(second.Args["already"]!.GetValue<bool>());
        Assert.Equal(0, second.Args["level"]!.GetValue<int>());
    }

    [Fact]
    public void Numbered_lists_indent_by_three_spaces_and_number_the_marker()
    {
        var plain = new Plain();
        Assert.Equal("1. ", plain.Say("start numbered list | 0.95").Args["marker"]!.GetValue<string>());
        plain.Say("first | 0.9");

        var once = plain.Say("indent | 0.95");
        Assert.Equal("   ", once.Args["indent"]!.GetValue<string>()); // three spaces under "1. "
        Assert.Equal(1, once.Args["level"]!.GetValue<int>());
        Assert.Equal(2, plain.Say("indent | 0.95").Args["level"]!.GetValue<int>());
    }

    // ---- Format commands -----------------------------------------------------------------------

    [Theory]
    [InlineData("bold that", "bold", "that")]
    [InlineData("make that bold", "bold", "that")]
    [InlineData("italicize that", "italic", "that")]
    [InlineData("make that italic", "italic", "that")]
    [InlineData("underline that", "underline", "that")]
    [InlineData("bold on", "bold", "on")]
    [InlineData("start bold", "bold", "on")]
    [InlineData("stop bold", "bold", "off")]
    [InlineData("italics on", "italic", "on")]
    [InlineData("italics off", "italic", "off")]
    [InlineData("underline off", "underline", "off")]
    [InlineData("heading one", "heading_1", "paragraph")]
    [InlineData("make that a heading", "heading_1", "paragraph")]
    [InlineData("heading two", "heading_2", "paragraph")]
    [InlineData("heading 3", "heading_3", "paragraph")]
    [InlineData("normal text", "normal", "paragraph")]
    public void Format_commands_carry_style_and_scope(string said, string style, string scope)
    {
        var (_, intent) = new Run(FakeApp.Word).Say($"{said} | 0.95");

        Assert.Equal(IntentKind.Command, intent!.Kind);
        Assert.Equal(IntentAction.Format, intent.Action);
        Assert.Equal(style, intent.Args["style"]!.GetValue<string>());
        Assert.Equal(scope, intent.Args["scope"]!.GetValue<string>()); // "on" / "off" stay strings, not YAML booleans
    }

    [Fact]
    public void Format_is_on_the_wire_as_format()
    {
        Assert.Equal("format", ContractEnum.ToWire(IntentAction.Format));
    }

    // ---- Spoken punctuation ----------------------------------------------------------------------

    [Theory]
    [InlineData("Dear John comma how are you question mark", "Dear John, how are you?")]
    [InlineData("Hello full stop how are you.", "Hello. How are you.")]
    [InlineData("The end period.", "The end.")]
    [InlineData("It was a period of time.", "It was a period of time.")]
    [InlineData("Hello, comma world.", "Hello, world.")]
    [InlineData("Wait exclamation mark really.", "Wait! Really.")]
    [InlineData("Items colon milk semicolon eggs.", "Items: milk; eggs.")]
    [InlineData("He said open quote hello close quote.", "He said \"hello\"")]
    [InlineData("See open bracket page two close bracket.", "See (page two)")]
    [InlineData("A well hyphen known fact.", "A well-known fact.")]
    [InlineData("No marks here.", "No marks here.")]
    public void Spoken_punctuation_becomes_symbols(string text, string expected)
    {
        Assert.Equal(expected, SpokenPunctuation.Apply(text));
    }

    [Fact]
    public void Dictated_punctuation_reaches_the_intent()
    {
        var (_, intent) = new Run().Say("dear john comma | 0.9");

        Assert.Equal(IntentKind.Dictation, intent!.Kind);
        Assert.Equal("Dear john,", intent.Args["text"]!.GetValue<string>()); // the spoken mark replaces the full stop
    }

    [Fact]
    public void An_escaped_utterance_types_the_word()
    {
        var (_, intent) = new Run().Say("literal comma | 0.95");

        Assert.Equal(IntentKind.Dictation, intent!.Kind);
        Assert.Contains("omma", intent.Args["text"]!.GetValue<string>());
        Assert.DoesNotContain(",", intent.Args["text"]!.GetValue<string>());
    }
}
