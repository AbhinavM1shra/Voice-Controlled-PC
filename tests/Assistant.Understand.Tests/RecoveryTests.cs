using Assistant.Contracts;
using Assistant.Understand.Assist;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// The recovery commands in Part 2 (Block 6): "type that" types the last words heard, cleaned as
/// Block 7 would; "make that a command" deletes the last dictation (Block 10 removes what it
/// typed) and runs the same words as a command through Blocks 5 and 6; "scratch that" only deletes.
/// </summary>
public class RecoveryTests
{
    // These tests need a command phrase heard too unsure to run ("select all | 0.5": typed, or kind
    // none in command mode). Since 15 Dec 2026 an exact phrase is confident from 0.30
    // (thresholds.exact_command_confident), and below 0.30 two words are dropped as noise, so they
    // use the old bar of 0.60 for exact phrases too.
    private static readonly UnderstandData Unsure = Run.Data with { Config = Run.Data.Config with { Thresholds = Run.Data.Config.Thresholds with { ExactCommandConfident = 0.60 } } };

    private static string? Arg(Intent intent, string name) => intent.Args[name]?.GetValue<string>();

    private static int IntArg(Intent intent, string name) => intent.Args[name]!.GetValue<int>();

    private static Run CommandMode(ILanguageAssist? assist = null)
    {
        var run = new Run(assist: assist, data: Unsure);
        run.Screen.SetFieldFocused(false);
        return run;
    }

    // ---- "type that" --------------------------------------------------------------------------

    [Fact]
    public void Type_that_types_what_command_mode_could_not_use()
    {
        var run = CommandMode();
        var (_, none) = run.Say("um so the meeting is uh moved to thursday | 0.9");
        Assert.Equal(IntentKind.None, none!.Kind);
        run.Screen.SetFieldFocused(true); // the user clicks into the field, or stays in command mode: either way

        var (decision, typed) = Assert.Single(run.SayAll("type that | 0.95"));

        Assert.Equal(IntentKind.Dictation, typed!.Kind);
        Assert.Equal(IntentAction.TypeText, typed.Action);
        Assert.Equal("So the meeting is moved to Thursday.", Arg(typed, "text"));
        Assert.Equal(Mode.Dictation, decision.Mode);
        Assert.Equal(RecoveryCommands.TypeThat, Arg(typed, "recovery"));
        Assert.Equal(none.UtteranceId, IntArg(typed, "from_utterance_id"));
        Assert.Equal(none.UtteranceId + 1, typed.UtteranceId);
        Assert.Equal(typed.UtteranceId, decision.UtteranceId);
        Assert.True(typed.IntentId > none.IntentId);
    }

    [Fact]
    public void Type_that_while_dictating_types_the_words_again()
    {
        var run = new Run(data: Unsure);
        run.Say("select all | 0.5"); // not confident: typed
        var (_, typed) = Assert.Single(run.SayAll("type that | 0.95"));

        Assert.Equal("Select all.", Arg(typed!, "text"));
    }

    [Theory]
    [InlineData("type it")]
    [InlineData("um, type that please")]
    public void Other_ways_to_say_it(string said)
    {
        var run = CommandMode();
        run.Say("thanks for the update | 0.9");

        var (_, typed) = Assert.Single(run.SayAll($"{said} | 0.95"));

        Assert.Equal("Thanks for the update.", Arg(typed!, "text"));
    }

    [Fact]
    public void Type_that_leaves_out_a_leading_command_word()
    {
        var run = CommandMode();
        run.Say("command hello there | 0.95"); // "command" + words that are no command: kind none

        var (_, typed) = Assert.Single(run.SayAll("type that | 0.95"));

        Assert.Equal("Hello there.", Arg(typed!, "text"));
    }

    [Fact]
    public void Type_that_is_not_itself_remembered()
    {
        var run = CommandMode();
        run.Say("thanks for the update | 0.9");
        run.SayAll("type that | 0.95");

        var (_, again) = Assert.Single(run.SayAll("type that | 0.95"));

        Assert.Equal("Thanks for the update.", Arg(again!, "text"));
    }

