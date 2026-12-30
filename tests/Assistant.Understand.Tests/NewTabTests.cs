using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Assist.V2;
using Assistant.Understand.Commands;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// 28 Dec 2026, from the field log and a replay of it: "open a new tab and search for ..." without a browser in front, and
/// plans the model guessed from words that were no request or were heard unsurely.
/// </summary>
public class NewTabTests
{
    private static readonly UnderstandData V2 = Run.WithSites with { Config = Run.WithSites.Config with { Slm = Run.Data.Config.Slm with { Planner = PlannerVersion.V2 } } };

    /// <summary>The short planner's model: writes these lines, the first one ahead of the rest as the server streams it.</summary>
    /// <param name="goal">It takes the words for something the PC could help with, which "some issues" needs to be planned at all.</param>
    private sealed class Writes(string answer, bool goal = false) : ILanguageAssist
    {
        public bool IsAvailable => true;
        public string Model => "fake-qwen3.5";
        public bool SupportsTools => true;

        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) =>
            Task.FromResult<SlmReply?>(new SlmReply(request.Ask is SlmAsk.Remark or SlmAsk.NamesWindow || goal && request.Ask is SlmAsk.Goal or SlmAsk.GoalNow or SlmAsk.GoalHelps or SlmAsk.GoalServes ? "yes" : "0", 0.9));

