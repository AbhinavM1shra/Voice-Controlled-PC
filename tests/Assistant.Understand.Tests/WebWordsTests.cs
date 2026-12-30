using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Commands;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>28 Dec 2026: requests to a browser, read from the words without the model.</summary>
public class WebWordsTests
{
    private static readonly UnderstandConfig Config = Run.WithSites.Config;

    private static ScreenSnapshot In(string process, string app, params OpenWindow[] behind) => new()
    {
        TMs = 1, SnapshotId = 1, FocusedApp = new FocusedApp(process, app, app), FocusedField = null, ListState = ListState.None,
        Controls = [new ControlInfo("c1", app, "Window", "", [0, 0, 1000, 800], [ControlPattern.Window], true)],
        OpenWindows = [new OpenWindow(app, ""), .. behind],
    };

    private static readonly ScreenSnapshot Chrome = In("chrome.exe", "Google Chrome");
    private static readonly ScreenSnapshot Word = In("WINWORD.EXE", "Word");
    private static readonly ScreenSnapshot Console = In("WindowsTerminal.exe", "Windows Terminal");
    private static readonly HashSet<string> Installed = ["google chrome", "microsoft edge", "notepad", "zoom"];

    private static WebPlan? Read(string said, ScreenSnapshot screen, string? host = null) => new WebWords(Config.Websites, Config.KnownApps, Installed).Read(said, screen, () => host);

    /// <summary>What goes into the address bar.</summary>
    private static string? Typed(WebPlan? plan) => plan?.Steps.FirstOrDefault(s => s.Tool == SlmPlanner.TypeText)?.Text("text");

    // ---- words for the search engine -------------------------------------------------------------------

    [Theory]
    [InlineData("Google the weather in Pune.", "the weather in Pune")]
    [InlineData("google how to clear the cache in chrome", "how to clear the cache in chrome")]     // all of it is the question
    [InlineData("Google for train times to Goa", "train times to Goa")]
    [InlineData("Search the web for wireless mice.", "wireless mice")]
    [InlineData("Search Google for wireless mice", "wireless mice")]
    [InlineData("search on the internet for wireless mice", "wireless mice")]
    [InlineData("Search for wireless mice on Google.", "wireless mice")]
    [InlineData("look up wireless mice online", "wireless mice")]
    [InlineData("Could you please search for wireless mice on the web for me?", "wireless mice")]
    [InlineData("do a Google search for wireless mice", "wireless mice")]
    [InlineData("Open a new tab and search for cat videos.", "cat videos")]
    [InlineData("open a new tab, and then google cat videos", "cat videos")]
    [InlineData("Open Chrome and search for cat videos", "cat videos")]
    [InlineData("open google chrome, open a new tab and search for cat videos", "cat videos")]
    [InlineData("go to Google and search for cat videos", "cat videos")]
    [InlineData("open google and type cat videos and press enter", "cat videos")]
    [InlineData("Go to google.com and search cat videos", "cat videos")]
    [InlineData("open the browser and look up cat videos", "cat videos")]
    [InlineData("in a new tab search for cat videos", "cat videos")]
    [InlineData("search for salt and pepper on google", "salt and pepper")]
    [InlineData("google Virat Kohli's average, 2026", "Virat Kohli's average 2026")]
    [InlineData("google my ip address", "my ip address")]
    public void Words_to_search_for(string said, string typed)
    {
        foreach (var screen in (ScreenSnapshot[])[Word, Chrome, Console])
        {
            var plan = Read(said, screen);
            Assert.Equal(typed, Typed(plan));
            Assert.Equal($"search the web for “{typed}”", plan!.Says);
            Assert.Equal((screen == Chrome ? [] : new[] { SlmPlanner.OpenApp }).Concat([SlmPlanner.PressKeys, SlmPlanner.TypeText, SlmPlanner.PressKeys]), plan.Steps.Select(s => s.Tool));
            Assert.Equal("enter", plan.Steps[^1].Text("keys"));
        }
    }

    [Theory]
    [InlineData("search for cat videos")]
    [InlineData("search cat videos")]
    public void Without_the_web_in_the_words_it_goes_there_from_a_browser_or_a_console(string said)
    {
        Assert.Equal("cat videos", Typed(Read(said, Chrome)));
        Assert.Equal("cat videos", Typed(Read(said, Chrome, "www.bbc.co.uk")));
        Assert.Equal("cat videos", Typed(Read(said, Console)));
        Assert.Null(Read(said, Word));                                    // its own search
        Assert.Null(Read(said, Chrome, "mail.google.com"));               // so has Gmail
    }

