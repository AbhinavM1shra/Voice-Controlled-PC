using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>29 Dec 2026: what 220 newly written everyday requests showed to be missing.</summary>
public partial class PlainWordsTests
{
    private static ControlInfo Row(string name, int y) => C(name, "DataItem", y);
    private static ControlInfo Combo(string name) => C(name, "ComboBox", 70, 300, ControlPattern.ExpandCollapse, ControlPattern.Value);
    private static ControlInfo Head(string name) => C(name, "HeaderItem", 120);

    /// <summary>Built when first asked for: which of the two files is initialised first is not said anywhere.</summary>
    private static Dictionary<string, ScreenSnapshot> MorePlaces => _more ??= new()
    {
        ["shop"] = In("chrome.exe", "Google Chrome", "Running shoes - Shop - Google Chrome", null,
            [.. Browser, Box("Search products", 80), Link("Cart 2 items", 80), Link("Wishlist", 80), Link("Blue running shoes for women", 200), Link("Red trail shoes", 300), Link("Blue socks", 400), Button("Add to cart", 500)]),
        ["letter"] = In("chrome.exe", "Google Chrome", "Lunch on Friday? - Gmail - Google Chrome", null,
            [.. Browser, Link("Inbox 3 unread", 160), Button("Archive", 120), Button("Delete", 120), Button("Report spam", 120), Button("Reply", 600), Button("Forward", 600)]),
        ["thread"] = In("olk.exe", "Outlook", "Lunch on Friday? - Outlook", null, [Button("Reply", 120), Button("Reply", 300), C("Reply", "Hyperlink", 820), Button("Archive", 120), Button("Archive", 300)]),
        ["chats"] = In("WhatsApp.exe", "WhatsApp", "WhatsApp", new FocusedField("Type a message", "Edit", FieldKind.PlainText, false),
            [Box("Search or start a new chat"), C("Asha Rao See you at six 9:12", "ListItem", 120), C("Ravi Kumar Thanks! 8:40", "ListItem", 180), Box("Type a message", 700), Button("Attach", 700), Button("Send", 700)]),
        ["twins"] = In("WhatsApp.exe", "WhatsApp", "WhatsApp", null, [C("Ravi Kumar Thanks! 8:40", "ListItem", 180), C("Ravi Shah Call me 7:15", "ListItem", 240), Button("Send", 700)]),
        ["advert"] = In("chrome.exe", "Google Chrome", "BBC News - Google Chrome", null, [Button("Close", 5), .. Browser, Button("Close", 300)]),
        ["edge"] = In("msedge.exe", "Microsoft Edge", "BBC News - Microsoft Edge", null, Browser),
        ["report"] = In("WINWORD.EXE", "Word", "Quarterly report.docx - Word", new FocusedField("Page 1 content", "Document", FieldKind.RichText, false),
            [Tab("Home"), Tab("Insert"), Button("Bullets", 70), Button("Numbering", 70), Combo("Font"), Combo("Font Size")]),
        ["list"] = In("explorer.exe", "File Explorer", "Downloads - File Explorer", null, [Box("Search Downloads", 40), Head("Name"), Head("Date modified"), Head("Type"), Head("Size"), File("draft.docx", 160)]),
        ["settings"] = In("SystemSettings.exe", "Settings", "Settings", null, [C("System", "ListItem", 160, 20, ControlPattern.SelectionItem), C("Bluetooth & devices", "ListItem", 190, 20, ControlPattern.SelectionItem)]),
        ["typed"] = In("notepad.exe", "Notepad", "note.txt - Notepad", new FocusedField("Text editor", "Document", FieldKind.PlainText, false) { TextBefore = "First line\r\nIt rains. We stay in. Call me" }, []),
        ["sentence"] = In("notepad.exe", "Notepad", "note.txt - Notepad", new FocusedField("Text editor", "Document", FieldKind.PlainText, false) { TextBefore = "We are " }, []),
        ["long"] = In("notepad.exe", "Notepad", "note.txt - Notepad", new FocusedField("Text editor", "Document", FieldKind.PlainText, false) { TextBefore = new string('a', 119) }, []),
        ["typing on youtube"] = Places["watch"] with { FocusedField = new FocusedField("Address and search bar", "Edit", FieldKind.PlainText, false) },
    };

