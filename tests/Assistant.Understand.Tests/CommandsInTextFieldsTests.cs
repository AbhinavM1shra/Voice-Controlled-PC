using Assistant.Contracts;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// routing.commands_in_text_fields (Phase 2, 10 Dec 2026; off by default). Desktop bench: with
/// Notepad's editor in front, "close notepad", "go to calculator" and "restore the window" were
/// typed. With the switch on they are commands, as with no text field in front; ordinary
/// sentences are still typed.
/// </summary>
public class CommandsInTextFieldsTests
{
    private static readonly UnderstandData Off = Run.Data with
    {
        Config = Run.Data.Config with { Routing = Run.Data.Config.Routing with { CommandsInTextFields = false } },
    };

    private static readonly UnderstandData On = Run.Data with
    {
        Config = Run.Data.Config with { Routing = Run.Data.Config.Routing with { CommandsInTextFields = true } },
    };

    private static ModeDecision Say(string words, bool on)
    {
        var run = new Run(data: on ? On : Off);
        run.Screen.SetFieldFocused(true);
        return run.Say($"{words} | 0.95").Decision;
    }

    [Fact]
    public void The_shipped_file_has_it_on()
    {
        // On by default since 10 Dec, 13:17 (the person: "turn these on by default").
        Assert.True(Run.Data.Config.Routing.CommandsInTextFields);
        Assert.True(Run.Data.Config.Slm.NativeTools);
        Assert.True(Run.Data.Config.Slm.ContextV2); // on by default since 10 Dec, 18:27
    }

    [Theory]
    [InlineData("close notepad")]
    [InlineData("minimize notepad")]
    [InlineData("go to calculator")]
    [InlineData("open calculator and maximize it")]
    public void Off_these_are_typed_as_before(string words) => Assert.Equal(Mode.Dictation, Say(words, on: false).Mode);

    [Theory]
    [InlineData("close notepad")]
    [InlineData("minimize notepad")]
    [InlineData("maximize notepad")]
    [InlineData("restore the window")]
    [InlineData("go to calculator")]
    [InlineData("open calculator and maximize it")]
    [InlineData("please switch to word")]
    [InlineData("umm close the window")]
    public void On_a_verb_and_an_app_or_the_window_is_a_command(string words) => Assert.Equal(Mode.Command, Say(words, on: true).Mode);

    [Theory]
    [InlineData("hello world this is a test")]
    [InlineData("open the door to the garden")]
    [InlineData("we should go to the park tomorrow")]
    [InlineData("close to the river")]
    [InlineData("go")]
    [InlineData("close notepad because i have finished writing my whole long letter")]
    [InlineData("type close notepad")]
    public void On_sentences_are_still_typed(string words) => Assert.Equal(Mode.Dictation, Say(words, on: true).Mode);

    [Fact]
    public void A_command_in_a_text_field_that_the_grammar_does_not_know_is_kind_none_for_block_6b()
    {
        var run = new Run(data: On);
        run.Screen.SetFieldFocused(true);
        var (decision, intent) = run.Say("close notepad | 0.95");
        Assert.Equal(Mode.Command, decision.Mode);
        Assert.Equal(IntentKind.None, intent!.Kind);
    }

    [Fact]
    public void Switches_turn_on_for_one_run_and_unknown_names_are_refused()
    {
        var config = ConfigLoader.WithSwitches(Run.Data.Config, "routing.commands_in_text_fields, slm.native_tools");
        Assert.True(config.Routing.CommandsInTextFields);
        Assert.True(config.Slm.NativeTools);
        Assert.Same(Run.Data.Config, ConfigLoader.WithSwitches(Run.Data.Config, null));
        Assert.Throws<InvalidDataException>(() => ConfigLoader.WithSwitches(Run.Data.Config, "everything"));
    }
}
