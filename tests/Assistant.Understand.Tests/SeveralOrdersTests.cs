using Assistant.Contracts;
using Assistant.Understand.Assist;
using Assistant.Understand.Commands;
using Assistant.Understand.Tests.Support;
using Assistant.Understand.Text;

namespace Assistant.Understand.Tests;

/// <summary>
/// 29 Dec 2026: 1,577 everyday commands with a second order behind each. In 257 of them one of the two was lost: it was taken for a part of
/// a name ("a folder called projects and open it"), "next" went for "then", or the first one was so already.
/// </summary>
public partial class PlainWordsTests
{
    private static string Reads(Intent intent) => intent.Args[SlmEscalation.ReadBackArg]?.GetValue<string>() ?? "";
    private static bool Asks(Intent intent) => intent.Args[CommandEngine.AskFirstArg]?.GetValue<bool>() == true;
    private static ScreenSnapshot Place(string where) => Places.TryGetValue(where, out var place) ? place : MorePlaces[where];
    private static async Task<(string Reads, string Steps, Intent Intent, Run Run)> Long(string said, string where)
    {
        var (run, intent) = await SayLong(new Down(), said, Place(where));
        return (Reads(intent), intent.Args[SlmEscalation.PlanStepsArg] is null ? "" : SlmPlanner.ReadBack(StepsOf(run, intent)), intent, run);
    }

    [Theory]
    [InlineData("files", "create a folder called projects and open it", "make a new folder called “projects”, then open it", "Press Ctrl+Shift+N, type “projects”, press Enter, then press Enter")]
    [InlineData("files", "make a new folder with the name photos and go into it", "make a new folder called “photos”, then open it", "Press Ctrl+Shift+N, type “photos”, press Enter, then press Enter")]
    [InlineData("files", "rename this file to report and then undo it", "rename this to “report”, then undo", "Press F2, type “report”, press Enter, then press Ctrl+Z")]
    [InlineData("desk", "what is the weather today and then open the calculator", "search the web for “weather today”, then open Calculator", null)]
    [InlineData("desk", "check the weather in delhi and then open notepad", "search the web for “weather in delhi”, then open notepad", null)]
    [InlineData("display", "change the scale to 150 percent and then open the calculator", "set “Scale” to “150%”, then open Calculator", null)]
    [InlineData("code", "go to line one hundred and twenty and then undo it", "go to line 120, then undo", null)]
    public async Task A_second_order_is_no_part_of_a_name(string where, string said, string reads, string? steps)
    {
        var (does, all, _, _) = await Long(said, where);
        Assert.Equal(reads, does, ignoreCase: true);
        if (steps is not null) Assert.Equal(steps, all, ignoreCase: true);
    }

    [Theory]
    [InlineData("page", "next page and then open the calculator", "go to the next page, then open Calculator")]
    [InlineData("watch", "next video and then mute it", "go to the next one, then mute the sound")]
    [InlineData("desk", "next song and turn the volume up", "go to the next one, then turn the volume up")]
    [InlineData("page", "scroll down, next go back", "scroll down, then go back")]
    public async Task Next_belongs_to_what_it_names(string where, string said, string reads) => Assert.Equal(reads, (await Long(said, where)).Reads, ignoreCase: true);

    // ---- so already, not possible, or the user's turn ----------------------------------------------------------------------------

    [Theory]
    // "Go to word and make this bold" is two commands of the grammar here; the first finds Word in front already.
    [InlineData("watch", "play it and then go ahead 10 seconds", "go ahead 10 seconds")]
    public async Task What_is_so_already_is_left_out(string where, string said, string reads)
    {
        var place = Place(where);
        if (where == "word") place = place with { OpenWindows = [new OpenWindow("Word", "Quarterly report.docx - Word") { Recent = 0 }] };
        var (_, intent) = await SayLong(new Down(), said, place);
        Assert.Equal(reads, Reads(intent), ignoreCase: true);
    }

    [Theory]
    [InlineData("watch", "skip this ad and then make it full screen", "There is no Skip button on the screen yet")]
    [InlineData("mail", "reply to it and then go back", "There is no “Reply” button here. Open the email first")]
    [InlineData("word", "change the text colour to red and then save this", "Choosing the colour of text does not work by voice yet")]
    public async Task What_cannot_be_done_is_said_and_no_model_asked(string where, string said, string why)
    {
        var assist = new ShortPlannerTests.Lines("open notepad");
        var (_, intent) = await SayLong(assist, said, Place(where));
        Assert.Equal((IntentKind.None, why), (intent.Kind, intent.Args[SlmEscalation.WhyArg]?.GetValue<string>()));
        Assert.Empty(assist.Requests);
    }

