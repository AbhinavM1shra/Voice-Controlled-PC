using Assistant.Contracts;
using Assistant.Understand.Assist;
using Assistant.Understand.Commands;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// Four things ported from the partner's Block 5 into Part 2 (Blocks 5 and 6): chained commands,
/// one-word short forms that are commands only in command mode, "default mode", and installed
/// apps for the &lt;app&gt; slot.
/// </summary>
public class Block5PortTests
{
    private static string Reason(Intent intent) => intent.Args["reason"]!.GetValue<string>();

    private static Run CommandMode(Understand.Assist.ILanguageAssist? assist = null, UnderstandData? data = null)
    {
        var run = new Run(assist: assist, data: data);
        run.Screen.SetFieldFocused(false);
        return run;
    }

    // ---- 1. Chaining ------------------------------------------------------------------------

    [Fact]
    public void Two_commands_joined_by_and_run_in_order()
    {
        var results = CommandMode().SayAll("open notepad and switch to word | 0.95");

        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.Equal(Mode.Command, r.Decision.Mode));
        Assert.Equal(["open notepad", "switch to word"], results.Select(r => r.Decision.NormalizedText));
        Assert.Equal([IntentAction.OpenApp, IntentAction.SwitchApp], results.Select(r => r.Intent!.Action));
        Assert.Equal("notepad", results[0].Intent!.Args["app"]!.GetValue<string>());
        Assert.Equal("word", results[1].Intent!.Args["app"]!.GetValue<string>());
        Assert.Single(results.Select(r => r.Intent!.UtteranceId).Distinct());
        Assert.True(results[0].Intent!.IntentId < results[1].Intent!.IntentId);
    }

    [Theory]
    [InlineData("copy then paste", new[] { IntentAction.Copy, IntentAction.Paste })]
    [InlineData("select all and then copy", new[] { IntentAction.Select, IntentAction.Copy })]
    [InlineData("scroll down and scroll up and go back and minimise window",
        new[] { IntentAction.Scroll, IntentAction.Scroll, IntentAction.GoBack, IntentAction.MinimizeWindow })]
    [InlineData("click send and open word", new[] { IntentAction.Invoke, IntentAction.OpenApp })]
    public void Chains(string said, IntentAction[] actions)
    {
        var results = CommandMode().SayAll($"{said} | 0.95");

        Assert.Equal(actions, results.Select(r => r.Intent!.Action));
        Assert.All(results, r => Assert.Equal(IntentKind.Command, r.Intent!.Kind));
    }

    [Theory]
    [InlineData("open notepad and write a letter to mum")]                       // a part is not a command
    [InlineData("copy and paste and undo and scroll down and scroll up")]        // five: more than chain.max_commands
    [InlineData("open word and click send")]                                     // a control after the window changed
    [InlineData("and copy")]                                                     // one part
    public void Otherwise_unchanged_one_result(string said)
    {
        var results = CommandMode().SayAll($"{said} | 0.95");

        var (decision, intent) = Assert.Single(results);
        Assert.Equal(Mode.Command, decision.Mode);
        Assert.Equal(IntentKind.None, intent!.Kind);
    }

    [Fact]
    public void Never_while_dictating()
    {
        // routing.commands_in_text_fields is on by default since 10 Dec, 13:17; this checks dictation itself, so with it off.
        var off = Run.Data with { Config = Run.Data.Config with { Routing = Run.Data.Config.Routing with { CommandsInTextFields = false } } };
        var results = new Run(data: off).SayAll("open notepad and switch to word | 0.95");

        var (decision, intent) = Assert.Single(results);
        Assert.Equal(Mode.Dictation, decision.Mode);
        Assert.Equal(IntentKind.Dictation, intent!.Kind);
    }

    [Fact]
    public void Each_part_gets_its_own_word_times()
    {
        var results = CommandMode().SayAll("copy that / and then paste | 0.95");

        Assert.Equal(2, results.Count);
        Assert.True(results[1].Intent!.TStartMs >= results[0].Intent!.TEndMs);
    }

    [Fact]
    public async Task A_chain_is_not_escalated_and_a_failed_chain_still_is()
    {
        var assist = FakeAssist.Picking("click Send");
        var chained = await CommandMode(assist).SayAsync("open notepad and switch to word | 0.95");
        Assert.Null(chained.Intent!.Args["source"]);

        var whole = await CommandMode(assist).SayAsync("please send it and then close the window | 0.95");
        Assert.Equal("slm", whole.Intent!.Args["source"]?.GetValue<string>());
    }

    // ---- 2. One-word short forms --------------------------------------------------------------

    [Fact]
    public void Back_is_go_back_in_command_mode()
    {
        var (decision, intent) = CommandMode().Say("back | 0.95");

        Assert.Equal(Mode.Command, decision.Mode);
        Assert.Equal(IntentKind.Command, intent!.Kind);
        Assert.Equal(IntentAction.GoBack, intent.Action);
    }

    [Theory]
    [InlineData("forward", "go_forward")]
    [InlineData("louder", "volume_up")]
    [InlineData("quieter", "volume_down")]
    [InlineData("click", "click_pointer")]
    [InlineData("click here", "click_pointer")]
    [InlineData("click that", "click_pointer")]
    [InlineData("um, forward please", "go_forward")]
    public void Short_forms_without_a_v1_action_are_kind_none_needs_v2(string said, string v2)
    {
        var (_, intent) = CommandMode().Say($"{said} | 0.95");

        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(CommandEngine.ReasonNeedsV2, Reason(intent));
        Assert.Equal(v2, intent.Args["v2_action"]!.GetValue<string>());
    }

    [Fact]
    public void A_bare_number_is_click_number_with_its_amount()
    {
        // A v1 command since 2026-12-09 (review issue 5): control c3 of the snapshot.
        var (_, intent) = CommandMode().Say("three | 0.95");

        Assert.Equal(IntentKind.Command, intent!.Kind);
        Assert.Equal(IntentAction.ClickNumber, intent.Action);
        Assert.Equal(3, intent.Args["amount"]!.GetValue<int>());
        Assert.Equal(3, intent.Args["number"]!.GetValue<int>());
        Assert.Equal("c3", intent.Target!.ControlId);
    }

    [Theory]
    [InlineData("back", "Back.")]
    [InlineData("forward", "Forward.")]
    [InlineData("click", "Click.")]
    [InlineData("louder", "Louder.")]
    [InlineData("three", "Three.")]
    public void While_dictating_they_are_typed(string said, string typed)
    {
        var (decision, intent) = new Run().Say($"{said} | 0.95");

        Assert.Equal(Mode.Dictation, decision.Mode);
        Assert.False(decision.Checks.KnownPhrase);
        Assert.Equal(typed, intent!.Args["text"]!.GetValue<string>());
    }

    [Fact]
    public void Only_said_on_their_own()
    {
        // "back" and a number inside a sentence are not phrases: kind none says no_match, as before.
        var (_, intent) = CommandMode().Say("send it back to the three of them | 0.95");

        Assert.Equal("no_match", Reason(intent!));
        Assert.Null(intent!.Args["matched_phrase"]);
    }

    [Fact]
    public void The_force_command_word_makes_them_commands_while_dictating()
    {
        var (decision, intent) = new Run().Say("command back | 0.95");

        Assert.Equal(Mode.Command, decision.Mode);
        Assert.Equal(IntentAction.GoBack, intent!.Action);
    }

    [Fact]
    public async Task Needs_v2_is_never_escalated()
    {
        var (_, intent) = await CommandMode(FakeAssist.Picking("click Send")).SayAsync("forward | 0.95");

        Assert.Equal(CommandEngine.ReasonNeedsV2, Reason(intent!));
        Assert.Null(intent!.Args["source"]);
    }

    [Fact]
    public void Short_forms_stay_off_the_6b_menu_and_dictation_hotwords()
    {
        var catalog = new ActionCatalog(Run.Data.Commands);
        Assert.DoesNotContain(catalog.Commands, c => c.CommandModeOnly);

        var dictating = CommandPhrases.Hotwords(Run.Data.Commands, Mode.Dictation);
        Assert.DoesNotContain("click that", dictating);
        Assert.DoesNotContain("click here", dictating);
    }

    // ---- 3. "default mode" ----------------------------------------------------------------------

    [Fact]
    public void Default_mode_drops_a_spoken_mode()
    {
        var run = new Run(); // cursor in the message body: dictation by focus
        run.Say("command mode | 0.95");
        Assert.Equal(Mode.Command, run.Pipeline.State.ListeningMode(run.Screen.Current));

        var (decision, intent) = run.Say("default mode | 0.95");

        Assert.Equal(Mode.Command, decision.Mode);
        Assert.Equal(IntentAction.SetMode, intent!.Action);
        Assert.Equal("default", intent.Args["mode"]!.GetValue<string>());
        Assert.Null(run.Pipeline.State.ChosenMode);
        Assert.Equal(Mode.Dictation, run.Pipeline.State.ListeningMode(run.Screen.Current));
    }

    [Theory]
    [InlineData("auto mode")]
    [InlineData("automatic mode")]
    public void Other_ways_to_say_it(string said)
    {
        var run = CommandMode();
        run.Say("dictation mode | 0.95");
        Assert.Equal(Mode.Dictation, run.Pipeline.State.ListeningMode(run.Screen.Current));

        run.Say($"{said} | 0.95");

        Assert.Equal(Mode.Command, run.Pipeline.State.ListeningMode(run.Screen.Current)); // no field: command by focus
    }

    [Fact]
    public void Default_mode_is_off_the_6b_menu()
    {
        Assert.Contains("default_mode", Run.Data.Config.Slm.MenuExclude);
    }

    // ---- 4. Installed apps ------------------------------------------------------------------

    [Fact]
    public void Installed_apps_fill_the_app_slot()
    {
        var withApps = Run.Data.WithApps(["OBS Studio", "visual studio code", "Git Bash"]);

        var (_, intent) = CommandMode(data: withApps).Say("open obs studio | 0.95");
        Assert.Equal(IntentAction.OpenApp, intent!.Action);
        Assert.Equal("obs studio", intent.Args["app"]!.GetValue<string>());

        var (_, bash) = CommandMode(data: withApps).Say("switch to git bash | 0.95");
        Assert.Equal(IntentAction.SwitchApp, bash!.Action);
    }

    [Fact]
    public void Without_the_index_an_unknown_app_is_not_a_command()
    {
        var (_, intent) = CommandMode().Say("open obs studio | 0.95"); // not in known_apps

        Assert.Equal(IntentKind.None, intent!.Kind);
    }

    [Fact]
    public void Installed_apps_leave_known_apps_and_the_other_app_guard_alone()
    {
        var withApps = Run.Data.WithApps(["Run", "Spotify"]);

        Assert.Equal(Run.Data.Config.KnownApps, withApps.Config.KnownApps);
        Assert.Contains("run", withApps.Config.InstalledApps);
        Assert.Empty(Run.Data.Config.InstalledApps);
    }
}
