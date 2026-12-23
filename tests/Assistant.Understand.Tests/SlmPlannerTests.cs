using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// Block 6b as a planner with a FIFO queue (slm.mode planner, the redesign of 10 Dec 2026): a
/// dozen typed step tools, the whole request planned at once and read back in one question, each
/// step bound to a fresh screen when its turn comes, one repair on a failed step, then stop.
/// </summary>
public class SlmPlannerTests
{
    /// <summary>Answers each request in turn and keeps the prompts.</summary>
    private sealed class Answers(params SlmToolCall[][] rounds) : ILanguageAssist
    {
        private int _next;
        public List<string> Prompts { get; } = [];
        public JsonArray? Tools { get; private set; }
        public bool IsAvailable => true;
        public string Model => "fake-qwen3";
        public bool SupportsTools => true;
        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => Task.FromResult<SlmReply?>(new SlmReply("0", 0.9));

        public Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            if (request.Prewarm) return Task.FromResult<SlmToolReply?>(new SlmToolReply([], ""));
            Prompts.Add(request.UserPrompt);
            Tools = request.Tools;
            var calls = _next < rounds.Length ? rounds[_next++] : [];
            return Task.FromResult<SlmToolReply?>(new SlmToolReply(calls, calls.Length == 0 ? "none" : ""));
        }
    }

    private static SlmToolCall Call(string name, string arguments = "{}") => SlmTools.Call(name, JsonValue.Create(arguments));

    private static async Task<(Run Run, Intent Intent)> Say(Answers assist, string line, FakeApp app = FakeApp.Outlook, UnderstandData? data = null)
    {
        var run = new Run(app: app, assist: assist, data: data);
        run.Screen.SetFieldFocused(false);
        var speech = new FakeSpeechSource(new ScriptedClock(10_000)).Parse(line);
        var results = await run.Pipeline.ProcessAllAsync(speech, run.Screen.Current);
        var intent = Assert.Single(results).intent!;
        ContractSchema.AssertValid(intent);
        return (run, intent);
    }

    private static ActionResult Result(Intent intent, ActionStatus status, string? error = null) => new()
    {
        TMs = 20_000, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = intent.SnapshotId,
        Action = intent.Action, Target = intent.Target, Status = status, Verified = null, Method = ExecMethod.Keyboard,
        StateBefore = null, StateAfter = null, Error = error, Sensitive = false, Say = null, Undo = null, ExecMs = 1, VerifyMs = 0,
    };

    private static async Task<PlanNext> Next(Run run, Intent after, ActionStatus status = ActionStatus.Done, FakeApp? now = null, bool field = true, string? error = null)
    {
        if (now is { } app) run.Screen.Focus(app);
        run.Screen.SetFieldFocused(field);
        var next = await run.Pipeline.NextStepAsync(Result(after, status, error), run.Screen.Current);
        foreach (var i in next.Intents) ContractSchema.AssertValid(i);
        return next;
    }

    private static string? Text(Intent intent, string key) => intent.Args[key]?.GetValue<string>();

    private static int? Int(Intent intent, string key) => intent.Args[key]?.GetValue<int>();

    // ---- Planning ------------------------------------------------------------------------------

    [Fact]
    public void Understand_yaml_plans_by_default()
    {
        Assert.Equal(["qwen3.5-4b", "qwen3-4b"], Run.Data.Config.Slm.ToolModels); // one model by default (17 Dec 2026: two models measured mixed)
        Assert.True(Run.Data.Config.Slm.MaxPlanSteps >= 8);
    }

    [Fact]
    public async Task A_natural_request_becomes_a_plan_read_back_in_one_question()
    {
        var assist = new Answers([
            Call("open_app", """{"app":"notepad"}"""),
            Call("type_text", """{"text":"hello world"}"""),
            Call("press_keys", """{"keys":"ctrl+s"}"""),
        ]);
        var (_, first) = await Say(assist, "could you pop open notepad write hello world and then save it | 0.95");

        Assert.Equal(IntentKind.Command, first.Kind);
        Assert.Equal(IntentAction.OpenApp, first.Action);
        Assert.Equal("notepad", Text(first, "app"));
        Assert.Equal("slm", Text(first, "source"));
        Assert.Equal("planner", Text(first, "slm_mode"));
        Assert.Equal(1, Int(first, SlmEscalation.PlanStepArg));
        Assert.Equal(3, Int(first, SlmEscalation.PlanStepsArg));
        Assert.Equal(first.IntentId, Int(first, SlmEscalation.PlanIdArg));
        Assert.Equal("Open notepad, type “hello world”, then press Ctrl+S", Text(first, SlmEscalation.ReadBackArg));
        Assert.Equal(0.95, first.Confidence, 3);
    }

    [Fact]
    public async Task The_planner_sees_control_names_and_the_step_tools_not_control_ids()
    {
        var assist = new Answers([Call("click", """{"name":"Send"}""")]);
        await Say(assist, "go ahead and hit send | 0.95");

        var prompt = Assert.Single(assist.Prompts);
        Assert.Contains("STATE: app Outlook", prompt);
        Assert.Contains("button \"Send\"", prompt);
        Assert.DoesNotContain("c1:", prompt);
        var names = assist.Tools!.Select(t => t!["function"]!["name"]!.GetValue<string>()).ToList();
        Assert.Equal(["open_app", "window", "click", "focus_field", "type_text", "press_keys", "go_to_website", "search_page", "scroll", "select_all", "format", "ask_user", "system_get", "system_set", "open"], names.Take(15));
    }

    [Fact]
    public async Task Click_by_name_is_bound_to_this_screens_control()
    {
        var assist = new Answers([Call("click", """{"name":"send button"}""")]);
        var (_, intent) = await Say(assist, "go ahead and hit the send button | 0.95");

        Assert.Equal(IntentAction.Invoke, intent.Action);
        Assert.Equal("c1", intent.Target!.ControlId);
        Assert.Equal("Send", intent.Target.Name);
    }

    [Fact]
    public async Task Words_that_are_not_a_request_give_none()
    {
        var (_, intent) = await Say(new Answers(), "I think we should leave at six then | 0.95");

        Assert.Equal(IntentKind.None, intent.Kind);
        Assert.Equal(SlmEscalation.ReasonNotACommand, Text(intent, "reason"));
    }

    [Fact]
    public async Task Ask_user_gives_none_with_the_question_and_raises_it()
    {
        var assist = new Answers([Call("ask_user", """{"question":"Which app should I open?"}""")]);
        var run = new Run(assist: assist);
        run.Screen.SetFieldFocused(false);
        string? asked = null;
        run.Pipeline.Escalation.Asked += (_, q) => asked = q;
        var speech = new FakeSpeechSource(new ScriptedClock(10_000)).Parse("open that thing for me | 0.95");
        var intent = Assert.Single(await run.Pipeline.ProcessAllAsync(speech, run.Screen.Current)).intent!;

        Assert.Equal(IntentKind.None, intent.Kind);
        Assert.Equal(SlmEscalation.ReasonAsks, Text(intent, "reason"));
        Assert.Equal("Which app should I open?", Text(intent, "slm_question"));
        Assert.Equal("Which app should I open?", asked);
    }

    [Theory]
    [InlineData("press_keys", """{"keys":"ctrl+banana"}""")]
    [InlineData("window", """{"action":"explode"}""")]
    [InlineData("scroll", """{"direction":"sideways"}""")]
    [InlineData("format", """{"style":"sparkly"}""")]
    [InlineData("launch_rockets", "{}")]
    [InlineData("type_text", "{}")]
    public async Task A_bad_step_rejects_the_whole_plan(string name, string arguments)
    {
        // 17 Dec 2026: the model is told what was wrong and asked once more; the same answer again rejects it.
        SlmToolCall[] bad = [Call("open_app", """{"app":"notepad"}"""), Call(name, arguments)];
        var assist = new Answers(bad, bad);
        var (_, intent) = await Say(assist, "open notepad and do the thing | 0.95");

        Assert.Equal(IntentKind.None, intent.Kind);
        Assert.Equal(SlmEscalation.ReasonInvalid, Text(intent, "reason"));
        Assert.Equal(2, assist.Prompts.Count);
    }

    [Fact]
    public async Task A_plan_longer_than_max_plan_steps_is_rejected()
    {
        var calls = Enumerable.Range(0, 11).Select(_ => Call("scroll", """{"direction":"down"}""")).ToArray();
        var (_, intent) = await Say(new Answers(calls, calls), "scroll down eleven times | 0.95");

        Assert.Equal(IntentKind.None, intent.Kind);
        Assert.Equal(SlmEscalation.ReasonInvalid, Text(intent, "reason"));
    }

    [Theory]
    [InlineData("close_app", """{"app":"notepad"}""", "close")]
    [InlineData("maximize_window", """{"app":"chrome"}""", "maximize")]
    [InlineData("minimize", """{"window":"chrome"}""", "minimize")]
    public async Task Grammar_style_names_are_read_as_the_window_step_on_that_app(string name, string arguments, string action)
    {
        var (run, first) = await Say(new Answers([Call(name, arguments)]), $"{action} that app for me | 0.95");

        Assert.Equal(IntentAction.SwitchApp, first.Action);
        Assert.Equal(2, Int(first, SlmEscalation.PlanStepsArg));
        var next = await Next(run, first);
        var step = Assert.Single(next.Intents);
        Assert.Equal(action switch { "close" => IntentAction.CloseWindow, "maximize" => IntentAction.MaximizeWindow, _ => IntentAction.MinimizeWindow }, step.Action);
    }

    [Fact]
    public async Task A_window_step_on_the_app_in_front_needs_no_switch()
    {
        var (_, first) = await Say(new Answers([Call("window", """{"action":"maximize","app":"outlook"}""")]), "make outlook bigger | 0.95");

        Assert.Equal(IntentAction.MaximizeWindow, first.Action);
        Assert.Equal(1, Int(first, SlmEscalation.PlanStepsArg));
    }

    [Fact]
    public async Task Minimize_then_maximize_goes_back_to_the_minimised_app()
    {
        var assist = new Answers([
            Call("window", """{"action":"minimize","app":"chrome"}"""),
            Call("window", """{"action":"maximize"}"""),
        ]);
        var (_, first) = await Say(assist, "minimize chrome and then bring it back big | 0.95");

        Assert.Equal("Switch to chrome, minimize the window, switch to chrome, then maximize the window", Text(first, SlmEscalation.ReadBackArg));
    }

    // ---- The queue ---------------------------------------------------------------------------

    [Fact]
    public async Task Each_step_is_bound_to_the_screen_when_its_turn_comes()
    {
        var assist = new Answers([
            Call("switch_app", """{"app":"word"}"""),
            Call("click", """{"name":"Bold"}"""),
            Call("type_text", """{"text":"Dear Sam"}"""),
        ]);
        var (run, first) = await Say(assist, "hop over to word turn on bold and write dear sam | 0.95");
        Assert.Equal(IntentAction.OpenApp, first.Action);

        // The switch ran: Word is in front now. Bold is a control of Word's, not of Outlook's.
        var second = Assert.Single((await Next(run, first, now: FakeApp.Word)).Intents);
        Assert.Equal(IntentAction.Toggle, second.Action);
        Assert.Equal("c2", second.Target!.ControlId);
        Assert.Equal("Word", second.Target.App);
        Assert.Equal(run.Screen.Current.SnapshotId, second.SnapshotId);
        Assert.Equal(2, Int(second, SlmEscalation.PlanStepArg));
        Assert.Equal(first.IntentId, Int(second, SlmEscalation.PlanIdArg));
        Assert.NotEqual(first.IntentId, second.IntentId);
        Assert.Equal(first.UtteranceId, second.UtteranceId);

        var third = Assert.Single((await Next(run, second)).Intents);
        Assert.Equal(IntentAction.TypeText, third.Action);
        Assert.Equal(IntentKind.Command, third.Kind);
        Assert.Equal("Dear Sam", Text(third, "text"));
        Assert.Equal("Page 1 content", third.Target!.Name);

        var end = await Next(run, third);
        Assert.Empty(end.Intents);
        Assert.Null(end.Notice);
        Assert.False(run.Pipeline.Escalation.IsQueued(third.IntentId));
    }

    [Fact]
    public async Task Keys_scroll_select_and_format_steps_carry_their_args()
    {
        var assist = new Answers([
            Call("select_all"),
            Call("press_keys", """{"keys":"Ctrl + C"}"""),
            Call("scroll", """{"direction":"down","amount":3}"""),
            Call("format", """{"style":"bold","scope":"on"}"""),
        ]);
        var (run, first) = await Say(assist, "select everything copy it scroll down a bit and start bold | 0.95", FakeApp.Word);
        Assert.Equal(IntentAction.Select, first.Action);
        Assert.Equal("all", Text(first, "scope"));

        var keys = Assert.Single((await Next(run, first, now: FakeApp.Word)).Intents);
        Assert.Equal(IntentAction.PressKeys, keys.Action);
        Assert.Equal("""["ctrl","c"]""", keys.Args["keys"]!.ToJsonString());

        var scroll = Assert.Single((await Next(run, keys)).Intents);
        Assert.Equal(IntentAction.Scroll, scroll.Action);
        Assert.Equal("down", Text(scroll, "direction"));
        Assert.Equal(3, Int(scroll, "amount"));

        var format = Assert.Single((await Next(run, scroll)).Intents);
        Assert.Equal(IntentAction.Format, format.Action);
        Assert.Equal("bold", Text(format, "style"));
        Assert.Equal("on", Text(format, "scope"));
    }

    [Fact]
    public async Task Waiting_for_the_yes_keeps_the_plan()
    {
        var assist = new Answers([Call("open_app", """{"app":"notepad"}"""), Call("type_text", """{"text":"hi"}""")]);
        var (run, first) = await Say(assist, "open notepad and write hi | 0.95");

        Assert.Empty((await Next(run, first, ActionStatus.NeedsConfirm)).Intents);
        Assert.True(run.Pipeline.Escalation.IsQueued(first.IntentId));
        Assert.Single((await Next(run, first)).Intents);
    }

    [Theory]
    [InlineData(ActionStatus.Dropped)]
    [InlineData(ActionStatus.Cancelled)]
    public async Task No_or_stop_drops_the_rest(ActionStatus status)
    {
        var assist = new Answers([Call("open_app", """{"app":"notepad"}"""), Call("type_text", """{"text":"hi"}""")]);
        var (run, first) = await Say(assist, "open notepad and write hi | 0.95");

        var next = await Next(run, first, status);
        Assert.Empty(next.Intents);
        Assert.Null(next.Notice);
        Assert.False(run.Pipeline.Escalation.IsQueued(first.IntentId));
    }

    [Fact]
    public async Task Stop_forgets_every_queued_plan()
    {
        var assist = new Answers([Call("open_app", """{"app":"notepad"}"""), Call("type_text", """{"text":"hi"}""")]);
        var (run, first) = await Say(assist, "open notepad and write hi | 0.95");

        Assert.Equal(1, run.Pipeline.Escalation.ForgetAll());
        Assert.Empty((await Next(run, first)).Intents);
    }

    // ---- Repair ------------------------------------------------------------------------------

    [Fact]
    public async Task A_failed_step_is_repaired_once_on_the_screen_as_it_is_now()
    {
        var assist = new Answers(
            [Call("switch_app", """{"app":"word"}"""), Call("click", """{"name":"Italic"}""")],
            [Call("click", """{"name":"Bold"}""")]);
        var (run, first) = await Say(assist, "over in word i want the italic one | 0.95", data: Run.PlannerOnly);

        // Word has no Italic control: step 2 cannot bind, and the model is asked again on Word.
        var repaired = Assert.Single((await Next(run, first, now: FakeApp.Word)).Intents);
        Assert.Equal(IntentAction.Toggle, repaired.Action);
        Assert.Equal("c2", repaired.Target!.ControlId);
        Assert.True(repaired.Args["slm_repair"]!.GetValue<bool>());
        Assert.Equal(first.IntentId, Int(repaired, SlmEscalation.PlanIdArg));
        Assert.Equal(2, assist.Prompts.Count);
        Assert.Contains("STATE: app Word", assist.Prompts[1]);
        Assert.Contains("DONE: open word", assist.Prompts[1]);
        Assert.Contains("FAILED: click Italic: no control called \"Italic\" in Word", assist.Prompts[1]);
    }

    [Fact]
    public async Task A_second_failure_stops_the_plan_and_says_where()
    {
        var assist = new Answers(
            [Call("switch_app", """{"app":"word"}"""), Call("click", """{"name":"Bold"}"""), Call("type_text", """{"text":"x"}""")],
            [Call("click", """{"name":"Bold"}"""), Call("type_text", """{"text":"x"}""")]);
        var (run, first) = await Say(assist, "go to word press bold and type x | 0.95");
        var bold = Assert.Single((await Next(run, first, now: FakeApp.Word)).Intents);

        var repaired = Assert.Single((await Next(run, bold, ActionStatus.Failed, error: "not_changed")).Intents);
        Assert.Equal(IntentAction.Toggle, repaired.Action);

        var stopped = await Next(run, repaired, ActionStatus.Failed, error: "not_changed");
        Assert.Empty(stopped.Intents);
        Assert.Equal("Stopped at step 2 of 3: click Bold did not work (not_changed). Should I think more about it? Say yes.", stopped.Notice);
    }

    [Fact]
    public async Task A_repair_that_finds_nothing_stops_the_plan()
    {
        var assist = new Answers([Call("switch_app", """{"app":"word"}"""), Call("click", """{"name":"Italic"}""")]);
        var (run, first) = await Say(assist, "over in word i want the italic one | 0.95", data: Run.PlannerOnly);

        var next = await Next(run, first, now: FakeApp.Word);
        Assert.Empty(next.Intents);
        Assert.StartsWith("Stopped at step 2 of 2: click Italic: no control called \"Italic\" in Word", next.Notice);
    }

    [Fact]
    public async Task A_name_that_is_no_installed_app_is_said_so_to_the_repair()
    {
        // 17 Dec 2026 live run: open_app("Flipkart") failed (app_not_found) and the repair planned it again.
        var assist = new Answers(
            [Call("open_app", """{"app":"Flipkart"}"""), Call("search_page", """{"query":"running shoes"}""")],
            [Call("go_to_website", """{"address":"flipkart.com"}"""), Call("search_page", """{"query":"running shoes"}""")]);
        var (run, first) = await Say(assist, "open flipkart and search for running shoes | 0.95", FakeApp.Chrome);
        Assert.Equal(IntentAction.OpenApp, first.Action);

        var repaired = Assert.Single((await Next(run, first, ActionStatus.Failed, now: FakeApp.Chrome, field: false, error: ActionErrors.AppNotFound)).Intents);

        Assert.Contains("no app called \"Flipkart\" is installed on this PC. If it is a website, go_to_website opens it", assist.Prompts[^1]);
        Assert.Equal(IntentAction.PressKeys, repaired.Action); // Ctrl+L: the website, from the address bar
    }

    [Fact]
    public async Task A_name_that_is_no_installed_app_is_skipped_when_the_plan_goes_to_the_website_next()
    {
        // 17 Dec 2026: what the model plans, 5 of 5: open_app("Flipkart"), then the website. The repair asked the person instead.
        var assist = new Answers(
            [Call("open_app", """{"app":"Flipkart"}"""), Call("go_to_website", """{"address":"flipkart.com"}"""), Call("search_page", """{"query":"running shoes"}""")]);
        var (run, first) = await Say(assist, "open flipkart and search for running shoes | 0.95", FakeApp.Chrome);
        Assert.Equal(IntentAction.OpenApp, first.Action);

        var next = Assert.Single((await Next(run, first, ActionStatus.Failed, now: FakeApp.Chrome, field: false, error: ActionErrors.AppNotFound)).Intents);

        Assert.Equal(IntentAction.PressKeys, next.Action); // Ctrl+L, step 2 of the plan
        Assert.Equal(2, Int(next, SlmEscalation.PlanStepArg));
        Assert.Single(assist.Prompts); // no repair asked
    }

    [Fact]
    public async Task The_repair_after_a_missing_app_plans_and_does_not_ask()
    {
        // 17 Dec 2026 live run 15:11-15:14: "open Instagram" three times; the repair asked the person instead of planning.
        var assist = new Answers([Call("open_app", """{"app":"Instagram"}""")], [Call("go_to_website", """{"address":"instagram.com"}""")]);
        var (run, first) = await Say(assist, "can you open instagram for me | 0.95", FakeApp.Chrome);
        Assert.Contains(assist.Tools!, t => t!["function"]!["name"]!.GetValue<string>() == SlmPlanner.AskUser); // the plan itself may ask

        var next = Assert.Single((await Next(run, first, ActionStatus.Failed, now: FakeApp.Chrome, field: false, error: ActionErrors.AppNotFound)).Intents);

        Assert.DoesNotContain(assist.Tools!, t => t!["function"]!["name"]!.GetValue<string>() == SlmPlanner.AskUser);
        Assert.Equal(IntentAction.PressKeys, next.Action); // Ctrl+L: the website, in the browser in front
    }

    [Fact]
    public async Task A_website_with_no_browser_in_front_is_not_typed_into_the_app_in_front()
    {
        // 17 Dec 2026, the model with Outlook in front: open_app("instagram") failed, then the website's keys and address.
        var assist = new Answers([Call("open_app", """{"app":"Instagram"}""")], [Call("go_to_website", """{"address":"instagram.com"}""")]);
        var (run, first) = await Say(assist, "can you open instagram for me | 0.95", FakeApp.Outlook);

        var stopped = await Next(run, first, ActionStatus.Failed, now: FakeApp.Outlook, error: ActionErrors.AppNotFound);

        Assert.Empty(stopped.Intents);
        Assert.Equal($"Stopped at step 1 of 3: go to instagram: no browser in front. {SlmEscalation.ThinkOfferLine}", stopped.Notice);
        Assert.Equal("no_address_bar", stopped.Stop!.Why);
    }

    [Fact]
    public async Task A_plan_that_starts_with_a_website_needs_a_browser_in_front()
    {
        var assist = new Answers([Call("go_to_website", """{"address":"youtube.com"}""")]);
        var (_, intent) = await Say(assist, "take me to youtube.com | 0.95", FakeApp.Outlook);

        Assert.Equal(IntentKind.None, intent.Kind);
        Assert.Equal("no_address_bar", Text(intent, "slm_reject"));
    }

    [Fact]
    public void An_address_bar_is_a_text_box_outside_the_page_named_or_filled_for_an_address()
    {
        ScreenSnapshot With(params ControlInfo[] controls) => new FakeScreenModel(new ScriptedClock(1), FakeApp.Outlook).Current with { Controls = controls };
        var named = new ControlInfo("c1", "Address and search bar", "Edit", "", [0, 0, 100, 20], [ControlPattern.Value], true) { Landmark = "menu" };
        var filled = new ControlInfo("c1", "Omnibox", "Edit", "", [0, 0, 100, 20], [ControlPattern.Value], true) { Landmark = "menu", State = "value=example.com/a" };
        var formField = new ControlInfo("c1", "Address line 1", "Edit", "", [0, 0, 100, 20], [ControlPattern.Value], true) { Landmark = "content" };
        var search = new ControlInfo("c1", "Search", "Edit", "", [0, 0, 100, 20], [ControlPattern.Value], true) { Landmark = "menu" };

        Assert.NotNull(SlmPlanner.AddressBar(With(named)));
        Assert.NotNull(SlmPlanner.AddressBar(With(filled)));
        Assert.Null(SlmPlanner.AddressBar(With(formField))); // a field on the page, not the browser's
        Assert.Null(SlmPlanner.AddressBar(With(search))); // Outlook's search box
        Assert.NotNull(SlmPlanner.AddressBar(new FakeScreenModel(new ScriptedClock(1), FakeApp.Chrome).Current));
        Assert.Null(SlmPlanner.AddressBar(new FakeScreenModel(new ScriptedClock(1), FakeApp.Outlook).Current));
    }

    [Fact]
    public async Task A_repair_that_opens_the_missing_app_again_stops_the_plan()
    {
        var assist = new Answers(
            [Call("open_app", """{"app":"Flipkart"}"""), Call("search_page", """{"query":"running shoes"}""")],
            [Call("open_app", """{"app":"Flipkart"}"""), Call("search_page", """{"query":"running shoes"}""")]);
        var (run, first) = await Say(assist, "open flipkart and search for running shoes | 0.95", FakeApp.Chrome);

        var stopped = await Next(run, first, ActionStatus.Failed, now: FakeApp.Chrome, field: false, error: ActionErrors.AppNotFound);

        Assert.Empty(stopped.Intents); // not asked or run a second time
        Assert.Equal($"repair_repeats:failed:{ActionErrors.AppNotFound}", stopped.Stop!.Why);
        Assert.Equal(1, stopped.Stop.Step);
    }

    // ---- Tidying a plan (live bench, 10 Dec) ---------------------------------------------------

    [Fact]
    public async Task Text_the_person_never_said_is_not_typed()
    {
        var assist = new Answers([Call("type_text", """{"text":"Please find attached the file."}"""), Call("click", """{"name":"Attach File (button)"}""")]);
        var (_, first) = await Say(assist, "i want to attach a file to this | 0.95");

        Assert.Equal(IntentAction.Invoke, first.Action);
        Assert.Equal("c2", first.Target!.ControlId);
        Assert.Equal(1, Int(first, SlmEscalation.PlanStepsArg));
    }

    [Fact]
    public async Task A_rejected_plan_says_why_as_a_code_without_words()
    {
        var assist = new Answers([Call("type_text", """{"text":"Please find attached the file."}""")]);
        var (_, intent) = await Say(assist, "i want to attach a file to this | 0.95");

        Assert.Equal(IntentKind.None, intent.Kind);
        Assert.Equal("unsaid_text", Text(intent, "slm_reject")); // for the field log: no words in it
    }

    [Fact]
    public async Task A_plan_of_only_unsaid_text_is_rejected()
    {
        var (_, intent) = await Say(new Answers([Call("type_text", """{"text":"Dear hiring manager"}""")]), "write me a cover letter | 0.95");

        Assert.Equal(IntentKind.None, intent.Kind);
        Assert.Equal(SlmEscalation.ReasonInvalid, Text(intent, "reason"));
    }

    [Fact]
    public void Said_text_and_numbers_are_kept()
    {
        PlannedStep T(string text) => new("type_text", new JsonObject { ["text"] = text });
        var kept = SlmPlanner.KeepSaid([T("Good morning, everyone!"), T("leave at 6")], "write good morning everyone then leave at six", out var dropped);
        Assert.Equal(2, kept.Count);
        Assert.Empty(dropped);
    }

    [Theory]
    [InlineData("show me my sent items", "maximize", false)]
    [InlineData("go back to chrome and refresh the page", "minimize", false)]
    [InlineData("get chrome out of my way", "minimize", true)]
    [InlineData("launch spotify and make it full screen", "maximize", true)]
    [InlineData("put this window back to normal size", "restore", true)]
    [InlineData("shut notepad", "close", true)]
    public void A_window_step_needs_words_that_ask_for_it(string heard, string action, bool kept)
    {
        var step = new PlannedStep("window", new JsonObject { ["action"] = action });
        var result = SlmPlanner.KeepSaid([step], heard, out _);
        Assert.Equal(kept, result.Count == 1);
    }

    [Fact]
    public void Focusing_the_field_that_has_focus_is_left_out()
    {
        PlannedStep S(string tool, string json) => new(tool, (JsonObject)JsonNode.Parse(json)!);
        var planner = new Run(app: FakeApp.Word).Pipeline.Escalation.Planner;
        var word = new FakeScreenModel(new ScriptedClock(9_500), FakeApp.Word).Current; // "Page 1 content" has focus

        var steps = planner.AimAtApps([
            S("focus_field", """{"name":"Page 1 content (document)"}"""),
            S("type_text", """{"text":"good morning"}"""),
            S("press_keys", """{"keys":"enter"}"""),
        ], word);

        Assert.Equal(["type_text", "press_keys"], steps.Select(s => s.Tool));
    }

    [Fact]
    public async Task Opening_the_app_in_front_before_more_steps_is_left_out()
    {
        var assist = new Answers([Call("window", """{"action":"focus","app":"outlook"}"""), Call("click", """{"name":"Sent Items"}""")]);
        var (_, first) = await Say(assist, "show me my sent items | 0.95");

        Assert.Equal(IntentAction.Invoke, first.Action);
        Assert.Equal("c3", first.Target!.ControlId);
    }

    [Theory]
    [InlineData("Message body (document)", "Message body")]
    [InlineData("Send", "Send")]
    [InlineData("Save (Ctrl+S)", "Save")]
    public void The_type_after_a_control_name_comes_off(string name, string bare) => Assert.Equal(bare, SlmPlanner.ControlName(name));

    // ---- Reading back --------------------------------------------------------------------------

    [Fact]
    public void Read_back_names_every_step_in_order()
    {
        PlannedStep S(string tool, string json) => new(tool, (JsonObject)JsonNode.Parse(json)!);
        Assert.Equal("Click Send", SlmPlanner.ReadBack([S("click", """{"name":"Send"}""")]));
        Assert.Equal("Switch to word, then make it bold",
            SlmPlanner.ReadBack([S("switch_app", """{"app":"word"}"""), S("format", """{"style":"bold"}""")]));
        Assert.Equal("Scroll down 5, select all, then press Ctrl+Shift+T",
            SlmPlanner.ReadBack([S("scroll", """{"direction":"down","amount":5}"""), S("select_all", "{}"), S("press_keys", """{"keys":"ctrl+shift+t"}""")]));
    }

    [Theory]
    [InlineData("ctrl+s", "ctrl,s")]
    [InlineData("Alt + F4", "alt,f4")]
    [InlineData("page_down", "page_down")]
    [InlineData("enter", "enter")]
    [InlineData("ctrl+shift+t", "ctrl,shift,t")]
    public void Keys_are_read_as_wire_names(string keys, string wire) =>
        Assert.Equal(wire.Split(','), SlmPlanner.Keys(keys));

    // ---- Grammar chains (step 6) ---------------------------------------------------------------

    [Fact]
    public void A_later_command_of_a_chain_is_read_again_on_the_new_window()
    {
        var run = new Run();
        var outlook = run.Screen.Current;
        var close = new Intent
        {
            TMs = 1, IntentId = 7, UtteranceId = 3, SnapshotId = outlook.SnapshotId, Source = IntentSource.Speech,
            Kind = IntentKind.Command, Action = IntentAction.CloseWindow,
            Target = new IntentTarget(null, outlook.FocusedApp.WindowTitle, "Window", "Outlook"),
            Args = [], Confidence = 0.95, TStartMs = 0, TEndMs = 1,
        };
        run.Screen.Focus(FakeApp.Word);
        var rebound = run.Pipeline.Rebind(close, run.Screen.Current);

        Assert.Equal("Report.docx - Word", rebound.Target!.Name);
        Assert.Equal("Word", rebound.Target.App);
        Assert.Equal(run.Screen.Current.SnapshotId, rebound.SnapshotId);
    }

    [Fact]
    public void A_control_of_a_chain_is_found_again_by_name()
    {
        var run = new Run(app: FakeApp.Word);
        var old = run.Screen.Current;
        var bold = new Intent
        {
            TMs = 1, IntentId = 7, UtteranceId = 3, SnapshotId = old.SnapshotId - 5, Source = IntentSource.Speech,
            Kind = IntentKind.Command, Action = IntentAction.Toggle,
            Target = new IntentTarget("c9", "Bold", "Button", "Word"),
            Args = [], Confidence = 0.95, TStartMs = 0, TEndMs = 1,
        };
        var rebound = run.Pipeline.Rebind(bold, old);

        Assert.Equal("c2", rebound.Target!.ControlId);
    }

    // ---- Field run 10 Dec, 14:12: lost commands --------------------------------------------------

    [Theory]
    [InlineData("volume_up", "volume_up")]
    [InlineData("volume down", "volume_down")]
    [InlineData("caps_lock", "caps_lock")]
    [InlineData("brightness_up", "brightness_up")]
    [InlineData("ctrl+tab", "ctrl,tab")]
    public void System_keys_are_read_as_wire_names(string keys, string wire)
    {
        Assert.Equal(wire.Split(','), SlmPlanner.Keys(keys));
        Assert.All(wire.Split(','), k => Assert.True(KeyWireNames.IsKnown(k)));
    }

    [Fact]
    public async Task Volume_up_many_times_is_one_step_with_times()
    {
        var assist = new Answers([Call("press_keys", """{"keys":"volume_up","times":25}""")]);
        var (_, intent) = await Say(assist, "increase the volume by fifty percent | 0.95");
        Assert.Equal(IntentAction.PressKeys, intent.Action);
        Assert.Equal("""["volume_up"]""", intent.Args["keys"]!.ToJsonString());
        Assert.Equal(25, Int(intent, "times"));
        Assert.Contains("25 times", Text(intent, SlmEscalation.ReadBackArg));
    }

    [Theory]
    [InlineData("close this tab", "window", """{"action":"close"}""", "ctrl,w")]
    [InlineData("switch to a different tab", "open_app", """{"app":"New Tab"}""", "ctrl,tab")]
    [InlineData("open a new tab", "open_app", """{"app":"new tab"}""", "ctrl,t")]
    [InlineData("can you please close this tab for me", "window", """{"action":"close","app":"Outlook"}""", "ctrl,w")]
    [InlineData("switch to a different tab", "window", """{"action":"switch_to","app":"outlook"}""", "ctrl,tab")]
    public async Task A_tab_is_not_a_window_or_an_app(string heard, string tool, string arguments, string keys)
    {
        var assist = new Answers([Call(tool, arguments)]);
        var (_, intent) = await Say(assist, $"{heard} | 0.95");
        Assert.Equal(IntentAction.PressKeys, intent.Action);
        Assert.Equal(keys.Split(','), intent.Args["keys"]!.AsArray().Select(k => k!.GetValue<string>()));
    }

    [Fact]
    public void Closing_the_window_is_kept_when_window_is_said()
    {
        var step = new PlannedStep("window", new JsonObject { ["action"] = "close" });
        Assert.Equal("window", Assert.Single(SlmPlanner.KeepSaid([step], "close this window and its tabs", out _)).Tool);
        var other = new PlannedStep("open_app", new JsonObject { ["app"] = "chrome" });
        Assert.Equal("open_app", Assert.Single(SlmPlanner.KeepSaid([other], "open a new tab in chrome", out _)).Tool);
    }

    [Fact]
    public async Task The_prompt_lists_open_apps_and_clips_long_names()
    {
        var assist = new Answers([Call("open_app", """{"app":"outlook"}""")]);
        var run = new Run(app: FakeApp.Outlook, assist: assist);
        run.Screen.SetFieldFocused(false);
        var screen = run.Screen.Current with
        {
            OpenApps = ["Outlook", "Google Chrome", "Notepad"],
            FocusedApp = run.Screen.Current.FocusedApp with { WindowTitle = new string('x', 300) },
        };
        var speech = new FakeSpeechSource(new ScriptedClock(10_000)).Parse("go back to my email | 0.95");
        await run.Pipeline.ProcessAllAsync(speech, screen);

        var prompt = Assert.Single(assist.Prompts);
        Assert.Contains("WINDOWS: Outlook, Google Chrome, Notepad", prompt);
        Assert.DoesNotContain(new string('x', SlmPlanner.MaxNameChars), prompt);
        Assert.Contains("…", prompt);
    }

    [Fact]
    public void Clip_keeps_short_text_and_cuts_long_text_to_the_limit()
    {
        Assert.Equal("Save", SlmPlanner.Clip("  Save ", 40));
        Assert.Equal("a b", SlmPlanner.Clip("a\n  b", 40));
        Assert.Equal(40, SlmPlanner.Clip(new string('y', 100), 40).Length);
    }

    [Fact]
    public void Understand_yaml_sends_unsure_grammar_matches_and_whole_sentences()
    {
        var slm = Run.Data.Config.Slm;
        Assert.Contains("not_confident", slm.EscalateReasons);
        Assert.Equal(5, slm.PrefilterMinWords);
        Assert.Contains("volume", slm.ActionWords);
        Assert.Contains("tab", slm.ActionWords);
        Assert.Equal(1500, slm.MaxControlListChars);
    }
}
