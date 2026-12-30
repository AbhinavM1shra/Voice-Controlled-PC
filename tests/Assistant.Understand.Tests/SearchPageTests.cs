using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Commands;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// 17 Dec 2026 (live run: "open YouTube and search for Virat Kohli" clicked YouTube's "Search with your voice", read
/// 0.35 s after Enter, and left out the typing): search_page searches any website with its own search box, found on the
/// page when its turn comes; a step whose control is not drawn yet waits for its page. No site is named in the code.
/// </summary>
public class SearchPageTests
{
    private static SlmToolCall Call(string name, string arguments = "{}") => SlmTools.Call(name, JsonValue.Create(arguments));

    private sealed class Answers(params SlmToolCall[][] rounds) : ILanguageAssist
    {
        private int _next;
        public List<SlmToolRequest> Requests { get; } = [];
        public bool IsAvailable => true;
        public string Model => "fake-qwen3";
        public bool SupportsTools => true;
        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => Task.FromResult<SlmReply?>(new SlmReply("0", 0.9));

        public Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            if (request.Prewarm) return Task.FromResult<SlmToolReply?>(new SlmToolReply([], ""));
            Requests.Add(request);
            var calls = _next < rounds.Length ? rounds[_next++] : [];
            foreach (var call in calls) request.OnCall?.Invoke(call);
            return Task.FromResult<SlmToolReply?>(new SlmToolReply(calls, calls.Length == 0 ? "none" : ""));
        }
    }

    /// <summary>
    /// A web page in Chrome as UI Automation gives it: the address bar in the toolbar (landmark menu) holding the
    /// page's address, then the page's own controls (landmark content).
    /// </summary>
    private static ScreenSnapshot Page(int snapshotId, string title, string address, params ControlInfo[] page) => new()
    {
        TMs = 30_000,
        SnapshotId = snapshotId,
        FocusedApp = new FocusedApp("chrome.exe", "Google Chrome", $"{title} - Google Chrome"),
        FocusedField = null,
        ListState = ListState.None,
        OpenApps = ["Google Chrome"],
        Controls =
        [
            new ControlInfo("c1", $"{title} - Google Chrome", "Window", "Chrome_WidgetWin_1", [0, 0, 1920, 1080], [ControlPattern.Window], true),
            new ControlInfo("c2", "Address and search bar", "Edit", "", [160, 48, 1400, 34], [ControlPattern.Value], true) { Landmark = "menu", State = $"value={address}" },
            .. page.Select((c, i) => c with { Id = $"c{i + 3}", Landmark = c.Landmark ?? "content" }),
        ],
    };

    /// <summary>YouTube's top bar as Chrome showed it on 17 Dec 2026: the search box, its search button, and voice search.</summary>
    private static readonly ControlInfo[] YouTubeTop =
    [
        new("", "Search", "ComboBox", "", [700, 70, 560, 40], [ControlPattern.Value], true),
        new("", "Search", "Button", "", [1260, 70, 64, 40], [ControlPattern.Invoke], true),
        new("", "Search with your voice", "Button", "", [1340, 70, 40, 40], [ControlPattern.Invoke], true),
        new("", "Shorts", "Hyperlink", "", [10, 200, 200, 40], [ControlPattern.Invoke], true),
    ];

    private static ScreenSnapshot YouTube(int snapshotId) => Page(snapshotId, "YouTube", "youtube.com", YouTubeTop);
    private static ScreenSnapshot Loading(int snapshotId) => Page(snapshotId, "youtube.com", "youtube.com");

    private static async Task<(Run Run, Intent First)> Say(Answers assist, string line, UnderstandData? data = null)
    {
        var run = new Run(app: FakeApp.Chrome, assist: assist, data: data);
        run.Screen.SetFieldFocused(false);
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse(line), run.Screen.Current);
        var intent = Assert.Single(results).intent!;
        ContractSchema.AssertValid(intent);
        return (run, intent);
    }

    private static ActionResult Done(Intent intent) => new()
    {
        TMs = 20_000, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = intent.SnapshotId,
        Action = intent.Action, Target = intent.Target, Status = ActionStatus.Done, Verified = null, Method = ExecMethod.Keyboard,
        StateBefore = null, StateAfter = null, Error = null, Sensitive = false, Say = null, Undo = null, ExecMs = 1, VerifyMs = 0,
    };

    /// <summary>The next step after <paramref name="done"/>, read on <paramref name="screen"/>; <paramref name="later"/>: the screens read again, in turn (the last one stays).</summary>
    private static async Task<PlanNext> Next(Run run, Intent done, ScreenSnapshot screen, params ScreenSnapshot[] later)
    {
        var again = new Queue<ScreenSnapshot>(later);
        var next = await run.Pipeline.NextStepAsync(Done(done), screen, default,
            later.Length == 0 ? null : _ => Task.FromResult(again.Count > 1 ? again.Dequeue() : again.Peek()));
        foreach (var i in next.Intents) ContractSchema.AssertValid(i);
        return next;
    }

    private static string Did(Intent intent) => ContractEnum.ToWire(intent.Action)
        + (intent.Args["keys"] is JsonArray keys ? " " + string.Join("+", keys.Select(k => k!.GetValue<string>()))
            : intent.Args["text"] is JsonValue text ? " " + text.GetValue<string>()
            : intent.Target is { ControlId: not null } target ? $" {target.Name} ({target.ControlType})" : "");

    private static readonly SlmToolCall[] TabYouTubeSearch =
    [
        Call("press_keys", """{"keys":"ctrl+t"}"""), Call("go_to_website", """{"address":"youtube.com"}"""), Call("search_page", """{"query":"virat kohli"}"""),
    ];

    private const string Asked = "get me a fresh tab, take me to youtube and look for virat kohli there | 0.95";

    /// <summary>Ctrl+T, then Ctrl+L, the address and Enter on the new tab: the intent for Enter.</summary>
    private static async Task<Intent> ToEnter(Run run, Intent first)
    {
        Assert.Equal("press_keys ctrl+t", Did(first));
        var intent = first;
        foreach (var expected in new[] { "press_keys ctrl+l", "type_text youtube", "press_keys enter" })
        {
            intent = Assert.Single((await Next(run, intent, run.Screen.Current)).Intents);
            Assert.Equal(expected, Did(intent));
        }
        return intent;
    }

    [Fact]
    public async Task A_search_runs_in_the_pages_own_search_box()
    {
        var (run, first) = await Say(new Answers(TabYouTubeSearch), Asked);
        var enter = await ToEnter(run, first);

        var focus = Assert.Single((await Next(run, enter, YouTube(950))).Intents);
        Assert.Equal("focus Search (ComboBox)", Did(focus)); // not "Search with your voice", not the Search button
        Assert.Equal("c3", focus.Target!.ControlId);
        var typing = Assert.Single((await Next(run, focus, YouTube(951))).Intents);
        Assert.Equal("type_text virat kohli", Did(typing));
        var search = Assert.Single((await Next(run, typing, YouTube(952))).Intents);
        Assert.Equal("press_keys enter", Did(search));
        Assert.Equal(7, search.Args[SlmEscalation.PlanStepsArg]!.GetValue<int>());

        var end = await Next(run, search, YouTube(953));
        Assert.Empty(end.Intents);
        Assert.Equal(SayKeys.PlanDone, end.Say!.Key);
    }

    /// <summary>28 Dec 2026 (act.one_step_search, as understand.yaml has it): the address goes in one step, its page is waited for, and the search is in the page's own box.</summary>
    [Fact]
    public async Task In_one_step_the_address_goes_first_and_then_the_page_is_searched()
    {
        Assert.True(UnderstandData.Load().Config.Act.OneStepSearch);
        var data = Run.Data with { Config = Run.Data.Config with { Act = Run.Data.Config.Act with { OneStepSearch = true } } };
        var (run, first) = await Say(new Answers(TabYouTubeSearch), Asked, data);
        Assert.Equal("press_keys ctrl+t", Did(first));

        var website = Assert.Single((await Next(run, first, run.Screen.Current)).Intents);
        Assert.Equal((IntentAction.Open, "youtube", false, 3), (website.Action, website.Args["web"]!.GetValue<string>()[..7], website.Args["new_tab"]!.GetValue<bool>(), website.Args[SlmEscalation.TogetherArg]!.GetValue<int>()));

        var focus = Assert.Single((await Next(run, website, run.Screen.Current, Loading(960), YouTube(961), YouTube(962))).Intents);
        Assert.Equal("focus Search (ComboBox)", Did(focus));
        Assert.Equal("type_text virat kohli", Did(Assert.Single((await Next(run, focus, YouTube(963))).Intents)));
    }

    /// <summary>28 Dec 2026 (act.check_field): twice in Chrome the box had the cursor, and a moment later the words were not in it. Now they are typed only while it has it.</summary>
    [Fact]
    public async Task The_words_of_a_search_name_the_box_they_are_for()
    {
        var (run, first) = await Say(new Answers(TabYouTubeSearch), Asked);
        var focus = Assert.Single((await Next(run, await ToEnter(run, first), YouTube(950))).Intents);

        var typed = Assert.Single((await Next(run, focus, YouTube(951))).Intents);
        Assert.Equal("type_text virat kohli", Did(typed));
        var into = typed.Args[SlmEscalation.IntoArg]!;
        Assert.Equal(("Search", "ComboBox", 700), (into["name"]!.GetValue<string>(), into["control_type"]!.GetValue<string>(), into["rect"]![0]!.GetValue<int>()));
    }

    [Fact]
    public async Task A_search_waits_for_the_page_to_load()
    {
        var (run, first) = await Say(new Answers(TabYouTubeSearch), Asked);
        var enter = await ToEnter(run, first);

        // Read 0.35 s after Enter, the page has not drawn yet; it has on the second read again.
        var focus = Assert.Single((await Next(run, enter, Loading(960), Loading(961), YouTube(962))).Intents);

        Assert.Equal("focus Search (ComboBox)", Did(focus));
        Assert.Equal(962, focus.SnapshotId); // bound on the screen it was found on
    }

    [Fact]
    public async Task A_click_waits_for_its_control_to_appear()
    {
        var assist = new Answers([Call("go_to_website", """{"address":"youtube.com"}"""), Call("click", """{"name":"Shorts"}""")]);
        var (run, first) = await Say(assist, "take me to youtube and open the shorts | 0.95");
        Assert.Equal("press_keys ctrl+l", Did(first));
        var intent = first;
        for (var n = 0; n < 2; n++) intent = Assert.Single((await Next(run, intent, run.Screen.Current)).Intents);
        Assert.Equal("press_keys enter", Did(intent));

        var click = Assert.Single((await Next(run, intent, Loading(970), Loading(971), YouTube(972))).Intents);

        Assert.Equal("invoke Shorts (Hyperlink)", Did(click));
        Assert.Single(assist.Requests); // found by waiting: no repair asked
    }

    [Fact]
    public async Task Typing_after_a_website_waits_for_the_page_it_loaded()
    {
        // 17 Dec 2026 live run: "flipkart" typed and Enter, then the search words typed 0.9 s later into a page still loading.
        var assist = new Answers([Call("press_keys", """{"keys":"ctrl+t"}"""), Call("go_to_website", """{"address":"flipkart.com"}"""),
            Call("type_text", """{"text":"running shoes"}""")]);
        var (run, first) = await Say(assist, "open a new tab go to flipkart and type running shoes | 0.95");
        var intent = first;
        foreach (var expected in new[] { "press_keys ctrl+l", "type_text flipkart", "press_keys enter" })
        {
            intent = Assert.Single((await Next(run, intent, run.Screen.Current)).Intents);
            Assert.Equal(expected, Did(intent));
        }
        var box = new ControlInfo("", "Search for Products, Brands and More", "Edit", "", [400, 20, 600, 40], [ControlPattern.Value], true);

        // Read just after Enter: the title has not changed yet; then the page loads, draws its search box, and stays.
        var focus = Assert.Single((await Next(run, intent, Page(990, "New Tab", ""), Page(991, "flipkart.com", "flipkart.com"),
            Page(992, "Flipkart", "flipkart.com", box), Page(993, "Flipkart", "flipkart.com", box))).Intents);

        Assert.Equal(993, focus.SnapshotId); // sent once the page had settled
        // Nothing on the page has the keyboard: typed there, the words would go nowhere. They go in its search box.
        Assert.Equal("focus Search for Products, Brands and More (Edit)", Did(focus));
        var typing = Assert.Single((await Next(run, focus, Page(994, "Flipkart", "flipkart.com", box))).Intents);
        Assert.Equal("type_text running shoes", Did(typing));
        var search = Assert.Single((await Next(run, typing, Page(995, "Flipkart", "flipkart.com", box))).Intents);
        Assert.Equal("press_keys enter", Did(search));
    }

    [Fact]
    public async Task Typing_on_a_page_that_put_the_caret_in_a_field_types_there()
    {
        var assist = new Answers([Call("go_to_website", """{"address":"docs.example.com"}"""), Call("type_text", """{"text":"running shoes"}""")]);
        var (run, first) = await Say(assist, "please visit docs.example.com for me and there type running shoes | 0.95");
        var intent = first;
        for (var n = 0; n < 2; n++) intent = Assert.Single((await Next(run, intent, run.Screen.Current)).Intents);
        Assert.Equal("press_keys enter", Did(intent));
        var box = new ControlInfo("", "Search", "Edit", "", [400, 20, 600, 40], [ControlPattern.Value], true);
        var page = Page(996, "Untitled document", "docs.example.com", box) with { FocusedField = new FocusedField("Document", "Edit", FieldKind.RichText, false) };

        var typing = Assert.Single((await Next(run, intent, page)).Intents);

        Assert.Equal("type_text running shoes", Did(typing));
    }

    [Fact]
    public async Task A_step_after_opening_an_app_waits_for_the_app_to_come_up()
    {
        // 17 Dec 2026 live run 14:57: read 350 ms after Chrome was brought up, the old window was still in front.
        var assist = new Answers([Call("open_app", """{"app":"notepad"}"""), Call("type_text", """{"text":"hello"}""")]);
        var (run, first) = await Say(assist, "bring up notepad and write hello in it | 0.95");
        Assert.Equal(IntentAction.OpenApp, first.Action);
        var notepad = new ScreenSnapshot
        {
            TMs = 30_000, SnapshotId = 1101, FocusedApp = new FocusedApp("notepad.exe", "Notepad", "Untitled - Notepad"),
            FocusedField = new FocusedField("Text editor", "Document", FieldKind.PlainText, false), ListState = ListState.None, OpenApps = ["Notepad"],
            Controls = [new ControlInfo("c1", "Untitled - Notepad", "Window", "", [0, 0, 800, 600], [ControlPattern.Window], true)],
        };

        var typing = Assert.Single((await Next(run, first, Page(1100, "New Tab", ""), notepad, notepad with { SnapshotId = 1102 })).Intents);

        Assert.Equal("type_text hello", Did(typing));
        Assert.Equal(1102, typing.SnapshotId); // bound in Notepad, not on the screen read before it came up
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_click_is_never_aimed_at_the_page_itself(bool linkThere)
    {
        // 17 Dec 2026 live run 14:53: click("amazon") was matched to the page (its Document), whose middle was clicked.
        var assist = new Answers([Call("go_to_website", """{"address":"amazon.com"}"""), Call("click", """{"name":"amazon"}""")]);
        var (run, first) = await Say(assist, "take me to amazon.com and press the amazon thing there | 0.95");
        var intent = first;
        for (var n = 0; n < 2; n++) intent = Assert.Single((await Next(run, intent, run.Screen.Current)).Intents);
        Assert.Equal("press_keys enter", Did(intent));
        var page = new ControlInfo("", "Amazon.com. Spend less. Smile more.", "Document", "", [0, 120, 1920, 900], [ControlPattern.Scroll], true);
        var link = new ControlInfo("", "Amazon", "Hyperlink", "", [20, 130, 120, 40], [ControlPattern.Invoke], true);
        var screen = linkThere ? Page(1200, "Amazon.com", "amazon.com", page, link) : Page(1200, "Amazon.com", "amazon.com", page);

        var next = await Next(run, intent, screen);

        if (linkThere) Assert.Equal("invoke Amazon (Hyperlink)", Did(Assert.Single(next.Intents)));
        else
        {
            Assert.Empty(next.Intents); // not the page: the repair found nothing, and the plan stops and says so
            Assert.NotNull(next.Stop);
        }
    }

    [Fact]
    public async Task A_step_that_changed_no_title_goes_on_at_once()
    {
        var (run, first) = await Say(new Answers(TabYouTubeSearch), Asked);

        // Ctrl+T on the New Tab page leaves the title as it was: Ctrl+L is sent on the screen read just after.
        var next = Assert.Single((await Next(run, first, Page(995, "New Tab", ""), Page(996, "Other", "x"))).Intents);

        Assert.Equal("press_keys ctrl+l", Did(next));
        Assert.Equal(995, next.SnapshotId);
    }

    [Fact]
    public async Task A_search_on_an_empty_tab_searches_from_the_address_bar()
    {
        // 17 Dec 2026 live run 15:04 and 15:50: "search for ..." on a new tab was rejected: no search box.
        var run = new Run(app: FakeApp.Chrome, assist: new Answers([Call("search_page", """{"query":"weather in bangalore"}""")]));
        var newTab = Page(1300, "New Tab", "");

        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse("look up weather in bangalore for me | 0.95"), newTab);

        var first = Assert.Single(results).intent!;
        Assert.Equal("press_keys ctrl+l", Did(first));
        var typing = Assert.Single((await Next(run, first, newTab)).Intents);
        Assert.Equal("type_text weather in bangalore", Did(typing));
        Assert.Equal("press_keys enter", Did(Assert.Single((await Next(run, typing, newTab)).Intents)));
    }

    [Fact]
    public async Task A_search_after_opening_the_browser_on_an_empty_tab_searches_from_the_address_bar()
    {
        var assist = new Answers([Call("open_app", """{"app":"chrome"}"""), Call("search_page", """{"query":"weather in bangalore"}""")]);
        var run = new Run(app: FakeApp.Word, assist: assist, data: Run.WholeSentences);
        run.Screen.SetFieldFocused(false);
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse("chrome please and there the weather in bangalore | 0.95"), run.Screen.Current);
        var first = Assert.Single(results).intent!;
        Assert.Equal(IntentAction.OpenApp, first.Action);

        var next = Assert.Single((await Next(run, first, Page(1310, "New Tab", ""))).Intents);

        Assert.Equal("press_keys ctrl+l", Did(next));
    }

    [Fact]
    public async Task A_page_without_a_search_box_has_a_button_for_it()
    {
        var (run, first) = await Say(new Answers(TabYouTubeSearch), Asked);
        var enter = await ToEnter(run, first);
        var button = new ControlInfo("", "Open quick search, type / to search", "Button", "", [900, 110, 400, 40], [ControlPattern.Invoke], true);

        var press = Assert.Single((await Next(run, enter, Page(980, "Some page", "example.com", button))).Intents);
        Assert.Equal((IntentAction.Invoke, "c3"), (press.Action, press.Target!.ControlId));

        // What it opens has the box.
        var opened = Page(981, "Some page", "example.com", button, new ControlInfo("", "Search", "ComboBox", "", [700, 70, 560, 40], [ControlPattern.Value], true) { Landmark = "dialog" });
        var box = Assert.Single((await Next(run, press, opened)).Intents);
        Assert.Equal((IntentAction.Focus, "c4"), (box.Action, box.Target!.ControlId));
        Assert.Equal("type_text virat kohli", Did(Assert.Single((await Next(run, box, opened with { SnapshotId = 982 })).Intents)));
    }

    /// <summary>Until 29 Dec 2026 the plan stopped there, and nothing was searched.</summary>
    [Fact]
    public async Task Without_box_and_button_the_web_is_searched_on_that_site()
    {
        var (run, first) = await Say(new Answers(TabYouTubeSearch), Asked);
        var enter = await ToEnter(run, first);
        var keys = Assert.Single((await Next(run, enter, Page(980, "Some page", "example.com", new ControlInfo("", "Search with your voice", "Button", "", [10, 10, 40, 40], [ControlPattern.Invoke], true)))).Intents);
        Assert.Equal("press_keys ctrl+l", Did(keys));
        Assert.Equal("type_text virat kohli site:example.com", Did(Assert.Single((await Next(run, keys, Page(981, "Some page", "example.com"))).Intents)));
    }

    /// <summary>29 Dec 2026: "open google maps and search for beaches in goa" typed "beaches in goa" before "google maps" into Google's own box.</summary>
    [Fact]
    public async Task A_site_said_without_its_ending_is_opened_from_the_results()
    {
        var (run, first) = await Say(new Answers([Call("go_to_website", """{"address":"google maps"}"""), Call("search_page", """{"query":"beaches in goa"}""")]), "open google maps and search for beaches in goa | 0.95");
        var typed = Assert.Single((await Next(run, first, Page(970, "New Tab", ""))).Intents);
        var enter = Assert.Single((await Next(run, typed, Page(971, "New Tab", "google maps"))).Intents);
        Assert.Equal("press_keys enter", Did(enter));
        var results = Page(972, "google maps - Google Search", "google.com/search?q=google+maps",
            new ControlInfo("", "Search", "ComboBox", "", [300, 230, 1400, 100], [ControlPattern.Value], true) { State = "collapsed, value=\"google maps\"" },
            new ControlInfo("", "Google Maps – Apps on Google Play Google Play https://play.google.com › store › apps", "Hyperlink", "", [325, 400, 700, 142], [ControlPattern.Invoke], true),
            new ControlInfo("", "Google Maps Google Maps https://maps.google.com", "Hyperlink", "", [325, 600, 342, 142], [ControlPattern.Invoke], true));
        var link = Assert.Single((await Next(run, enter, results)).Intents);
        Assert.Equal((IntentAction.Invoke, "c5"), (link.Action, link.Target!.ControlId));
        var maps = Page(973, "Google Maps", "google.com/maps", new ControlInfo("", "Search Google Maps", "ComboBox", "", [100, 100, 300, 40], [ControlPattern.Value], true));
        Assert.Equal((IntentAction.Focus, "c3"), (Assert.Single((await Next(run, link, maps)).Intents) is var box ? (box.Action, box.Target!.ControlId) : default));
    }

    [Theory]
    [InlineData("google maps", "https://maps.google.com", true)]
    [InlineData("google maps", "https://www.google.com › maps", true)]
    [InlineData("stack overflow", "https://stackoverflow.com", true)]
    [InlineData("flipkart", "https://www.flipkart.com", true)]
    [InlineData("times of india", "https://timesofindia.indiatimes.com", true)]
    [InlineData("google maps", "https://play.google.com › store › apps › details", false)]
    [InlineData("weather in goa", "https://www.accuweather.com › en › in › goa", false)]
    [InlineData("flipkart", "https://en.wikipedia.org › wiki › Flipkart", false)]
    public void The_site_itself_is_told_by_its_address(string name, string address, bool isIt)
    {
        var page = Page(990, $"{name} - Google Search", "", new ControlInfo("", $"Some title {address}", "Hyperlink", "", [325, 600, 342, 142], [ControlPattern.Invoke], true));
        Assert.Equal(isIt, SitePages.LinkTo(name, page) is not null);
    }

    [Fact]
    public void The_search_box_is_one_that_takes_text_in_the_page()
    {
        Assert.Equal("c3", SlmPlanner.SearchBox(YouTube(1))!.Id);
        // Only buttons named search, and the address bar: no search box.
        Assert.Null(SlmPlanner.SearchBox(Page(2, "Some page", "example.com",
            new ControlInfo("", "Search", "Button", "", [10, 10, 40, 40], [ControlPattern.Invoke], true),
            new ControlInfo("", "Search with your voice", "Button", "", [60, 10, 40, 40], [ControlPattern.Invoke], true))));
        // Any site's wording: "Search Wikipedia", "Search for products, brands and more".
        Assert.Equal("Search Wikipedia", SlmPlanner.SearchBox(Page(3, "Wikipedia", "wikipedia.org",
            new ControlInfo("", "Search Wikipedia", "Edit", "", [600, 20, 400, 30], [ControlPattern.Value], true)))!.Name);
        Assert.Equal("Search for products, brands and more", SlmPlanner.SearchBox(Page(4, "Shop", "shop.example",
            new ControlInfo("", "Search for products, brands and more", "Edit", "", [600, 20, 600, 30], [ControlPattern.Value], true)))!.Name);
        // An address bar the screen model could not place is still not a search box: it holds a web address.
        Assert.Null(SlmPlanner.SearchBox(Page(5, "Some page", "example.com") with
        {
            Controls = [new ControlInfo("c1", "Address and search bar", "Edit", "", [160, 48, 1400, 34], [ControlPattern.Value], true) { State = "value=example.com/page" }],
        }));
    }

    private static SlmPlanner Planner()
    {
        var data = Run.Data;
        var t = data.Config.Thresholds;
        var prompt = new SlmPrompt(new ActionCatalog(data.Commands), data.Config.Slm);
        return new SlmPlanner(data.Config.Slm, prompt, new LevenshteinControlMatcher(t.PartialNameFactor, t.PhoneticScore), t, data.Config.AppAliases) { Settings = data.Settings };
    }

    private static IReadOnlyList<PlannedStep> Kept(string heard, params SlmToolCall[] calls) =>
        SlmPlanner.KeepSaid(Planner().Read(calls, out _)!, heard, out _);

    [Fact]
    public void The_words_searched_for_must_have_been_said()
    {
        Assert.Single(Kept("search youtube for virat kohli", Call("search_page", """{"query":"Virat Kohli"}""")));
        Assert.Empty(Kept("search youtube for him", Call("search_page", """{"query":"virat kohli"}""")));
        // The model may write the search into the address itself: its words are checked the same way, for any site.
        Assert.Single(Kept("search youtube for virat kohli", Call("go_to_website", """{"address":"youtube.com/results?search_query=virat+kohli"}""")));
        Assert.Empty(Kept("search youtube for cricket", Call("go_to_website", """{"address":"youtube.com/results?search_query=virat+kohli"}""")));
    }

    [Fact]
    public void Search_tools_the_model_names_otherwise_are_search_page()
    {
        var steps = Planner().Read([Call("search", """{"text":"black holes"}""")], out var problem);
        Assert.Null(problem);
        var step = Assert.Single(steps!);
        Assert.Equal(SlmPlanner.SearchPage, step.Tool);
        Assert.Equal("black holes", step.Text("query"));
    }

    [Fact]
    public void A_search_on_a_new_tab_is_typed_in_the_address_bar()
    {
        // 17 Dec 2026 (SLM test): "open a new tab and search for weather in Bangalore" -> ctrl+t; search_page. A new tab
        // has no website to search, so the browser's own search runs it.
        var steps = Planner().Read([Call("press_keys", """{"keys":"ctrl+t"}"""), Call("search_page", """{"query":"weather in Bangalore"}""")], out _)!;

        var aimed = Planner().AimAtApps(steps, Page(1, "New Tab", ""));

        Assert.Equal(["press_keys", "press_keys", "type_text", "press_keys"], aimed.Select(s => s.Tool));
        Assert.Equal("weather in Bangalore", aimed[2].Text("text"));
    }

    [Fact]
    public void An_enter_after_going_to_a_website_is_not_pressed_twice()
    {
        // 17 Dec 2026 live run: go_to_website(youtube); press_keys(enter) pressed Enter on the page as well.
        var steps = Planner().Read([Call("go_to_website", """{"address":"youtube.com"}"""), Call("press_keys", """{"keys":"enter"}"""),
            Call("search_page", """{"query":"virat kohli"}""")], out _)!;

        var aimed = Planner().AimAtApps(steps, Page(1, "New Tab", ""));

        Assert.Equal(["press_keys", "type_text", "press_keys", "search_page"], aimed.Select(s => s.Tool));
    }
}
