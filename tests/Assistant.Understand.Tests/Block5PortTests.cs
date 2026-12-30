using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Commands;
using Assistant.Understand.Config;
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

    // 14 Dec 2026 live run: Parakeet writes a spoken list with commas and full stops, not "and".
    [Theory]
    [InlineData("Open Calculator, open Chrome, switch to Calculator.", new[] { IntentAction.OpenApp, IntentAction.OpenApp, IntentAction.SwitchApp })]
    [InlineData("Copy. Paste. Undo.", new[] { IntentAction.Copy, IntentAction.Paste, IntentAction.Undo })]
    [InlineData("Open Notepad, then switch to Chrome.", new[] { IntentAction.OpenApp, IntentAction.SwitchApp })]
    public void Commas_and_full_stops_split_a_list_of_commands(string said, IntentAction[] actions)
    {
        var results = CommandMode().SayAll($"{said} | 0.95");

        Assert.Equal(actions, results.Select(r => r.Intent!.Action));
    }

    [Theory]
    [InlineData("open notepad and write a letter to mum")]                       // a part is not a command
    [InlineData("copy and paste and undo and scroll down and scroll up and copy and paste and undo and redo")] // nine: more than chain.max_commands (8)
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
        var results = new Run().SayAll("we opened notepad and switched to word | 0.95");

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

    // 28 Dec 2026: one hold of the talk key is one utterance, however often the user pauses in it.
    [Theory]
    [InlineData("scroll down / scroll down", new[] { IntentAction.Scroll, IntentAction.Scroll })]
    [InlineData("copy / switch to word / paste", new[] { IntentAction.Copy, IntentAction.SwitchApp, IntentAction.Paste })]
    [InlineData("scroll down / and go back", new[] { IntentAction.Scroll, IntentAction.GoBack })]
    [InlineData("open / notepad and switch to word", new[] { IntentAction.OpenApp, IntentAction.SwitchApp })] // the pause is inside a command
    public void Commands_said_one_after_another_in_one_hold_all_run(string said, IntentAction[] actions)
    {
        var results = CommandMode().SayAll($"{said} | 0.95");

        Assert.Equal(actions, results.Select(r => r.Intent!.Action));
        Assert.All(results, r => Assert.Equal(IntentKind.Command, r.Intent!.Kind));
    }

    [Theory]
    [InlineData("open a new tab and / search for some music")]
    [InlineData("open notepad / and write a letter to mum")]
    public void A_pause_inside_one_request_leaves_it_whole(string said)
    {
        var (_, intent) = Assert.Single(CommandMode().SayAll($"{said} | 0.95"));

        Assert.Equal(IntentKind.None, intent!.Kind); // for the model, with all its words
    }

    [Fact]
    public void A_pause_inside_one_command_does_not_matter()
    {
        var (_, intent) = Assert.Single(CommandMode().SayAll("go / back | 0.95"));

        Assert.Equal(IntentAction.GoBack, intent!.Action);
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
    [InlineData("click", "click_pointer")]
    [InlineData("click here", "click_pointer")]
    [InlineData("click that", "click_pointer")]
    [InlineData("um, click here please", "click_pointer")]
    public void Short_forms_without_a_v1_action_are_kind_none_needs_v2(string said, string v2)
    {
        var (_, intent) = CommandMode().Say($"{said} | 0.95");

        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(CommandEngine.ReasonNeedsV2, Reason(intent));
        Assert.Equal(v2, intent.Args["v2_action"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("forward")]
    [InlineData("go forward")]
    [InlineData("um, forward please")]
    public void Forward_is_alt_right(string said)
    {
        // Until 28 Dec 2026 it was understood and did nothing.
        var (_, intent) = CommandMode().Say($"{said} | 0.95");

        Assert.Equal((IntentKind.Command, IntentAction.PressKeys), (intent!.Kind, intent.Action));
        Assert.Equal(["alt", "right"], intent.Args["keys"]!.AsArray().Select(k => k!.GetValue<string>()));
        Assert.True(intent.Args[CommandEngine.ExactPhraseArg]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("louder", "up")]
    [InlineData("quieter", "down")]
    [InlineData("quieter please", "down")]
    public void Louder_and_quieter_move_the_volume(string said, string change)
    {
        var (_, intent) = CommandMode().Say($"{said} | 0.95");

        Assert.Equal((IntentKind.Command, IntentAction.SystemSet), (intent!.Kind, intent.Action));
        Assert.Equal(("volume", change), (intent.Args["property"]!.GetValue<string>(), intent.Args["change"]!.GetValue<string>()));
    }

    [Theory]
    [InlineData("minimize this window", IntentAction.MinimizeWindow)]
    [InlineData("minimise the window", IntentAction.MinimizeWindow)]
    [InlineData("maximise this window", IntentAction.MaximizeWindow)]
    [InlineData("maximize this window please", IntentAction.MaximizeWindow)]
    [InlineData("restore this window", IntentAction.RestoreWindow)]
    [InlineData("close this window", IntentAction.CloseWindow)]
    public void This_window_is_the_one_in_front(string said, IntentAction action)
    {
        var (_, intent) = CommandMode().Say($"{said} | 0.95");

        Assert.Equal((IntentKind.Command, action), (intent!.Kind, intent.Action));
    }

    [Fact]
    public void Keys_in_the_command_file_must_be_key_names()
    {
        const string Command = "- id: x\n  patterns: [\"x\"]\n  action: press_keys\n  valid_states: [any]\n  args: { keys: KEYS }\n";

        Assert.Equal(2, CommandCatalog.Parse(Command.Replace("KEYS", "alt+left"))["x"].Args["keys"]!.AsArray().Count);
        Assert.Throws<InvalidDataException>(() => CommandCatalog.Parse(Command.Replace("KEYS", "alt+sideways")));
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
        var (_, intent) = await CommandMode(FakeAssist.Picking("click Send")).SayAsync("click here | 0.95");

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

/// <summary>14 Dec 2026 live runs: a spoken list, each part on its own; "close calculator"; "start a new tab".</summary>
public class SpokenListTests
{
    private static Run CommandMode()
    {
        var run = new Run();
        run.Screen.SetFieldFocused(false);
        return run;
    }

    [Theory]
    [InlineData("close calculator")]
    [InlineData("close the calculator")]
    [InlineData("quit notepad")]
    public void Close_an_app_is_switch_to_it_then_close_its_window(string said)
    {
        var results = CommandMode().SayAll($"{said} | 0.95");

        Assert.Equal([IntentAction.SwitchApp, IntentAction.CloseWindow], results.Select(r => r.Intent!.Action));
    }

    [Theory]
    [InlineData("start a new tab")]
    [InlineData("new tab")]
    [InlineData("open a new tab")]
    public void New_tab_presses_ctrl_t(string said)
    {
        var (_, intent) = Assert.Single(CommandMode().SayAll($"{said} | 0.95"));

        Assert.Equal(IntentAction.PressKeys, intent!.Action);
        Assert.Equal(["ctrl", "t"], intent.Args["keys"]!.AsArray().Select(k => k!.GetValue<string>()));
    }

    [Fact]
    public void The_live_list_runs_every_part()
    {
        var results = CommandMode().SayAll("Switch to Chrome. Switch to Calculator. Close Calculator. Start a new tab. | 0.95");

        Assert.Equal([IntentAction.SwitchApp, IntentAction.SwitchApp, IntentAction.SwitchApp, IntentAction.CloseWindow, IntentAction.PressKeys],
            results.Select(r => r.Intent!.Action));
    }

    [Fact]
    public void A_part_no_command_matches_is_left_to_6b_on_its_own()
    {
        var results = CommandMode().SayAll("Open Notepad, write a letter to mum. | 0.95");

        Assert.Equal(2, results.Count);
        Assert.Equal(IntentAction.OpenApp, results[0].Intent!.Action);
        Assert.Equal(IntentKind.None, results[1].Intent!.Kind);
    }

    [Fact]
    public void A_click_after_the_window_changed_stops_the_list_there()
    {
        var results = CommandMode().SayAll("Open Calculator, open Chrome, switch to Calculator, click 2, tidy the frobnicator. | 0.95");

        Assert.Equal(4, results.Count);
        Assert.Equal([IntentAction.OpenApp, IntentAction.OpenApp, IntentAction.SwitchApp], results.Take(3).Select(r => r.Intent!.Action));
        Assert.Equal(UnderstandPipeline.ReasonListStopped, results[3].Intent!.Args["reason"]!.GetValue<string>());
    }

    /// <summary>A planner model that answers every request with these tool calls.</summary>
    private sealed class Planning(params SlmToolCall[] calls) : Understand.Assist.ILanguageAssist
    {
        public bool IsAvailable => true;
        public string Model => "fake-qwen3";
        public bool SupportsTools => true;
        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => Task.FromResult<SlmReply?>(new SlmReply("0", 0.9));
        public Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            if (request.Prewarm) return Task.FromResult<SlmToolReply?>(new SlmToolReply([], ""));
            foreach (var call in calls) request.OnCall?.Invoke(call);
            return Task.FromResult<SlmToolReply?>(new SlmToolReply(calls, ""));
        }
    }

    [Theory]
    [InlineData("Open Chrome, search for Virat Kohli on YouTube.")]
    [InlineData("Open Calculator, open Chrome, switch to Calculator, click 2, switch to Chrome.")]
    [InlineData("Open a new tab, go to Flipkart, search for running shoes.")] // 17 Dec: three pieces, planned before any ran
    [InlineData("Open a new tab. Go to Flipkart. Search for running shoes.")]
    public async Task With_the_planner_up_a_list_that_would_stop_goes_whole_to_it(string said)
    {
        // 17 Dec 2026 live run: the list ran "open Chrome" and stopped, asking for the rest again: the sentence read as cut.
        var planner = new Planning(SlmTools.Call("open_app", System.Text.Json.Nodes.JsonValue.Create("""{"app":"chrome"}""")),
            SlmTools.Call("search_page", System.Text.Json.Nodes.JsonValue.Create("""{"query":"virat kohli"}""")));
        var run = new Run(assist: planner);
        run.Screen.SetFieldFocused(false);

        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse($"{said} | 0.95"), run.Screen.Current);

        var (_, intent) = Assert.Single(results);
        Assert.Equal("slm", intent!.Args["source"]!.GetValue<string>());
    }

    [Fact]
    public void An_and_chain_with_a_part_that_is_no_command_still_goes_whole()
    {
        var (_, intent) = Assert.Single(CommandMode().SayAll("open notepad and write a letter to mum | 0.95"));
        Assert.Equal(IntentKind.None, intent!.Kind);
    }
}