    /// <summary>In the print window the user has something to choose, so "close it" is not for now, and the bar says so.</summary>
    [Theory]
    [InlineData("page", "print this page and then close it", "print this (say the rest after that)", "Press Ctrl+P")]
    [InlineData("note", "save this as a new file and close it", "save this as another file (say the rest after that)", "Press Ctrl+Shift+S")]
    [InlineData("desk", "set a timer for five minutes and play some music", "open the timer page of Clock, where the time can be set (say the rest after that)", "Open clock, then click Timer")]
    [InlineData("chats", "attach a picture, then send", "open “Attach” (say the rest after that)", "Click Attach")]
    [InlineData("desk", "restart the computer and then open chrome", "restart the computer (say the rest after that)", null)]
    public async Task Where_the_user_has_to_choose_the_plan_ends(string where, string said, string reads, string? steps)
    {
        var (does, all, intent, _) = await Long(said, where);
        Assert.Equal(reads, does, ignoreCase: true);
        if (steps is not null) Assert.Equal(steps, all, ignoreCase: true);
        Assert.Equal(steps is null, Asks(intent));
    }

    [Fact]
    public async Task Nothing_to_choose_when_the_picture_is_for_what_comes_next()
    {
        Assert.Equal("Press Windows+Print Screen, open paint, then paste it", (await Long("take a screenshot and then open paint and paste it", "desk")).Steps, ignoreCase: true);
        Assert.DoesNotContain("Print Screen", (await Long("open paint and take a screenshot", "desk")).Steps, StringComparison.OrdinalIgnoreCase);
    }

    // ---- guesses ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_guess_at_the_start_is_asked_about_with_the_rest()
    {
        var (reads, _, intent, _) = await Long("open the second story and then scroll down", "page");
        Assert.True(Asks(intent));
        Assert.Equal("open “How to sleep better”, then scroll down", reads);
    }

    [Fact]
    public async Task A_later_guess_is_asked_about_when_its_turn_comes()
    {
        var (_, _, scroll, run) = await Long("scroll down a bit and then open the second story", "page");
        Assert.Equal(IntentAction.Scroll, scroll.Action);
        Assert.False(Asks(scroll));
        var open = Assert.Single((await run.Pipeline.NextStepAsync(Result(scroll), Places["page"])).Intents);
        Assert.Equal((IntentAction.Invoke, "How to sleep better"), (open.Action, open.Target!.Name));
        Assert.True(Asks(open));
    }

    // ---- read again when its turn comes ----------------------------------------------------------------------------------------

    [Fact]
    public async Task What_is_so_already_by_then_is_skipped()
    {
        var (_, _, first, run) = await Long("go ahead 10 seconds, then pause the video, then go back", "watch");
        var paused = Places["watch"] with { Controls = [.. Places["watch"].Controls.Select(c => c.Name.StartsWith("Pause", StringComparison.Ordinal) ? c with { Name = c.Name.Replace("Pause", "Play", StringComparison.Ordinal) } : c)] };
        var back = Assert.Single((await run.Pipeline.NextStepAsync(Result(first), paused)).Intents);
        Assert.Equal(IntentAction.GoBack, back.Action);
    }

    [Fact]
    public async Task What_cannot_be_done_by_then_ends_the_plan_with_the_reason()
    {
        var (_, _, first, run) = await Long("go ahead 10 seconds and then skip the ad and then go back", "watch");
        var next = await run.Pipeline.NextStepAsync(Result(first), Places["watch"]);
        Assert.Empty(next.Intents);
        Assert.Contains("There is no Skip button on the screen yet", next.Notice, StringComparison.Ordinal);
    }

    /// <summary>The model was shown the whole sentence again, and did the first half of it once more.</summary>
    [Fact]
    public async Task What_is_not_there_by_then_is_asked_of_the_model_alone()
    {
        var assist = new ShortPlannerTests.Lines("scroll down");
        var (run, search) = await SayLong(assist, "search the web for the capital of australia and open the wikipedia link", Places["page"]);
        Assert.Equal("the capital of australia", search.Args["web"]!.GetValue<string>());
        Assert.Empty(assist.Requests);
        var next = await run.Pipeline.NextStepAsync(Result(search), Places["page"]);
        Assert.EndsWith("Said: open the wikipedia link", Assert.Single(assist.Requests).UserPrompt, StringComparison.Ordinal);
        Assert.Equal(IntentAction.Scroll, Assert.Single(next.Intents).Action); // it may be further down
    }

    [Theory]
    [InlineData("mail", "go to sent and open the first one", "open “Sent”, then open the first one")]
    [InlineData("chat", "search for ravi and open his chat", "search here for “ravi”, then open the chat with ravi")]
    [InlineData("page", "search for running shoes and click the amazon link", "search the web for “running shoes”, then click the amazon link")]
    public async Task What_comes_next_is_in_what_was_opened(string where, string said, string reads)
    {
        var (does, _, intent, run) = await Long(said, where);
        Assert.Equal(reads, does, ignoreCase: true);
        Assert.Equal(SlmPlanner.AsSaid, StepsOf(run, intent)[^1].Tool);
    }