    private static Dictionary<string, ScreenSnapshot>? _more;

    private static string Reads(string place, string said, bool held = true) => MorePlaces.TryGetValue(place, out var screen)
        ? Shown(Words.Read(Text.Polite.Order(said, held), screen, held) ?? Words.OnScreen(Text.Polite.Order(said, held), screen, held)) : Does(place, said, held);

    [Theory]
    [InlineData("page", "duplicate this tab", "ctrl+l; alt+enter")]
    [InlineData("page", "open this page in a new tab", "ctrl+l; alt+enter")]
    [InlineData("page", "bookmark this page", "click Bookmark this tab")]
    [InlineData("page", "add this to my bookmarks", "click Bookmark this tab")]
    [InlineData("page", "save this page to favourites", "click Bookmark this tab")]
    [InlineData("page", "save this page as a pdf", "ctrl+p")]
    [InlineData("page", "download this as pdf", "ctrl+p")]
    [InlineData("page", "go one page back", "alt+left")]
    [InlineData("page", "two pages back", "alt+left x2")]
    [InlineData("page", "go one page forward", "alt+right")]
    [InlineData("page", "set the zoom to 150 percent", "ctrl+0; ctrl+plus x3")]
    [InlineData("page", "set the zoom to one hundred and fifty percent", "ctrl+0; ctrl+plus x3")]
    [InlineData("page", "zoom to 50 percent", "ctrl+0; ctrl+minus x5")]
    [InlineData("page", "zoom out to 90 percent", "ctrl+0; ctrl+minus")]
    [InlineData("page", "set the zoom to 100 percent", "ctrl+0")]
    [InlineData("page", "zoom to 5 percent", "-")]
    [InlineData("word", "duplicate this tab", "-")]
    public void A_browser(string place, string said, string does) => Assert.Equal(does, Reads(place, said));

    [Theory]
    [InlineData("watch", "rewind a bit", "j")]
    [InlineData("watch", "go back a little", "j")]
    [InlineData("watch", "skip ahead a bit", "l")]
    [InlineData("watch", "fast forward the video", "l")]
    [InlineData("watch", "restart the video", "0")]
    [InlineData("watch", "play it from the beginning", "0")]
    [InlineData("watch", "speed up the video", "shift+period")]
    [InlineData("watch", "increase the speed", "shift+period")]
    [InlineData("watch", "play it slower", "shift+comma")]
    [InlineData("watch", "slow down", "shift+comma")]
    [InlineData("watch", "play at double speed", "shift+period x4")]
    [InlineData("typing on youtube", "rewind a bit", "box Pause keyboard shortcut k; j")]
    [InlineData("typing on youtube", "skip ahead 30 seconds", "box Pause keyboard shortcut k; l x3")]
    [InlineData("page", "speed up the video", "-")]
    [InlineData("word", "slow down", "-")]
    public void A_video(string place, string said, string does) => Assert.Equal(does, Reads(place, said));

    [Theory]
    [InlineData("desk", "connect to the wifi", "page wifi settings")]
    [InlineData("desk", "connect my headphones", "page bluetooth settings")]
    [InlineData("desk", "pair a new bluetooth device", "page bluetooth settings")]
    [InlineData("desk", "disconnect the wifi", "page wifi settings; switch wifi off")]
    [InlineData("desk", "change my wallpaper", "page wallpaper settings")]
    [InlineData("word", "change the lock screen", "page lock screen settings")]
    [InlineData("word", "change the background", "-")] // of the page, or of the desktop
    [InlineData("desk", "change the background", "page background settings")]
    [InlineData("settings", "open the sound page", "page sound settings")]
    [InlineData("page", "open the sound page", "-")]
    [InlineData("desk", "open windows settings", "open settings")]
    [InlineData("word", "change the title", "-")]
    public void Settings_by_their_name(string place, string said, string does) => Assert.Equal(does, Reads(place, said));

    [Theory]
    [InlineData("set a timer for five minutes", "open clock; click Timer")]
    [InlineData("start a ten minute timer", "open clock; click Timer")]
    [InlineData("set an alarm for seven am", "open clock; click Alarm")]
    [InlineData("wake me up at six", "open clock; click Alarm")]
    [InlineData("start the stopwatch", "open clock; click Stopwatch")]
    [InlineData("remind me to call mom at five", "nothing: This app cannot set reminders yet")]
    public void Timers_and_alarms(string said, string does)
    {
        var words = new PlainWords(Config.KnownApps, new HashSet<string>([.. Installed, "clock"]), Config.AppAliases) { Settings = Run.Data.Settings };
        Assert.Equal(does, Shown(words.Read(said, Places["word"])));
    }

