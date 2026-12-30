using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Commands;
using Assistant.Understand.Tests.Support;
using Assistant.Understand.Text;

namespace Assistant.Understand.Tests;

/// <summary>
/// 29 Dec 2026: sentences of several orders, each read on the page or in the app that the ones before it have opened. The model planned
/// them whole, left out Enter and the search, and pressed play.
/// </summary>
public partial class PlainWordsTests
{
    private const string Results = "youtube.com/results?search_query=";

    private static async Task<(Run Run, Intent Intent)> SayLong(ILanguageAssist assist, string said, ScreenSnapshot screen, bool list = true)
    {
        var run = new Run(assist: assist, data: AsShipped with { Config = AsShipped.Config with { UseWebsiteList = list } });
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse($"{said} | 0.95") with { Activation = Activation.PushToTalk }, screen);
        return (run, results[^1].intent!);
    }

    [Theory]
    [InlineData("Could you open Chrome and open in a new tab? Go to YouTube and then play some jazz music on it.", "jazz+music")]
    [InlineData("open chrome, open a new tab, search for youtube and play jazz music", "jazz+music")]
    [InlineData("open youtube in a new tab and play some old songs there", "old+songs")]
    [InlineData("hey can you open up youtube for me and like play some jazz music", "jazz+music")]
    [InlineData("open youtube and play a song by miles davis", "a+song+by+miles+davis")]
    [InlineData("play jazz music", "jazz+music")]
    public async Task What_is_to_be_played_is_searched_for_once_and_its_first_video_opened(string said, string query)
    {
        var (run, intent) = await SayLong(new Down(), said, Places["word"]);
        var steps = 0;
        if (intent.Action == IntentAction.OpenApp)
        {
            // The browser alone, when it was named.
            intent = Assert.Single((await run.Pipeline.NextStepAsync(Result(intent), Titled("New Tab - Google Chrome"))).Intents);
            steps++;
        }
        Assert.Equal((IntentAction.Open, Results + query), (intent.Action, intent.Args["web"]!.GetValue<string>()));

        var wait = run.Pipeline.Escalation;
        Assert.True(wait.StillToCome(Result(intent), Titled("New Tab - Google Chrome")) > TimeSpan.Zero);
        Assert.Equal(TimeSpan.FromSeconds(10), wait.StillToCome(Result(intent), Titled("jazz music - YouTube - Google Chrome")));
        var page = Titled("jazz music - YouTube - Google Chrome", C("Smooth jazz by Night Films 3 hours, 2 minutes", "Hyperlink", 300, 100, ControlPattern.Invoke), C("Jazz for work by Cafe 1 hour, 1 minute", "Hyperlink", 500, 100, ControlPattern.Invoke));
        Assert.Equal(TimeSpan.Zero, wait.StillToCome(Result(intent), page));
        var play = Assert.Single((await run.Pipeline.NextStepAsync(Result(intent), page)).Intents);
        Assert.Equal((IntentAction.Invoke, "Smooth jazz by Night Films 3 hours, 2 minutes"), (play.Action, play.Target!.Name));
        Assert.Empty((await run.Pipeline.NextStepAsync(Result(play), page)).Intents);
        Assert.True(steps <= 1);
    }

    /// <summary>30 Dec 2026: with the list of websites "go to nasa.gov and search for the moon" searched the web; without it the model planned all of it.</summary>
    [Theory]
    [InlineData("go to nasa.gov and search for the james webb telescope", "nasa.gov", "the james webb telescope")]
    [InlineData("open nationalgeographic.com and look for penguins", "nationalgeographic.com", "penguins")]
    [InlineData("go to python.org and such for dictionary", "python.org", "dictionary")] // "search", misheard
    public async Task A_page_that_was_just_opened_is_searched_with_its_own_box(string said, string address, string query)
    {
        foreach (var list in (bool[])[false, true])
        {
            var (run, intent) = await SayLong(new Down(), said, Places["page"], list);
            Assert.Equal(IntentAction.Open, intent.Action);
            Assert.Contains(address, intent.Args["web"]!.GetValue<string>(), StringComparison.Ordinal);
            var page = Titled("Welcome - Google Chrome", C("Home", "Hyperlink", 120, 100, ControlPattern.Invoke), C("Search", "Edit", 120, 600, ControlPattern.Value), C("Contact us", "Hyperlink", 900, 100, ControlPattern.Invoke));
            var box = Assert.Single((await run.Pipeline.NextStepAsync(Result(intent), page)).Intents);
            Assert.Equal((IntentAction.Focus, "Search"), (box.Action, box.Target!.Name));
            var types = Assert.Single((await run.Pipeline.NextStepAsync(Result(box), page with { FocusedField = new FocusedField("Search", "Edit", FieldKind.PlainText, false) })).Intents);
            Assert.Equal((IntentAction.TypeText, query), (types.Action, types.Args["text"]!.GetValue<string>()));
        }
    }

    [Theory]
    [InlineData("go to example.com and there type running shoes")] // was "find type running choose" by its sound
    [InlineData("go to example.com and find out who won")]
    public async Task What_is_no_search_is_not_made_one(string said)
    {
        var (_, intent) = await SayLong(new Down(), said, Places["page"], list: false);
        Assert.DoesNotContain("search there", intent.Args["plan_readback"]?.GetValue<string>() ?? "", StringComparison.Ordinal);
    }

    /// <summary>30 Dec 2026: said in Calculator, the last order was left out: "Calculator is in front already".</summary>
    [Theory]
    [InlineData("switch to notepad, type good morning and then go back to the calculator")]
    [InlineData("open notepad, then type hello and go to the calculator")]
    public async Task What_the_orders_before_have_left_counts_and_not_what_was_in_front(string said)
    {
        var (_, intent) = await SayLong(new Down(), said, Places["calc"]);
        Assert.EndsWith("Calculator", intent.Args["plan_readback"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>In a narrow Notepad "Replace all" is in the list behind the arrow of "Replace".</summary>
    [Fact]
    public async Task What_is_behind_the_arrow_of_a_button_is_clicked_there()
    {
        ControlInfo Arrow() => C("Replace", "SplitButton", 200, 300, ControlPattern.Invoke, ControlPattern.ExpandCollapse);
        var screen = Places["note"] with { Controls = [.. Places["note"].Controls, Arrow()] };
        var (run, intent) = await SayLong(new Down(), "replace cat with dog", screen);
        for (var n = 0; n < 5; n++) intent = Assert.Single((await run.Pipeline.NextStepAsync(Result(intent), screen)).Intents);
        Assert.Equal((IntentAction.Expand, "Replace"), (intent.Action, intent.Target!.Name));
        var open = screen with { Controls = [.. screen.Controls, C("Replace all", "MenuItem", 230, 300, ControlPattern.Invoke)] };
        intent = Assert.Single((await run.Pipeline.NextStepAsync(Result(intent), open)).Intents);
        Assert.Equal((IntentAction.Invoke, "Replace all"), (intent.Action, intent.Target!.Name));
    }

    /// <summary>30 Dec 2026: "delete it" was the grammar's, which takes back only what was dictated, so nothing was deleted. The Delete key and a button of that name are asked about.</summary>
    [Theory]
    [InlineData("files", "select everything and delete it", "press_keys delete")]
    [InlineData("word", "select everything and delete it", "press_keys delete")]
    [InlineData("word", "select everything, copy it, and delete it", "press_keys delete")]
    [InlineData("mail", "open the first email and delete it", "invoke Delete")]
    [InlineData("mail", "delete the email from city bank", "invoke Delete")]
    [InlineData("open", "delete it", "invoke Delete")]
    public async Task What_was_chosen_or_opened_is_deleted(string place, string said, string last)
    {
        var letter = Places["mail"] with { Controls = [.. Places["mail"].Controls.Take(8), Button("Delete", 120), Button("Archive", 120), Button("Reply", 600)] };
        var screen = place == "open" ? letter : Places[place];
        var (run, intent) = await SayLong(new Down(), said, screen);
        for (var n = 0; n < 5; n++)
        {
            if (place == "mail" && intent.Action == IntentAction.Invoke) screen = letter;
            if ((await run.Pipeline.NextStepAsync(Result(intent), screen)).Intents is not [var next]) break;
            intent = next;
        }
        Assert.Equal(last, intent.Action == IntentAction.PressKeys ? $"press_keys {string.Join('+', intent.Args["keys"]!.AsArray())}" : $"{intent.Action.ToString().ToLowerInvariant()} {intent.Target?.Name}");
    }

    private static ScreenSnapshot Titled(string title, params ControlInfo[] controls) => In("chrome.exe", "Google Chrome", title, null, controls);

    /// <summary>The picture beside a title may be a link of its own, called by its length; and a video lists its parts under it.</summary>
    [Theory]
    [InlineData("play the first video", "Smooth jazz by Night Films 2 days ago 3 hours, 2 minutes")]
    [InlineData("play the second video", "Jazz for work by Cafe 1 hour, 1 minute")]
    [InlineData("play the third video", "Slow jazz by Home Films 40 minutes ago 12 minutes, 9 seconds")]
    [InlineData("play the slow jazz video next", "Slow jazz by Home Films 40 minutes ago 12 minutes, 9 seconds")]
    public async Task Each_video_counts_once(string said, string opens)
    {
        var page = Titled("jazz music - YouTube - Google Chrome", C("News of the day 5 minutes ago", "Hyperlink", 200, 100, ControlPattern.Invoke),
            C("3:02:11", "Hyperlink", 300, 100, ControlPattern.Invoke), C("Smooth jazz by Night Films 2 days ago 3 hours, 2 minutes", "Hyperlink", 300, 400, ControlPattern.Invoke), C("Opening song 0:00", "Hyperlink", 340, 400, ControlPattern.Invoke),
            C("1:01:05 1 hour, 1 minute, 5 seconds Now playing", "Hyperlink", 500, 100, ControlPattern.Invoke), C("Jazz for work by Cafe 1 hour, 1 minute", "Hyperlink", 500, 400, ControlPattern.Invoke),
            C("Slow jazz by Home Films 40 minutes ago 12 minutes, 9 seconds", "Hyperlink", 700, 400, ControlPattern.Invoke));
        var (_, intent) = await SayLong(new Down(), said, page);
        Assert.Equal((IntentAction.Invoke, opens), (intent.Action, intent.Target!.Name));
    }

    /// <summary>A search in the same tab: the page from before still shows videos of its own for a moment.</summary>
    [Fact]
    public async Task The_page_from_before_is_not_taken_for_the_next()
    {
        var before = Titled("jazz music - YouTube - Google Chrome", C("Smooth jazz by Night Films 3 hours, 2 minutes", "Hyperlink", 300, 100, ControlPattern.Invoke));
        var run = new Run(assist: new Down(), data: AsShipped);
        run.Pipeline.Site = _ => "www.youtube.com";
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse("search for cooking videos and play the first one | 0.95") with { Activation = Activation.PushToTalk }, before);
        var search = results[^1].intent!;
        Assert.Equal(Results + "cooking+videos", search.Args["web"]!.GetValue<string>());
        var wait = run.Pipeline.Escalation;
        Assert.Equal(TimeSpan.FromSeconds(3), wait.StillToCome(Result(search), before));
        var after = Titled("cooking videos - YouTube - Google Chrome", C("Rice in ten minutes by Home Films 10 minutes", "Hyperlink", 300, 100, ControlPattern.Invoke), C("Soup by Home Films 5 minutes", "Hyperlink", 400, 100, ControlPattern.Invoke));
        Assert.Equal(TimeSpan.Zero, wait.StillToCome(Result(search), after));
        var play = Assert.Single((await run.Pipeline.NextStepAsync(Result(search), after)).Intents);
        Assert.Equal("Rice in ten minutes by Home Films 10 minutes", play.Target!.Name);
    }

    [Theory]
    [InlineData("open amazon in a new tab and search for headphones", "amazon.in/s?k=headphones", 1)]
    [InlineData("open amazon and search for headphones and sort by price", "amazon.in/s?k=headphones", 2)]
    [InlineData("go to wikipedia and look for alan turing", "en.wikipedia.org/w/index.php?search=alan+turing", 1)]
    [InlineData("open google and search for pizza near me and open the first link", "pizza near me", 2)]
    [InlineData("search youtube for jazz music and play the second one", Results + "jazz+music", 2)]
    [InlineData("go to youtube, search for jazz and play the first video in full screen", Results + "jazz", 3)]
    [InlineData("open a new tab, go to amazon and search for running shoes", "amazon.in/s?k=running+shoes", 1)]
    [InlineData("search for youtube", "youtube.com", 1)]
    [InlineData("open a new tab and search for wikipedia", "en.wikipedia.org", 1)]
    public async Task One_page_is_opened_and_not_each_on_the_way(string said, string typed, int parts)
    {
        var (_, intent) = await SayLong(new Down(), said, Places["page"]);
        Assert.Equal((IntentAction.Open, typed), (intent.Action, intent.Args["web"]!.GetValue<string>()));
        Assert.Equal(3 + parts - 1, intent.Args[SlmEscalation.PlanStepsArg]!.GetValue<int>()); // the tab, the words and Enter are three
    }

    [Theory]
    [InlineData("open gmail and compose a new email to ravi", "Open Google Chrome, press Ctrl+T, type “mail.google.com”, press Enter, click Compose, then type “Ravi”")]
    [InlineData("open the start menu and search for paint", "Press Windows, then type “paint”")]
    [InlineData("open calculator and add 25 and 40", "Open calculator, press Escape, then type “25+40=”")]
    [InlineData("open notepad and type hello world and save it as test", "Open notepad, type “Hello world”, press Ctrl+Shift+S, type “test”, then press Enter")]
    [InlineData("open a new window in chrome and go to github", "Open chrome, press Ctrl+T, type “github.com”, then press Enter")] // it opens a window by itself
    public async Task Later_orders_are_for_what_was_opened(string said, string steps)
    {
        var desk = In("explorer.exe", "File Explorer", "Program Manager", null) with { OpenWindows = [] };
        var (run, intent) = await SayLong(new Down(), said, desk);
        Assert.Equal(steps, SlmPlanner.ReadBack(StepsOf(run, intent)), ignoreCase: true);
    }

    private static IReadOnlyList<PlannedStep> StepsOf(Run run, Intent intent)
    {
        var field = typeof(SlmEscalation).GetField("_runs", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        var plans = field?.GetValue(run.Pipeline.Escalation) as System.Collections.IDictionary ?? throw new InvalidOperationException("no plans");
        var plan = plans[(object)intent.IntentId] ?? throw new InvalidOperationException("no plan");
        return (IReadOnlyList<PlannedStep>?)plan.GetType().GetProperty("Steps")?.GetValue(plan) ?? [];
    }

    private static WebWords Web => new(Config.Websites, Config.KnownApps, new HashSet<string>(["google chrome", "notepad", "spotify"]));

    [Theory]
    [InlineData("play a game")]
    [InlineData("play with me")]
    [InlineData("play chess")]
    [InlineData("watch out")]
    [InlineData("listen to me")]
    [InlineData("put on the lights")]
    [InlineData("play despacito on spotify")]
    [InlineData("play the kitten video next")]
    public void Not_for_youtube(string said) => Assert.Null(Web.Plays(said, Places["word"]));

    [Fact]
    public void An_app_that_plays_by_itself_is_left_alone()
    {
        Assert.Null(Web.Plays("play jazz music", In("Spotify.exe", "Spotify", "Spotify", null)));
        Assert.NotNull(Web.Plays("play jazz music", Places["word"]));
    }

    // ---- an order that only the model can do ----------------------------------------------------------------------------------

    [Fact]
    public async Task The_model_is_asked_for_the_one_order_that_cannot_be_read()
    {
        var assist = new ChatTests.Talker("compose a short poem about rain") { Written = "The rain falls on the roof." };
        var (run, open) = await SayLong(assist, "open notepad and write a short poem about rain, then save it", Places["word"]);
        Assert.Equal(IntentAction.OpenApp, open.Action);
        Assert.Empty(assist.Asked); // not before Notepad is there

        var poem = Assert.Single((await run.Pipeline.NextStepAsync(Result(open), Places["note"])).Intents);
        var asked = Assert.Single(assist.Asked).UserPrompt;
        Assert.EndsWith("Said: write a short poem about rain", asked, StringComparison.Ordinal);
        Assert.StartsWith("In front: Notepad", asked, StringComparison.Ordinal);
        Assert.DoesNotContain("save it", asked, StringComparison.Ordinal); // nor as something said before
        Assert.Equal((IntentAction.TypeText, "The rain falls on the roof."), (poem.Action, poem.Args["text"]!.GetValue<string>().Trim()));

        var save = Assert.Single((await run.Pipeline.NextStepAsync(Result(poem), Places["note"])).Intents);
        Assert.Equal((IntentAction.PressKeys, "ctrl+s"), (save.Action, string.Join('+', save.Args["keys"]!.AsArray())));
        Assert.Single(assist.Asked);
    }

    [Theory]
    [InlineData("open paint and pick the brush tool", "pick the brush tool")]
    [InlineData("open the calculator, then use the scientific one", "use the scientific one")]
    [InlineData("open notepad and write a to do list for a party", "write a to do list for a party")]
    public async Task What_cannot_be_read_waits_for_its_turn(string said, string part)
    {
        var assist = new ShortPlannerTests.Lines("none");
        var (run, intent) = await SayLong(assist, said, Places["word"]);
        Assert.Equal(IntentAction.OpenApp, intent.Action);
        Assert.Empty(assist.Requests);
        Assert.Equal((SlmPlanner.AskPart, part), (StepsOf(run, intent)[^1].Tool, StepsOf(run, intent)[^1].Text("words")));
    }

    /// <summary>What was to come after it is not done: "write a poem and send it" would send nothing, or something else.</summary>
    [Fact]
    public async Task An_order_the_model_cannot_do_ends_the_plan()
    {
        var (run, open) = await SayLong(new ShortPlannerTests.Lines("none"), "open notepad and write a short poem about rain, then save it", Places["word"]);
        var next = await run.Pipeline.NextStepAsync(Result(open), Places["note"]);
        Assert.Empty(next.Intents);
        Assert.Contains("write a short poem about rain", next.Notice, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("open notepad and write the")] // more was to come
    [InlineData("open whatsapp and tell ravi that i will come and bring the cake")] // one message
    [InlineData("print this and then make it nicer")] // the print window waits for the user
    [InlineData("i opened chrome and then i went home")]
    public async Task These_go_to_the_model_whole_or_to_nobody(string said)
    {
        var assist = new ShortPlannerTests.Lines("open notepad");
        var (_, intent) = await SayLong(assist, said, Places["word"]);
        if (assist.Requests.Count > 0) Assert.Contains(said, assist.Requests[0].UserPrompt, StringComparison.Ordinal);
        else Assert.DoesNotContain("then bring the cake", intent.Args["plan_readback"]?.ToString() ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_setting_gives_the_model_the_whole_sentence()
    {
        var data = AsShipped with { Config = AsShipped.Config with { AskPerOrder = false } };
        var assist = new ShortPlannerTests.Lines("open notepad\ntype Rain falls.");
        var run = new Run(assist: assist, data: data);
        await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse("open notepad and write a short poem about rain | 0.95") with { Activation = Activation.PushToTalk }, Places["word"]);
        Assert.Contains("open notepad and write a short poem about rain", assist.Requests[0].UserPrompt, StringComparison.Ordinal);
        Assert.True(UnderstandData.Load().Config.AskPerOrder);
    }

    // ---- misheard, or said without an "and" -----------------------------------------------------------------------------------

    [Theory]
    [InlineData("Open Notepad in type hello world", "Open Notepad and type hello world")]
    [InlineData("Close this window in open Notepad.", "Close this window and open Notepad.")]
    [InlineData("Open settings in go to display", "Open settings and go to display")]
    [InlineData("Open Amazon and such for headphones", "Open Amazon and search for headphones")]
    [InlineData("Such for headphones", "Search for headphones")]
    [InlineData("Open you to then play jazz", "Open YouTube then play jazz")]
    [InlineData("Go to you too, and play jazz", "Go to YouTube, and play jazz")]
    [InlineData("Open what's up and message Ravi", "Open WhatsApp and message Ravi")]
    [InlineData("Go to G mail and compose", "Go to Gmail and compose")]
    [InlineData("Play some loafy music.", "Play some lofi music.")]
    [InlineData("Search for lo fine hip hop", "Search for lofi hip hop")]
    [InlineData("Reply saying,'Yes, I will come.", "Reply saying, Yes, I will come.")]
    [InlineData("Write in email to Ravi", "Write an email to Ravi")]
    [InlineData("Go to display and turn on light light", "Go to display and turn on night light")]
    public void Words_that_leave_no_doubt_are_put_right(string heard, string right) => Assert.Equal(right, HeardOrders.Right(Heard(heard)).Text);

    [Theory]
    [InlineData("Zoom in open the menu")]
    [InlineData("Log in type my name")]
    [InlineData("Search in open tabs")]
    [InlineData("Type hello in notepad")]
    [InlineData("Open the page in chrome")]
    [InlineData("Open it in play store")]
    [InlineData("What's up")]
    [InlineData("Type what's up with you")]
    [InlineData("I will send it to you to play with")]
    [InlineData("The lofty towers of the city")]
    [InlineData("No such for me")]
    [InlineData("Is it for you to open")]
    public void What_can_be_right_stays(string heard) => Assert.Equal(heard, HeardOrders.Right(Heard(heard)).Text);

    private static SpeechResult Heard(string words) => new FakeSpeechSource(new ScriptedClock(1)).Parse($"{words} | 0.9") with
    {
        Text = words, Words = [.. words.Split(' ').Select((w, i) => new WordInfo(w, i * 300, i * 300 + 250, 0.9))],
    };

    [Theory]
    [InlineData("go to youtube search for jazz and play the first one", "search YouTube for “jazz”, then play the first one")]
    [InlineData("open notepad type hello world", "open notepad, then type “Hello world.”")]
    [InlineData("open a new tab go to amazon search for shoes", "search Amazon for “shoes”")]
    [InlineData("scroll down click on the first link", "scroll down, then click on the first link")]
    [InlineData("the door is open close the window", null)]
    [InlineData("i want to go to the market open the shop and close it", null)]
    [InlineData("how to open a file in word", null)]
    public async Task Orders_need_no_and_between_them(string said, string? reads)
    {
        var (_, intent) = await SayLong(new Down(), said, Places["page"]);
        if (reads is null) Assert.True(intent.Args[SlmEscalation.ReadBackArg]?.GetValue<string>() is not { } does || !does.Contains(", then", StringComparison.Ordinal), intent.Args.ToJsonString());
        else Assert.EndsWith(reads, intent.Args[SlmEscalation.ReadBackArg]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>One misheard word lost the whole sentence. The order it is in is repaired by its sound, and the plan asked about before any of it runs.</summary>
    [Theory]
    [InlineData("open settings and turn off the by fight", "turn wi-fi off")]
    [InlineData("open youtube and goes this stab", "close this tab")]
    [InlineData("go to amazon and open a new dab and scroll town", "scroll down")]
    public async Task One_misheard_order_of_several_is_repaired_and_asked_about(string said, string reads)
    {
        var (_, intent) = await SayLong(new Down(), said, Places["page"]);
        Assert.Contains(reads, intent.Args[SlmEscalation.ReadBackArg]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase);
        Assert.True(intent.Args[CommandEngine.AskFirstArg]!.GetValue<bool>());
    }

    /// <summary>The model's own plan: an address with more to come after it had no Enter.</summary>
    [Fact]
    public void Enter_comes_after_an_address_also_when_more_steps_follow()
    {
        PlannedStep Step(string tool, string arg, string value) => new(tool, new System.Text.Json.Nodes.JsonObject { [arg] = value });
        var steps = NewTab.Fix([Step(SlmPlanner.OpenApp, "app", "chrome"), Step(SlmPlanner.PressKeys, "keys", "ctrl+t"), Step(SlmPlanner.TypeText, "text", "youtube"), Step(SlmPlanner.Click, "name", "Trending")],
            "open youtube in chrome and show what is trending", Places["word"], new HashSet<string>());
        Assert.Equal(["chrome", "ctrl+t", "youtube", "enter", "Trending"], steps.Select(s => s.Text("app") ?? s.Text("keys") ?? s.Text("text") ?? s.Text("name")));
    }
}
