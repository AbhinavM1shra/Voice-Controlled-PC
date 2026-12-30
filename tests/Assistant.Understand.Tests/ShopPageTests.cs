using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Commands;
using Assistant.Understand.Tests.Support;
using Assistant.Understand.Text;

namespace Assistant.Understand.Tests;

/// <summary>
/// 28 Dec 2026, live run on amazon.in. "Add this to my cart" goes to the model, whose answer is a name, and the first of the buttons called that was pressed:
/// four sentences pressed three products' buttons, and nobody was asked. And "amazon.in" said on its own was no command.
/// </summary>
public class ShopPageTests
{
    private sealed class Answers(params SlmToolCall[][] rounds) : ILanguageAssist
    {
        private int _next;
        public int Asked => Prompts.Count;
        public List<string> Prompts { get; } = [];
        public bool IsAvailable => true;
        public string Model => "fake-qwen3";
        public bool SupportsTools => true;
        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => Task.FromResult<SlmReply?>(new SlmReply("0", 0.9));

        public Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            if (request.Prewarm) return Task.FromResult<SlmToolReply?>(new SlmToolReply([], ""));
            Prompts.Add(request.UserPrompt);
            var calls = _next < rounds.Length ? rounds[_next++] : [];
            return Task.FromResult<SlmToolReply?>(new SlmToolReply(calls, calls.Length == 0 ? "none" : ""));
        }
    }

    private static SlmToolCall Call(string name, string arguments) => SlmTools.Call(name, JsonValue.Create(arguments));

    private static readonly ScreenSnapshot Chrome = new Run(app: FakeApp.Chrome).Screen.Current;

    private static ControlInfo Button(string id, string name, int x, int y = 600) => new(id, name, "Button", "", [x, y, 200, 40], [ControlPattern.Invoke], true);

    private static ScreenSnapshot Shop(params ControlInfo[] more) => Chrome with { Controls = [.. Chrome.Controls, .. more] };

    private static readonly ControlInfo[] ThreeCarts = [Button("c8", "Add to cart", 100), Button("c9", "Add to cart", 500), Button("c10", "Add to cart", 900)];

    private static SpeechResult Speech(string line) => new FakeSpeechSource(new ScriptedClock(10_000)).Parse(line);

    private static async Task<(Run Run, Intent Intent)> Say(ILanguageAssist? assist, string line, ScreenSnapshot screen, Action<UnderstandPipeline>? set = null)
    {
        var run = new Run(app: FakeApp.Chrome, assist: assist);
        set?.Invoke(run.Pipeline);
        var intent = Assert.Single(await run.Pipeline.ProcessAllAsync(Speech(line), screen)).intent!;
        ContractSchema.AssertValid(intent);
        return (run, intent);
    }

    private static ActionResult Done(Intent intent) => new()
    {
        TMs = 20_000, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = intent.SnapshotId,
        Action = intent.Action, Target = intent.Target, Status = ActionStatus.Done, Verified = true, Method = ExecMethod.Keyboard,
        StateBefore = null, StateAfter = null, Error = null, Sensitive = false, Say = null, Undo = null, ExecMs = 1, VerifyMs = 0,
    };

    private static void AsksWhichOfThree(Intent intent)
    {
        Assert.Equal((IntentKind.Clarify, IntentAction.AskUser), (intent.Kind, intent.Action));
        Assert.Equal("Which Add to cart? There are 3: say a number.", intent.Args["question"]!.GetValue<string>());
        Assert.Equal(["c8", "c9", "c10"], intent.Args["options"]!.AsArray().Select(o => o!["control_id"]!.GetValue<string>()));
    }

    // ---- Which one ----

    [Theory]
    [InlineData("click", """{"name":"Add to cart"}""")]
    [InlineData("ui_invoke", """{"target":"Add to cart"}""")]
    public async Task The_models_click_on_a_name_that_several_have_asks_which(string tool, string arguments)
    {
        var (run, intent) = await Say(new Answers([Call(tool, arguments)]), "add this item to my cart | 0.93", Shop(ThreeCarts));
        AsksWhichOfThree(intent);
        Assert.False(run.Pipeline.Escalation.IsQueued(intent.IntentId)); // nothing goes on behind the question
    }

    [Fact]
    public async Task One_button_of_that_name_is_pressed()
    {
        var (_, intent) = await Say(new Answers([Call("click", """{"name":"Add to cart"}""")]), "add this item to my cart | 0.93", Shop(ThreeCarts[1]));
        Assert.Equal((IntentAction.Invoke, "c9"), (intent.Action, intent.Target!.ControlId));
    }

    /// <summary>A label on the button, and the same button read twice, are not a second one.</summary>
    [Fact]
    public async Task A_button_and_its_label_are_one()
    {
        var label = new ControlInfo("c11", "Add to cart", "Text", "", [140, 610, 100, 20], [], true);
        var (_, intent) = await Say(new Answers([Call("click", """{"name":"Add to cart"}""")]), "add this item to my cart | 0.93", Shop(ThreeCarts[0], label, Button("c12", "Add to cart", 102)));
        Assert.Equal((IntentAction.Invoke, "c8"), (intent.Action, intent.Target!.ControlId));
    }

    [Fact]
    public async Task A_later_step_asks_too()
    {
        var assist = new Answers([Call("click", """{"name":"Reload"}"""), Call("click", """{"name":"Add to cart"}""")]);
        var run = new Run(app: FakeApp.Chrome, assist: assist, data: Run.WholeSentences);
        var first = Assert.Single(await run.Pipeline.ProcessAllAsync(Speech("reload the page and add this item to my cart | 0.93"), Shop(ThreeCarts[0]))).intent!;
        Assert.Equal("c5", first.Target!.ControlId);
        AsksWhichOfThree(Assert.Single((await run.Pipeline.NextStepAsync(Done(first), Shop(ThreeCarts))).Intents));
    }

    // ---- 29 Dec 2026, trying the demo for real ----

    private static ControlInfo At(string id, string name, string type, int[] rect, params ControlPattern[] patterns) => new(id, name, type, "", rect, patterns, true);

    /// <summary>YouTube has each title twice: the heading, and the link in it with the length. "Which one?" was asked for every video.</summary>
    [Fact]
    public async Task A_title_and_the_link_in_it_are_one()
    {
        var page = Shop(At("c8", "All 8 Artemis Mission's Explained", "Text", [650, 130, 230, 26]), At("c9", "All 8 Artemis Mission's Explained 24 minutes, 41 seconds", "Hyperlink", [650, 132, 220, 22], ControlPattern.Invoke),
            At("c10", "All 8 Artemis Mission's Explained again", "Hyperlink", [650, 700, 220, 22], ControlPattern.Invoke));
        var one = page with { Controls = [.. page.Controls.Where(c => c.Id != "c10")] };
        Assert.Equal((IntentAction.Invoke, "c9"), (await Say(null, "click on all eight artemis missions explained | 0.95", one)).Intent is var i ? (i.Action, i.Target!.ControlId) : default);
        Assert.Equal(IntentKind.Clarify, (await Say(null, "click on all eight artemis missions explained | 0.95", page with { Controls = [.. page.Controls.Where(c => c.Id != "c8")] })).Intent.Kind); // two places: two things
    }

    /// <summary>The whole name of a button and nothing else asked: it is pressed, without the model, which scrolled for "go to the next page".</summary>
    [Theory]
    [InlineData("go to the next page | 0.93", "c20")]
    [InlineData("open the next page | 0.93", "c20")]
    [InlineData("next page | 0.93", "c20")]
    [InlineData("click the next page button | 0.93", "c20")]
    [InlineData("show me trending games | 0.93", "c21")]
    [InlineData("take me to the library | 0.93", "c22")]
    [InlineData("show me racing smashy | 0.93", "c23")]   // the title of a long name
    [InlineData("library | 0.93 | hands_free", null)]      // one word may be said to anybody
    [InlineData("library | 0.93", "c22")]                  // with the talk key held it is meant (Abhinav, 29 Dec 2026)
    [InlineData("add the next page to my notes | 0.93", null)] // more is asked than that
    [InlineData("the next page is boring | 0.93", null)]
    [InlineData("open notepad | 0.93", null)]
    public async Task The_name_of_a_thing_on_the_screen_is_enough(string line, string? pressed)
    {
        var page = Shop(Button("c20", "Next page", 900, 1000), Button("c21", "Trending games", 100, 800), At("c22", "Library", "ListItem", [0, 900, 140, 120], ControlPattern.SelectionItem),
            Button("c23", "Racing Smashy. 179 total ratings. Average rating of 4.4 out of five stars. Free", 100, 400));
        var assist = new Answers();
        var (_, intent) = await Say(assist, line, page);
        Assert.Equal(pressed, intent.Action == IntentAction.Invoke ? intent.Target!.ControlId : null);
        if (pressed is not null) Assert.Equal(0, assist.Asked);
    }

    [Fact]
    public async Task Two_of_that_name_ask_which() =>
        Assert.Equal(IntentKind.Clarify, (await Say(null, "go to the next page | 0.93", Shop(Button("c20", "Next page", 900, 100), Button("c21", "Next page", 900, 1000)))).Intent.Kind);

    /// <summary>"Close the chat" is spelled a bit like "close this", and the whole window was to be closed.</summary>
    [Fact]
    public async Task Words_that_name_a_thing_on_the_screen_are_no_misspelled_command()
    {
        var assist = new Answers([Call("click", """{"name":"Chat"}""")]);
        var (_, intent) = await Say(assist, "close the chat | 0.93", Shop(Button("c20", "Chat", 900, 100)));
        Assert.NotEqual(IntentAction.CloseWindow, intent.Action);
        Assert.True(assist.Asked > 0);
        Assert.Equal(IntentAction.Format, (await Say(null, "make that world | 0.5", Shop(Button("c20", "Chat", 900, 100)))).Intent.Action); // still "make that bold"
    }

    [Theory]
    [InlineData("scroll down a bit please | 0.93", 0.93)]
    [InlineData("scroll down a little | 0.93", 0.93)]
    public async Task A_bit_is_nothing_to_ask_about(string line, double confidence)
    {
        var (_, intent) = await Say(null, line, Chrome);
        Assert.Equal((IntentAction.Scroll, confidence), (intent.Action, intent.Confidence));
        Assert.Null(intent.Args[UnderstandPipeline.NearHeardArg]);
    }

    /// <summary>"Work out 18 percent of 2450" was 18 divided by 2450, and "chess" was put behind the words of the search before.</summary>
    /// <summary>29 Dec 2026: "select everything and make it bigger" typed "20" over a whole document, and "open the third picture" went to another tab.</summary>
    [Theory]
    [InlineData("type_text", """{"text":"20"}""", "select everything and make it bigger", false)]
    [InlineData("type_text", """{"text":"20"}""", "type 20", true)]
    [InlineData("type_text", """{"text":"20"}""", "type twenty", true)]
    [InlineData("type_text", """{"text":"4500*2+3000="}""", "work out 4500 times 2 plus 3000", true)]
    [InlineData("press_keys", """{"keys":"ctrl+tab"}""", "go to the next tab", true)]
    [InlineData("press_keys", """{"keys":"ctrl+shift+t"}""", "show me something nice", false)]
    [InlineData("press_keys", """{"keys":"ctrl+shift+t"}""", "bring back the tab i closed", true)]
    public void What_nobody_asked_for_is_not_done(string tool, string args, string heard, bool stays)
    {
        var step = new PlannedStep(tool, (JsonObject)JsonNode.Parse(args)!);
        Assert.Equal(stays, SlmPlanner.KeepSaid([step], heard, out _, relatedClicks: true, screen: Chrome).Count == 1);
    }

    /// <summary>29 Dec 2026: the selected text in Word grew, and not the mouse pointer.</summary>
    [Theory]
    [InlineData("my mouse pointer is too small", "mouse pointer")]
    [InlineData("the text on my screen is too small", "text size")]
    [InlineData("make the title bigger", null)]
    public void What_is_too_small_is_what_was_named(string heard, string? page)
    {
        var step = Assert.Single(SlmPlanner.KeepSaid([new PlannedStep(SlmPlanner.Format, new() { ["style"] = "bigger" })], heard, out _, relatedClicks: true, screen: Chrome));
        Assert.Equal((page is null ? SlmPlanner.Format : SlmPlanner.Open, page), (step.Tool, step.Text("target")));
    }

    /// <summary>29 Dec 2026: said before YouTube had loaded, "open the first video" pressed Ctrl+Shift+T, and "open the third picture" Ctrl+Tab.</summary>
    [Theory]
    [InlineData("open the first video", "first video")]
    [InlineData("please open the third picture", "third picture")]
    public void One_of_the_page_is_a_click_on_it_or_nothing(string heard, string name)
    {
        var step = Assert.Single(SlmPlanner.KeepSaid([new PlannedStep(SlmPlanner.PressKeys, new() { ["keys"] = "ctrl+shift+t" })], heard, out _, relatedClicks: true, screen: Chrome));
        Assert.Equal((SlmPlanner.Click, name), (step.Tool, step.Text("name")));
    }

    /// <summary>29 Dec 2026: "is my bluetooth on" switched it on.</summary>
    [Theory]
    [InlineData("is my bluetooth on", 1)]
    [InlineData("turn my bluetooth on", 2)]
    public void A_question_switches_nothing_in_an_ordinary_plan_either(string heard, int steps)
    {
        PlannedStep[] plan = [new(SlmPlanner.Open, new() { ["target"] = "bluetooth" }), new(SlmPlanner.UiToggle, new() { ["target"] = "Bluetooth", ["state"] = "on" })];
        Assert.Equal(steps, SlmPlanner.KeepSaid(plan, heard, out _, relatedClicks: true, screen: Chrome).Count);
    }

    /// <summary>29 Dec 2026: "turn it up a bit" scrolled up.</summary>
    [Theory]
    [InlineData("turn it up a bit", "+10")]
    [InlineData("please turn that down a little", "-10")]
    [InlineData("scroll up a bit", null)]
    [InlineData("turn the page up", null)]
    public void Turn_it_up_is_the_sound(string heard, string? change)
    {
        var step = SlmPlanner.KeepSaid([new PlannedStep(SlmPlanner.Scroll, new() { ["direction"] = "up" })], heard, out _, relatedClicks: true, screen: Chrome)[0];
        Assert.Equal(change is null ? (SlmPlanner.Scroll, null) : (SlmPlanner.SystemSet, change), (step.Tool, step.Text("change")));
    }

    /// <summary>29 Dec 2026: the model wrote it the other way round.</summary>
    [Fact]
    public void All_is_selected_before_it_gets_bold()
    {
        PlannedStep[] plan = [new(SlmPlanner.Format, new() { ["style"] = "bold" }), new(SlmPlanner.PressKeys, new() { ["keys"] = "ctrl+a" })];
        Assert.Equal([SlmPlanner.PressKeys, SlmPlanner.Format], SlmPlanner.KeepSaid(plan, "select everything and make it bold", out _, relatedClicks: true, screen: Chrome).Select(s => s.Tool));
    }

    /// <summary>29 Dec 2026: "how much battery do I have left" changed the battery saver, the volume, the brightness and the night light.</summary>
    [Theory]
    [InlineData("how much battery do i have left", true)]
    [InlineData("what is my battery level", true)]
    [InlineData("is the bluetooth on", true)]
    [InlineData("tell me how much space is left", true)]
    [InlineData("how do i make the screen darker", false)]
    [InlineData("do not disturb on", false)]
    [InlineData("why is my screen so dark", false)]
    [InlineData("can you make it darker", false)]
    [InlineData("my eyes hurt in the evening", false)]
    public void A_question_changes_nothing(string heard, bool asks)
    {
        PlannedStep[] plan = [new(SlmPlanner.Open, new() { ["target"] = "battery" }), new(SlmPlanner.SystemSet, new() { ["property"] = "volume", ["value"] = 100 }), new(SlmPlanner.UiToggle, new() { ["target"] = "Night light" })];
        Assert.Equal(asks ? 1 : 3, Assistant.Understand.Assist.V2.GoalRules.OnlyLooks(plan, heard).Count);
    }

    /// <summary>29 Dec 2026: "the text on my screen is too small" with Settings in front.</summary>
    [Theory]
    [InlineData(FakeApp.Chrome, "open")]
    [InlineData(FakeApp.Word, "format")]
    public void Bigger_letters_are_those_of_the_document_or_of_the_screen(FakeApp app, string tool)
    {
        var screen = new Run(app: app).Screen.Current;
        var t = Run.Data.Config.Thresholds;
        var planner = new SlmPlanner(Run.Data.Config.Slm, new SlmPrompt(new ActionCatalog(Run.Data.Commands), Run.Data.Config.Slm), new LevenshteinControlMatcher(t.PartialNameFactor, t.PhoneticScore), t, Run.Data.Config.AppAliases);
        Assert.Equal(tool, Assert.Single(planner.AimAtApps([new PlannedStep(SlmPlanner.Format, new() { ["style"] = "bigger" })], screen)).Tool);
    }

    [Theory]
    [InlineData("18% of 2450", "0.18*2450")]
    [InlineData("18 percent of 2450", "0.18*2450")]
    [InlineData("half of 80", null)]
    public void A_share_of_a_number_is_a_product(string sum, string? keys)
    {
        if (keys is not null) Assert.Equal(keys, SlmPlanner.CalculatorKeys(sum));
        else Assert.DoesNotContain("/", SlmPlanner.CalculatorKeys(sum) ?? "");
    }

    [Theory]
    [InlineData("value=minecraft launcher", true)]
    [InlineData("value=\"minecraft launcher\"", true)]
    [InlineData("collapsed, value=\"google maps\"", true)] // Google and YouTube
    [InlineData("collapsed", false)]
    [InlineData("value=\"\"", false)]
    [InlineData("value=", false)]
    [InlineData(null, false)]
    public void A_search_replaces_the_one_before(string? state, bool cleared)
    {
        var box = new ControlInfo("c30", "Search", "Edit", "SearchBox", [300, 90, 600, 40], [ControlPattern.Value], true) { State = state, Landmark = "content" };
        var steps = SlmPlanner.SearchSteps(new PlannedStep(SlmPlanner.SearchPage, new JsonObject { ["query"] = "chess" }), Shop(box))!;
        Assert.Equal(cleared, steps.Any(s => s.Text("keys") == "ctrl+a"));
        Assert.Equal("chess", steps.Single(s => s.Tool == SlmPlanner.TypeText).Text("text"));
    }

    // ---- An address on its own ----

    private static readonly IReadOnlySet<string> Endings = UnderstandData.Load().Formatting.EmailTlds;

    [Theory]
    [InlineData("amazon.in", "amazon.in")]
    [InlineData("Amazon.in.", "amazon.in")]
    [InlineData("amazon dot in", "amazon.in")]
    [InlineData("www.bbc.co.uk", "www.bbc.co.uk")]
    [InlineData("1mg.com", "1mg.com")]
    [InlineData("amazon in", null)]   // as "sign in"
    [InlineData("sign in", null)]
    [InlineData("go to amazon.in", null)] // the model's, as before
    [InlineData("amazon.in is down", null)]
    [InlineData("report.docx", null)]
    [InlineData("10.30", null)]
    [InlineData("the.in", null)]
    [InlineData("name@amazon.in", null)]
    [InlineData("", null)]
    public void An_address_is_all_that_was_said(string heard, string? address) => Assert.Equal(address, SpokenAddress.Alone(heard, Endings));

    [Theory]
    [InlineData("amazon.in | 0.93")]
    [InlineData("Amazon.in. | 0.93")]
    [InlineData("amazon dot in | 0.93")]
    public async Task It_opens_the_site_without_the_model(string line)
    {
        var assist = new Answers();
        var (_, intent) = await Say(assist, line, Chrome);
        Assert.Equal((IntentKind.Command, IntentAction.Open, "amazon.in"), (intent.Kind, intent.Action, intent.Args["web"]!.GetValue<string>()));
        Assert.Null(intent.Args["app"]); // the browser in front
        Assert.Equal(0.93, intent.Confidence);
        Assert.Equal(0, assist.Asked);
        Assert.Equal(IntentAction.Open, (await Say(null, line, Chrome)).Intent.Action); // also with longer requests turned off
    }

    /// <summary>The recogniser writes "amazon.in" itself. The model read "go to amazon in", and "amazon" was opened, without the ending that was said.</summary>
    [Theory]
    [InlineData("go to amazon.in | 0.93", "amazon.in", "amazon.in")]
    [InlineData("Go to Amazon.in. | 0.93", "amazon.com", "amazon.in")] // the ending is the one that was said
    [InlineData("go to amazon dot in | 0.93", "amazon.in", "amazon.in")]
    [InlineData("go to amazon | 0.93", "amazon.com", "amazon")]        // none said: the browser picks (the user, 21 Dec 2026)
    public async Task The_ending_that_was_said_is_opened(string line, string written, string opened)
    {
        var assist = new Answers([Call("go_to_website", $$"""{"address":"{{written}}"}""")]);
        var (run, intent) = await Say(assist, line, Chrome);
        // An address with its ending is read from the words since 30 Dec 2026, without the model.
        if (opened.Contains('.'))
        {
            Assert.Equal(0, assist.Asked);
            Assert.Contains(run.Pipeline.Escalation.PlanSteps(intent.IntentId)!, step => step.Contains($"“{opened}”", StringComparison.Ordinal));
        }
        else Assert.Contains(run.Pipeline.Escalation.PlanSteps(intent.IntentId)!, step => step.EndsWith($"“{opened}”", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("go to amazon in", "Go to amazon.in.", "go to amazon.in")]
    [InlineData("search bbc co uk for rain and open amazon in", "Search bbc.co.uk for rain and open Amazon.in", "search bbc.co.uk for rain and open amazon.in")]
    [InlineData("sign in to amazon in", "Sign in to amazon.in", "sign in to amazon.in")]
    [InlineData("open report docx", "open report.docx", "open report docx")]
    [InlineData("mail anna amazon in", "mail anna@amazon.in", "mail anna amazon in")]
    [InlineData("go to amazon in", "go to amazon in", "go to amazon in")]
    [InlineData("work out 18 of 2450", "Work out 18% of 2450.", "work out 18% of 2450")]
    [InlineData("add 2 5 and 1 200", "Add 2.5 and 1,200.", "add 2.5 and 1,200")]
    [InlineData("type the meeting is at 3 30", "Type the meeting is at 3:30.", "type the meeting is at 3:30")]
    [InlineData("open page 12", "Open page 12.", "open page 12")]
    public void The_recognisers_own_dots_are_put_back(string heard, string said, string expected) => Assert.Equal(expected, SpokenAddress.Restore(heard, said, Endings));

    [Fact]
    public async Task With_another_app_in_front_a_browser_comes_first()
    {
        var outlook = FakeScreenModel.Outlook(1, 0) with { FocusedField = null };
        var (_, open) = await Say(null, "amazon.in | 0.93", outlook with { OpenApps = ["Outlook", "Google Chrome"] }, p => p.DefaultBrowser = () => "Microsoft Edge");
        Assert.Equal("Google Chrome", open.Args["app"]!.GetValue<string>());
        var (_, closed) = await Say(null, "amazon.in | 0.93", outlook with { OpenApps = ["Outlook"] }, p => p.DefaultBrowser = () => "Microsoft Edge");
        Assert.Equal("Microsoft Edge", closed.Args["app"]!.GetValue<string>());
        Assert.Equal(IntentKind.None, (await Say(null, "amazon.in | 0.93", outlook with { OpenApps = ["Outlook"] })).Intent.Kind);
    }

    /// <summary>Dictated into a mail it is text. In the address bar nobody wants it only written down.</summary>
    [Fact]
    public async Task Where_words_are_dictated_it_is_text_except_in_the_address_bar()
    {
        var run = new Run();
        run.Pipeline.State.ModeFollowsFocus = true;
        var mail = Assert.Single(await run.Pipeline.ProcessAllAsync(Speech("amazon.in | 0.93"), run.Screen.Current)).intent!;
        Assert.Equal(IntentKind.Dictation, mail.Kind);

        var bar = Chrome with { FocusedField = new FocusedField("Address and search bar", "Edit", FieldKind.PlainText, false) };
        Assert.Equal(IntentAction.Open, Assert.Single(await run.Pipeline.ProcessAllAsync(Speech("amazon.in | 0.93"), bar)).intent!.Action);
        Assert.Equal(IntentKind.Dictation, Assert.Single(await run.Pipeline.ProcessAllAsync(Speech("shoes for running | 0.93"), bar)).intent!.Kind);
    }
}