    [Theory]
    [InlineData("shop", "add this to the cart", "click Add to cart")]
    [InlineData("shop", "put it in my basket", "click Add to cart")]
    [InlineData("shop", "open my cart", "click Cart 2 items")]
    [InlineData("shop", "show me the blue shoes", "click Blue running shoes for women")]
    [InlineData("shop", "show me the shoes", "-")] // one word, and two pairs of them
    [InlineData("shop", "show me the blue hats", "-")]
    [InlineData("letter", "reply to this email", "click Reply")]
    [InlineData("letter", "forward this message", "click Forward at 600")] // the browser has one of its own
    [InlineData("thread", "reply to this email", "click Reply at 820")] // the one below the last of them
    [InlineData("thread", "archive this conversation", "-")] // which one
    [InlineData("letter", "archive this", "click Archive")]
    [InlineData("letter", "delete this email", "click Delete")]
    [InlineData("letter", "go to the inbox", "click Inbox 3 unread")]
    [InlineData("letter", "snooze this", "-")]
    [InlineData("page", "add this to the cart", "-")]
    public void Buttons_and_links_by_other_words(string place, string said, string does) => Assert.Equal(does, Reads(place, said));

    [Theory]
    [InlineData("chats", "send ravi a message", "click Ravi Kumar Thanks! 8:40")]
    [InlineData("chats", "tell asha i will be late", "click Asha Rao See you at six 9:12; type I will be late; click Send")]
    [InlineData("chats", "send a message to ravi saying see you soon", "click Ravi Kumar Thanks! 8:40; type See you soon; click Send")]
    [InlineData("chats", "tell me the time", "read time")]
    [InlineData("chats", "tell me about it", "-")]
    [InlineData("chats", "tell ravi kumar i will be late", "click Ravi Kumar Thanks! 8:40; type I will be late; click Send")]
    [InlineData("chats", "tell priya i will be late", "box Search or start a new chat; ctrl+a; type Priya; click chat with Priya; type I will be late; click Send")]
    [InlineData("twins", "tell ravi i will be late", "-")] // which of the two
    [InlineData("twins", "tell ravi shah i will be late", "click Ravi Shah Call me 7:15; type I will be late; click Send")]
    [InlineData("twins", "tell priya i will be late", "-")] // no chat of theirs, and no box to look for it
    [InlineData("word", "tell asha i will be late", "open whatsapp; click chat with Asha; type I will be late; click Send")]
    [InlineData("word", "message asha on whatsapp", "open whatsapp; click chat with Asha")]
    [InlineData("word", "message asha rao", "open whatsapp; click chat with Asha Rao")]
    [InlineData("word", "text asha hello", "open whatsapp; click chat with Asha; type Hello; click Send")]
    [InlineData("word", "tell asha rao that lunch is at one", "open whatsapp; click chat with Asha Rao; type Lunch is at one; click Send")]
    [InlineData("word", "send a whatsapp message to asha saying see you soon", "open whatsapp; click chat with Asha; type See you soon; click Send")]
    [InlineData("word", "open whatsapp and tell asha i will be late", "open whatsapp; click chat with Asha; type I will be late; click Send")]
    [InlineData("word", "send good morning to asha on whatsapp", "open whatsapp; click chat with Asha; type Good morning; click Send")]
    [InlineData("word", "message my mom", "open whatsapp; click chat with Mom")]
    [InlineData("word", "send good morning to asha", "-")] // by what
    [InlineData("word", "send this page to asha on whatsapp", "-")]
    [InlineData("word", "text wrapping", "-")]
    [InlineData("word", "tell google to stop", "-")]
    [InlineData("word", "tell notepad to stop", "-")]
    [InlineData("word", "tell them to wait", "-")]
    [InlineData("word", "tell asha about that thing", "-")]
    [InlineData("word", "write to asha that i will be late", "-")] // here, perhaps
    [InlineData("thread", "tell asha i will be late", "-")] // by email, or by WhatsApp
    public void Messages(string place, string said, string does) => Assert.Equal(does, Reads(place, said));