    /// <summary>29 Dec 2026: "look up the meaning of resilient" is said of the web, unless the window has a search box.</summary>
    [Fact]
    public void Look_up_is_said_of_the_web()
    {
        Assert.Equal("cat videos", Typed(Read("Look up cat videos.", Word)));
        Assert.Equal("cat videos", Typed(Read("Look up cat videos.", Chrome)));
        Assert.Null(Read("Look up cat videos.", Word with { Controls = [new ControlInfo("c9", "Search", "Edit", "", [10, 10, 90, 20], [ControlPattern.Value], true)] }));
        Assert.Null(Read("Look up cat videos.", Chrome, "mail.google.com"));
    }

    [Theory]
    [InlineData("search for amazon.in")]
    [InlineData("Look up amazon.in.")]
    [InlineData("search for amazon dot in")]
    public void An_address_is_that_website_whatever_is_in_front(string said)
    {
        foreach (var (screen, host) in ((ScreenSnapshot, string?)[])[(Word, null), (Chrome, null), (Chrome, "mail.google.com"), (Chrome, "www.youtube.com"), (Console, null)])
        {
            var plan = Read(said, screen, host);
            Assert.Equal(("amazon.in", "go to amazon.in"), (Typed(plan), plan!.Says));
            Assert.Equal(screen == Chrome ? "ctrl+t" : "Google Chrome", plan.Steps[0].Text("keys") ?? plan.Steps[0].Text("app"), ignoreCase: true);
        }
    }

    // ---- websites ----------------------------------------------------------------------------------------

    [Theory]
    [InlineData("search YouTube for cat videos", "youtube.com/results?search_query=cat+videos", "YouTube")]
    [InlineData("Search for cat videos on YouTube.", "youtube.com/results?search_query=cat+videos", "YouTube")]
    [InlineData("open YouTube and search for cat videos", "youtube.com/results?search_query=cat+videos", "YouTube")]
    [InlineData("go to youtube.com and type cat videos", "youtube.com/results?search_query=cat+videos", "YouTube")]
    [InlineData("look for cat videos on you tube", "youtube.com/results?search_query=cat+videos", "YouTube")]
    [InlineData("find me cat videos on YouTube in Chrome", "youtube.com/results?search_query=cat+videos", "YouTube")]
    [InlineData("Search for cat videos on Amazon.in", "amazon.in/s?k=cat+videos", "Amazon")]
    [InlineData("look for cat videos on amazon", "amazon.in/s?k=cat+videos", "Amazon")]
    [InlineData("open a new tab and search flip cart for cat videos", "flipkart.com/search?q=cat+videos", "Flipkart")]
    public void Words_to_search_a_website_for(string said, string typed, string site)
    {
        var plan = Read(said, Chrome);
        Assert.Equal(typed, Typed(plan));
        Assert.Equal($"search {site} for “cat videos”", plan!.Says);
        Assert.Equal("ctrl+t", plan.Steps[0].Text("keys"));
    }

    [Theory]
    [InlineData("search for cat videos", "www.youtube.com", "youtube.com/results?search_query=cat+videos")]
    [InlineData("search for running shoes", "www.amazon.in", "amazon.in/s?k=running+shoes")]
    public void On_a_website_a_search_stays_there_in_the_same_tab(string said, string host, string typed)
    {
        var plan = Read(said, Chrome, host);
        Assert.Equal(typed, Typed(plan));
        Assert.Equal("ctrl+l", plan!.Steps[0].Text("keys"));
    }

    [Fact]
    public void This_website_is_the_one_in_front()
    {
        Assert.Equal("amazon.in/s?k=running+shoes", Typed(Read("search for running shoes on this website", Chrome, "www.amazon.in")));
        Assert.Null(Read("search for running shoes on this website", Chrome, "www.bbc.co.uk")); // how its search works is not known
        Assert.Null(Read("search for running shoes on this website", Word));
    }

    [Fact]
    public void Special_characters_reach_a_website_as_they_were_said() =>
        Assert.Equal("youtube.com/results?search_query=salt+%26+pepper+%2B+100%25", Typed(Read("search youtube for salt & pepper + 100%", Chrome)));

    [Fact]
    public void A_website_without_a_search_address_is_searched_for() =>
        Assert.Equal("cat posters Myntra", Typed(Read("search for cat posters on myntra", Chrome)));