        public async Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            if (request.Prewarm) return new SlmToolReply([], "");
            if (request.ReadFirstLine is { } first && request.OnCall is { } onCall && OpenAiCompatibleAssist.FirstWholeLine(answer + "\n") is { } line && first(line) is { } call)
            {
                onCall(call);
                await Task.Delay(100, ct).ConfigureAwait(false); // the rest is still being written
            }
            return new SlmToolReply(request.ReadLines?.Invoke(answer) ?? [], answer);
        }
    }

    private static ScreenSnapshot In(string process, string app, bool tabs = false, params OpenWindow[] behind) => new()
    {
        TMs = 1, SnapshotId = 1, FocusedApp = new FocusedApp(process, app, app), FocusedField = null, ListState = ListState.None,
        Controls =
        [
            new ControlInfo("c1", app, "Window", "", [0, 0, 1000, 800], [ControlPattern.Window], true),
            .. tabs ? [new ControlInfo("c2", "First", "TabItem", "", [0, 0, 100, 30], [ControlPattern.SelectionItem], true)] : Array.Empty<ControlInfo>(),
        ],
        OpenWindows = [new OpenWindow(app, ""), .. behind],
    };

    private static readonly ScreenSnapshot Terminal = In("WindowsTerminal.exe", "Windows Terminal", tabs: true, new OpenWindow("Notepad", "note.txt") { Recent = 1 }, new OpenWindow("Microsoft Edge", "News") { Recent = 2 });
    private static readonly ScreenSnapshot Chrome = In("chrome.exe", "Google Chrome", tabs: true);

    private static async Task<(Run Run, Intent Intent)> Say(string answer, string line, ScreenSnapshot screen, bool goal = false)
    {
        var run = new Run(assist: new Writes(answer, goal), data: V2);
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse(line), screen);
        var intent = results[^1].intent!;
        ContractSchema.AssertValid(intent);
        return (run, intent);
    }

    private static bool AsksFirst(Intent intent) => intent.Args[CommandEngine.AskFirstArg]?.GetValue<bool>() == true;

    private static PlannedStep Keys(string keys) => new(SlmPlanner.PressKeys, new JsonObject { ["keys"] = keys });
    private static PlannedStep Type(string text) => new(SlmPlanner.TypeText, new JsonObject { ["text"] = text });
    private static PlannedStep Open(string app) => new(SlmPlanner.OpenApp, new JsonObject { ["app"] = app });

    private static string Fixed(string heard, ScreenSnapshot screen, params PlannedStep[] steps) =>
        string.Join("; ", NewTab.Fix(steps, heard, screen, new HashSet<string> { "chrome", "google chrome" }).Select(SlmPlanner.Describe));

    // ---- a new tab -----------------------------------------------------------------------------

    [Fact]
    public async Task A_search_in_a_new_tab_goes_to_the_browser_in_one_step()
    {
        // What the current model writes with a terminal in front. "open a new tab" used to start at once, as an app of that name.
        var (_, intent) = await Say("open a new tab\nkeys ctrl+t\ntype cat videos", "open a new tab and search for cat videos | 0.95", Terminal);

        Assert.Equal(IntentAction.Open, intent.Action);
        Assert.Null(intent.Args["slm_early_start"]);
        Assert.Equal("cat videos", intent.Args[SlmEscalation.WebArg]!.GetValue<string>());
        Assert.True(intent.Args[SlmEscalation.NewTabArg]!.GetValue<bool>());
        Assert.Equal("Microsoft Edge", intent.Args["app"]!.GetValue<string>()); // the browser that is open, not the one that is likelier
    }

    [Fact]
    public async Task In_the_browser_the_same_words_open_one_tab_there()
    {
        var (_, intent) = await Say("open a new tab\nkeys ctrl+t\ntype cat videos", "open a new tab and search for cat videos | 0.95", Chrome);

        Assert.Equal(IntentAction.Open, intent.Action);
        Assert.Equal("cat videos", intent.Args[SlmEscalation.WebArg]!.GetValue<string>());
        Assert.Null(intent.Args["app"]);
    }

    [Theory]
    [InlineData("chrome.exe", "Google Chrome", true, "press Ctrl+T")]
    [InlineData("explorer.exe", "File Explorer", true, "press Ctrl+T")]                 // it has tabs of its own
    [InlineData("OUTLOOK.EXE", "Outlook", false, "open google chrome; press Ctrl+T")]
    [InlineData("Code.exe", "Visual Studio Code", true, "open google chrome; press Ctrl+T")]     // there Ctrl+T looks for a symbol
    [InlineData("WindowsTerminal.exe", "Windows Terminal", true, "open google chrome; press Ctrl+T")]
    public void A_new_tab_is_opened_where_there_are_tabs_or_in_the_browser(string process, string app, bool tabs, string steps) =>
        Assert.Equal(steps, Fixed("open a new tab", In(process, app, tabs), Keys("ctrl+t")));

    [Fact]
    public void A_search_is_for_the_browser_also_when_the_window_has_tabs() =>
        Assert.Equal("open google chrome; press Ctrl+T; type “cat videos”; press Enter",
            Fixed("open a new tab and search for cat videos", In("explorer.exe", "File Explorer", tabs: true), Keys("ctrl+t"), Type("cat videos")));

    [Fact]
    public void The_browser_they_name_comes_first() =>
        Assert.Equal("open edge; press Ctrl+T", Fixed("open a new tab in edge", In("OUTLOOK.EXE", "Outlook"), Keys("ctrl+t")));

    [Theory]
    [InlineData("open a new tab in outlook")]            // they name the window in front
    [InlineData("a new tab in outlook please")]
    public void A_window_they_name_keeps_its_keys(string heard) =>
        Assert.Equal("press Ctrl+T", Fixed(heard, In("OUTLOOK.EXE", "Outlook"), Keys("ctrl+t")));

    [Fact]
    public void An_app_the_plan_opens_first_keeps_what_follows() =>
        Assert.Equal("open notepad; press Ctrl+T; type “hello”", Fixed("open notepad and a new tab and put hello", Terminal, Open("notepad"), Keys("ctrl+t"), Type("hello")));

    [Theory]
    [InlineData("open a new tab and type cat videos", "press Ctrl+T; type “cat videos”")]                   // they asked for the words only
    [InlineData("open a new tab and go to youtube", "press Ctrl+T; type “cat videos”; press Enter")]
    public void Words_for_the_address_bar_get_their_enter_unless_they_are_only_to_be_typed(string heard, string steps) =>
        Assert.Equal(steps, Fixed(heard, Chrome, Keys("ctrl+t"), Type("cat videos")));

    [Theory]
    [InlineData("open a new tab", "press Ctrl+T")]
    [InlineData("open two new tabs", "press Ctrl+T; press Ctrl+T")]
    [InlineData("open a new tab and then another tab", "press Ctrl+T; press Ctrl+T")]
    public void One_tab_asked_for_is_opened_once(string heard, string steps) => Assert.Equal(steps, Fixed(heard, Chrome, Keys("ctrl+t"), Keys("ctrl+t")));

    // ---- searches as the model writes them -----------------------------------------------------------

    private static ScreenSnapshot WithBox(string process, string app, string box) =>
        In(process, app) with { Controls = [new ControlInfo("c1", app, "Window", "", [0, 0, 1000, 800], [ControlPattern.Window], true), new ControlInfo("c2", box, "Edit", "", [600, 10, 200, 30], [ControlPattern.Value], true)] };

    [Fact]
    public void A_console_s_own_new_tab_is_no_place_to_search() =>
        Assert.Equal("open Microsoft Edge; press Ctrl+T; type “cat videos”; press Enter; click first video",
            Fixed("open a new tab search for cat videos and click the first video", Terminal, Keys("ctrl+shift+t"), Type("cat videos"), Keys("enter"), new(SlmPlanner.Click, new JsonObject { ["name"] = "first video" })));

    [Fact]
    public void A_new_tab_of_the_console_is_left_alone() =>
        Assert.Equal("press Ctrl+Shift+T", Fixed("open a new terminal tab", Terminal, Keys("ctrl+shift+t")));

    [Fact]
    public void Words_to_search_for_get_a_tab_in_the_browser_that_was_opened() =>
        Assert.Equal("open google chrome; press Ctrl+T; type “weather in pune”; press Enter", Fixed("use chrome to search the weather in pune", Terminal, Open("google chrome"), Type("weather in pune")));

    [Fact]
    public void The_words_search_for_are_not_searched_for()
    {
        const string Said = "open a new tab and in there search for some music";
        Assert.Equal("press Ctrl+T; type “some music”; press Enter", Fixed(Said, Chrome, Keys("ctrl+t"), Type("search for some music"), Keys("enter")));
        Assert.Equal("open google chrome; press Ctrl+T; type “some music”; press Enter", Fixed(Said, Terminal, Open("google chrome"), Type("Search for some music"), Keys("enter")));
        Assert.Equal("press Ctrl+T; type “search for some music”", Fixed("open a new tab and type search for some music", Chrome, Keys("ctrl+t"), Type("search for some music")));
        Assert.Equal("press Ctrl+N; type “search for the cause”", Fixed("make a new note to search for the cause", In("notepad.exe", "Notepad"), Keys("ctrl+n"), Type("search for the cause")));
    }

    [Theory]
    [InlineData("explorer.exe", "File Explorer", "Search Downloads", "click Search Downloads; type “invoices”; press Enter")]
    [InlineData("OUTLOOK.EXE", "Outlook", "Search", "click Search; type “invoices”; press Enter")]
    [InlineData("claude.exe", "Claude", "Search", "type “invoices”")]                                     // lists while one types: Enter would open the first
    [InlineData("OUTLOOK.EXE", "Outlook", "To", "type “invoices”")]
    public void A_window_s_own_search_box_is_clicked_first_and_gets_enter(string process, string app, string box, string steps) =>
        Assert.Equal(steps, Fixed("search for invoices", WithBox(process, app, box), Type("invoices")));

    [Fact]
    public void Enter_follows_words_in_a_search_box_the_plan_clicked()
    {
        PlannedStep click = new(SlmPlanner.Click, new JsonObject { ["name"] = "Search mail" });
        Assert.Equal("click Search mail; type “invoices”; press Enter", Fixed("search for invoices", WithBox("OUTLOOK.EXE", "Outlook", "Search mail"), click, Type("invoices")));
        Assert.Equal("click Search mail; type “invoices”", Fixed("click search mail and type invoices", WithBox("OUTLOOK.EXE", "Outlook", "Search mail"), click, Type("invoices")));
    }

    // ---- websites as the model writes them --------------------------------------------------------------

    [Theory]
    [InlineData("i feel like watching something on youtube | 0.95", "open youtube", "youtube.com")]
    [InlineData("i want to see what my friends did on face book | 0.95", "open facebook", "facebook.com")]
    [InlineData("i wonder what google says about the weather in pune | 0.95", "open google\ntype weather in pune", "weather in pune")]
    public async Task A_website_the_model_takes_for_an_app_is_opened_in_the_browser(string line, string answer, string typed)
    {
        foreach (var screen in (ScreenSnapshot[])[Chrome, Terminal])
        {
            var (_, intent) = await Say(answer, line, screen);
            Assert.Equal(IntentAction.Open, intent.Action);
            Assert.Null(intent.Args["slm_early_start"]);
            Assert.Equal(typed, intent.Args[SlmEscalation.WebArg]!.GetValue<string>());
            Assert.Equal(screen == Chrome ? null : "Microsoft Edge", intent.Args["app"]?.GetValue<string>());
        }
    }

    [Theory]
    [InlineData("open browser")]
    [InlineData("open web browser")]
    [InlineData("switch browser")]
    public async Task Any_browser_is_the_one_used_last(string answer)
    {
        var (_, intent) = await Say(answer, "i need my browser for a moment | 0.95", Terminal);
        Assert.Equal("Microsoft Edge", intent.Args["app"]?.GetValue<string>());
    }

    [Fact]
    public async Task A_new_tab_the_model_takes_for_an_app_is_its_keys()
    {
        var (_, intent) = await Say("open new tab", "i would like yet another new tab over here | 0.95", Chrome);

        Assert.Equal(IntentAction.PressKeys, intent.Action);
        Assert.Equal(["ctrl", "t"], intent.Args["keys"]!.AsArray().Select(k => k!.GetValue<string>()));
    }

    [Fact]
    public void A_plan_without_a_tab_is_left_alone()
    {
        IReadOnlyList<PlannedStep> steps = [Open("notepad"), Type("hello")];
        Assert.Same(steps, NewTab.Fix(steps, "open notepad and type hello", Terminal, new HashSet<string>()));
    }

    // ---- words that stop before the end ------------------------------------------------------------

    [Fact]
    public async Task Text_that_was_only_about_to_be_said_is_not_typed()
    {
        var (_, intent) = await Say("open notepad\ntype the", "open notepad and write the | 0.95", Chrome);

        Assert.Equal("notepad", intent.Args["app"]!.GetValue<string>());
        Assert.Equal(1, intent.Args[SlmEscalation.PlanStepsArg]!.GetValue<int>());
    }

    [Fact]
    public async Task A_whole_text_that_ends_on_such_a_word_is_typed()
    {
        var (_, intent) = await Say("open notepad\ntype dear sir and", "open notepad and write dear sir and | 0.79", Chrome);

        Assert.Equal(2, intent.Args[SlmEscalation.PlanStepsArg]!.GetValue<int>());
    }

    // ---- plans that are a guess ----------------------------------------------------------------------

    [Theory]
    [InlineData("some issues | 0.95", "keys ctrl+shift+esc", true)]
    [InlineData("next tab please | 0.95", "keys ctrl+tab", false)]       // names what the keys do
    [InlineData("make it fill the screen | 0.95", "keys f11", false)]    // an order
    public async Task Keys_that_the_words_do_not_ask_for_are_asked_about(string line, string answer, bool asks)
    {
        var (_, intent) = await Say(answer, line, Chrome, goal: true);

        Assert.Equal(IntentAction.PressKeys, intent.Action);
        Assert.Equal(asks, AsksFirst(intent));
    }

    [Theory]
    [InlineData("in this chat look for the address | 0.95", "click Type a message\ntype address\nkeys enter", true)]
    [InlineData("in this chat look for the address | 0.95", "click Search or start a new chat\ntype address\nkeys enter", false)]
    [InlineData("in this chat put good morning and send it | 0.95", "click Type a message\ntype good morning\nkeys enter", false)] // it was said
    public async Task A_message_that_nobody_spoke_of_is_not_sent_unasked(string line, string answer, bool asks)
    {
        var screen = PlainWordsTests.Places["chat"] with { FocusedField = null };
        var (run, intent) = await Say(answer, line, screen);
        var asked = AsksFirst(intent);
        // The first step runs while the rest is still being written.
        while (!asked && (await run.Pipeline.NextStepAsync(Done(intent), screen)).Intents is [{ } next, ..])
        {
            intent = next;
            asked = AsksFirst(next);
        }

        Assert.Equal(asks, asked);
    }

    private static ActionResult Done(Intent intent) => new()
    {
        TMs = 20_000, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = intent.SnapshotId,
        Action = intent.Action, Target = intent.Target, Status = ActionStatus.Done, Verified = null, Method = ExecMethod.Keyboard,
        StateBefore = null, StateAfter = null, Error = null, Sensitive = false, Say = null, Undo = null, ExecMs = 1, VerifyMs = 0,
    };

    [Theory]
    [InlineData("minimize", IntentAction.MinimizeWindow, 0.3, true)]
    [InlineData("volume +10", IntentAction.SystemSet, 0.7, false)]                  // the mean: a wrong one is put right with a word
    [InlineData("volume +10\nopen notepad", IntentAction.SystemSet, 0.3, true)]     // not all of it is harmless
    public async Task Of_words_heard_unsurely_only_what_does_no_harm_runs(string answer, IntentAction action, double confidence, bool asks)
    {
        var (_, intent) = await Say(answer, "shrink:0.9 this:0.95 and:0.95 raise:0.3 volume:0.95 now:0.15 | 0.15", Chrome);

        Assert.Equal(action, intent.Action);
        Assert.Equal((asks, confidence), (AsksFirst(intent), intent.Confidence));
    }
}
