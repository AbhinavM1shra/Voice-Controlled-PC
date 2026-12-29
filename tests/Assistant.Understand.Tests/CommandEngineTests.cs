using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Commands;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>Block 6. Examples A, C, D, E are covered in ExampleTests; these are the edges.</summary>
public class CommandEngineTests
{
    [Fact]
    public void Exact_control_name_is_invoked()
    {
        var (_, intent) = new Run().Say("click attach file | 0.9");

        Assert.Equal(IntentKind.Command, intent!.Kind);
        Assert.Equal(IntentAction.Invoke, intent.Action);
        Assert.Equal(new IntentTarget("c2", "Attach File", "Button", "Outlook"), intent.Target);
        Assert.Equal(1.0, intent.Args["match_score"]!.GetValue<double>());
        Assert.Equal(0.9, intent.Confidence);
    }

    [Fact]
    public void Confidence_is_speech_confidence_times_match_score()
    {
        var (_, intent) = new Run().Say("click attach fil | 0.9");

        var score = intent!.Args["match_score"]!.GetValue<double>();
        Assert.Equal(0.9091, score, 4); // 1 - 1/11
        Assert.Equal(Math.Round(0.9 * score, 4), intent.Confidence, 4);
    }

    [Fact]
    public void Nothing_close_enough_is_kind_none()
    {
        // Command mode. In a text field the words are typed instead (CommandExtrasTests).
        var run = new Run();
        run.Screen.SetFieldFocused(false);
        var (decision, intent) = run.Say("click banana | 0.95");

        Assert.Equal(Mode.Command, decision.Mode);
        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(IntentAction.None, intent.Action);
        Assert.Null(intent.Target);
        Assert.Equal("banana", intent.Args["control_query"]!.GetValue<string>());
        Assert.Equal("no_control_match", intent.Args["reason"]!.GetValue<string>());
        Assert.Equal("click banana", intent.Args["heard"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("thanks for the update | 0.95")]          // no_match
    [InlineData("next item | 0.95")]                      // not_valid_in_state
    [InlineData("click send when you are ready | 0.95")]  // not_said_alone
    [InlineData("click send | 0.09")]                     // not_confident (under thresholds.exact_command_confident 0.30)
    [InlineData("click banana | 0.95")]                   // no_control_match
    public void Every_kind_none_command_says_why(string line)
    {
        var run = new Run();
        run.Screen.SetFieldFocused(false);
        var intent = run.Say(line).Intent!;
        Assert.Equal(IntentKind.None, intent.Kind);
        Assert.False(string.IsNullOrEmpty(intent.Args["reason"]?.GetValue<string>()));
        Assert.False(string.IsNullOrEmpty(intent.Args["heard"]?.GetValue<string>()));
    }

    [Fact]
    public void Two_controls_with_the_same_name_are_one_button_not_a_question()
    {
        // Until 14 Dec this asked "Send, or Send?", which nobody can answer (live run: Notepad's
        // save box asked "Don't save, or Don't save?" five times). The one that can be clicked wins.
        var run = new Run();
        var screen = run.Screen.Current with
        {
            Controls = [.. run.Screen.Current.Controls, new ControlInfo("c9", "Send", "MenuItem", "SendMenu", [0, 0, 0, 0], [ControlPattern.Invoke], true)],
        };
        var speech = new FakeSpeechSource(new ScriptedClock(10_000)).Parse("click send | 0.93");
        var (_, intent) = run.Process(speech, screen);

        Assert.Equal(IntentKind.Command, intent!.Kind);
        Assert.Equal("c1", intent.Target!.ControlId);
    }

    [Fact]
    public void Of_two_same_named_controls_the_one_with_a_size_on_screen_is_clicked()
    {
        var run = new Run();
        run.Screen.SetFieldFocused(false);
        var hidden = new ControlInfo("c20", "Don't save", "Text", "", [0, 0, 0, 0], [], true);
        var button = new ControlInfo("c21", "Don't save", "Button", "SecondaryButton", [400, 300, 90, 32], [ControlPattern.Invoke], true) { Landmark = "dialog" };
        var screen = run.Screen.Current with { Controls = [.. run.Screen.Current.Controls, hidden, button] };
        var speech = new FakeSpeechSource(new ScriptedClock(10_000)).Parse("click don't save | 0.96");
        var (_, intent) = run.Process(speech, screen);

        Assert.True(intent!.Kind == IntentKind.Command, intent.Args.ToJsonString());
        Assert.Equal("c21", intent.Target!.ControlId);
    }

    /// <summary>A "Send" in every row: each can be had by its number, and the name alone asks which (until 28 Dec 2026 it meant the nearest one).</summary>
    [Theory]
    [InlineData("click 40", "c40")]
    [InlineData("click 42", "c42")]
    public void Each_of_several_with_the_same_name_has_its_number(string said, string id)
    {
        var run = new Run();
        var (_, intent) = run.Process(new FakeSpeechSource(new ScriptedClock(10_000)).Parse($"{said} | 0.93"), SendInEveryRow(run));
        Assert.Equal((IntentKind.Command, id, "Send"), (intent!.Kind, intent.Target!.ControlId, intent.Target.Name));
    }

    private static ScreenSnapshot SendInEveryRow(Run run, params ControlInfo[] more) => run.Screen.Current with
    {
        Controls = [.. run.Screen.Current.Controls, .. Enumerable.Range(40, 3).Select(i => new ControlInfo($"c{i}", "Send", "Button", "SendButton", [12, 40 * i, 64, 56], [ControlPattern.Invoke], true)), .. more],
    };

    [Fact]
    public void A_name_in_several_places_asks_which_one()
    {
        var run = new Run();
        // None of these is one more Send to choose from: the same button once more, a menu's that is closed, and a heading.
        var screen = SendInEveryRow(run,
            new ControlInfo("c50", "Send", "Button", "", [14, 1602, 62, 54], [ControlPattern.Invoke], true),
            new ControlInfo("c51", "Send", "MenuItem", "SendMenu", [0, 0, 0, 0], [ControlPattern.Invoke], true),
            new ControlInfo("c52", "Send", "Text", "", [900, 900, 60, 20], [], true));
        var (_, intent) = run.Process(new FakeSpeechSource(new ScriptedClock(10_000)).Parse("click send | 0.93"), screen);

        Assert.Equal(IntentKind.Clarify, intent!.Kind);
        var ask = IntentArgs.Read<ClarifyArgs>(intent.Args);
        Assert.Equal("Which Send? There are 4: say a number.", ask.Question);
        Assert.Equal(["c1", "c40", "c41", "c42"], ask.Options.Select(o => o.ControlId));
    }

    /// <summary>In a settings page the name of a list item is the page's heading, too: one of them can be used.</summary>
    [Fact]
    public void A_heading_with_the_name_of_a_button_is_no_choice()
    {
        var run = new Run();
        var screen = run.Screen.Current with
        {
            Controls = [.. run.Screen.Current.Controls,
                new ControlInfo("c30", "Privacy", "ListItem", "", [0, 200, 200, 40], [ControlPattern.SelectionItem], true),
                new ControlInfo("c31", "Privacy", "Text", "", [400, 40, 200, 40], [], true)],
        };
        var (_, intent) = run.Process(new FakeSpeechSource(new ScriptedClock(10_000)).Parse("click privacy | 0.93"), screen);
        Assert.Equal((IntentKind.Command, "c30"), (intent!.Kind, intent.Target?.ControlId));
    }

    [Fact]
    public void Two_different_names_about_as_close_still_ask()
    {
        var run = new Run();
        var screen = run.Screen.Current with
        {
            Controls = [.. run.Screen.Current.Controls,
                new ControlInfo("c30", "Save draft", "Button", "", [0, 0, 50, 20], [ControlPattern.Invoke], true),
                new ControlInfo("c31", "Save drafts", "Button", "", [60, 0, 50, 20], [ControlPattern.Invoke], true)],
        };
        var speech = new FakeSpeechSource(new ScriptedClock(10_000)).Parse("click save draft | 0.93");
        var (_, intent) = run.Process(speech, screen);

        Assert.Equal(IntentKind.Clarify, intent!.Kind);
    }

    [Fact]
    public void A_clear_winner_is_not_a_clarify()
    {
        // "send" scores 1.0 for Send and 0.54 for Sent Items: far apart.
        var (_, intent) = new Run().Say("click send | 0.93");
        Assert.Equal(IntentKind.Command, intent!.Kind);
        Assert.Equal("c1", intent.Target!.ControlId);
    }

    [Fact]
    public void Close_this_without_a_window_control_targets_the_window_title()
    {
        var (_, intent) = new Run(FakeApp.Outlook).Say("close this | 0.95");

        Assert.Equal(IntentAction.CloseWindow, intent!.Action);
        Assert.Equal(new IntentTarget(null, "Re: Quarterly review - Message", "Window", "Outlook"), intent.Target);
    }

    [Fact]
    public void Open_app_passes_the_name_through()
    {
        var (_, intent) = new Run().Say("open notepad | 0.95");

        Assert.Equal(IntentAction.OpenApp, intent!.Action);
        Assert.Null(intent.Target);
        Assert.Equal("notepad", intent.Args["app"]!.GetValue<string>());
        Assert.Equal("open <app>", intent.Args["matched_phrase"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("open visual studio code | 0.95", "visual studio code")] // from dictation_style.verbatim.apps
    [InlineData("switch to whatsapp | 0.95", "whatsapp")]
    [InlineData("open notepad please | 0.95", "notepad")]
    public void An_app_slot_takes_a_known_app_name(string line, string app)
    {
        var run = new Run();
        run.Screen.SetFieldFocused(false);
        var (_, intent) = run.Say(line);
        Assert.Equal(IntentKind.Command, intent!.Kind);
        Assert.Equal(app, intent.Args["app"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("open your heart | 0.95")]
    [InlineData("open sent items folder | 0.95")] // "open sent items" presses Sent Items since 29 Dec 2026 (ShopPageTests)
    [InlineData("open up the attachment menu | 0.95")]
    [InlineData("switch to word and make it bold | 0.95")]
    public void An_app_slot_does_not_take_any_words(string line)
    {
        var run = new Run();
        run.Screen.SetFieldFocused(false);
        var (_, intent) = run.Say(line);
        Assert.Equal(IntentKind.None, intent!.Kind); // grammar only here; with block 6b on, the SLM is asked
        Assert.Null(intent.Args["app"]);
    }

    [Fact]
    public void Open_with_words_that_are_no_app_is_typed_in_a_text_field()
    {
        var (_, intent) = new Run().Say("open your heart | 0.95");
        Assert.Equal(IntentKind.Dictation, intent!.Kind);
    }

    [Fact]
    public void Fixed_args_come_from_the_command_data()
    {
        var (_, intent) = new Run().Say("scroll down | 0.95");

        Assert.Equal(IntentAction.Scroll, intent!.Action);
        Assert.Equal("down", intent.Args["direction"]!.GetValue<string>());
        Assert.False(intent.Args.ContainsKey("matched_phrase")); // no slot, so no matched_phrase (as in example D)
    }

    [Fact]
    public void Editing_commands_target_the_focused_field()
    {
        var (_, intent) = new Run().Say("delete that | 0.95");
        Assert.Equal(new IntentTarget("c4", "Message body", "Document", "Outlook"), intent!.Target);
    }

    [Fact]
    public void Bullet_list_start_next_and_exit()
    {
        var run = new Run(FakeApp.Word);
        var (_, start) = run.Say("start list | 0.95");
        Assert.Equal("* ", start!.Args["marker"]!.GetValue<string>());
        Assert.Equal("bullet", start.Args["new_list_state"]!.GetValue<string>());

        run.Screen.SetListState(ListState.Bullet); // Part 3 would report this after Part 4 typed the marker
        var (_, next) = run.Say("next item | 0.95");
        Assert.Equal(IntentAction.ListNext, next!.Action);
        Assert.Equal("", next.Args["marker"]!.GetValue<string>()); // Word continues the list on Enter

        var (_, end) = run.Say("exit list | 0.95");
        Assert.Equal(IntentAction.ListEnd, end!.Action);
        Assert.Equal("none", end.Args["new_list_state"]!.GetValue<string>());
    }

    [Fact]
    public void Numbered_list_in_plain_text_types_the_next_number()
    {
        var run = new Run(FakeApp.Word);
        run.Say("start numbered list | 0.95");
        var plain = run.Screen.Current with
        {
            ListState = ListState.Numbered,
            FocusedField = new FocusedField("Page 1 content", "Document", FieldKind.PlainText, false),
        };
        var speech = new FakeSpeechSource(new ScriptedClock(10_000)).Parse("next item | 0.95");
        var (_, next) = run.Process(speech, plain);

        Assert.Equal("2. ", next!.Args["marker"]!.GetValue<string>());
        Assert.Equal(2, next.Args["item_number"]!.GetValue<int>());
    }

    [Theory]
    [InlineData("click bold | 0.95")]
    [InlineData("press bold | 0.95")]
    [InlineData("click bold in word | 0.95")]
    public void Click_on_a_toggle_button_is_a_toggle(string line)
    {
        // Review issue 6 (suite F11, J09): Bold has the Toggle pattern, so a click flips it.
        var run = new Run(FakeApp.Word);
        run.Screen.SetFieldFocused(false);
        var (_, intent) = run.Say(line);

        Assert.Equal(IntentAction.Toggle, intent!.Action);
        Assert.Equal("Bold", intent.Target!.Name);
        Assert.Null(intent.Args["state"]); // flip
    }

    [Fact]
    public void Click_on_a_plain_button_stays_invoke()
    {
        var run = new Run();
        run.Screen.SetFieldFocused(false);
        var (_, intent) = run.Say("click send | 0.95");

        Assert.Equal(IntentAction.Invoke, intent!.Action);
    }

    [Fact]
    public void Matcher_is_replaceable()
    {
        var pipeline = new UnderstandPipeline(Run.Data, new ScriptedClock(10_000), matcher: new AlwaysBold());
        var screen = FakeScreenModel.Word(1, 0);
        var speech = new FakeSpeechSource(new ScriptedClock(10_000)).Parse("click whatever | 0.9");

        var (_, intent) = pipeline.Process(speech, screen);
        Assert.Equal("c2", intent!.Target!.ControlId);
    }

    private sealed class AlwaysBold : IControlMatcher
    {
        public IReadOnlyList<ControlScore> Rank(string spoken, IReadOnlyList<ControlInfo> controls) =>
            [new ControlScore(controls.Single(c => c.Name == "Bold"), 1.0)];
    }
}