    [Theory]
    [InlineData("Open YouTube.", "youtube.com", "go to YouTube")]
    [InlineData("go to youtube", "youtube.com", "go to YouTube")]
    [InlineData("can you open YouTube for me please", "youtube.com", "go to YouTube")]
    [InlineData("take me to the youtube website", "youtube.com", "go to YouTube")]
    [InlineData("open youtube in a new tab", "youtube.com", "go to YouTube")]
    [InlineData("open a new tab and go to YouTube", "youtube.com", "go to YouTube")]
    [InlineData("open Chrome and go to YouTube", "youtube.com", "go to YouTube")]
    [InlineData("open youtube in chrome", "youtube.com", "go to YouTube")]
    [InlineData("check my Gmail", "mail.google.com", "go to Gmail")]
    [InlineData("Google Maps.", "google.com/maps", "go to Google Maps")]
    [InlineData("open google docs", "docs.google.com", "go to Google Docs")]
    [InlineData("open google", "google.com", "go to Google")]
    [InlineData("open chat gpt", "chatgpt.com", "go to ChatGPT")]
    [InlineData("launch WhatsApp web", "web.whatsapp.com", "go to WhatsApp Web")]
    [InlineData("switch to YouTube", "youtube.com", "go to YouTube")]                        // no tab or window of that name: the grammar would have it
    [InlineData("switch over to github.com", "github.com", "go to github.com")]
    [InlineData("Go to github.com.", "github.com", "go to github.com")]
    [InlineData("go to github dot com", "github.com", "go to github.com")]
    [InlineData("Go to GitHub.com/anthropics", "github.com/anthropics", "go to github.com/anthropics")]
    [InlineData("open github dot com slash features slash copilot", "github.com/features/copilot", "go to github.com/features/copilot")]
    [InlineData("visit www dot bbc dot co dot uk", "www.bbc.co.uk", "go to www.bbc.co.uk")]
    [InlineData("w w w dot irctc dot co dot in", null, null)]                               // an address alone is no request
    [InlineData("open w w w dot irctc dot co dot in", "www.irctc.co.in", "go to www.irctc.co.in")]
    [InlineData("go to localhost 3000", "localhost:3000", "go to localhost:3000")]
    [InlineData("google github.com", "github.com", "go to github.com")]
    public void A_website_to_open(string said, string? typed, string? says)
    {
        var plan = Read(said, Chrome);
        Assert.Equal((typed, says), (Typed(plan), plan?.Says));
        if (plan is not null) Assert.Equal(["ctrl+t", "enter"], plan.Steps.Where(s => s.Tool == SlmPlanner.PressKeys).Select(s => s.Text("keys")!));
    }

    // ---- tabs --------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Open a new tab.", "ctrl+t")]
    [InlineData("new tab", "ctrl+t")]
    [InlineData("open another tab please", "ctrl+t")]
    [InlineData("open a new tab and", "ctrl+t")]            // the rest never came
    [InlineData("next tab", "ctrl+tab")]
    [InlineData("go to the next tab", "ctrl+tab")]
    [InlineData("switch tabs", "ctrl+tab")]
    [InlineData("Previous tab.", "ctrl+shift+tab")]
    [InlineData("switch back to the previous tab", "ctrl+shift+tab")]
    [InlineData("reopen the last closed tab", "ctrl+shift+t")]
    [InlineData("reopen the tab i just close", "ctrl+shift+t")]
    [InlineData("bring back the tab I closed", "ctrl+shift+t")]
    [InlineData("close this tab", "ctrl+w")]
    [InlineData("Close the current tab, please.", "ctrl+w")]
    [InlineData("go to tab three", "ctrl+3")]
    [InlineData("switch to the second tab", "ctrl+2")]
    [InlineData("refresh the page", "f5")]
    [InlineData("reload", "f5")]
    public void Keys_for_tabs_in_a_browser(string said, string keys)
    {
        var plan = Read(said, Chrome);
        Assert.Equal([keys], plan!.Steps.Select(s => s.Text("keys")!));
    }

    [Fact]
    public void Only_a_new_tab_is_asked_for_outside_a_browser()
    {
        Assert.Equal(["google chrome", "ctrl+t"], Read("open a new tab", Word)!.Steps.Select(s => s.Text("app") ?? s.Text("keys")!));
        foreach (var said in (string[])["next tab", "close this tab", "refresh", "go to tab three"]) Assert.Null(Read(said, Word));
    }

