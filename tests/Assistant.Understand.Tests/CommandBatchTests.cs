using Assistant.Contracts.Examples;
using Assistant.Contracts;
using Assistant.Harness;
using Assistant.Understand.Commands;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// Review issue 5 (2026-12-09), Part 2's side: "press &lt;keys&gt;", click by number, show / hide
/// numbers, maximise / restore window, cut and redo. Each was kind none needs_v2_action or
/// missing before.
/// </summary>
public class CommandBatchTests
{
    /// <summary>No text field focused: command mode, as in Block5PortTests.</summary>
    private static Run CommandMode()
    {
        var run = new Run();
        run.Screen.SetFieldFocused(false);
        return run;
    }

    private static string[] KeysOf(Intent intent) => [.. intent.Args["keys"]!.AsArray().Select(k => k!.GetValue<string>())];

    // ---- Key names -------------------------------------------------------------------------------

    [Theory]
    [InlineData("control s", "ctrl s")]
    [InlineData("ctrl plus shift s", "ctrl shift s")]
    [InlineData("shift control s", "ctrl shift s")]       // modifiers in a fixed order
    [InlineData("alt f4", "alt f4")]
    [InlineData("alt f four", "alt f4")]
    [InlineData("f 5", "f5")]
    [InlineData("page down", "page_down")]
    [InlineData("the enter key", "enter")]
    [InlineData("return", "enter")]
    [InlineData("escape", "escape")]
    [InlineData("windows d", "win d")]
    [InlineData("shift tab", "shift tab")]
    [InlineData("control alpha", "ctrl a")]
    [InlineData("up arrow", "up")]
    [InlineData("control zero", "ctrl 0")]
    [InlineData("alt", "alt")]
    public void Key_names_become_wire_names(string said, string keys)
    {
        Assert.Equal(keys.Split(' '), KeyNames.Parse(said.Split(' ')));
    }

    [Theory]
    [InlineData("send")]
    [InlineData("s control")]        // modifiers come first
    [InlineData("down down")]        // one key at a time
    [InlineData("control control s")]
    [InlineData("control banana")]
    [InlineData("plus")]
    public void Anything_else_is_no_key(string said)
    {
        Assert.Null(KeyNames.Parse(said.Split(' ')));
    }

    [Fact]
    public void Every_wire_name_is_one_the_contract_knows()
    {
        foreach (var said in new[] { "control s", "alt f12", "page up", "windows", "backspace", "insert", "nine", "zulu" })
        {
            Assert.All(KeyNames.Parse(said.Split(' '))!, k => Assert.True(KeyWireNames.IsKnown(k), k));
        }
    }

    // ---- press <keys> ----------------------------------------------------------------------------

    [Theory]
    [InlineData("press control s", "ctrl s")]
    [InlineData("press alt tab", "alt tab")]
    [InlineData("press enter", "enter")]
    [InlineData("press escape", "escape")]
    [InlineData("press home", "home")]   // a key name wins over "press <control>"
    public void Press_keys_is_a_command_with_the_keys(string said, string keys)
    {
        var (_, intent) = CommandMode().Say($"{said} | 0.95");

        Assert.Equal(IntentKind.Command, intent!.Kind);
        Assert.Equal(IntentAction.PressKeys, intent.Action);
        Assert.Equal(keys.Split(' '), KeysOf(intent));
        Assert.Null(intent.Target);
    }

    [Fact]
    public void Press_a_control_name_still_clicks_it()
    {
        var (_, intent) = CommandMode().Say("press send | 0.95");

        Assert.Equal(IntentAction.Invoke, intent!.Action);
        Assert.Equal("Send", intent.Target!.Name);
    }

    [Fact]
    public void Press_keys_said_alone_while_dictating_is_still_a_command()
    {
        var (_, intent) = new Run().Say("press control s | 0.95");

        Assert.Equal(IntentAction.PressKeys, intent!.Action);
    }

    // ---- click <number> ---------------------------------------------------------------------------

    [Theory]
    [InlineData("click 2", 2, "Attach File")]
    [InlineData("click number three", 3, "Sent Items")]
    [InlineData("two", 2, "Attach File")]                  // the bare number, in command mode
    public void Click_number_targets_control_cn(string said, int number, string name)
    {
        var (_, intent) = CommandMode().Say($"{said} | 0.95");

        Assert.Equal(IntentKind.Command, intent!.Kind);
        Assert.Equal(IntentAction.ClickNumber, intent.Action);
        Assert.Equal(number, intent.Args["number"]!.GetValue<int>());
        Assert.Equal($"c{number}", intent.Target!.ControlId);
        Assert.Equal(name, intent.Target.Name);
    }