    [Fact]
    public void Type_that_with_nothing_heard_is_kind_none()
    {
        var (_, intent) = Assert.Single(CommandMode().SayAll("type that | 0.95"));

        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(UnderstandPipeline.ReasonNothingHeard, Arg(intent, "reason"));
        Assert.Equal("type that", Arg(intent, "matched_phrase"));
    }

    [Fact]
    public void Typed_as_dictation_says_while_dictating()
    {
        // "literal type that" is the escape: it types the words "Type that."
        var (_, intent) = new Run(data: Unsure).Say("literal type that | 0.95");

        Assert.Equal("Type that.", Arg(intent!, "text"));
    }

    // ---- "make that a command" ----------------------------------------------------------------

    [Fact]
    public void Make_that_a_command_deletes_the_dictation_then_runs_the_words()
    {
        var run = new Run(data: Unsure);
        var (_, typed) = run.Say("select all | 0.5"); // heard, but not confident: typed "Select all."
        Assert.Equal(IntentKind.Dictation, typed!.Kind);

        var results = run.SayAll("make that a command | 0.95");

        Assert.Equal(2, results.Count);
        var delete = results[0].Intent!;
        Assert.Equal(IntentKind.Command, delete.Kind);
        Assert.Equal(IntentAction.Delete, delete.Action);
        Assert.Equal(UnderstandPipeline.ScopeLastDictation, Arg(delete, "scope"));
        Assert.Equal(typed.IntentId, IntArg(delete, "intent_id"));
        Assert.Equal(RecoveryCommands.MakeThatACommand, Arg(delete, "recovery"));
        Assert.Equal(Mode.Command, results[0].Decision.Mode);

        var command = results[1].Intent!;
        Assert.Equal(IntentKind.Command, command.Kind);
        Assert.Equal(IntentAction.Select, command.Action);
        Assert.Equal("all", Arg(command, "scope"));
        Assert.Equal(0.95, command.Confidence); // the user vouched for the words
        Assert.Equal(typed.UtteranceId, IntArg(command, "from_utterance_id"));
        Assert.Equal("select all", results[1].Decision.NormalizedText);
        Assert.Equal(delete.UtteranceId, command.UtteranceId);
        Assert.True(command.IntentId > delete.IntentId);
    }

    [Theory]
    [InlineData("make:0.95 it:0.14 a:1 command.:0.99 | 0.14")]      // 14 Dec 2026 live run
    [InlineData("make:0.9 that:0.9 a:0.04 command:0.97 | 0.04")]
    public void An_unsure_short_word_does_not_hide_make_that_a_command(string line)
    {
        // 17 Dec 2026 merge: "select all" said word for word at 0.5 is a command under soft speech (exact phrases need 0.30),
        // so, as the other tests here do, exact phrases need 0.60 again to get a dictation to turn into a command.
        var run = new Run(data: Unsure);
        run.Say("select all | 0.5");

        var results = run.SayAll(line);

        Assert.Equal(2, results.Count);
        Assert.Equal(RecoveryCommands.MakeThatACommand, Arg(results[0].Intent!, "recovery"));
        Assert.Equal(IntentAction.Select, results[1].Intent!.Action);
    }

    [Fact]
    public void An_unsure_long_word_still_makes_make_that_a_command_unsure()
    {
        var run = new Run();
        run.Say("select all | 0.5");

        var (_, intent) = Assert.Single(run.SayAll("make:0.95 that:0.95 a:1 command:0.2 | 0.2"));

        Assert.NotEqual(RecoveryCommands.MakeThatACommand, intent!.Args["recovery"]?.GetValue<string>());
    }