    [Fact]
    public void The_browser_they_name_is_used()
    {
        Assert.Equal("edge", Read("open edge and search for cat videos", Chrome)!.Steps[0].Text("app"));
        Assert.Equal("edge", Read("open a new tab in edge", Chrome)!.Steps[0].Text("app"));
        Assert.Equal("ctrl+t", Read("open chrome and search for cat videos", Chrome)!.Steps[0].Text("keys"));
        Assert.Equal("Microsoft Edge", Read("google cat videos", In("WINWORD.EXE", "Word", new OpenWindow("Microsoft Edge", "News") { Recent = 1 }))!.Steps[0].Text("app"));
    }

    // ---- left to the model -----------------------------------------------------------------------------------

    [Theory]
    [InlineData("open the browser", "Microsoft Edge", "open the browser")]             // the one used last
    [InlineData("Open my web browser, please.", "Microsoft Edge", "open the browser")]
    [InlineData("switch to the browser", "Microsoft Edge", "open the browser")]
    [InlineData("go back to the browser", "Microsoft Edge", "open the browser")]
    [InlineData("go to chrome", "chrome", "open chrome")]
    [InlineData("bring up Google Chrome", "google chrome", "open google chrome")]
    [InlineData("open google chrome", "google chrome", "open google chrome")]
    [InlineData("switch back to edge", "edge", "open edge")]
    public void The_browser_itself(string said, string app, string says)
    {
        var plan = Read(said, In("WINWORD.EXE", "Word", new OpenWindow("Google Chrome", "News") { Recent = 5 }, new OpenWindow("Microsoft Edge", "Mail") { Recent = 2 }));
        Assert.Equal((SlmPlanner.OpenApp, app), (Assert.Single(plan!.Steps).Tool, plan.Steps[0].Text("app")));
        Assert.Equal(says, plan.Says);
    }

    [Theory]
    [InlineData("open a new window", "ctrl+n")]
    [InlineData("new window please", "ctrl+n")]
    [InlineData("open another chrome window", "ctrl+n")]
    [InlineData("open an incognito window", "ctrl+shift+n")]
    [InlineData("open a new incognito tab", "ctrl+shift+n")]
    [InlineData("can you open incognito mode", "ctrl+shift+n")]
    [InlineData("go incognito", "ctrl+shift+n")]
    [InlineData("open a private window in chrome", "ctrl+shift+n")]
    public void A_new_window_and_a_private_one(string said, string keys) =>
        Assert.Equal((SlmPlanner.PressKeys, keys), (Assert.Single(Read(said, Chrome)!.Steps).Tool, Read(said, Chrome)!.Steps[0].Text("keys")));

    [Fact]
    public void Firefox_has_other_keys_for_it() =>
        Assert.Equal("ctrl+shift+p", Assert.Single(Read("open a private window", In("firefox.exe", "Mozilla Firefox"))!.Steps).Text("keys"));

    [Theory]
    [InlineData("open an incognito window", true, "open_app Google Chrome|press_keys ctrl+shift+n")]
    [InlineData("open an incognito window", false, "open_app google chrome|press_keys ctrl+shift+n")]
    [InlineData("open a new edge window", true, "open_app edge")] // it opens with one
    [InlineData("open a new chrome window", true, "open_app chrome|press_keys ctrl+n")]
    [InlineData("open a new browser window", false, "open_app google chrome")]
    public void From_another_app_the_browser_goes_first(string said, bool running, string steps)
    {
        var plan = Read(said, running ? In("WINWORD.EXE", "Word", new OpenWindow("Google Chrome", "News")) : Word);
        Assert.Equal(steps, string.Join('|', plan!.Steps.Select(s => $"{s.Tool} {s.Text("app")}{s.Text("keys")}")));
    }

    [Fact]
    public void In_another_app_a_new_window_is_its_own() => Assert.Null(Read("open a new window", Word));

