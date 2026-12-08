using Assistant.Contracts;
using Assistant.Harness;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// Escapes and the command/dictation listening modes, following the partner architecture
/// (Layer 4): "type"/"literal" force text, "command" forces a command, focus outside a text
/// field (or "command mode") makes every utterance a command, and spelling ends with "done".
/// </summary>
public class ListeningModeTests
{
    private static string Reason(Intent intent) => intent.Args["reason"]!.GetValue<string>();

    [Fact]
    public void Type_is_an_escape_like_literal()
    {
        var (decision, intent) = new Run().Say("type click send | 0.95");

        Assert.Equal(Mode.Dictation, decision.Mode);
        var args = IntentArgs.Read<DictationArgs>(intent!.Args);
        Assert.Equal("Click send.", args.Text);
        var removed = Assert.Single(args.Removed);
        Assert.Equal(RemovalKind.EscapeWord, removed.Kind);
        Assert.Equal("type", removed.Text);
    }

    [Fact]
    public void Type_alone_is_ignored()
    {
        var (decision, intent) = new Run().Say("type | 0.95");
        Assert.Equal(Mode.Ignore, decision.Mode);
        Assert.Null(intent);
    }

    [Fact]
    public void Command_prefix_forces_a_command_while_dictating()
    {
        // The prefix is dropped before the checks, so the phrase is still said alone.
        var (decision, intent) = new Run().Say("command click send | 0.95");

        Assert.Equal(Mode.Command, decision.Mode);
        Assert.Equal("command click send", decision.NormalizedText);
        Assert.Equal(IntentAction.Invoke, intent!.Action);
        Assert.Equal("c1", intent.Target!.ControlId);
    }

    [Fact]
    public void Command_prefix_with_no_match_is_kind_none_never_typed()
    {
        var (decision, intent) = new Run().Say("command thanks for the update | 0.95");

        Assert.Equal(Mode.Command, decision.Mode);
        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(IntentAction.None, intent.Action);
        Assert.Equal("thanks for the update", intent.Args["heard"]!.GetValue<string>());
        Assert.Equal("no_match", Reason(intent));
    }

    [Fact]
    public void Command_mode_phrase_is_not_mistaken_for_the_prefix()
    {
        var (_, intent) = new Run().Say("command mode | 0.95");
        Assert.Equal(IntentAction.SetMode, intent!.Action);
        Assert.Equal("command", intent.Args["mode"]!.GetValue<string>());
    }

    [Fact]
    public void No_focused_field_means_command_mode()
    {
        var run = new Run();
        run.Screen.SetFieldFocused(false);

        var (decision, intent) = run.Say("thanks for the update | 0.95");
        Assert.Equal(Mode.Command, decision.Mode);
        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal("no_match", Reason(intent));

        Assert.Equal(IntentAction.Invoke, run.Say("click send | 0.95").Intent!.Action);
    }

    [Theory]
    [InlineData("click send | 0.50", "not_confident", "click <control>")]
    [InlineData("click send when you are ready | 0.95", "not_said_alone", "click <control>")]
    [InlineData("next item | 0.95", "not_valid_in_state", "next item")]
    public void Command_mode_failures_say_why(string line, string reason, string phrase)
    {
        var run = new Run();
        run.Screen.SetFieldFocused(false);

        var (decision, intent) = run.Say(line);
        Assert.Equal(Mode.Command, decision.Mode);
        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(reason, Reason(intent));
        Assert.Equal(phrase, intent.Args["matched_phrase"]!.GetValue<string>());
    }

    [Fact]
    public void Literal_still_types_in_command_mode()
    {
        var run = new Run();
        run.Screen.SetFieldFocused(false);

        var (decision, intent) = run.Say("literal thanks for the update | 0.95");
        Assert.Equal(Mode.Dictation, decision.Mode);
        Assert.Equal("Thanks for the update.", IntentArgs.Read<DictationArgs>(intent!.Args).Text);
    }

    [Fact]
    public void Spoken_command_mode_lasts_until_focus_moves()
    {
        var run = new Run();
        run.Say("command mode | 0.95");
        Assert.Equal(Mode.Command, run.Pipeline.State.ChosenMode);
        Assert.Equal(IntentKind.None, run.Say("thanks for the update | 0.95").Intent!.Kind);

        run.Screen.Focus(FakeApp.Word); // a different app and field: focus decides again
        var (decision, intent) = run.Say("thanks for the update | 0.95");
        Assert.Equal(Mode.Dictation, decision.Mode);
        Assert.Equal(IntentAction.TypeText, intent!.Action);
        Assert.Null(run.Pipeline.State.ChosenMode);
    }

    [Fact]
    public void Spoken_dictation_mode_types_even_without_a_field()
    {
        var run = new Run();
        run.Screen.SetFieldFocused(false);
        run.Say("dictation mode | 0.95");

        var (decision, intent) = run.Say("thanks for the update | 0.95");
        Assert.Equal(Mode.Dictation, decision.Mode);
        Assert.Equal(IntentAction.TypeText, intent!.Action);
    }

    [Fact]
    public void Spell_that_and_done()
    {
        var run = new Run();
        Assert.Equal("spelling", run.Say("spell that | 0.95").Intent!.Args["mode"]!.GetValue<string>());
        Assert.Equal("kris", IntentArgs.Read<DictationArgs>(run.Say("k r i s | 0.9").Intent!.Args).Text);

        var (decision, intent) = run.Say("done | 0.95");
        Assert.Equal(Mode.Command, decision.Mode);
        Assert.Equal("listening", intent!.Args["mode"]!.GetValue<string>());
        Assert.Equal(Config.RouterMode.Normal, run.Pipeline.State.Mode);
    }

    [Fact]
    public void Done_outside_spelling_is_just_a_word()
    {
        var (decision, _) = new Run().Say("done | 0.95");
        Assert.Equal(Mode.Dictation, decision.Mode);
    }

    [Fact]
    public void Leaving_spelling_keeps_the_spoken_command_mode()
    {
        var run = new Run();
        run.Say("command mode | 0.95");
        run.Say("spell that | 0.95");
        run.Say("done | 0.95");

        Assert.Equal(Mode.Command, run.Pipeline.State.ChosenMode);
        Assert.Equal(IntentKind.None, run.Say("thanks for the update | 0.95").Intent!.Kind);
    }
}