    [Fact]
    public void An_escaped_dictation_runs_without_its_escape_word()
    {
        // The voice demo, rows 18-19: "literal select all" types "Select all.", then it is made a command.
        var run = new Run(data: Unsure);
        var (_, typed) = run.Say("literal select all | 0.95");
        Assert.Equal("Select all.", Arg(typed!, "text"));

        var results = run.SayAll("make that a command | 0.95");

        Assert.Equal(typed!.IntentId, IntArg(results[0].Intent!, "intent_id"));
        Assert.Equal(IntentAction.Select, results[1].Intent!.Action);
        Assert.Equal("all", Arg(results[1].Intent!, "scope"));
    }

    [Fact]
    public void A_control_command_is_matched_on_this_screen()
    {
        var run = new Run(data: Unsure);
        run.Say("click send | 0.5");

        var results = run.SayAll("make it a command | 0.95");

        var command = results[1].Intent!;
        Assert.Equal(IntentAction.Invoke, command.Action);
        Assert.Equal("Send", command.Target!.Name);
    }

    [Fact]
    public void Words_that_are_no_command_end_kind_none()
    {
        var run = new Run(data: Unsure);
        run.Say("thanks for the update | 0.95");

        var results = run.SayAll("that was a command | 0.95");

        Assert.Equal(IntentAction.Delete, results[0].Intent!.Action);
        Assert.Equal(IntentKind.None, results[1].Intent!.Kind);
        Assert.Equal("no_match", Arg(results[1].Intent!, "reason"));
    }

    [Fact]
    public void With_no_dictation_it_is_kind_none()
    {
        var (_, intent) = Assert.Single(CommandMode().SayAll("make that a command | 0.95"));

        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(UnderstandPipeline.ReasonNoDictation, Arg(intent, "reason"));
    }

    [Fact]
    public void A_command_since_the_dictation_ends_it()
    {
        var run = new Run(data: Unsure);
        run.Say("hello there | 0.95");
        run.Say("new line | 0.95");

        var (_, intent) = Assert.Single(run.SayAll("make that a command | 0.95"));

        Assert.Equal(UnderstandPipeline.ReasonNoDictation, Arg(intent!, "reason"));
    }

    [Fact]
    public void A_setting_since_the_dictation_does_not()
    {
        var run = new Run(data: Unsure);
        run.Say("select all | 0.5");
        run.Say("command mode | 0.95");

        var results = run.SayAll("make that a command | 0.95");

        Assert.Equal([IntentAction.Delete, IntentAction.Select], results.Select(r => r.Intent!.Action));
    }

    [Fact]
    public void It_is_used_up()
    {
        var run = new Run(data: Unsure);
        run.Say("hello there | 0.95");
        run.SayAll("make that a command | 0.95");

        var (_, intent) = Assert.Single(run.SayAll("make that a command | 0.95"));

        Assert.Equal(UnderstandPipeline.ReasonNoDictation, Arg(intent!, "reason"));
    }

    [Fact]
    public void Type_that_then_make_that_a_command_round_trips()
    {
        var run = CommandMode();
        run.Say("select all | 0.5"); // command mode, not confident: kind none
        var (_, typed) = Assert.Single(run.SayAll("type that | 0.95"));

        var results = run.SayAll("make that a command | 0.95");

        Assert.Equal(typed!.IntentId, IntArg(results[0].Intent!, "intent_id"));
        Assert.Equal(IntentAction.Select, results[1].Intent!.Action);
    }

    [Fact]
    public async Task The_words_may_still_go_to_6b()
    {
        var run = new Run(assist: FakeAssist.Picking("click Send"), data: Unsure);
        run.Say("please send it | 0.95"); // dictating: typed

        var (_, intent) = await run.SayAsync("make that a command | 0.95");

        Assert.Equal(IntentAction.Invoke, intent!.Action);
        Assert.Equal("slm", Arg(intent, "source"));
    }

    [Fact]
    public void Nothing_is_remembered_while_asleep()
    {
        var run = CommandMode();
        run.Say("thanks for the update | 0.9");
        run.Say("stop listening | 0.95");
        run.Say("some words while asleep | 0.95");
        run.Say("wake up | 0.95");

        var (_, typed) = Assert.Single(run.SayAll("type that | 0.95"));

        Assert.Equal("Thanks for the update.", Arg(typed!, "text"));
    }