    [Theory]
    [InlineData("search for cat videos and open the first one")]          // more than one request
    [InlineData("open youtube and play the first video")]
    [InlineData("google it")]                                            // what?
    [InlineData("google this")]
    [InlineData("search for that")]
    [InlineData("search for")]
    [InlineData("click the search bar")]
    [InlineData("search bar")]
    [InlineData("search this page for invoices")]
    [InlineData("search for invoices on this page")]
    [InlineData("search for invoices in my inbox")]
    [InlineData("search for my invoices")]
    [InlineData("Go to Microsoft Edge, open a new tab, and search for amazon.in on the website, search for")]    // and then a pause
    [InlineData("search for amazon.in, look for shoes")]                  // two requests
    [InlineData("search for shoes and search for socks")]
    [InlineData("search for invoices in outlook")]                        // an app
    [InlineData("google chrome")]
    [InlineData("open notepad")]
    [InlineData("open report.docx")]                                      // a file
    [InlineData("open the first link in a new tab")]
    [InlineData("open zoom")]
    [InlineData("show me my downloads")]
    [InlineData("find the settings button")]
    [InlineData("go to the next page")]
    [InlineData("go to the youtube tab")]                                 // it is open already
    [InlineData("go back to youtube")]
    [InlineData("switch to google")]                                      // the browser, more often than that page
    [InlineData("open brave")]                                            // not on this computer
    [InlineData("open the browser settings")]
    [InlineData("open a new tab in notepad and write the")]
    [InlineData("private")]                                               // say what
    [InlineData("incognito")]
    [InlineData("open the private window settings")]
    [InlineData("close the incognito window")]
    [InlineData("open a new window and search for cat videos")]
    [InlineData("open a new window in word")]
    [InlineData("open a new brave window")]                               // not on this computer
    [InlineData("i was going to google the weather")]                     // tells, does not ask
    [InlineData("close all the tabs")]
    [InlineData("youtube")]
    [InlineData("what is youtube")]
    [InlineData("play some music")]
    [InlineData("")]
    public void What_it_cannot_read_whole_is_left_to_the_model(string said) => Assert.Null(Read(said, Chrome));

    [Fact]
    public void An_app_of_that_name_is_no_website()
    {
        var words = new WebWords(Config.Websites, Config.KnownApps, new HashSet<string> { "youtube" });
        Assert.Null(words.Read("go to youtube", Chrome));
        Assert.Null(Read("go to claude", In("chrome.exe", "Google Chrome", new OpenWindow("Claude", ""))));
    }

    // ---- through the pipeline -----------------------------------------------------------------------------------

    private static readonly UnderstandData V2 = Run.WithSites with { Config = Config with { Slm = Config.Slm with { Planner = PlannerVersion.V2 } } };

