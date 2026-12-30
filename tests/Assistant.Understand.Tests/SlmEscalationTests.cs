using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>Block 6b with a fake SLM: when it is asked, the menu it picks from, and what its answer may become.</summary>
public class SlmEscalationTests
{
    private static Run CommandMode(FakeAssist assist, UnderstandData? data = null, FakeApp app = FakeApp.Outlook)
    {
        var run = new Run(app: app, assist: assist, data: data);
        run.Screen.SetFieldFocused(false);
        return run;
    }

    private static string? Reason(Intent intent) => intent.Args["reason"]?.GetValue<string>();

    private static string Rejected(Intent intent) => intent.Args["slm_rejected"]!.GetValue<string>();

    // ---- When it is asked ------------------------------------------------------------------

    [Fact]
    public async Task No_match_escalates_and_a_picked_command_runs()
    {
        var assist = FakeAssist.Picking("click Send");
        var (decision, intent) = await CommandMode(assist).SayAsync("please send this on its way | 0.95");

        // The commands alone first (Send is not there: 0), then the full menu.
        Assert.Equal([SlmAsk.PickCommand, SlmAsk.Pick], assist.Asks.Select(a => a.Ask));
        Assert.All(assist.Asks, ask => Assert.Equal("no_match", ask.Reason));
        Assert.All(assist.Asks, ask => Assert.Equal(1, ask.MaxTokens)); // one token: the menu number
        Assert.Equal(Mode.Command, decision.Mode);
        Assert.Equal(IntentKind.Command, intent!.Kind);
        Assert.Equal(IntentAction.Invoke, intent.Action);
        Assert.Equal("Send", intent.Target!.Name);
        Assert.Equal("slm", intent.Args["source"]!.GetValue<string>());
        Assert.Equal("fake-slm", intent.Args["model"]!.GetValue<string>());
        Assert.Equal(0.855, intent.Confidence); // speech 0.95 x the model's probability 0.9
    }

    [Fact]
    public async Task A_command_without_a_control_gets_its_target_and_args_from_commands_yaml()
    {
        var (_, intent) = await CommandMode(FakeAssist.Picking("scroll down")).SayAsync("show me what is lower down | 0.95");
        Assert.Equal(IntentAction.Scroll, intent!.Action);
        Assert.Equal("down", intent.Args["direction"]!.GetValue<string>());
        Assert.Null(intent.Args["amount"]);
        Assert.NotNull(intent.Target); // the focused window, as for "scroll down"
    }

    [Theory]
    [InlineData("go down five | 0.95", 5)]
    [InlineData("go down 12 | 0.95", 12)]
    public async Task An_amount_comes_from_the_words_heard(string line, int amount)
    {
        var (_, intent) = await CommandMode(FakeAssist.Picking("scroll down")).SayAsync(line);
        Assert.Equal(IntentAction.Scroll, intent!.Action);
        Assert.Equal(amount, intent.Args["amount"]!.GetValue<int>());
    }