    // ---- a text, and an order after it -------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("note", "type good morning everyone and then save it", "Type “Good morning everyone”, then press Ctrl+S")]
    [InlineData("note", "please type good morning and then save it", "Type “Good morning”, then press Ctrl+S")]
    [InlineData("note", "type hello and press enter and then type world", "Type “Hello”, press Enter, then type “World.”")]
    [InlineData("chat", "type i am on my way and send it", "Type “I am on my way”, then click Send")]
    [InlineData("note", "type hello and press enter and then open the calculator", "Type “Hello”, press Enter, then open calculator")]
    public async Task An_order_after_a_text_is_not_typed(string where, string said, string steps) => Assert.Equal(steps, (await Long(said, where)).Steps, ignoreCase: true);

    [Theory]
    [InlineData("type i left the keys and the door open", "I left the keys and the door open")]
    [InlineData("type please open the door and close the window", "Please open the door and close the window")]
    [InlineData("type call me when you get home and then we can talk", "Call me when you get home and then we can talk")]
    [InlineData("type i went to the shop and then i came home", "I went to the shop and then I came home")]
    [InlineData("type rock and roll", "Rock and roll")]
    public async Task A_text_with_an_and_in_it_stays_one(string said, string text)
    {
        var (_, _, intent, _) = await Long(said, "note");
        Assert.Equal((IntentAction.TypeText, text), (intent.Action, intent.Args["text"]!.GetValue<string>().Trim().TrimEnd('.')));
    }

    [Theory]
    [InlineData("note", "write down the following buy milk eggs and bread", "Buy milk eggs and bread")]
    [InlineData("note", "note down call the bank", "Call the bank")]
    [InlineData("note", "write hello world", "Hello world")]
    public async Task What_is_to_be_written_down(string where, string said, string text) => Assert.Equal(text, (await Long(said, where)).Intent.Args["text"]?.GetValue<string>());

    // ---- what "it" and "one" are ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("desk", "open settings and go to bluetooth and turn it on", "then turn bluetooth on")]
    [InlineData("desk", "open wifi settings and turn it off", "then turn wi-fi off")]
    [InlineData("desk", "open google docs and create a new document", "start a new one")]
    public async Task It_is_what_was_named_last(string where, string said, string ends) => Assert.EndsWith(ends, (await Long(said, where)).Reads, StringComparison.OrdinalIgnoreCase);

    [Theory]
    [InlineData("open google docs", "docs.google.com")]
    [InlineData("open google docs and create a new document", "docs.new")]
    [InlineData("go to google slides and make a new presentation", "slides.new")]
    [InlineData("create a new google sheet", "sheets.new")]
    [InlineData("open a new google form", "forms.new")]
    public async Task Google_has_an_address_for_a_new_one(string said, string address) => Assert.Equal(address, (await Long(said, "page")).Intent.Args["web"]?.GetValue<string>());

    // ---- folders ------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("desk", "make a new folder on the desktop called bills", "Press Ctrl+Shift+N, type “bills”, then press Enter")]
    [InlineData("page", "make a folder on my desktop called bills", "Open desktop, press Ctrl+Shift+N, type “bills”, then press Enter")]
    [InlineData("files", "create a folder called test on the desktop", "Open desktop, press Ctrl+Shift+N, type “test”, then press Enter")]
    [InlineData("files", "create a folder called test in my downloads", "Press Ctrl+Shift+N, type “test”, then press Enter")]
    [InlineData("word", "create a new folder named invoices in the documents folder", "Open documents, press Ctrl+Shift+N, type “invoices”, then press Enter")]
    [InlineData("files", "create a folder called notes in english", "Press Ctrl+Shift+N, type “notes in english”, then press Enter")]
    public async Task A_folder_is_made_where_it_is_said(string where, string said, string steps) => Assert.Equal(steps, (await Long(said, where)).Steps, ignoreCase: true);

    // ---- a question for Claude, a letter, a cell -----------------------------------------------------------------------------------

    [Theory]
    [InlineData("ask chatgpt what is the capital of france", "chatgpt.com", "ask it what is the capital of france")]
    [InlineData("go to gemini and ask how far the moon is", "gemini.google.com", null)]
    // "Open claude and type hello": Claude is an app here.
    public async Task A_question_is_asked_there_and_not_searched_for(string said, string address, string? last)
    {
        var (reads, _, intent, run) = await Long(said, "page");
        Assert.Equal(address, intent.Args["web"]?.GetValue<string>());
        Assert.DoesNotContain("search", reads, StringComparison.OrdinalIgnoreCase);
        if (last is not null) Assert.Equal(last, StepsOf(run, intent)[^1].Text("words"));
    }