    [Theory]
    [InlineData("click two | 0.55")]
    [InlineData("two | 0.35")]
    public void A_number_on_screen_is_an_exact_slot_so_a_soft_number_word_is_not_dropped(string said)
    {
        // Week 1 logs, 16 Dec: "click fourteen" heard at 0.32-0.58 in Calculator was dropped every
        // other time. The number is one of the few on screen: Block 9's exact-phrase bands apply.
        var (_, intent) = CommandMode().Say(said);

        Assert.Equal(IntentAction.ClickNumber, intent!.Action);
        Assert.True(intent.Args[CommandEngine.ExactPhraseArg]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("five", 5, true)]          // a bare number zooms into the cell
    [InlineData("click five", 5, false)]   // "click N" clicks its centre
    [InlineData("click 9", 9, false)]
    public void While_the_grid_is_shown_a_number_is_a_grid_cell(string said, int number, bool zoom)
    {
        var run = CommandMode();
        var speech = new FakeSpeechSource(new ScriptedClock(10_000)).Parse($"{said} | 0.6");
        var (_, intent) = run.Process(speech, run.Screen.Current with { GridShown = true });

        Assert.Equal(IntentAction.ClickNumber, intent!.Action);
        Assert.Null(intent.Target); // no control: the risky-name check has nothing to read, the grid has no names
        Assert.True(intent.Args["grid"]!.GetValue<bool>());
        Assert.Equal(zoom, intent.Args["zoom"]!.GetValue<bool>());
        Assert.Equal(number, intent.Args["number"]!.GetValue<int>());
    }

    [Fact]
    public void A_grid_has_no_cell_twelve()
    {
        var run = CommandMode();
        var speech = new FakeSpeechSource(new ScriptedClock(10_000)).Parse("click 12 | 0.95");
        var (_, intent) = run.Process(speech, run.Screen.Current with { GridShown = true });

        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(CommandEngine.ReasonNoSuchNumber, intent.Args["reason"]!.GetValue<string>());
    }

    // ---- "click nine" with no numbers on the screen (28 Dec 2026) ----------------------------------------------

    /// <summary>Calculator as UI Automation reads it: the ninth control on the list is not the 9 key.</summary>
    private static ScreenSnapshot Calculator(Run run, bool? numbersShown, bool nine = true)
    {
        string[] names = ["Calculator", "Open Navigation", "Standard", "Percent", "Clear", "Backspace", "Divide by", "Seven", "Eight", .. nine ? new[] { "Nine" } : [], "Multiply by"];
        return run.Screen.Current with
        {
            NumbersShown = numbersShown,
            Controls = [.. names.Select((n, i) => new ControlInfo($"c{i + 1}", n, i == 0 ? "Window" : "Button", "", [100 * i, 100, 80, 40], [ControlPattern.Invoke], true))],
        };
    }

    private static Intent In(ScreenSnapshot screen, Run run, string said, double confidence = 0.95)
    {
        var (_, intent) = run.Process(new FakeSpeechSource(new ScriptedClock(10_000)).Parse($"{said} | {confidence.ToString(System.Globalization.CultureInfo.InvariantCulture)}"), screen);
        return intent!;
    }

    [Theory]
    [InlineData("click nine")]
    [InlineData("click 9")]
    [InlineData("click number nine")]
    [InlineData("nine")]
    public void With_no_numbers_on_the_screen_a_number_is_the_control_of_that_name(string said)
    {
        var run = CommandMode();
        var intent = In(Calculator(run, numbersShown: false), run, said, 0.4); // number words are heard softly: an exact slot, as on the overlay

        Assert.Equal(IntentAction.Invoke, intent.Action);
        Assert.Equal("Nine", intent.Target!.Name);
        Assert.Equal("c10", intent.Target.ControlId);
        Assert.True(intent.Args[CommandEngine.ExactPhraseArg]!.GetValue<bool>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(null)] // a snapshot that does not say: as before
    public void With_the_numbers_shown_it_is_the_control_that_has_that_number(bool? shown)
    {
        var run = CommandMode();
        var intent = In(Calculator(run, shown), run, "click nine");

        Assert.Equal(IntentAction.ClickNumber, intent.Action);
        Assert.Equal("Eight", intent.Target!.Name); // c9
    }

    [Fact]
    public void A_number_that_names_nothing_is_not_clicked_somewhere_else()
    {
        var run = CommandMode();
        var screen = Calculator(run, numbersShown: false, nine: false);

        var bare = In(screen, run, "nine");
        Assert.Equal(IntentKind.None, bare.Kind);
        Assert.Equal(CommandEngine.ReasonNoSuchNumber, bare.Args["reason"]!.GetValue<string>());
        Assert.False(bare.Args[CommandEngine.NumbersShownArg]!.GetValue<bool>());

        // "click nine" may be on the screen all the same (a calculator drawn on a web page): looked for like any name.
        var click = In(screen, run, "click nine");
        Assert.Equal("no_control_match", click.Args["reason"]!.GetValue<string>());
        Assert.Equal("9", click.Args["control_query"]!.GetValue<string>());
        Assert.True(run.Pipeline.MissesControl(new FakeSpeechSource(new ScriptedClock(10_000)).Parse("click nine | 0.95"), screen));
    }

    [Fact]
    public void A_number_named_after_opening_an_app_waits_for_that_apps_screen()
    {
        var run = CommandMode();
        var screen = Calculator(run, numbersShown: false);
        var speech = new FakeSpeechSource(new ScriptedClock(10_000)).Parse("open notepad and click nine | 0.95");

        Assert.Single(run.Pipeline.ProcessAll(speech, screen)); // not cut into two commands: the planner gets the whole sentence
        Assert.Equal(2, run.Pipeline.ProcessAll(speech with { Text = "open notepad and scroll down", Words = [] }, screen).Count);
    }

    [Theory]
    [InlineData("show grid", "on")]
    [InlineData("mouse grid", "on")]
    [InlineData("hide grid", "off")]
    public void Grid_commands_are_show_numbers_with_style_grid(string said, string state)
    {
        var (_, intent) = CommandMode().Say($"{said} | 0.95");

        Assert.Equal(IntentAction.ShowNumbers, intent!.Action);
        Assert.Equal(state, intent.Args["state"]!.GetValue<string>());
        if (state == "on") Assert.Equal("grid", intent.Args["style"]!.GetValue<string>());
    }

    [Fact]
    public void Click_a_number_that_is_not_on_screen_is_kind_none_no_such_number()
    {
        var (_, intent) = CommandMode().Say("click 9 | 0.95");

        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(CommandEngine.ReasonNoSuchNumber, intent.Args["reason"]!.GetValue<string>());
        Assert.Equal(9, intent.Args["number"]!.GetValue<int>());
    }

    [Fact]
    public void Click_a_name_still_clicks_the_control()
    {
        var (_, intent) = CommandMode().Say("click send | 0.95");

        Assert.Equal(IntentAction.Invoke, intent!.Action);
        Assert.Equal("c1", intent.Target!.ControlId);
    }

    [Fact]
    public void A_bare_number_while_dictating_is_typed()
    {
        var (_, intent) = new Run().Say("three | 0.95");

        Assert.Equal(IntentKind.Dictation, intent!.Kind);
    }

    // ---- the rest of the batch ----------------------------------------------------------------------

    [Theory]
    [InlineData("show numbers", "show_numbers", "on")]
    [InlineData("numbers on", "show_numbers", "on")]
    [InlineData("show me the numbers", "show_numbers", "on")]
    [InlineData("two numbers", "show_numbers", "on")] // what the recogniser makes of it
    [InlineData("2 numbers", "show_numbers", "on")]
    [InlineData("to numbers", "show_numbers", "on")]
    [InlineData("numbers", "show_numbers", "on")]
    [InlineData("hide numbers", "show_numbers", "off")]
    [InlineData("clear numbers", "show_numbers", "off")]
    public void Show_and_hide_numbers(string said, string action, string state)
    {
        var (_, intent) = CommandMode().Say($"{said} | 0.95");

        Assert.Equal(action, ContractEnum.ToWire(intent!.Action));
        Assert.Equal(state, intent.Args["state"]!.GetValue<string>()); // "on" / "off" stay strings
    }

    [Theory]
    [InlineData("two numbers")]
    [InlineData("numbers")]
    [InlineData("show desktop")]
    [InlineData("close everything")]
    public void In_a_text_field_these_are_words(string said)
    {
        var (_, intent) = new Run().Say($"{said} | 0.95");

        Assert.Equal(IntentKind.Dictation, intent!.Kind);
    }

    [Theory]
    [InlineData("two numbers please and thank you")]
    [InlineData("add the two numbers")]
    public void Two_numbers_in_a_longer_sentence_is_not_show_numbers(string said)
    {
        var (_, intent) = CommandMode().Say($"{said} | 0.95");

        Assert.NotEqual(IntentAction.ShowNumbers, intent!.Action);
    }

    [Theory]
    [InlineData("show desktop")]
    [InlineData("show the desktop")]
    [InlineData("minimize everything")]
    [InlineData("minimise all windows")]
    public void Show_desktop_presses_its_keys(string said)
    {
        var (_, intent) = CommandMode().Say($"{said} | 0.95");

        Assert.Equal(IntentAction.PressKeys, intent!.Action);
        Assert.Equal(["win", "d"], intent.Args["keys"]!.AsArray().Select(k => k!.GetValue<string>()));
    }

    [Theory]
    [InlineData("volume up", "volume", "up")]
    [InlineData("turn the volume up", "volume", "up")]
    [InlineData("turn down the volume please", "volume", "down")]
    [InlineData("increase the brightness", "brightness", "up")]
    [InlineData("dim the screen", "brightness", "down")]
    public void Sound_and_brightness_need_no_model(string said, string property, string change)
    {
        var (_, intent) = CommandMode().Say($"{said} | 0.95");

        Assert.Equal(IntentAction.SystemSet, intent!.Action);
        Assert.Equal(property, intent.Args["property"]!.GetValue<string>());
        Assert.Equal(change, intent.Args["change"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("turn the volume up to fifty percent")] // the amount is for the model
    [InlineData("volume up in the video")]
    public void With_an_amount_or_a_place_they_are_not_the_whole_command(string said)
    {
        var (_, intent) = CommandMode().Say($"{said} | 0.95");

        Assert.NotEqual(IntentAction.SystemSet, intent!.Action);
    }

    [Theory]
    [InlineData("page down", "page_down")]
    [InlineData("page up", "page_up")]
    public void Page_keys_by_their_name(string said, string key)
    {
        var (_, intent) = CommandMode().Say($"{said} | 0.95");

        Assert.Equal(IntentAction.PressKeys, intent!.Action);
        Assert.Equal([key], intent.Args["keys"]!.AsArray().Select(k => k!.GetValue<string>()));
    }

    [Theory]
    [InlineData("close everything")]
    [InlineData("close all windows")]
    public void Close_everything_is_the_window_in_front(string said) // and Block 9 asks first
    {
        var (_, intent) = CommandMode().Say($"{said} | 0.95");

        Assert.Equal(IntentAction.CloseWindow, intent!.Action);
        Assert.Equal("Window", intent.Target!.ControlType);
    }

    [Theory]
    [InlineData("maximize window", IntentAction.MaximizeWindow)]
    [InlineData("maximise this", IntentAction.MaximizeWindow)]
    [InlineData("restore window", IntentAction.RestoreWindow)]
    [InlineData("unmaximize window", IntentAction.RestoreWindow)]
    public void Maximise_and_restore_act_on_the_focused_window(string said, IntentAction action)
    {
        var (_, intent) = CommandMode().Say($"{said} | 0.95");

        Assert.Equal(action, intent!.Action);
        Assert.Equal("Window", intent.Target!.ControlType);
    }

    [Theory]
    [InlineData("cut", IntentAction.Cut)]
    [InlineData("cut that", IntentAction.Cut)]
    [InlineData("redo", IntentAction.Redo)]
    [InlineData("redo that", IntentAction.Redo)]
    public void Cut_and_redo_act_on_the_focused_field(string said, IntentAction action)
    {
        var (_, intent) = new Run().Say($"{said} | 0.95");

        Assert.Equal(IntentKind.Command, intent!.Kind);
        Assert.Equal(action, intent.Action);
        Assert.Equal("Message body", intent.Target!.Name);
    }

    [Fact]
    public void No_short_form_is_still_waiting_for_click_number()
    {
        Assert.DoesNotContain(Run.Data.Commands.Commands, c => c.V2Action == "click_number");
        Assert.Equal(IntentAction.ClickNumber, Run.Data.Commands["number_short"].Action);
    }

    [Theory]
    [InlineData("press_keys")]
    [InlineData("click_number")]
    [InlineData("number_short")]
    public void The_model_menu_leaves_out_what_one_number_cannot_carry(string id)
    {
        Assert.Contains(id, Run.Data.Config.Slm.MenuExclude);
    }
}