    // ---- "scratch that" -----------------------------------------------------------------------

    [Fact]
    public void Scratch_that_deletes_the_last_dictation_and_nothing_more()
    {
        var run = new Run(data: Unsure);
        var (_, typed) = run.Say("hello there | 0.95");

        var (decision, delete) = Assert.Single(run.SayAll("scratch that | 0.95"));

        Assert.Equal(Mode.Command, decision.Mode);
        Assert.Equal(IntentKind.Command, delete!.Kind);
        Assert.Equal(IntentAction.Delete, delete.Action);
        Assert.Equal(UnderstandPipeline.ScopeLastDictation, Arg(delete, "scope"));
        Assert.Equal(typed!.IntentId, IntArg(delete, "intent_id"));
        Assert.Equal(RecoveryCommands.ScratchThat, Arg(delete, "recovery"));
        Assert.Equal(typed.UtteranceId, IntArg(delete, "from_utterance_id"));
    }

    [Fact]
    public void Scratch_that_in_command_mode_after_type_that()
    {
        var run = CommandMode();
        run.Say("thanks for the update | 0.9");
        var (_, typed) = Assert.Single(run.SayAll("type that | 0.95"));

        var (_, delete) = Assert.Single(run.SayAll("scratch that | 0.95"));

        Assert.Equal(typed!.IntentId, IntArg(delete!, "intent_id"));
    }

    [Fact]
    public void Scratch_that_with_no_dictation_is_kind_none()
    {
        var run = new Run(data: Unsure);
        run.Say("hello there | 0.95");
        run.Say("new line | 0.95");

        var (_, intent) = Assert.Single(run.SayAll("scratch that | 0.95"));

        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(UnderstandPipeline.ReasonNoDictation, Arg(intent, "reason"));
    }

    [Fact]
    public void Scratch_that_uses_the_dictation_up()
    {
        var run = new Run(data: Unsure);
        run.Say("select all | 0.5");
        run.SayAll("scratch that | 0.95");

        var (_, intent) = Assert.Single(run.SayAll("make that a command | 0.95"));

        Assert.Equal(UnderstandPipeline.ReasonNoDictation, Arg(intent!, "reason"));
    }

    [Theory]
    [InlineData("delete that")]
    [InlineData("delete it")]
    public void Delete_that_stays_a_plain_delete(string said)
    {
        var run = new Run(data: Unsure);
        run.Say("hello there | 0.95");

        var (_, intent) = Assert.Single(run.SayAll($"{said} | 0.95"));

        Assert.Equal(IntentAction.Delete, intent!.Action);
        Assert.Null(intent.Args["scope"]);
        Assert.Null(intent.Args["recovery"]);
        Assert.Null(run.Pipeline.State.LastDictation); // a command since the dictation
    }

    // ---- Config -------------------------------------------------------------------------------

    [Fact]
    public void All_three_are_off_the_6b_menu()
    {
        Assert.Contains("type_that", Run.Data.Config.Slm.MenuExclude);
        Assert.Contains("make_that_a_command", Run.Data.Config.Slm.MenuExclude);
        Assert.Contains("scratch_that", Run.Data.Config.Slm.MenuExclude);
        var catalog = new ActionCatalog(Run.Data.Commands);
        Assert.DoesNotContain(catalog.Commands, c => c.Recovery is not null);
    }

    [Fact]
    public void An_unknown_recovery_is_rejected()
    {
        const string yaml = """
            - id: odd
              patterns: ["odd thing"]
              action: type_text
              args: { recovery: something_else }
              valid_states: [any]
            """;

        var e = Assert.Throws<InvalidDataException>(() => CommandCatalog.Parse(yaml));
        Assert.Contains("args.recovery", e.Message);
    }
}