    [Fact]
    public async Task An_app_item_asks_a_second_short_question_for_the_name()
    {
        // Obsidian is not in known_apps, so the words alone do not give the name.
        var assist = FakeAssist.Picking("switch to <app>", app: "Obsidian.");
        var (_, intent) = await CommandMode(assist).SayAsync("go over to obsidian | 0.95");

        Assert.Equal([SlmAsk.PickCommand, SlmAsk.AppName], assist.Asks.Select(a => a.Ask));
        Assert.Equal(IntentAction.SwitchApp, intent!.Action);
        Assert.Equal("Obsidian", intent.Args["app"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("get microsoft teams open again | 0.95", "open <app>", IntentAction.OpenApp, "microsoft teams")]
    [InlineData("get ms teams open again | 0.95", "open <app>", IntentAction.OpenApp, "teams")]
    [InlineData("bring whatsapp forward | 0.95", "switch to <app>", IntentAction.SwitchApp, "whatsapp")]
    public async Task A_known_app_in_the_words_is_the_app_without_a_second_question(string line, string label, IntentAction action, string app)
    {
        // Block 6b, 2026-12-10: the fine-tuned model on the iGPU answered "ChromeChristine" and
        // "TeamsTEAM", and the other-app guard rejected the pick.
        var assist = FakeAssist.Picking(label, app: "ChromeChristine");
        var (_, intent) = await CommandMode(assist).SayAsync(line);

        Assert.Equal([SlmAsk.PickCommand], assist.Asks.Select(a => a.Ask));
        Assert.Equal(IntentKind.Command, intent!.Kind);
        Assert.Equal(action, intent.Action);
        Assert.Equal(app, intent.Args["app"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_model_app_name_that_runs_on_is_cut_back_to_the_words()
    {
        var assist = FakeAssist.Picking("switch to <app>", app: "ObsidianNotes");
        var (_, intent) = await CommandMode(assist).SayAsync("go over to obsidian | 0.95");
        Assert.Equal(IntentAction.SwitchApp, intent!.Action);
        Assert.Equal("Obsidian", intent.Args["app"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("please open google chrome for me", "google chrome")]
    [InlineData("open microsoft teams", "microsoft teams")]
    [InlineData("open notepad plus plus", "notepad plus plus")]
    [InlineData("move this from chrome to edge", null)]    // two apps: the model decides
    [InlineData("open obsidian", null)]                    // not a known app
    [InlineData("please open notepad plus for me", null)]  // the start of "notepad plus plus", not Notepad
    public void App_from_words_finds_one_named_app(string heard, string? app) =>
        Assert.Equal(app, new Run().Pipeline.Escalation.AppFromWords(heard));

    [Theory]
    [InlineData("ChromeChristine", "please open google chrome for me", "Chrome")]
    [InlineData("TeamsTEAM", "please open ms teams for me", "Teams")]
    [InlineData("Outlook-lookahead", "bring outlook forward", "Outlook")]
    [InlineData("DiscordDropbox", "kindly open discord", "Discord")]
    [InlineData("Storefront", "bring the store forward", "Store")]
    [InlineData("Microsoft Store", "bring the store forward", "Microsoft Store")] // a known app whole
    [InlineData("Notepad++", "please open notepad plus for me", "Notepad++")]    // the words back it up whole
    [InlineData("PowerPoint", "flip to ppt", "PowerPoint")]                       // nothing to cut back to
    [InlineData("Obsidian", "open obsidian", "Obsidian")]
    public void A_run_on_app_name_is_cut_back(string answer, string heard, string expected) =>
        Assert.Equal(expected, new Run().Pipeline.Escalation.CleanAppName(answer, heard));

    [Theory]
    [InlineData("take me back | 0.95", "go back", IntentAction.GoBack)]
    [InlineData("shut this window | 0.95", "close window", IntentAction.CloseWindow)]
    [InlineData("get rid of this window | 0.95", "close window", IntentAction.CloseWindow)]
    [InlineData("take me to what is lower down | 0.95", "scroll down", IntentAction.Scroll)]
    public async Task Command_verbs_the_grammar_lacks_reach_the_slm(string line, string label, IntentAction action)
    {
        var assist = FakeAssist.Picking(label);
        var (_, intent) = await CommandMode(assist).SayAsync(line);
        // A command without a control: picked from the short menu, one question.
        Assert.Equal(SlmAsk.PickCommand, Assert.Single(assist.Asks).Ask);
        Assert.Equal(IntentKind.Command, intent!.Kind);
        Assert.Equal(action, intent.Action);
        Assert.Equal("slm", intent.Args["source"]!.GetValue<string>());
    }

    [Fact]
    public async Task An_unsure_pick_from_the_commands_alone_asks_the_full_menu()
    {
        // Real screens: the short menu is sure of plain commands, the full one often not.
        var assist = new FakeAssist(r => r.Ask == SlmAsk.PickCommand
            ? new SlmReply(FakeAssist.Number(r, "scroll down").ToString(), 0.42)
            : new SlmReply(FakeAssist.Number(r, "scroll down").ToString(), 0.9));
        var (_, intent) = await CommandMode(assist).SayAsync("take me to what is lower down | 0.95");

        Assert.Equal([SlmAsk.PickCommand, SlmAsk.Pick], assist.Asks.Select(a => a.Ask));
        Assert.Equal(IntentAction.Scroll, intent!.Action);
        Assert.Equal(0.855, intent.Confidence); // the full menu's answer
    }

    [Theory]
    [InlineData("0")]
    [InlineData("none")]
    [InlineData("down")]
    public async Task No_pick_from_the_commands_alone_asks_the_full_menu(string answer)
    {
        var assist = new FakeAssist(r => r.Ask == SlmAsk.PickCommand ? new SlmReply(answer, 0.9) : new SlmReply(FakeAssist.Number(r, "click Send").ToString(), 0.9));
        var (_, intent) = await CommandMode(assist).SayAsync("hit the button that sends it | 0.95");

        Assert.Equal([SlmAsk.PickCommand, SlmAsk.Pick], assist.Asks.Select(a => a.Ask));
        Assert.Equal("Send", intent!.Target!.Name);
    }

    [Fact]
    public async Task An_app_name_the_grammar_does_not_know_goes_to_the_slm()
    {
        var assist = FakeAssist.Picking("open <app>", app: "Obsidian");
        var (_, intent) = await CommandMode(assist).SayAsync("open obsidian | 0.95");
        Assert.Equal([SlmAsk.PickCommand, SlmAsk.AppName], assist.Asks.Select(a => a.Ask));
        Assert.Equal(IntentAction.OpenApp, intent!.Action);
        Assert.Equal("Obsidian", intent.Args["app"]!.GetValue<string>());
    }

    [Fact]
    public async Task An_app_item_without_an_app_name_is_rejected()
    {
        var assist = FakeAssist.Picking("switch to <app>", app: null);
        var (_, intent) = await CommandMode(assist).SayAsync("go over to obsidian | 0.95");
        Assert.Equal(SlmEscalation.ReasonInvalid, Reason(intent!));
        Assert.Contains("without an app name", Rejected(intent!));
    }

    [Theory]
    [InlineData("thanks for the update | 0.95")]   // the pre-filter: no action word, no control word
    [InlineData("please send this on its way | 0.55 | hands_free")] // the words may be wrong
    [InlineData("please send this on its way | 0.05")]             // with the talk key held too
    [InlineData("next item | 0.95")]               // not_valid_in_state is a deliberate no
    [InlineData("click send | 0.95")]              // the grammar already succeeded
    public async Task These_never_reach_the_slm(string line)
    {
        var assist = FakeAssist.Picking("click Send");
        var (_, intent) = await CommandMode(assist).SayAsync(line);
        Assert.Empty(assist.Asks);
        Assert.Null(intent!.Args["source"]);
    }

    [Fact]
    public async Task Dictation_never_reaches_the_slm()
    {
        var assist = FakeAssist.Picking("click Send");
        var (decision, intent) = await new Run(assist: assist).SayAsync("please send it the report | 0.95");
        Assert.Equal(Mode.Dictation, decision.Mode);
        Assert.Equal(IntentKind.Dictation, intent!.Kind);
        Assert.Empty(assist.Calls); // not even a prewarm: a text field has focus
    }

    [Fact]
    public async Task Sleep_never_reaches_the_slm()
    {
        var assist = FakeAssist.Picking("click Send");
        var run = CommandMode(assist);
        await run.SayAsync("go to sleep | 0.95");
        var (decision, intent) = await run.SayAsync("please send this on its way | 0.95");
        Assert.Equal(Mode.Sleep, decision.Mode);
        Assert.Null(intent);
        Assert.Empty(assist.Asks);
    }

    [Fact]
    public async Task Unavailable_or_switched_off_means_grammar_only()
    {
        var down = FakeAssist.Picking("click Send");
        down.IsAvailable = false;
        var (_, intent) = await CommandMode(down).SayAsync("please send this on its way | 0.95");
        Assert.Empty(down.Calls);
        Assert.Equal("no_match", Reason(intent!));
        Assert.Null(intent!.Args["source"]);

        var off = FakeAssist.Picking("click Send");
        var run = CommandMode(off);
        run.Pipeline.Escalation.Enabled = false;
        await run.SayAsync("please send this on its way | 0.95");
        Assert.Empty(off.Calls);
    }

    [Theory]
    [InlineData("thanks for the update | 0.95", "no action word and no on-screen control name in the words")]
    [InlineData("please send this on its way | 0.55 | hands_free", "speech confidence 0.55 is below slm.min_confidence 0.60")]
    [InlineData("please send this on its way | 0.05", "speech confidence 0.05 is below thresholds.held_ask_from 0.30")]
    [InlineData("next item | 0.95", "grammar reason not_valid_in_state is not sent to the model")]
    [InlineData("click send | 0.95", "the grammar matched")]
    public async Task Each_intent_not_sent_to_the_model_says_why(string line, string why)
    {
        var run = CommandMode(FakeAssist.Picking("click Send"));
        var reasons = new List<string>();
        run.Pipeline.Escalation.NotAsked += (_, reason) => reasons.Add(reason);

        await run.SayAsync(line);

        Assert.Equal([why], reasons);
    }

    [Fact]
    public async Task Why_not_names_a_stopped_model_dictation_and_slm_off()
    {
        var down = FakeAssist.Picking("click Send");
        down.IsAvailable = false;
        Assert.Equal("the model is not running", await WhyNot(CommandMode(down), "please send this on its way | 0.95"));

        var off = CommandMode(FakeAssist.Picking("click Send"));
        off.Pipeline.Escalation.Enabled = false;
        Assert.Equal("6b is off (:slm off)", await WhyNot(off, "please send this on its way | 0.95"));

        Assert.Equal("dictation, not a command", await WhyNot(new Run(assist: FakeAssist.Picking("click Send")), "please send it the report | 0.95"));

        static async Task<string?> WhyNot(Run run, string line)
        {
            string? why = null;
            run.Pipeline.Escalation.NotAsked += (_, reason) => why = reason;
            await run.SayAsync(line);
            return why;
        }
    }

    [Fact]
    public async Task An_intent_sent_to_the_model_raises_no_reason()
    {
        var run = CommandMode(FakeAssist.Picking("click Send"));
        var reasons = new List<string>();
        run.Pipeline.Escalation.NotAsked += (_, reason) => reasons.Add(reason);

        var (_, intent) = await run.SayAsync("please send this on its way | 0.95");

        Assert.Equal("slm", intent!.Args["source"]!.GetValue<string>());
        Assert.Empty(reasons);
    }

    [Fact]
    public void Pre_filter_lets_through_action_words_and_control_words()
    {
        var run = new Run();
        var e = run.Pipeline.Escalation;
        Assert.True(e.PassesPreFilter("please send it", run.Screen.Current));          // action word
        Assert.True(e.PassesPreFilter("the attachment thing", run.Screen.Current)); // close to "Attach"
        Assert.True(e.PassesPreFilter("silence everything", run.Screen.Current));   // starts with a goal verb
        Assert.True(e.PassesPreFilter("stop playing", run.Screen.Current));         // starts with a step the planner can write
        Assert.True(e.PassesPreFilter("screenshot please", run.Screen.Current));
        Assert.False(e.PassesPreFilter("thanks for the update", run.Screen.Current));
    }

    // ---- What its answer may become ----------------------------------------------------------

    // ---- The other-app guard ------------------------------------------------------------------

    [Fact]
    public async Task A_pick_when_the_words_name_another_app_is_rejected()
    {
        // In Outlook the menu holds Outlook's Send: picking it for "on whatsapp" sends the wrong message.
        var assist = FakeAssist.Picking("click Send", probability: 0.98);
        var (_, intent) = await CommandMode(assist).SayAsync("click send on whatsapp | 0.95");

        Assert.Equal([SlmAsk.PickCommand, SlmAsk.Pick], assist.Asks.Select(a => a.Ask));
        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(SlmEscalation.ReasonOtherApp, Reason(intent));
        Assert.Contains("whatsapp", Rejected(intent));
        Assert.Equal("slm", intent.Args["source"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("send it on outlook | 0.95")]          // the focused app
    [InlineData("hit send in microsoft outlook | 0.95")]
    public async Task Naming_the_focused_app_passes(string line)
    {
        var (_, intent) = await CommandMode(FakeAssist.Picking("click Send")).SayAsync(line);
        Assert.Equal(IntentKind.Command, intent!.Kind);
        Assert.Equal("Send", intent.Target!.Name);
    }

    [Fact]
    public async Task Switching_to_the_app_named_passes()
    {
        var assist = FakeAssist.Picking("switch to <app>", app: "WhatsApp");
        var (_, intent) = await CommandMode(assist).SayAsync("whatsapp is where i want to be | 0.95"); // "go over to WhatsApp" is read from the words
        Assert.Equal(IntentAction.SwitchApp, intent!.Action);
    }

    [Fact]
    public async Task Switching_to_a_different_app_than_the_one_named_is_rejected()
    {
        // Two apps named, so the model names one; WhatsApp is then named but neither focused nor picked.
        var assist = FakeAssist.Picking("switch to <app>", app: "Teams");
        var (_, intent) = await CommandMode(assist).SayAsync("go from teams over to whatsapp | 0.95");
        Assert.Equal([SlmAsk.PickCommand, SlmAsk.AppName], assist.Asks.Select(a => a.Ask));
        Assert.Equal(SlmEscalation.ReasonOtherApp, Reason(intent!));
    }

    [Fact]
    public void A_packaged_app_named_in_its_own_window_passes()
    {
        // Calculator runs in ApplicationFrameHost: the focused app is "Application Frame Host",
        // the title is "Calculator" (2026-12-09: "close calculator" was rejected).
        var run = new Run();
        var screen = run.Screen.Current with { FocusedApp = new FocusedApp("ApplicationFrameHost.exe", "Application Frame Host", "Calculator") };
        var close = new SlmResponse("command", [new SlmStep("close_window", null, new JsonObject())], null, [], 0.9);

        Assert.Null(run.Pipeline.Escalation.OtherApp("close calculator", screen, close));
        Assert.Equal("outlook", run.Pipeline.Escalation.OtherApp("close outlook", screen, close));
    }

    [Fact]
    public void An_app_named_at_the_end_of_the_window_title_is_the_focused_app()
    {
        // Paint's file description cannot be read: the focused app was "mspaint.exe" (2026-12-10).
        var run = new Run();
        var screen = run.Screen.Current with { FocusedApp = new FocusedApp("mspaint.exe", "mspaint.exe", "Untitled - Paint") };
        var close = new SlmResponse("command", [new SlmStep("close_window", null, new JsonObject())], null, [], 0.9);

        Assert.Null(run.Pipeline.Escalation.OtherApp("close ms paint", screen, close));
        Assert.Equal("outlook", run.Pipeline.Escalation.OtherApp("close outlook", screen, close));
    }

    [Fact]
    public void Risk_words_for_block_9_are_in_understand_yaml()
    {
        Assert.Superset(
            new HashSet<string> { "send", "delete", "remove", "discard", "pay", "buy", "submit", "sign out" },
            Run.Data.Config.RiskWords.ToHashSet());
    }

    [Fact]
    public async Task Zero_is_a_silent_not_a_command()
    {
        var (_, intent) = await CommandMode(FakeAssist.NotACommand()).SayAsync("send my love to everyone | 0.95");
        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(SlmEscalation.ReasonNotACommand, Reason(intent));
        Assert.Null(intent.Args["question"]);
        Assert.Null(intent.Target);
    }

    [Fact]
    public async Task None_written_as_a_word_is_also_not_a_command()
    {
        var (_, intent) = await CommandMode(FakeAssist.Saying("none", 0.46)).SayAsync("send my love to everyone | 0.95");
        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(SlmEscalation.ReasonNotACommand, Reason(intent));
    }

    [Fact]
    public async Task A_pick_the_model_found_unlikely_is_a_silent_kind_none()
    {
        var (_, intent) = await CommandMode(FakeAssist.Picking("click Send", probability: 0.33)).SayAsync("click over there | 0.95");
        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(SlmEscalation.ReasonNotConfident, Reason(intent));
        Assert.Null(intent.Args["slm_rejected"]);
    }

    [Fact]
    public async Task A_runtime_without_probabilities_counts_every_pick_as_sure()
    {
        var assist = new FakeAssist(r => new SlmReply(FakeAssist.Number(r, "click Send").ToString(), null));
        var (_, intent) = await CommandMode(assist).SayAsync("please send this on its way | 0.95");
        Assert.Equal(IntentAction.Invoke, intent!.Action);
        Assert.Equal(0.95, intent.Confidence);
    }

    [Theory]
    [InlineData("99", "pick 99 is not on the menu")]
    [InlineData("Applying the rules, 6", "is not a menu number")]
    [InlineData("", "is not a menu number")]
    public async Task Answers_that_are_not_on_the_menu_are_rejected(string text, string why)
    {
        var (_, intent) = await CommandMode(FakeAssist.Saying(text)).SayAsync("please send this on its way | 0.95");

        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(IntentAction.None, intent.Action);
        Assert.Equal(SlmEscalation.ReasonInvalid, Reason(intent));
        Assert.Equal("no_match", intent.Args["grammar_reason"]!.GetValue<string>());
        Assert.Contains(why, Rejected(intent));
    }

    [Fact]
    public async Task Text_after_the_number_is_ignored()
    {
        var assist = new FakeAssist(r => new SlmReply($"{FakeAssist.Number(r, "click Send")}. click Send", 0.9));
        var (_, intent) = await CommandMode(assist).SayAsync("please send this on its way | 0.95");
        Assert.Equal("Send", intent!.Target!.Name);
    }

    /// <summary>Several picks: kept for an answer format that names more than one number.</summary>
    [Fact]
    public void Several_picks_become_a_clarify_or_a_plan_or_are_rejected()
    {
        var run = new Run();
        run.Screen.SetFieldFocused(false);
        var e = run.Pipeline.Escalation;
        var menu = e.Prompt.Menu(run.Screen.Current);
        int N(string label) => menu.Single(i => i.Label == label).Number;

        var clarify = e.Translate(new SlmAnswer("clarify", [N("click Send"), N("go to Sent Items")], null, null, 0.6), menu, out _)!;
        Assert.Equal("Did you mean click Send, or go to Sent Items?", clarify.Question);
        Assert.Equal(["c1", "c3"], clarify.Options.Select(o => o.ControlId));

        var plan = e.Translate(new SlmAnswer("plan", [N("click Attach File"), N("scroll down")], null, null, 0.8), menu, out _)!;
        Assert.Equal(["invoke", "scroll"], plan.Steps.Select(s => s.Action));

        string? Problem(SlmAnswer a) { e.Translate(a, menu, out var p); return p ?? e.Validate(e.Translate(a, menu, out _)!, run.Screen.Current); }
        Assert.Contains("fewer than 2", Problem(new SlmAnswer("clarify", [N("click Send")], null, null, 0.9)));
        Assert.Contains("without a control", Problem(new SlmAnswer("clarify", [N("scroll up"), N("scroll down")], null, null, 0.9)));
        Assert.Contains("the same pick twice", Problem(new SlmAnswer("plan", [N("go back"), N("go back")], null, null, 0.9)));
        Assert.Contains("command with 2 picks", Problem(new SlmAnswer("command", [1, 2], null, null, 0.9)));
        Assert.Contains("from the old window",
            Problem(new SlmAnswer("plan", [N("switch to <app>"), N("click Send")], "WhatsApp", null, 0.9)));
    }

    /// <summary>The menu only holds valid choices, but the old checks still run on what a pick becomes.</summary>
    [Theory]
    [InlineData("format_disk", "c1", "{}", "not in commands.yaml")]
    [InlineData("invoke", "c99", "{}", "not an enabled control")]
    [InlineData("toggle", "c1", "{}", "needs pattern toggle")]
    [InlineData("invoke", null, "{}", "needs a control")]
    [InlineData("undo", "c1", "{}", "takes no control")]
    [InlineData("scroll", null, "{\"direction\":\"sideways\"}", "are not one of")]
    [InlineData("scroll", null, "{\"direction\":\"down\",\"amount\":5000}", "not 1 to 999")]
    public void Validation_still_rejects_invented_or_wrong_steps(string action, string? control, string args, string why)
    {
        var run = new Run();
        var response = new SlmResponse("command", [new SlmStep(action, control, JsonNode.Parse(args)!.AsObject())], null, [], 0.9);
        Assert.Contains(why, run.Pipeline.Escalation.Validate(response, run.Screen.Current));
    }

    // ---- Failures never hang or lose the command --------------------------------------------

    [Fact]
    public async Task A_slow_model_times_out_and_the_grammar_result_stands()
    {
        var fast = Run.Data with { Config = Run.Data.Config with { Slm = Run.Data.Config.Slm with { TimeoutMs = 150 } } };
        var assist = FakeAssist.Picking("click Send");
        assist.Delay = TimeSpan.FromSeconds(10);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var (_, intent) = await CommandMode(assist, fast).SayAsync("please send this on its way | 0.95");

        Assert.True(watch.ElapsedMilliseconds < 3000, $"took {watch.ElapsedMilliseconds} ms");
        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(SlmEscalation.ReasonUnavailable, Reason(intent));
        Assert.Equal("please send this on its way", intent.Args["heard"]!.GetValue<string>());
        Assert.Equal("fake-slm", intent.Args["model"]!.GetValue<string>()); // named even with no answer
    }

    [Fact]
    public async Task No_answer_falls_back_to_kind_none()
    {
        var (_, intent) = await CommandMode(new FakeAssist(_ => null)).SayAsync("please send this on its way | 0.95");
        Assert.Equal(SlmEscalation.ReasonUnavailable, Reason(intent!));
    }

    [Fact]
    public async Task A_command_from_the_slm_counts_as_a_recent_command()
    {
        var assist = FakeAssist.Picking("click Send");
        var run = CommandMode(assist);
        await run.SayAsync("click attach file | 0.95");
        await run.SayAsync("please send this on its way | 0.95");
        await run.SayAsync("please send it again | 0.95");
        Assert.Contains("RECENT COMMANDS: invoke Attach File; invoke Send", assist.Asks[^1].UserPrompt); // the third utterance's
    }

    // ---- Prewarm -----------------------------------------------------------------------------

    [Fact]
    public async Task Prewarm_sends_the_screen_part_once_per_menu_and_the_ask_starts_with_it()
    {
        var assist = FakeAssist.Picking("click Send");
        var run = CommandMode(assist);
        var e = run.Pipeline.Escalation;

        await e.Prewarm(run.Screen.Current, run.Pipeline.State);
        await e.Prewarm(run.Screen.Current, run.Pipeline.State); // same menu: not sent again
        var prewarm = Assert.Single(assist.Calls);
        Assert.Equal(SlmAsk.Prewarm, prewarm.Ask);
        Assert.Equal(1, prewarm.MaxTokens);

        await run.SayAsync("please send this on its way | 0.95");
        Assert.Equal([SlmAsk.PickCommand, SlmAsk.Pick], assist.Asks.Select(a => a.Ask));
        var (commandsAlone, full) = (assist.Asks[0], assist.Asks[1]);
        Assert.Equal(prewarm.SystemPrompt, full.SystemPrompt);
        Assert.StartsWith(prewarm.UserPrompt, full.UserPrompt); // what the server read is reused
        Assert.EndsWith("HEARD: \"please send this on its way\"\n", full.UserPrompt);
        // The short menu is the full menu's first items: the prewarm covers it up to its last item.
        Assert.Equal(prewarm.SystemPrompt, commandsAlone.SystemPrompt);
        var screenPart = commandsAlone.UserPrompt[..commandsAlone.UserPrompt.IndexOf("RECENT COMMANDS", StringComparison.Ordinal)];
        Assert.StartsWith(screenPart, prewarm.UserPrompt);
        Assert.EndsWith("HEARD: \"please send this on its way\"\n", commandsAlone.UserPrompt);

        run.Screen.Focus(FakeApp.Word);
        run.Screen.SetFieldFocused(false);
        await e.Prewarm(run.Screen.Current, run.Pipeline.State); // a new menu: sent
        Assert.Equal(2, assist.Calls.Count(c => c.Ask == SlmAsk.Prewarm));
    }

    [Fact]
    public async Task Prewarm_only_in_command_mode_and_with_a_model()
    {
        var assist = FakeAssist.Picking("click Send");
        var run = new Run(assist: assist); // a text field has focus: dictation
        await run.Pipeline.Escalation.Prewarm(run.Screen.Current, run.Pipeline.State);
        Assert.Empty(assist.Calls);

        var down = FakeAssist.Picking("click Send");
        down.IsAvailable = false;
        var r2 = CommandMode(down);
        await r2.Pipeline.Escalation.Prewarm(r2.Screen.Current, r2.Pipeline.State);
        Assert.Empty(down.Calls);
    }

    [Fact]
    public async Task Speech_starting_prewarms_through_the_service()
    {
        var assist = FakeAssist.Picking("click Send");
        var clock = new SystemClock();
        var screen = new FakeScreenModel(clock);
        screen.SetFieldFocused(false);
        var speech = new FakeSpeechSource(clock);
        var pipeline = new UnderstandPipeline(Run.Data, clock, assist: assist);
        using var service = new UnderstandService(speech, screen, pipeline);

        speech.Emit("please send this on its way | 0.95"); // a partial, then the final
        // The prewarm runs in the background and is never waited for.
        Assert.True(SpinWait.SpinUntil(() => { lock (assist.Calls) return assist.Calls.Any(c => c.Ask == SlmAsk.Prewarm); }, 2000));
        Assert.Contains(assist.Calls, c => c.Ask == SlmAsk.Pick);
    }

    // ---- The menu and the prompt -------------------------------------------------------------

    private static IReadOnlyList<string> MenuLabels(ScreenSnapshot screen) =>
        new Run().Pipeline.Escalation.Prompt.Menu(screen).Select(i => i.Label).ToList();

    [Fact]
    public void Menu_has_one_item_per_usable_control_and_the_commands_without_one()
    {
        var run = new Run();
        run.Screen.SetFieldFocused(false);
        var labels = MenuLabels(run.Screen.Current);

        Assert.Contains("click Send", labels);
        Assert.Contains("click Attach File", labels);
        Assert.Contains("expand Attach File", labels);       // Attach File has expand_collapse
        Assert.DoesNotContain("click Sent Items", labels);   // a tree item has no invoke pattern
        Assert.Contains("go to Sent Items", labels);
        Assert.Contains("scroll down", labels);
        Assert.Contains("switch to <app>", labels);
        Assert.Contains("close window", labels);
        Assert.Equal(labels.Count, labels.Distinct().Count());
    }

    [Fact]
    public void Menu_leaves_out_excluded_commands_and_ones_not_valid_now()
    {
        var run = new Run();
        run.Screen.SetFieldFocused(false);
        var labels = MenuLabels(run.Screen.Current);

        Assert.DoesNotContain("pause listening", labels);   // slm.menu_exclude
        Assert.DoesNotContain("command mode", labels);
        Assert.DoesNotContain("next item", labels);         // not valid with no list
        Assert.DoesNotContain("new line", labels);          // acts on a field, and none has focus
        Assert.DoesNotContain(labels, l => l.Contains("wake up"));   // sleep mode only

        run.Screen.SetFieldFocused(true);
        run.Screen.SetListState(ListState.Bullet);
        var inList = MenuLabels(run.Screen.Current);
        Assert.Contains("next item", inList);
        Assert.Contains("new line", inList);
    }

    [Fact]
    public void Menu_puts_the_commands_without_a_control_first()
    {
        // Block 6b: on a full screen the control items run to about 100; with them first, scroll
        // down was item 94-106 and the model was rarely sure of it (Chrome, Claude: p 0.14-0.31).
        var run = new Run();
        run.Screen.SetFieldFocused(false);
        var controls = Enumerable.Range(1, 50)
            .Select(i => new ControlInfo($"x{i}", $"Button {i}", "Button", $"B{i}", [i * 10, 0, 10, 10], [ControlPattern.Invoke], true))
            .ToList();
        var menu = run.Pipeline.Escalation.Prompt.Menu(run.Screen.Current with { Controls = controls });

        var firstControl = menu.First(i => i.Control is not null).Number;
        Assert.All(menu.Where(i => i.Control is null), i => Assert.True(i.Number < firstControl, $"{i.Label} is item {i.Number}"));
        // Before all 50 controls, not after them (item 11 of 14 commands since maximise and restore
        // window were added; a fixed "item 10 or less" broke on that).
        var scrollDown = menu.Single(i => i.Label == "scroll down").Number;
        Assert.True(scrollDown < firstControl, $"scroll down is item {scrollDown}, the first control is item {firstControl}");
        Assert.Equal(Enumerable.Range(1, menu.Count), menu.Select(i => i.Number));
        // Within each group, commands.yaml order, as before.
        Assert.True(menu.Single(i => i.Label == "scroll up").Number < menu.Single(i => i.Label == "scroll down").Number);
        Assert.True(menu.Single(i => i.Label == "click Button 1").Number < menu.Single(i => i.Label == "click Button 2").Number);
    }

    [Fact]
    public void Menu_never_offers_a_password_field_and_at_most_max_controls()
    {
        var run = new Run();
        var controls = Enumerable.Range(1, 60)
            .Select(i => new ControlInfo($"x{i}", $"Button {i}", "Button", $"B{i}", [i * 10, 0, 10, 10], [ControlPattern.Invoke], true))
            .Append(new ControlInfo("pw", "Password", "Edit", "Pwd", [0, 0, 10, 10], [ControlPattern.Invoke], true))
            .ToList();
        var screen = run.Screen.Current with { Controls = controls };
        var prompt = run.Pipeline.Escalation.Prompt;

        Assert.Equal(50, prompt.Controls(screen).Count);
        var menu = prompt.Menu(screen);
        Assert.DoesNotContain(menu, i => i.Control?.Id == "pw");
        Assert.Equal(50, menu.Count(i => i.Spec.Wire == "invoke"));
        Assert.Equal(Enumerable.Range(1, menu.Count), menu.Select(i => i.Number));

        var user = prompt.User("please send it", menu, screen, run.Pipeline.State);
        Assert.Contains("1. open <app>", user);
        Assert.Contains("click Button 1", user);
        Assert.True(user.IndexOf("MENU:", StringComparison.Ordinal) < user.IndexOf("RECENT COMMANDS", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("6", 6)]
    [InlineData(" 12", 12)]
    [InlineData("6Applying the rules", 6)]
    [InlineData("0", 0)]
    [InlineData("click Send (6)", null)]
    [InlineData("", null)]
    [InlineData("none", 0)] // Phi-4-mini on "hello hello hello", 2026-12-09
    [InlineData(" None.", 0)]
    [InlineData("nothing", 0)]
    [InlineData("nonexistent", null)]
    public void Menu_number_is_read_from_the_start_of_the_answer(string text, int? number) =>
        Assert.Equal(number, SlmText.MenuNumber(text));

    [Theory]
    [InlineData("WhatsApp.", "WhatsApp")]
    [InlineData("\"Visual Studio Code\"\nIt is an editor.", "Visual Studio Code")]
    [InlineData("  ", null)]
    public void App_name_is_cleaned(string text, string? app) => Assert.Equal(app, SlmText.AppName(text));

    [Fact]
    public void Model_id_is_found_from_the_alias_and_localhost_becomes_127_0_0_1()
    {
        Assert.Equal("Phi-4-mini-instruct-generic-gpu",
            OpenAiCompatibleAssist.PickModel(["qwen2.5-0.5b", "Phi-4-mini-instruct-generic-gpu"], "phi-4-mini"));
        Assert.Null(OpenAiCompatibleAssist.PickModel(["qwen2.5-0.5b"], "phi-4-mini"));
        Assert.Equal("http://127.0.0.1:8000/v1", OpenAiCompatibleAssist.Ipv4("http://localhost:8000/v1"));
        Assert.Equal("http://localhostess:8000/v1", OpenAiCompatibleAssist.Ipv4("http://localhostess:8000/v1"));
    }

    // OVMS answers /v1/models at once, with an empty list until the model has loaded (a few s on
    // the GPU), and 404 for a question meanwhile: empty is "still loading", not up.
    [Theory]
    [InlineData("""{"data":[],"object":"list"}""", false)]
    [InlineData("""{"data":[{"id":"OpenVINO/Phi-4-mini-instruct-int4-ov"}],"object":"list"}""", true)]
    public async Task A_server_that_lists_no_model_yet_is_still_loading(string models, bool available)
    {
        using var assist = new OpenVinoAssist(Run.Data.Config.Slm, new ModelsHandler(models));

        Assert.Equal(available, await assist.WaitForCheckAsync(TimeSpan.FromSeconds(5)));
        if (available) Assert.Equal("OpenVINO/Phi-4-mini-instruct-int4-ov", assist.Model);
        else Assert.Contains("still loading", assist.LastError);
    }

    private sealed class ModelsHandler(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") });
    }
}