    /// <summary>From anywhere it is a command only when it is meant for the app: hands-free it may be said to somebody in the room.</summary>
    [Fact]
    public void Hands_free_whatsapp_is_named()
    {
        Assert.Equal("-", Reads("word", "tell asha i will be late", held: false));
        Assert.Equal("open whatsapp; click chat with Asha; type I will be late; click Send", Reads("word", "tell asha i will be late on whatsapp", held: false));
        var without = new PlainWords(Config.KnownApps, new HashSet<string>(["google chrome", "notepad"]), Config.AppAliases) { Settings = Run.Data.Settings };
        Assert.Equal("-", Shown(without.Read("message asha on whatsapp", Places["word"], held: true)));
        var open = Places["word"] with { OpenWindows = [new OpenWindow("Word", "Quarterly report.docx"), new OpenWindow("Google Chrome", "(2) WhatsApp") { Recent = 1 }] };
        Assert.Equal("to Google Chrome; click chat with Asha", Shown(without.Read("message asha on whatsapp", open, held: true)));
    }

    private static ScreenSnapshot Drawing => In("WhatsApp.exe", "WhatsApp", "WhatsApp", null);

    /// <summary>WhatsApp shows its window first and its chats seconds later; the plan was given up before.</summary>
    [Fact]
    public async Task What_a_window_shows_late_is_waited_for()
    {
        var (run, open) = await Say("tell asha i will be late | 0.95", "word");
        Assert.Equal((IntentAction.OpenApp, 4), (open.Action, open.Args[SlmEscalation.PlanStepsArg]!.GetValue<int>()));
        var wait = run.Pipeline.Escalation;
        Assert.Equal(TimeSpan.FromSeconds(10), wait.StillToCome(Result(open), Drawing));
        Assert.Equal(TimeSpan.Zero, wait.StillToCome(Result(open), MorePlaces["chats"]));
        Assert.Equal(TimeSpan.Zero, wait.StillToCome(Result(open) with { Status = ActionStatus.Failed }, Drawing));
        var chat = Assert.Single((await run.Pipeline.NextStepAsync(Result(open), MorePlaces["chats"])).Intents);
        Assert.Equal((IntentAction.Invoke, "Asha Rao See you at six 9:12"), (chat.Action, chat.Target!.Name));
        Assert.Equal(TimeSpan.Zero, wait.StillToCome(Result(chat), Drawing)); // it opened no window
        var typed = Assert.Single((await run.Pipeline.NextStepAsync(Result(chat), MorePlaces["chats"])).Intents);
        Assert.Equal("I will be late", typed.Args["text"]!.GetValue<string>().Trim());
        var send = Assert.Single((await run.Pipeline.NextStepAsync(Result(typed), MorePlaces["chats"])).Intents);
        Assert.Equal((IntentAction.Invoke, "Send"), (send.Action, send.Target!.Name));
        Assert.Equal(TimeSpan.Zero, wait.StillToCome(Result(send), MorePlaces["chats"])); // the last of them
    }

    [Fact]
    public async Task A_chat_that_the_list_does_not_show_is_looked_up()
    {
        var (run, open) = await Say("tell priya i will be late | 0.95", "word");
        var wait = run.Pipeline.Escalation;
        Assert.Equal(TimeSpan.FromSeconds(1.5), wait.StillToCome(Result(open), MorePlaces["chats"])); // the list is there, without her
        var box = Assert.Single((await run.Pipeline.NextStepAsync(Result(open), MorePlaces["chats"])).Intents);
        Assert.Equal((IntentAction.Focus, "Search or start a new chat"), (box.Action, box.Target!.Name));
        var looking = MorePlaces["chats"] with { FocusedField = new FocusedField("Search or start a new chat", "Edit", FieldKind.PlainText, false) };
        var all = Assert.Single((await run.Pipeline.NextStepAsync(Result(box), looking)).Intents);
        var name = Assert.Single((await run.Pipeline.NextStepAsync(Result(all), looking)).Intents);
        Assert.Equal("Priya", name.Args["text"]!.GetValue<string>().Trim());
        Assert.Equal(TimeSpan.FromSeconds(1.5), wait.StillToCome(Result(name), looking));
        var found = looking with { Controls = [.. looking.Controls.Where(c => c.ControlType != "ListItem"), C("Priya Shah Ok 6:20", "ListItem", 120)] };
        Assert.Equal(TimeSpan.Zero, wait.StillToCome(Result(name), found));
        var chat = Assert.Single((await run.Pipeline.NextStepAsync(Result(name), found)).Intents);
        Assert.Equal((IntentAction.Invoke, "Priya Shah Ok 6:20"), (chat.Action, chat.Target!.Name));
        Assert.Equal("I will be late", Assert.Single((await run.Pipeline.NextStepAsync(Result(chat), found)).Intents).Args["text"]!.GetValue<string>().Trim());
    }