    [Theory]
    [InlineData("mail", "find the email from city bank", "city bank")]
    [InlineData("mail", "search for the email from city bank and open it", "city bank")]
    [InlineData("mail", "search mails from ravi", "ravi")]
    public async Task A_letter_is_looked_for_by_who_it_is_from(string where, string said, string typed)
    {
        var run = new Run(assist: new Down(), data: AsShipped);
        run.Pipeline.Site = _ => "mail.google.com";
        var intent = (await run.Pipeline.ProcessAllAsync(Heard(said) with { Activation = Activation.PushToTalk }, Place(where)))[^1].intent!;
        Assert.Contains(StepsOf(run, intent), s => s.Tool == SlmPlanner.TypeText && s.Text("text") == typed);
    }

    // ---- a complaint, and what is to be done about it ---------------------------------------------------------------------------------

    /// <summary>"The screen is too dark, turn it up" turned the brightness up, and then the sound.</summary>
    [Theory]
    [InlineData("the screen is far too dark turn it up", "turn the brightness up")]
    [InlineData("it is too loud, turn it down", "turn the volume down")]
    [InlineData("the sound is too low make it louder", "turn the volume up")]
    [InlineData("the brightness is too high so please turn it down", "turn the brightness down")]
    [InlineData("i can not hear anything, turn it up", "turn the volume up")]
    [InlineData("the volume is too low", "turn the volume up")]
    [InlineData("this is too small make it bigger", "zoom in")]
    [InlineData("the text is very small make it big", "make the text bigger")]
    public async Task A_complaint_and_its_order_are_one(string said, string reads) => Assert.Equal(reads, (await Long(said, "page")).Reads);

    [Theory]
    [InlineData("it is very loud here")]
    [InlineData("the price is too high")]
    [InlineData("scroll down and be quiet")] // no video called "quiet"
    public async Task A_remark_is_no_order(string said) => Assert.DoesNotContain("“quiet”", string.Concat((await Long(said, "page")).Intent.Args.ToJsonString()).Replace("\\u201C", "“", StringComparison.Ordinal).Replace("\\u201D", "”", StringComparison.Ordinal));

    // ---- polite, and misheard ------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("could you please", true)]
    [InlineData("can you", true)]
    [InlineData("i want you to", true)]
    [InlineData("okay so now", true)]
    [InlineData("could you please close", false)]
    [InlineData("play", false)]
    [InlineData("", true)]
    public void Only_polite(string said, bool all) => Assert.Equal(all, Polite.IsAll(said));

    /// <summary>"Could you please" sounded like "play", and "close the" began an order of its own.</summary>
    [Fact]
    public async Task What_is_only_polite_is_no_order_of_its_own()
    {
        var (reads, _, intent, _) = await Long("could you please close the stab", "page");
        Assert.DoesNotContain("play", reads, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(["ctrl", "w"], intent.Args["keys"]!.AsArray().Select(k => k!.GetValue<string>()));
        Assert.True(Asks(intent));
    }

    [Theory]
    [InlineData("Open a loop.", "Open Outlook.")]
    [InlineData("Open out look and write an email", "Open Outlook and write an email")]
    [InlineData("I look at a loop", "I look at a loop")]
    [InlineData("Play a loop", "Play a loop")]
    public void Outlook_as_it_is_heard(string heard, string right) => Assert.Equal(right, HeardOrders.Right(Heard(heard)).Text);

    [Theory]
    [InlineData("open notepad and write down the following buy milk eggs and bread", "type “buy milk eggs and bread” in Notepad")]
    [InlineData("switch to notepad and jot down the wifi password is tiger", "type “the wifi password is tiger” in Notepad")]
    [InlineData("open notepad and note down call the plumber and save it as jobs", "type “call the plumber” in Notepad, then save this as “jobs”")]
    public async Task What_is_written_down_is_typed(string said, string reads)
    {
        var (says, _, _, _) = await Long(said, "page");
        Assert.Equal(reads, says);
    }

    /// <summary>29 Dec 2026: such a sentence took half a minute on a page with 1,500 links, while nothing else was heard.</summary>
    [Fact]
    public async Task A_long_sentence_that_cannot_be_read_does_not_hold_up_the_app_on_a_big_page()
    {
        var page = Place("page");
        page = page with { Controls = [.. page.Controls, .. Enumerable.Range(0, 1500).Select(i => Link($"Minister opens the {i}th bridge over a famous river in the north", 300 + i))] };
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await SayLong(new Down(), "go to the place where they sell shoes and pick the ones i like and put them in the basket and pay with my card and close it", page);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(8), $"{watch.Elapsed}");
    }
}