    private sealed class Down : ILanguageAssist
    {
        public bool IsAvailable => false;
        public string Model => "";
        public bool SupportsTools => true;
        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => throw new InvalidOperationException("the model was asked");
        public Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct) => throw new InvalidOperationException("the model was asked");
    }

    private static async Task<(Run Run, Intent Intent)> Say(string line, ScreenSnapshot screen, Activation how = Activation.PushToTalk, string? host = null)
    {
        var run = new Run(assist: new Down(), data: V2);
        run.Pipeline.Site = _ => host;
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse(line) with { Activation = how }, screen);
        ContractSchema.AssertValid(results[^1].intent!);
        return (run, results[^1].intent!);
    }

    [Fact]
    public async Task It_runs_in_one_step_and_without_the_model()
    {
        var (run, intent) = await Say("google the weather in pune | 0.9", Word);

        Assert.Equal((IntentKind.Command, IntentAction.Open), (intent.Kind, intent.Action));
        Assert.Equal("the weather in pune", intent.Args[SlmEscalation.WebArg]!.GetValue<string>());
        Assert.Equal("search the web for “the weather in pune”", intent.Args[SlmEscalation.SaysArg]!.GetValue<string>());
        Assert.Equal(intent.Args[SlmEscalation.SaysArg]!.GetValue<string>(), intent.Args[SlmEscalation.ReadBackArg]!.GetValue<string>());
        Assert.Null(intent.Args[CommandEngine.AskFirstArg]);
        // It is done after that one step.
        var next = await run.Pipeline.NextStepAsync(Result(intent, ActionStatus.Done), Chrome);
        Assert.Empty(next.Intents);
    }

    [Fact]
    public async Task When_the_address_bar_does_not_take_the_cursor_the_steps_are_tried_one_by_one()
    {
        var (run, intent) = await Say("google the weather in pune | 0.9", Chrome);

        var next = await run.Pipeline.NextStepAsync(Result(intent, ActionStatus.Failed, ActionErrors.FieldNotFocused), Chrome);
        Assert.Equal(IntentAction.PressKeys, Assert.Single(next.Intents).Action);
        Assert.Null(next.Intents[0].Args[SlmEscalation.SaysArg]);
    }

    private static ActionResult Result(Intent intent, ActionStatus status, string? error = null) => new()
    {
        TMs = 20_000, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = intent.SnapshotId,
        Action = intent.Action, Target = intent.Target, Status = status, Verified = error is null, Method = ExecMethod.Keyboard,
        StateBefore = null, StateAfter = null, Error = error, Sensitive = false, Say = null, Undo = null, ExecMs = 1, VerifyMs = 0,
    };

    [Fact]
    public async Task The_dots_of_an_address_are_kept()
    {
        var (_, intent) = await Say("go to docs.python.org | 0.9", Chrome);
        Assert.Equal("docs.python.org", intent.Args[SlmEscalation.WebArg]!.GetValue<string>());
    }

    [Fact]
    public async Task The_website_in_front_is_asked_for()
    {
        var (_, intent) = await Say("search for cat videos | 0.9", Chrome, host: "www.youtube.com");
        Assert.Equal("youtube.com/results?search_query=cat+videos", intent.Args[SlmEscalation.WebArg]!.GetValue<string>());
        Assert.False(intent.Args[SlmEscalation.NewTabArg]!.GetValue<bool>());
    }

    private static ScreenSnapshot ChromeWith(params ControlInfo[] more) => Chrome with { Controls = [.. Chrome.Controls, .. more] };

    private static ControlInfo Control(string id, string name, string type = "Button") => new(id, name, type, "", [100, 10, 40, 20], [ControlPattern.Invoke], true);

    [Theory]
    [InlineData("go to the next tab | 0.9", "New Tab", "ctrl+tab")]              // the button beside the tabs, in every Chrome window
    [InlineData("go to next tab | 0.9", "New Tab", "ctrl+tab")]
    [InlineData("go to github.com | 0.9", "GitHub", null)]                       // a link on the page
    [InlineData("click the second tab | 0.9", "Second", "ctrl+2")]
    public async Task A_control_with_a_name_like_it_is_not_what_they_mean(string line, string name, string? keys)
    {
        var (_, intent) = await Say(line, ChromeWith(Control("c2", name)));
        Assert.True(intent.Args[SlmEscalation.AsSaidArg]!.GetValue<bool>());
        if (keys is not null) Assert.Equal(keys, string.Join('+', intent.Args["keys"]!.AsArray().Select(k => k!.GetValue<string>())));
    }

    [Theory]
    [InlineData("open gmail | 0.9", "mail.google.com")]
    [InlineData("switch to gmail | 0.9", "mail.google.com")]
    [InlineData("open mail | 0.9", null)]
    [InlineData("open out look | 0.9", null)]                // Outlook, in two words
    public async Task An_app_with_a_name_like_it_is_not_what_they_mean(string line, string? address)
    {
        var (_, intent) = await Say(line, Word);
        Assert.Equal(address, intent.Args[SlmEscalation.WebArg]?.GetValue<string>());
        Assert.Equal(address is null, intent.Action == IntentAction.OpenApp);
    }

    [Fact]
    public async Task A_control_with_that_very_name_is()
    {
        var (_, intent) = await Say("click on new tab | 0.9", ChromeWith(Control("c2", "New Tab")));
        Assert.Equal((IntentAction.Invoke, "c2"), (intent.Action, intent.Target?.ControlId));
    }

    [Fact]
    public void Nothing_is_looked_for_on_the_screen_first()
    {
        var run = new Run(assist: new Down(), data: V2);
        SpeechResult Speech(string line) => new FakeSpeechSource(new ScriptedClock(10_000)).Parse(line);
        Assert.False(run.Pipeline.MissesControl(Speech("go to github.com | 0.9"), Chrome));
        Assert.True(run.Pipeline.MissesControl(Speech("go to checkout | 0.9"), Chrome));
    }

    [Theory]
    [InlineData("google:0.95 the:0.9 weather:0.9 in:0.5 pune:0.4 | 0.4", 0.73, false)]    // clear on the whole: a wrong search is a tab to close
    [InlineData("google:0.5 the:0.5 weather:0.5 in:0.4 pune:0.3 | 0.3", 0.4, true)]
    public async Task Words_heard_unsurely_are_asked_about_only_when_most_of_them_were(string line, double confidence, bool asks)
    {
        var (_, intent) = await Say(line, Chrome);
        Assert.Equal((confidence, asks), (intent.Confidence, intent.Args[CommandEngine.AskFirstArg] is not null));
    }

    [Fact]
    public async Task Hands_free_words_that_the_model_would_not_get_are_left_alone()
    {
        var (_, intent) = await Say("google:0.3 the:0.3 weather:0.3 | 0.3", Chrome, Activation.HandsFree);
        Assert.Equal(IntentKind.None, intent.Kind);
    }
}