    /// <summary>Nobody of that name: nothing is typed into another chat, and the bar says why it stopped.</summary>
    [Fact]
    public async Task Without_such_a_chat_nothing_is_written()
    {
        var (run, step) = await Say("tell priya i will be late | 0.95", "chats");
        for (var i = 0; i < 2; i++) step = Assert.Single((await run.Pipeline.NextStepAsync(Result(step), MorePlaces["chats"])).Intents);
        Assert.Equal("Priya", step.Args["text"]!.GetValue<string>().Trim());
        var next = await run.Pipeline.NextStepAsync(Result(step), MorePlaces["chats"]);
        Assert.Empty(next.Intents);
        Assert.Contains("WhatsApp shows no chat with Priya", next.Notice, StringComparison.Ordinal);
    }

    /// <summary>What the model names may be missing for good: it is looked for shortly, then the rest is planned again.</summary>
    [Fact]
    public async Task What_the_model_named_is_waited_for_shortly()
    {
        var run = new Run(assist: new ShortPlannerTests.Lines("open notepad\nclick Zebra"), data: AsShipped);
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse("please get the zebra out of its cage | 0.95") with { Activation = Activation.PushToTalk }, Places["word"]);
        var open = results[^1].intent!;
        Assert.Equal(IntentAction.OpenApp, open.Action);
        Assert.Equal(TimeSpan.FromSeconds(1.5), run.Pipeline.Escalation.StillToCome(Result(open), Places["note"]));
    }

    [Theory]
    [InlineData("note", "write hello there", "type Hello there")]
    [InlineData("note", "write hello there in it", "type Hello there")]
    [InlineData("note", "write there is milk in it", "type There is milk in it")]
    [InlineData("sentence", "write very happy", "type very happy")]
    [InlineData("note", "write a poem", "-")]
    [InlineData("note", "write about dogs", "-")]
    [InlineData("note", "write see you soon and then a full stop", "-")]
    [InlineData("files", "write hello there", "-")] // nothing takes text
    [InlineData("console", "write hello there", "-")]
    [InlineData("note", "save this as shopping list", "ctrl+shift+s; type shopping list; enter")]
    [InlineData("note", "save the file as notes dot txt", "ctrl+shift+s; type notes.txt; enter")]
    [InlineData("word", "save it as budget 2026", "f12; type budget 2026; enter")]
    [InlineData("word", "save as pdf", "f12")]
    [InlineData("word", "save as pdf and then print", "-")]
    [InlineData("note", "save this as a new file", "ctrl+shift+s")]
    [InlineData("note", "open a file", "ctrl+o")]
    [InlineData("word", "open another document", "ctrl+o")]
    [InlineData("files", "open a file", "-")]
    [InlineData("code", "close this file", "ctrl+w")]
    public void Texts_and_files(string place, string said, string does) => Assert.Equal(does, Reads(place, said));

    [Theory]
    [InlineData("typed", "delete that word", "ctrl+backspace")]
    [InlineData("typed", "delete the last three words", "ctrl+backspace x3")]
    [InlineData("typed", "delete the last two letters", "backspace x2")]
    [InlineData("typed", "delete the last sentence", "backspace x7")] // "Call me"
    [InlineData("typed", "delete the last two sentences", "backspace x19")]
    [InlineData("typed", "delete the last line", "backspace x29")]
    [InlineData("typed", "delete the last two lines", "backspace x40")]
    [InlineData("note", "delete the last sentence", "-")] // what is there cannot be read
    [InlineData("long", "delete the last sentence", "-")] // it began before what can be read
    public void Deleting_what_was_just_written(string place, string said, string does) => Assert.Equal(does, Reads(place, said));

    [Theory]
    [InlineData("report", "add bullet points", "click Bullets")]
    [InlineData("report", "make this a numbered list", "click Numbering")]
    [InlineData("report", "change the font size to 14", "box Font Size; type 14; enter")]
    [InlineData("report", "make the font size twenty four", "box Font Size; type 24; enter")]
    [InlineData("report", "set the font to arial", "box Font; type Arial; enter")]
    [InlineData("report", "change the font to times new roman", "box Font; type Times New Roman; enter")]
    [InlineData("report", "change the font to something else", "-")]
    [InlineData("report", "check the spelling", "f7")]
    [InlineData("page", "check the spelling", "-")]
    [InlineData("report", "insert a page break", "ctrl+enter")]
    [InlineData("report", "go to page three", "ctrl+g; type 3; enter; escape")]
    [InlineData("note", "add bullet points", "-")]
    public void Word_has_buttons_for_it(string place, string said, string does) => Assert.Equal(does, Reads(place, said));

    [Theory]
    [InlineData("files", "show the details view", "ctrl+shift+6")]
    [InlineData("files", "show large icons", "ctrl+shift+2")]
    [InlineData("files", "show the files as a list", "ctrl+shift+5")]
    [InlineData("list", "sort by date", "click Date modified")]
    [InlineData("list", "sort the files by size", "click Size")]
    [InlineData("files", "sort by date", "-")] // no such column to press
    [InlineData("files", "show me the list", "-")]
    [InlineData("calc", "clear it", "escape")]
    [InlineData("calc", "square root of eighty one", "escape; type 81@")]
    [InlineData("calc", "what is nine squared", "escape; type 9q")]
    [InlineData("calc", "square root", "type @")]
    [InlineData("calc", "multiply that by three", "type *3=")]
    [InlineData("word", "square root of eighty one", "-")]
    public void File_explorer_and_calculator(string place, string said, string does) => Assert.Equal(does, Reads(place, said));

    [Theory]
    [InlineData("code", "go to line 40", "ctrl+g; type 40; enter")]
    [InlineData("note", "go to line twelve", "ctrl+g; type 12; enter")]
    [InlineData("page", "go to line 40", "-")]
    [InlineData("code", "format the document", "alt+shift+f")]
    [InlineData("code", "comment this line", "ctrl+slash")]
    [InlineData("code", "run the program", "f5")]
    [InlineData("code", "open a new terminal", "ctrl+shift+p; type Terminal: Create New Terminal; enter")]
    [InlineData("code", "open app settings dot json", "ctrl+p; type app settings.json; enter")]
    [InlineData("code", "search all files for heard enter", "ctrl+shift+f; type heard enter")]
    [InlineData("note", "run the program", "-")]
    public void Code(string place, string said, string does) => Assert.Equal(does, Reads(place, said));

    [Theory]
    [InlineData("page", "go to word", "to Word")]
    [InlineData("word", "switch over to the notepad", "to Notepad")]
    [InlineData("page", "take me to the quarterly report", "to Word")]
    [InlineData("page", "open the report", "to Word")]
    [InlineData("page", "go to report", "-")] // one word, and no "the"
    [InlineData("page", "bring up the calculator", "open calculator")]
    [InlineData("page", "launch the calculator app", "open calculator")]
    [InlineData("word", "go to word", "nothing: Word is in front already")]
    [InlineData("page", "show me the money", "-")]
    [InlineData("page", "start the car", "-")]
    [InlineData("page", "open paint and draw a circle", "-")]
    [InlineData("page", "start chrome and notepad", "-")]
    public void Apps_and_windows(string place, string said, string does) => Assert.Equal(does, Reads(place, said));

    [Theory]
    [InlineData("page", "open three new tabs", "ctrl+t x3")]
    [InlineData("page", "show me my open tabs", "ctrl+shift+a")]
    [InlineData("page", "stop loading", "escape")]
    [InlineData("page", "open developer tools", "ctrl+shift+i")]
    [InlineData("page", "clear my browsing history", "ctrl+shift+delete")]
    [InlineData("page", "hide the bookmarks bar", "ctrl+shift+b")]
    [InlineData("files", "open a new tab", "ctrl+t")]
    [InlineData("files", "close this folder", "ctrl+w")]
    [InlineData("note", "new tab", "ctrl+n")]
    [InlineData("note", "go to the next tab", "ctrl+tab")]
    [InlineData("code", "next tab", "ctrl+page_down")]
    [InlineData("code", "close this editor", "ctrl+w")]
    [InlineData("console", "previous tab", "ctrl+shift+tab")]
    [InlineData("console", "close this tab", "ctrl+shift+w")]
    [InlineData("word", "next tab", "-")]
    [InlineData("desk", "close the folder", "-")]
    public void Tabs(string place, string said, string does) => Assert.Equal(does, Reads(place, said));

    [Theory]
    [InlineData("page", "keep going down", "scroll down")]
    [InlineData("page", "keep going", "scroll down")]
    [InlineData("video", "scroll down to see more videos", "scroll down")]
    [InlineData("page", "scroll down and click on sport", "-")]
    [InlineData("word", "take a screenshot of this window", "shift+win+s")]
    [InlineData("desk", "capture the screen", "shift+win+s")]
    [InlineData("desk", "open the snipping tool", "shift+win+s")]
    [InlineData("word", "capture this moment", "-")]
    [InlineData("video", "go to the search box", "box Search")]
    [InlineData("page", "click on the search bar", "box Search BBC")]
    [InlineData("calc", "go to the search box", "-")]
    public void Looking_around(string place, string said, string does) => Assert.Equal(does, Reads(place, said));

    [Theory]
    [InlineData("letter", "check my email", "click Inbox 3 unread")]
    [InlineData("word", "check my email", "open outlook")]
    [InlineData("page", "open my inbox", "open outlook")]
    [InlineData("word", "check my email address", "-")]
    public void The_mail(string place, string said, string does) => Assert.Equal(does, Reads(place, said));

    [Fact]
    public void The_mail_is_in_the_window_that_has_it_or_in_gmail()
    {
        var gmail = Places["word"] with { OpenWindows = [new OpenWindow("Word", "Quarterly report.docx"), new OpenWindow("Google Chrome", "Inbox (3) - Gmail") { Recent = 1 }] };
        Assert.Equal("to Google Chrome", Shown(Words.OnScreen("check my mail", gmail, held: true)));
        var without = new PlainWords(Config.KnownApps, new HashSet<string>(["google chrome", "notepad"]), Config.AppAliases) { Settings = Run.Data.Settings };
        Assert.Equal("open Google Chrome; ctrl+t; type mail.google.com; enter", Shown(without.OnScreen("open my mail", Places["word"], held: true)));
        Assert.Equal("ctrl+t; type mail.google.com; enter", Shown(without.OnScreen("open my mail", Places["page"], held: true)));
    }

    [Theory]
    [InlineData("mail", "send an email to asha", "click Compose; type Asha")]
    [InlineData("word", "write an email to asha rao", "open outlook; click New mail; type Asha Rao")]
    [InlineData("word", "write an email to asha about lunch", "-")] // for the model to write
    [InlineData("word", "write an email to them", "-")]
    public void A_new_email_to_somebody(string place, string said, string does) => Assert.Equal(does, Reads(place, said));

    /// <summary>The model closed the window for the first of these, and scrolled for the last.</summary>
    [Theory]
    [InlineData("word", "close the menu", "escape")]
    [InlineData("page", "close the pop up", "escape")]
    [InlineData("advert", "close the ad", "click Close at 300")] // not the one of the window
    [InlineData("advert", "hide the menu", "escape")]
    [InlineData("word", "close the report", "window close")]
    [InlineData("page", "read this page", "nothing: This app cannot read aloud. Microsoft Edge can, for a page that is open in it")]
    [InlineData("page", "read it out loud to me", "nothing: This app cannot read aloud. Microsoft Edge can, for a page that is open in it")]
    [InlineData("edge", "read this page aloud", "ctrl+shift+u")]
    [InlineData("page", "read", "-")]
    [InlineData("mail", "read the email from asha", "click Asha Rao, Lunch on Friday?, 9:12")]
    public void What_the_model_got_wrong(string place, string said, string does) => Assert.Equal(does, Reads(place, said));

    [Theory]
    [InlineData("page", "create a new word document", "to Word; ctrl+n")]
    [InlineData("word", "start a new word document", "ctrl+n")]
    [InlineData("page", "open a word document", "to Word")] // which one is chosen there
    [InlineData("page", "make a new spreadsheet", "-")] // Excel is not installed
    public void A_new_document_in_an_app(string place, string said, string does) => Assert.Equal(does, Reads(place, said));

    [Theory]
    [InlineData("insert today's date", "type 29 December 2026")]
    [InlineData("write the current time", "type 14:05")]
    [InlineData("add the date and time here", "type 29 December 2026, 14:05")]
    [InlineData("add the date of the meeting", "-")]
    public void The_date_is_written(string said, string does)
    {
        var words = new PlainWords(Config.KnownApps, Installed, Config.AppAliases) { Settings = Run.Data.Settings, Clock = () => new DateTime(2026, 12, 29, 14, 5, 0) };
        Assert.Equal(does, Shown(words.Read(said, Places["note"])));
    }

    [Theory]
    [InlineData("word", "i need the calculator", "open calculator")]
    [InlineData("word", "let me use whatsapp", "open whatsapp")]
    [InlineData("word", "i need a break", "-")]
    [InlineData("chats", "say hello", "type Hello")]
    [InlineData("note", "say hello", "-")]
    [InlineData("thread", "reply to all", "nothing: There is no “Reply all” button here")] // no such button
    [InlineData("calc", "delete the last digit", "backspace")]
    [InlineData("calc", "hundred minus thirty five", "escape; type 100-35=")]
    [InlineData("calc", "two hundred plus thousand", "escape; type 200+1000=")]
    [InlineData("word", "make the heading bigger", "click Increase Font Size")]
    [InlineData("word", "new tab", "-")] // the ribbon's tabs are none of a browser
    [InlineData("desk", "open chrome in incognito mode", "-")] // read by WebWords
    public void Said_in_yet_other_ways(string place, string said, string does) => Assert.Equal(does, Reads(place, said));

    /// <summary>The names of the keys and of the steps are ones the app has: through the whole path, with no model to ask.</summary>
    [Theory]
    [InlineData("Comment this line. | 0.9", "code", "ctrl+slash")]
    [InlineData("Play at double speed. | 0.9", "watch", "shift+period")]
    [InlineData("Play it slower. | 0.9", "watch", "shift+comma")]
    [InlineData("Duplicate this tab. | 0.9", "page", "ctrl+l")]
    [InlineData("Delete the last sentence. | 0.9", "typed", "backspace")]
    [InlineData("Go to line forty. | 0.9", "note", "ctrl+g")]
    [InlineData("Show the details view. | 0.9", "files", "ctrl+shift+6")]
    [InlineData("Could you check the spelling please? | 0.9", "report", "f7")]
    public async Task Its_keys_are_pressed(string line, string place, string keys)
    {
        var (_, intent) = await Say(line, place);
        Assert.Equal((IntentKind.Command, IntentAction.PressKeys), (intent.Kind, intent.Action));
        Assert.Equal(keys, string.Join('+', intent.Args["keys"]!.AsArray().Select(k => k!.GetValue<string>())));
    }

    [Fact]
    public async Task Of_several_reply_buttons_the_last_one_is_pressed()
    {
        var (_, intent) = await Say("Reply to this email. | 0.9", "thread");
        Assert.Equal((IntentKind.Command, IntentAction.Invoke), (intent.Kind, intent.Action));
        Assert.Equal(MorePlaces["thread"].Controls.Last(c => c.Name == "Reply").Id, intent.Target!.ControlId);
    }

    [Theory]
    [InlineData("Go to Word. | 0.9", "page", IntentAction.SwitchApp)]
    [InlineData("Set a timer for five minutes. | 0.9", "word", IntentAction.OpenApp)]
    [InlineData("Change my wallpaper. | 0.9", "word", IntentAction.Open)]
    [InlineData("Add this to the cart. | 0.9", "shop", IntentAction.Invoke)]
    [InlineData("Change the font size to fourteen. | 0.9", "report", IntentAction.Focus)]
    [InlineData("Write hello there. | 0.9", "note", IntentAction.TypeText)]
    [InlineData("Tell Asha I will be late. | 0.9", "chats", IntentAction.Invoke)]
    public async Task These_run_without_the_model_too(string line, string place, IntentAction action)
    {
        var (_, intent) = await Say(line, place);
        Assert.Equal((IntentKind.Command, action), (intent.Kind, intent.Action));
    }
}
