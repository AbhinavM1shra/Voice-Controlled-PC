using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Commands;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>29 Dec 2026: what is asked most of the window in front and of apps, read from the words without the model.</summary>
public partial class PlainWordsTests
{
    private static readonly UnderstandConfig Config = Run.WithSites.Config;
    private static readonly HashSet<string> Installed = ["google chrome", "microsoft edge", "notepad", "whatsapp", "word", "calculator", "outlook"];
    private static readonly PlainWords Words = new(Config.KnownApps, Installed, Config.AppAliases) { Settings = Run.Data.Settings };

    // ---- the windows it is said in front of ------------------------------------------------------------------

    private static int _id;

    private static ControlInfo C(string name, string type, int y = 100, int x = 100, params ControlPattern[] patterns) =>
        new($"c{Interlocked.Increment(ref _id)}", name, type, "", [x, y, 90, 24], patterns.Length > 0 ? patterns : [ControlPattern.Invoke], true);

    private static ControlInfo Button(string name, int y = 100) => C(name, "Button", y);
    private static ControlInfo Link(string name, int y) => C(name, "Hyperlink", y);
    private static ControlInfo Box(string name, int y = 60) => C(name, "Edit", y, 300, ControlPattern.Value);
    private static ControlInfo Tab(string name) => C(name, "TabItem", 8, 40, ControlPattern.SelectionItem);
    private static ControlInfo File(string name, int y) => C(name, "ListItem", y, 200, ControlPattern.SelectionItem, ControlPattern.Invoke);

    private static ScreenSnapshot In(string process, string app, string title, FocusedField? field, params ControlInfo[] controls) => new()
    {
        TMs = 1, SnapshotId = 1, FocusedApp = new FocusedApp(process, app, title), FocusedField = field, ListState = ListState.None,
        Controls = [C(title, "Window", 0, 0, ControlPattern.Window), .. controls],
        OpenWindows = [new OpenWindow(app, title), .. Others.Where(w => w.App != app)],
    };

    private static readonly OpenWindow[] Others =
    [
        new("Google Chrome", "BBC News") { Recent = 1 }, new("Notepad", "note.txt") { Recent = 2 }, new("Word", "Quarterly report.docx") { Recent = 3 }, new("File Explorer", "Downloads") { Recent = 4 },
    ];

    private static readonly ControlInfo[] Browser =
        [Button("Back", 40), Button("Forward", 40), Button("Reload", 40), Button("New Tab", 8), Box("Address and search bar", 40), Button("Bookmark this tab", 40)];

    internal static readonly Dictionary<string, ScreenSnapshot> Places = new()
    {
        ["page"] = In("chrome.exe", "Google Chrome", "BBC News - Google Chrome", null,
            [.. Browser, Tab("BBC News"), Tab("Inbox (3) - Gmail"), Box("Search BBC", 120), Link("Home", 120), Link("Sport", 140), Link("Weather", 160), Button("Sign in", 120), Link("Storm closes schools in the north", 220), Link("How to sleep better", 260), Link("Contact us", 900)]),
        ["video"] = In("chrome.exe", "Google Chrome", "cat videos - YouTube - Google Chrome", null,
            [.. Browser, Box("Search", 80), Button("Search", 80), Link("Funny cats of the year by Cat Club 10 minutes", 200), Link("Kitten learns to swim by Paws 3 minutes", 300), Link("Cats and boxes by Home Films 7 minutes", 400)]),
        ["watch"] = In("chrome.exe", "Google Chrome", "Funny cats of the year - YouTube - Google Chrome", null,
            [.. Browser, Box("Search", 80), Button("Skip navigation", 10), Button("Pause keyboard shortcut k", 500), Button("Next keyboard shortcut SHIFT+n", 500), Button("Mute keyboard shortcut m", 500), Button("Subtitles/closed captions keyboard shortcut c", 500),
             Button("Full screen keyboard shortcut f", 500), Button("like this video along with 12,000 other people", 560), Button("Dislike this video", 560), Button("Subscribe to Cat Club.", 560), Link("Kitten learns to swim by Paws 3 minutes", 800)]),
        ["mail"] = In("chrome.exe", "Google Chrome", "Inbox (3) - Gmail - Google Chrome", null,
            [.. Browser, Button("Compose", 120), Box("Search mail", 80), Link("Sent", 190), Button("Refresh", 120), C("Asha Rao, Lunch on Friday?, 9:12", "DataItem", 160), C("City Bank, Your statement is ready, 8:40", "DataItem", 190), C("Travel Desk, Ticket to Goa, Yesterday", "DataItem", 220)]),
        ["chat"] = In("WhatsApp.exe", "WhatsApp", "WhatsApp", new FocusedField("Type a message", "Edit", FieldKind.PlainText, false),
            [Box("Search or start a new chat"), C("Asha Rao See you at six 9:12", "ListItem", 120), Box("Type a message", 700), Button("Attach", 700), Button("Send", 700)]),
        ["note"] = In("notepad.exe", "Notepad", "note.txt - Notepad", new FocusedField("Text editor", "Document", FieldKind.PlainText, false),
            [C("Text editor", "Document", 100, 0, ControlPattern.Scroll), C("File", "MenuItem", 30, 10, ControlPattern.ExpandCollapse), C("Edit", "MenuItem", 30, 60, ControlPattern.ExpandCollapse)]),
        ["word"] = In("WINWORD.EXE", "Word", "Quarterly report.docx - Word", new FocusedField("Page 1 content", "Document", FieldKind.RichText, false),
            [Tab("Home"), Tab("Insert"), Button("Increase Font Size", 70), Button("Decrease Font Size", 70), Button("Zoom in", 900), Button("Zoom out", 900), C("Page 1 content", "Document", 200, 100, ControlPattern.Scroll)]),
        ["files"] = In("explorer.exe", "File Explorer", "Downloads - File Explorer", null,
            [Box("Search Downloads", 40), Button("Copy", 70), File("draft.docx", 160), File("holiday photos", 190), File("budget 2026.xlsx", 220), File("budget 2025.xlsx", 250), C("Desktop", "TreeItem", 160, 20, ControlPattern.SelectionItem)]),
        ["calc"] = In("CalculatorApp.exe", "Calculator", "Calculator", null, [Button("Nine", 300), Button("Plus", 300), Button("Equals", 400), Button("Clear", 200)]),
        ["code"] = In("Code.exe", "Visual Studio Code", "VC-PC - Visual Studio Code", new FocusedField("Terminal 1", "Edit", FieldKind.Terminal, false), [Tab("Program.cs")]),
        ["console"] = In("WindowsTerminal.exe", "Windows Terminal", "powershell", new FocusedField("Terminal", "Document", FieldKind.Terminal, false), []),
        ["saving"] = In("notepad.exe", "Notepad", "Save as", new FocusedField("File name:", "Edit", FieldKind.PlainText, false), [Box("File name:", 500), Button("Save", 560), Button("Cancel", 560)]),
        ["desk"] = In("explorer.exe", "File Explorer", "Program Manager", null, []) with { Controls = [], OpenWindows = Others },
        ["unsaved"] = In("WINWORD.EXE", "Word", "Microsoft Word", null, [C("Want to save your changes to Document1?", "Text", 400, 300), Button("Save", 460), Button("Don't Save", 460), Button("Cancel", 460)]),
        ["old"] = In("oldapp.exe", "Old App", "Old App", null, [C("Do you want to save changes to Untitled?", "Text", 400, 300), Button("Yes", 460), Button("No", 460), Button("Cancel", 460)]),
        ["display"] = In("SystemSettings.exe", "Settings", "Settings", null, [C("Scale", "ComboBox", 300, 500, ControlPattern.ExpandCollapse), C("Display orientation", "ComboBox", 360, 500, ControlPattern.ExpandCollapse), C("Night light", "Button", 200, 500, ControlPattern.Toggle)]),
        ["docs"] = In("chrome.exe", "Google Chrome", "Trip plan - Google Docs - Google Chrome", null, Browser),
    };

    // ---- what it reads, in a line -------------------------------------------------------------------------------

    private static WebPlan? Plan(string place, string said, bool held = true) =>
        Words.Read(Text.Polite.Order(said, held), Places[place], held) ?? Words.OnScreen(Text.Polite.Order(said, held), Places[place], held);

    private static string Does(string place, string said, bool held = true) => Shown(Plan(place, said, held));

    private static string Shown(WebPlan? read) => read switch
    {
        null => "-",
        { Nothing: { } why } => $"nothing: {why}",
        { Answer: { } answer } => $"answer: {answer}",
        var plan => string.Join("; ", plan.Steps.Select(Line)) + (plan.Sure ? "" : " ?"),
    };

    private static string Line(PlannedStep step)
    {
        string? A(string name) => step.Args[name]?.ToString();
        return step.Tool switch
        {
            SlmPlanner.PressKeys => A("keys") + (A("times") is { } n ? $" x{n}" : ""),
            SlmPlanner.Click => $"click {(A(SlmPlanner.RowArg) is not null ? "chat with " : "")}{A("name")}{(A(SlmEscalation.IfThereArg) is not null ? " if there" : "")}",
            SlmPlanner.ClickMark => $"click {A("mark_name")} at {step.Args["mark_rect"]![1]}",
            SlmPlanner.FocusField => $"box {A("name")}",
            SlmPlanner.TypeText => $"type {A("text")}",
            SlmPlanner.Scroll => $"scroll {A("direction")}{(A(SlmPlanner.ToEndArg) is not null ? " end" : A("amount") is { } much ? $" {much}" : "")}",
            SlmPlanner.OpenApp => $"open {A("app")}",
            SlmPlanner.SwitchApp => $"to {A("app")}",
            SlmPlanner.Window => $"window {A("action")}",
            SlmPlanner.SystemSet => $"{A("property")} {A("value") ?? A("change")}",
            SlmPlanner.SystemGet => $"read {A("property")}",
            SlmPlanner.Open => $"page {A("target")}",
            SlmPlanner.UiToggle => $"switch {A("target")} {A("state")}",
            SlmPlanner.UiSelect => $"pick {A("target")}{(A(SlmPlanner.SelectOnlyArg) is not null ? "" : " (opens it)")}",
            _ => step.Tool,
        };
    }

    // ---- apps and windows -----------------------------------------------------------------------------------------

    [Theory]
    [InlineData("page", "close chrome", "window close")]
    [InlineData("page", "Close Google Chrome.", "window close")]
    [InlineData("page", "quit the browser", "window close")]
    [InlineData("note", "close chrome", "to Google Chrome; window close")]
    [InlineData("page", "close word", "to Word; window close")]
    [InlineData("page", "minimise notepad", "to Notepad; window minimize")]
    [InlineData("page", "maximize the word window", "to Word; window maximize")]
    [InlineData("page", "close the quarterly report", "to Word; window close")]            // by its title
    [InlineData("page", "close spotify", "nothing: Spotify is not open")]
    [InlineData("page", "close the gmail tab", "click Inbox (3) - Gmail; ctrl+w")]
    [InlineData("page", "close bbc news", "ctrl+w")]
    [InlineData("word", "close the bbc tab", "to Google Chrome; ctrl+w")]
    [InlineData("page", "close the menu", "escape")]
    [InlineData("page", "close the window behind", "-")]
    [InlineData("page", "close all the tabs", "-")]
    [InlineData("word", "switch back", "to Google Chrome")]
    [InlineData("word", "go to the last window", "to Google Chrome")]
    [InlineData("note", "make this window bigger", "window maximize")]
    [InlineData("note", "restore", "window restore")]
    [InlineData("note", "snap this window to the left", "win+left")]
    [InlineData("note", "move this window to the right side", "win+right")]
    [InlineData("note", "move it to the left", "-")]                                        // what is in the window, maybe
    [InlineData("note", "move this window to the other screen", "shift+win+right")]
    [InlineData("note", "show me all open windows", "win+tab")]
    public void Windows(string place, string said, string does) => Assert.Equal(does, Does(place, said));

    // ---- closing without saving, lists that drop down, notes ------------------------------------------------------------

    [Theory]
    [InlineData("note", "close without saving", "window close; click don't save if there")]
    [InlineData("note", "close it and don't save", "window close; click don't save if there")]
    [InlineData("word", "exit without saving the changes", "window close; click don't save if there")]
    [InlineData("page", "close word without saving", "to Word; window close; click don't save if there")]
    [InlineData("page", "close spotify without saving", "nothing: Spotify is not open")]
    [InlineData("unsaved", "close without saving", "click Don't Save")]                        // it is asked already
    [InlineData("unsaved", "don't save", "click Don't Save")]
    [InlineData("unsaved", "discard the changes", "click Don't Save")]
    [InlineData("old", "don't save it", "click No")]
    [InlineData("note", "don't save", "-")]                                                   // nothing asks
    [InlineData("page", "close without saving", "-")]                                         // a page
    [InlineData("desk", "close without saving", "-")]
    [InlineData("chat", "leave without saying goodbye", "-")]
    public void Without_saving(string place, string said, string does) => Assert.Equal(does, Does(place, said));

    [Theory]
    [InlineData("display", "change the scale to 150 percent", "click Scale; click 150%")]
    [InlineData("display", "set the scale to one hundred and fifty percent", "click Scale; click 150%")]
    [InlineData("display", "set scale to 150%", "click Scale; click 150%")]
    [InlineData("display", "change the display orientation to portrait", "click Display orientation; click portrait")]
    [InlineData("display", "change the orientation to portrait", "-")]                       // the model can look
    [InlineData("display", "change the night light to red", "-")]                             // no list
    public void Lists_that_drop_down(string place, string said, string does) => Assert.Equal(does, Does(place, said));

    [Theory]
    [InlineData("desk", "take a note", "open notepad; ctrl+n")]
    [InlineData("desk", "start a new note", "open notepad; ctrl+n")]
    [InlineData("video", "make a note that the rent is due on Friday", "open notepad; ctrl+n; type The rent is due on Friday")]
    [InlineData("desk", "take a note buy milk", "open notepad; ctrl+n; type Buy milk")]
    [InlineData("desk", "note down call the bank", "open notepad; ctrl+n; type Call the bank")]
    [InlineData("desk", "write a note about tomorrow", "-")]                                  // the model's to write
    [InlineData("desk", "make a note of", "-")]
    [InlineData("chat", "make a note that the rent is due", "-")]                             // the cursor is in a box
    [InlineData("docs", "take a note", "-")]                                                  // its text cannot be seen
    public void Notes(string place, string said, string does) => Assert.Equal(does, Does(place, said));

    [Theory]
    [InlineData("desk", "switch to dark mode", "dark_mode on")]
    [InlineData("desk", "change the theme to light", "dark_mode off")]
    [InlineData("desk", "put the computer in dark mode", "dark_mode on")]
    [InlineData("desk", "dark mode", "dark_mode on")]
    [InlineData("desk", "use light theme", "dark_mode off")]
    [InlineData("desk", "turn the lights on", "-")]
    [InlineData("desk", "change the colour to dark blue", "-")]
    [InlineData("desk", "turn the volume way down", "volume -30")]
    [InlineData("desk", "turn the volume a bit up", "volume up")]
    [InlineData("page", "make it fill the screen", "f11")]
    [InlineData("watch", "let the video fill the whole screen", "click Full screen keyboard shortcut f")]
    public void The_look_and_the_sound_in_other_words(string place, string said, string does) => Assert.Equal(does, Does(place, said));

    [Theory]
    [InlineData("it's too loud", "volume down")]
    [InlineData("too loud", "volume down")]
    [InlineData("the music is way too quiet", "volume up")]
    [InlineData("i can't hear anything", "volume up")]
    [InlineData("the screen is too bright", "brightness down")]
    [InlineData("a bit too dark", "brightness up")]
    [InlineData("it's too late", "-")]
    [InlineData("i can't hear you", "-")]
    public void Too_much(string said, string does)
    {
        Assert.Equal(does, Does("watch", said));
        Assert.Equal("-", Does("watch", said, held: false)); // hands-free it may be said of anything
    }

    // ---- typing ------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("video", "type cat videos in the search box", "box Search; ctrl+a; type cat videos")]
    [InlineData("video", "type cat videos in the search bar and press enter", "box Search; ctrl+a; type cat videos; enter")]
    [InlineData("video", "Click the search box and type cat videos.", "box Search; ctrl+a; type cat videos")]
    [InlineData("video", "search for cat videos in the search box", "box Search; ctrl+a; type cat videos; enter")]
    [InlineData("page", "type youtube.com in the address bar and press enter", "ctrl+l; type youtube.com; enter")]
    [InlineData("page", "type cricket in the search bbc box", "box Search BBC; type cricket")]
    [InlineData("chat", "type see you soon in the message box", "box Type a message; type see you soon")]
    [InlineData("desk", "open notepad and type Hello, how are you?", "to Notepad; type Hello, how are you?")]
    [InlineData("note", "type hello in notepad", "type hello")]
    [InlineData("page", "open word and type hello", "to Word; type hello")]                   // it is open already
    [InlineData("page", "open excel and type hello", "-")]                                    // it starts with a page to choose from
    [InlineData("chat", "type i left the keys in the box", "-")]
    [InlineData("chat", "type we can meet in the office", "-")]
    [InlineData("chat", "type the money is in the bank", "-")]
    [InlineData("note", "write a note about tomorrow", "-")]                                  // the model's to write
    [InlineData("video", "click the search box", "box Search")]
    [InlineData("page", "go to the address bar", "ctrl+l")]
    [InlineData("files", "click the type column", "-")]                                       // the head of a list, no box
    public void Typing(string place, string said, string does) => Assert.Equal(does, Does(place, said));

    [Theory]
    [InlineData("video", "type cat videos in the search box", true)]
    [InlineData("chat", "type hello in the box", true)]
    [InlineData("chat", "type i left the keys in the box", false)]
    [InlineData("chat", "type we can meet in the office", false)]
    [InlineData("note", "type hello world", false)]
    public void The_end_says_where_it_is_typed(string place, string said, bool where) => Assert.Equal(where, Words.SaysWhere(said, Places[place]));

    [Theory]
    [InlineData("page", "find elections on this page", "ctrl+f; type elections")]
    [InlineData("note", "find the word budget in this note", "ctrl+f; type budget; enter")]
    [InlineData("page", "find the number two thousand and twenty five on this page", "ctrl+f; type 2025")]
    [InlineData("word", "find budget", "ctrl+f; type budget")]
    [InlineData("chat", "search for the word address in this chat", "box Search or start a new chat; ctrl+a; type address")] // not into "Type a message", where Enter sends it
    [InlineData("chat", "search address in this conversation", "box Search or start a new chat; ctrl+a; type address")]
    [InlineData("chat", "find address in this chat", "-")]
    [InlineData("word", "find a restaurant", "-")]
    [InlineData("word", "find my phone", "-")]
    [InlineData("word", "find chrome", "-")]
    [InlineData("mail", "search my mail for the invoice", "box Search mail; ctrl+a; type the invoice; enter")]
    [InlineData("files", "search for budget", "box Search Downloads; ctrl+a; type budget; enter")]
    [InlineData("page", "search bbc for elections", "box Search BBC; ctrl+a; type elections; enter")]
    public void Searching_here(string place, string said, string does) => Assert.Equal(does, Does(place, said));

    // ---- keys that have a name in every app --------------------------------------------------------------------------

    [Theory]
    [InlineData("page", "zoom in", "ctrl+plus")]
    [InlineData("page", "zoom in three times", "ctrl+plus x3")]
    [InlineData("page", "zoom out a lot", "ctrl+minus x3")]
    [InlineData("word", "zoom in", "click Zoom in")]
    [InlineData("page", "make it bigger", "ctrl+plus")]
    [InlineData("note", "make it bigger", "-")]                                                // the window, or the letters
    [InlineData("page", "make the text bigger", "ctrl+plus")]
    [InlineData("word", "increase the font size", "click Increase Font Size")]
    [InlineData("page", "reset the zoom", "ctrl+0")]
    [InlineData("page", "open my history", "ctrl+h")]
    [InlineData("word", "open the browser history", "open Google Chrome; ctrl+h")]
    [InlineData("page", "open my bookmarks", "ctrl+shift+o")]
    [InlineData("page", "copy the address of this page", "ctrl+l; ctrl+c")]
    [InlineData("page", "copy the link", "ctrl+l; ctrl+c")]
    [InlineData("page", "go to the last tab", "ctrl+9")]
    [InlineData("word", "center this text", "ctrl+e")]
    [InlineData("word", "align it to the right", "ctrl+r")]
    [InlineData("page", "center this text", "-")]
    [InlineData("note", "move the cursor two words back", "ctrl+left x2")]
    [InlineData("note", "go to the end of the line", "end")]
    [InlineData("note", "select this line", "home; shift+end")]
    [InlineData("note", "select the last word", "ctrl+shift+left")]
    [InlineData("note", "select all the text", "ctrl+a")]
    [InlineData("note", "copy everything", "ctrl+a; ctrl+c")]
    [InlineData("note", "save as", "ctrl+shift+s")]
    [InlineData("word", "save this as a new file", "f12")]
    public void Keys(string place, string said, string does) => Assert.Equal(does, Does(place, said));

    // ---- scrolling ------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("scroll", "scroll down")]
    [InlineData("scroll more", "scroll down")]
    [InlineData("scroll down again", "scroll down")]
    [InlineData("keep scrolling", "scroll down")]
    [InlineData("Scroll down the page.", "scroll down")]
    [InlineData("scroll down a little", "scroll down 5")]
    [InlineData("scroll up a bit", "scroll up 5")]
    [InlineData("scroll down a lot", "scroll down 30")]
    [InlineData("scroll down a bunch", "scroll down 30")]
    [InlineData("scroll down one page", "scroll down 18")]
    [InlineData("scroll down two pages", "scroll down 36")]
    [InlineData("scroll down half a page", "scroll down")]
    [InlineData("scroll down three times", "scroll down 30")]
    [InlineData("scroll down ten lines", "scroll down 10")]
    [InlineData("scroll up twice", "scroll up 20")]
    [InlineData("go down", "scroll down")]
    [InlineData("move up a bit", "scroll up 5")]
    [InlineData("down", "scroll down")]
    [InlineData("top", "scroll up end")]
    [InlineData("go to the bottom", "scroll down end")]
    [InlineData("scroll to the top of the page", "scroll up end")]
    [InlineData("scroll all the way down", "scroll down end")]
    [InlineData("go down to the shop", "-")]
    [InlineData("scroll through my photos", "-")]
    public void Scrolling(string said, string does) => Assert.Equal(does, Does("page", said));

    [Fact]
    public void Where_there_is_a_cursor_down_may_be_a_line()
    {
        Assert.Equal("-", Does("note", "go down"));
        Assert.Equal("-", Does("note", "down"));
        Assert.Equal("scroll down", Does("note", "scroll down the page"));
        Assert.Equal("ctrl+end", Does("note", "go to the end of the document"));
        Assert.Equal("scroll down end", Does("note", "scroll to the bottom"));
        Assert.Equal("alt+up", Does("files", "go up"));
        Assert.Equal("alt+up", Does("files", "go up one folder"));
    }

    // ---- keys by their names, undo, save, copy -------------------------------------------------------------------------------

    [Theory]
    [InlineData("note", "backspace", "backspace")]
    [InlineData("note", "press backspace five times", "backspace x5")]
    [InlineData("note", "press enter twice", "enter x2")]
    [InlineData("note", "down arrow three times", "down x3")]
    [InlineData("note", "control c", "ctrl+c")]
    [InlineData("note", "alt tab", "alt+tab")]
    [InlineData("note", "press the button", "-")]
    [InlineData("note", "click enter twice", "-")]
    [InlineData("note", "undo twice", "ctrl+z x2")]
    [InlineData("note", "undo the last change", "ctrl+z")]
    [InlineData("note", "undo what i did", "ctrl+z")]
    [InlineData("note", "redo it", "ctrl+y")]
    [InlineData("note", "save", "ctrl+s")]
    [InlineData("note", "save this file", "ctrl+s")]
    [InlineData("word", "save my work", "ctrl+s")]
    [InlineData("saving", "save", "click Save")]                                       // the window that asks where to
    [InlineData("saving", "save it", "click Save")]
    [InlineData("console", "save this", "-")]                                          // Ctrl+S stops a console
    [InlineData("desk", "save this", "-")]
    [InlineData("note", "save the date", "-")]
    [InlineData("note", "save me a seat", "-")]
    [InlineData("page", "print this page", "ctrl+p")]
    [InlineData("note", "print this", "ctrl+p")]
    [InlineData("note", "copy this", "ctrl+c")]
    [InlineData("note", "copy the selected text", "ctrl+c")]
    [InlineData("note", "cut this line", "home; shift+end; ctrl+x")]
    [InlineData("note", "paste it here", "ctrl+v")]
    [InlineData("note", "delete this line", "home; shift+end; backspace")]
    [InlineData("note", "delete the last word", "ctrl+backspace")]
    [InlineData("note", "delete everything", "ctrl+a; delete")]
    [InlineData("page", "delete everything", "-")]                                     // no text to delete
    [InlineData("note", "start a new line", "enter")]
    [InlineData("note", "open a new file", "ctrl+n")]
    [InlineData("word", "create a new document", "ctrl+n")]
    [InlineData("word", "open a new spreadsheet", "-")]                                // Excel's
    [InlineData("page", "open a new document", "-")]
    public void Editing(string place, string said, string does) => Assert.Equal(does, Does(place, said));

    // ---- back, on, full screen ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("page", "go back one page", "alt+left")]
    [InlineData("page", "take me back", "alt+left")]
    [InlineData("page", "previous page", "alt+left")]
    [InlineData("page", "go back twice", "alt+left x2")]
    [InlineData("page", "go back to the search results", "alt+left")]
    [InlineData("files", "go back to the previous folder", "alt+left")]
    [InlineData("word", "go back to the previous page", "page_up")]
    [InlineData("page", "next page", "page_down")]
    [InlineData("page", "go to the home page of this site", "click Home")]
    [InlineData("page", "refresh this", "f5")]
    [InlineData("page", "reload", "f5")]
    [InlineData("mail", "refresh my inbox", "click Refresh")]
    [InlineData("page", "full screen", "f11")]
    [InlineData("page", "exit full screen", "f11")]
    [InlineData("watch", "make the video full screen", "click Full screen keyboard shortcut f")]
    [InlineData("note", "make this full screen", "window maximize")]
    [InlineData("note", "exit full screen", "-")]
    public void Around(string place, string said, string does) => Assert.Equal(does, Does(place, said));

    // ---- what is playing ---------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("watch", "pause", "click Pause keyboard shortcut k")]
    [InlineData("watch", "pause the video", "click Pause keyboard shortcut k")]
    [InlineData("watch", "stop the video", "click Pause keyboard shortcut k")]
    [InlineData("watch", "play it", "nothing: It is playing already")]
    [InlineData("word", "pause the music", "media play_pause")]
    [InlineData("word", "resume", "media play_pause")]
    [InlineData("word", "start recording", "-")]
    [InlineData("word", "stop recording", "-")]
    [InlineData("watch", "next video", "click Next keyboard shortcut SHIFT+n")]
    [InlineData("word", "next song", "media next")]
    [InlineData("word", "skip this song", "media next")]
    [InlineData("word", "previous song", "media previous")]
    [InlineData("word", "next", "-")]
    [InlineData("watch", "skip the ad", "nothing: There is no Skip button on the screen yet")]      // "Skip navigation" is none
    [InlineData("watch", "mute the video", "click Mute keyboard shortcut m")]
    [InlineData("watch", "turn on subtitles", "click Subtitles/closed captions keyboard shortcut c")]
    [InlineData("watch", "skip ahead thirty seconds", "l x3")]
    [InlineData("watch", "go back ten seconds", "j")]
    [InlineData("watch", "rewind one minute", "j x6")]
    [InlineData("page", "skip ahead thirty seconds", "-")]                                            // l and j are YouTube's
    [InlineData("watch", "subscribe", "click Subscribe to Cat Club.")]
    [InlineData("watch", "like it", "click like this video along with 12,000 other people")]
    [InlineData("watch", "dislike this video", "click Dislike this video")]
    [InlineData("word", "like it", "-")]
    public void Playing(string place, string said, string does) => Assert.Equal(does, Does(place, said));

    [Fact]
    public void The_skip_button_of_an_advertisement()
    {
        var ad = Places["watch"] with { Controls = [.. Places["watch"].Controls, Button("Skip Ads", 480)] };
        foreach (var said in (string[])["skip the ad", "skip ads", "skip", "skip it", "skip this"]) Assert.Equal("click Skip Ads", Line(Words.Read(said, ad)!.Steps[0]));
        Assert.Equal("click Next keyboard shortcut SHIFT+n", Does("watch", "skip"));
    }

    [Fact]
    public void A_paused_player_is_not_started_by_pause()
    {
        var paused = Places["watch"] with { Controls = [.. Places["watch"].Controls.Where(c => !c.Name.StartsWith("Pause", StringComparison.Ordinal)), Button("Play keyboard shortcut k", 500)] };
        Assert.Equal("It is paused already", Words.Read("pause the video", paused)!.Nothing);
        Assert.Equal("click Play keyboard shortcut k", Line(Words.Read("resume", paused)!.Steps[0]));
    }

    // ---- sound, light, switches ------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("volume fifty", "volume 50")]
    [InlineData("volume 50%", "volume 50")]
    [InlineData("set the volume to sixty five percent", "volume 65")]
    [InlineData("turn the volume up to eighty", "volume 80")]
    [InlineData("increase the volume by ten", "volume +10")]
    [InlineData("turn the volume down by twenty", "volume -20")]
    [InlineData("increase the volume to maximum", "volume 100")]
    [InlineData("full brightness", "brightness 100")]
    [InlineData("set brightness to half", "brightness 50")]
    [InlineData("turn the volume up a lot", "volume +30")]
    [InlineData("make it louder", "volume up")]
    [InlineData("a bit quieter", "volume down")]
    [InlineData("make the screen brighter", "brightness up")]
    [InlineData("dim the screen", "brightness down")]
    [InlineData("mute", "mute on")]
    [InlineData("just mute it", "mute on")]
    [InlineData("can you mute the sound", "mute on")]
    [InlineData("turn the sound off", "mute on")]
    [InlineData("unmute the volume", "mute off")]
    [InlineData("turn the sound back on", "mute off")]
    [InlineData("volume control", "-")]
    [InlineData("set the volume to a hundred and fifty", "-")]
    [InlineData("it is too loud in here", "-")]
    [InlineData("turn it off", "-")]
    public void Sound_and_light(string said, string does) => Assert.Equal(does, Does("word", said));

    [Theory]
    [InlineData("turn wifi off", "page wifi settings; switch wifi off")]
    [InlineData("turn on the wi-fi", "page wifi settings; switch wifi on")]
    [InlineData("turn bluetooth on", "page bluetooth settings; switch bluetooth on")]
    [InlineData("enable night light", "page night light settings; switch night light on")]
    [InlineData("turn on dark mode", "dark_mode on")]
    [InlineData("turn off light mode", "dark_mode on")]
    [InlineData("flight mode on", "page airplane mode settings; switch airplane mode on")]
    [InlineData("open the bluetooth settings", "page bluetooth settings")]
    [InlineData("open display settings", "page display settings")]
    [InlineData("open chrome settings", "-")]
    [InlineData("open the oven settings", "-")]
    [InlineData("turn the lights off", "-")]
    public void Switches_and_settings(string said, string does) => Assert.Equal(does, Does("word", said));

    [Fact]
    public void Turning_the_computer_off_is_always_asked_about()
    {
        Assert.Equal("win+x; u; u ?", Does("desk", "shut down the computer"));
        Assert.Equal("win+x; u; r ?", Does("desk", "restart my laptop"));
        Assert.Equal("win+x; u; s ?", Does("desk", "put the laptop to sleep"));
        foreach (var said in (string[])["shut down", "restart", "restart the video", "turn off", "shut the door", "sleep"]) Assert.Equal("-", Does("desk", said));
    }

    // ---- what the PC knows itself ---------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("what time is it", "read time")]
    [InlineData("What's the time?", "read time")]
    [InlineData("tell me the time", "read time")]
    [InlineData("do you know what time it is", "read time")]
    [InlineData("what time is it now", "read time")]
    [InlineData("what time is it in london", "-")]
    [InlineData("what time is the meeting", "-")]
    [InlineData("time", "-")]
    [InlineData("it is time to go", "-")]
    [InlineData("what day is it today", "read date")]
    [InlineData("what's the date", "read date")]
    [InlineData("what is today's date?", "read date")]
    [InlineData("what day is my appointment", "-")]
    [InlineData("how much battery is left", "read battery")]
    [InlineData("how much battery do I have left", "read battery")]
    [InlineData("what's my battery level", "read battery")]
    [InlineData("battery percentage", "read battery")]
    [InlineData("check the battery", "read battery")]
    [InlineData("is my laptop charging", "read battery")]
    [InlineData("is it plugged in", "read battery")]
    [InlineData("the battery is dead", "-")]
    [InlineData("buy a new battery", "-")]
    [InlineData("what's the volume", "read volume")]
    [InlineData("what is the volume at", "read volume")]
    [InlineData("how loud is it", "read volume")]
    [InlineData("volume level", "read volume")]
    [InlineData("what's the brightness", "read brightness")]
    [InlineData("how bright is the screen", "read brightness")]
    [InlineData("is the sound muted", "read mute")]
    [InlineData("how loud is a lion", "-")]
    public void What_the_pc_knows_itself(string said, string does) => Assert.Equal(does, Does("word", said));

    // ---- files, folders, sums -----------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("word", "open my downloads", "open downloads")]
    [InlineData("word", "open the documents folder", "open documents")]
    [InlineData("word", "show me my photos", "open pictures")]
    [InlineData("word", "open the recycle bin", "open recycle bin")]
    [InlineData("word", "open the pictures", "-")]                                              // of this document, maybe
    [InlineData("word", "open my files", "open file explorer")]
    [InlineData("word", "switch to file manager", "to File Explorer")]
    [InlineData("files", "make a new folder called Holiday Plans", "ctrl+shift+n; type Holiday Plans; enter")]
    [InlineData("files", "create folder call test", "ctrl+shift+n; type test; enter")]          // "called", as it is often heard
    [InlineData("files", "rename the draft to final", "pick draft.docx; f2; type final; enter")]
    [InlineData("files", "delete the draft", "pick draft.docx; delete")]
    [InlineData("files", "delete this file", "delete")]
    [InlineData("files", "delete the budget", "-")]                                             // there are two
    [InlineData("files", "copy the draft file", "pick draft.docx; ctrl+c")]
    [InlineData("files", "select the draft", "pick draft.docx")]
    [InlineData("files", "open the holiday photos folder", "click holiday photos")]
    [InlineData("files", "delete all my files", "-")]
    [InlineData("files", "delete everything", "-")]
    [InlineData("word", "delete the draft", "-")]
    [InlineData("calc", "nine plus seven", "escape; type 9+7=")]
    [InlineData("calc", "what is twenty five times four?", "escape; type 25*4=")]
    [InlineData("calc", "100 - 45", "escape; type 100-45=")]
    [InlineData("calc", "add forty two and fifty eight", "escape; type 42+58=")]
    [InlineData("calc", "divide a hundred by four", "escape; type 100/4=")]
    [InlineData("calc", "subtract five from twenty", "escape; type 20-5=")]
    [InlineData("calc", "fifteen percent of eighty", "escape; type 0.15*80=")]
    [InlineData("calc", "plus ten", "type +10=")]
    [InlineData("calc", "switch to scientific mode", "alt+2")]
    [InlineData("calc", "nine times", "-")]
    [InlineData("word", "nine plus seven", "answer: 9 + 7 = 16")]
    public void Files_folders_and_sums(string place, string said, string does) => Assert.Equal(does, Does(place, said));

    // ---- names on the screen ----------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("video", "play the second video", "click Kitten learns to swim by Paws 3 minutes")]
    [InlineData("video", "third video", "click Cats and boxes by Home Films 7 minutes")]
    [InlineData("video", "open the video about boxes", "click Cats and boxes by Home Films 7 minutes")]
    [InlineData("mail", "open the first email", "click Asha Rao, Lunch on Friday?, 9:12")]
    [InlineData("mail", "open the email from the travel desk", "click Travel Desk, Ticket to Goa, Yesterday")]
    [InlineData("page", "read the first story", "click Storm closes schools in the north ?")]           // a guess
    [InlineData("page", "open the sport page in a new tab", "box Sport; ctrl+shift+enter")]
    [InlineData("page", "open the sport page in the new tab", "box Sport; ctrl+shift+enter")]
    [InlineData("page", "open the article and sleep", "click How to sleep better ?")]           // "on sleep", so it asks
    [InlineData("page", "open the article and share", "-")]
    [InlineData("page", "log in", "click Sign in")]
    [InlineData("page", "log out", "-")]
    [InlineData("page", "sign in", "click Sign in")]
    [InlineData("chat", "send it", "click Send")]
    [InlineData("mail", "send it", "nothing: There is no “Send” button here")]
    [InlineData("chat", "attach", "click Attach")]
    [InlineData("page", "weather", "click Weather")]
    [InlineData("page", "show me the weather", "click Weather")]
    [InlineData("page", "what's the weather like in pune", "ctrl+t; type weather in pune; enter")]
    [InlineData("word", "will it rain tomorrow", "open Google Chrome; ctrl+t; type weather tomorrow; enter")]
    [InlineData("word", "is it hot in here", "-")]
    [InlineData("page", "tell me about the storm", "-")]
    [InlineData("page", "okay", "-")]
    public void Names_on_the_screen(string place, string said, string does) => Assert.Equal(does, Does(place, said));

    // ---- hands-free, one word alone is no order ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("save")]
    [InlineData("backspace")]
    [InlineData("down")]
    [InlineData("resume")]
    [InlineData("subscribe")]
    [InlineData("restore")]
    public void One_word_alone_counts_only_with_the_talk_key_held(string said)
    {
        Assert.NotEqual("-", Does("watch", said));
        Assert.Equal("-", Does("watch", said, held: false));
    }

    // ---- through the whole path ---------------------------------------------------------------------------------------------------------------------------

    /// <summary>With the short planner, and in command mode until told otherwise, as the app runs (Run.Data has the older two).</summary>
    internal static readonly UnderstandData AsShipped = Run.WithSites with
    {
        Config = Config with { Slm = Config.Slm with { Planner = PlannerVersion.V2 }, AskPerOrder = true, Routing = Config.Routing with { ModeFollowsFocus = false } },
    };

    internal sealed class Down : ILanguageAssist
    {
        public bool IsAvailable => false;
        public string Model => "";
        public bool SupportsTools => true;
        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => throw new InvalidOperationException("the model was asked");
        public Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct) => throw new InvalidOperationException("the model was asked");
    }

    private static async Task<(Run Run, Intent Intent)> Say(string line, string place, Activation how = Activation.PushToTalk)
    {
        var run = new Run(assist: new Down(), data: AsShipped);
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse(line) with { Activation = how }, MorePlaces.TryGetValue(place, out var other) ? other : Places[place]);
        ContractSchema.AssertValid(results[^1].intent!);
        return (run, results[^1].intent!);
    }

    [Theory]
    [InlineData("Save this. | 0.9", "note", IntentAction.PressKeys)]
    [InlineData("would you mind closing this tab | 0.9", "page", IntentAction.PressKeys)]
    [InlineData("can you close this window please | 0.9", "note", IntentAction.CloseWindow)]
    [InlineData("could you scroll down a bit | 0.9", "page", IntentAction.Scroll)]
    [InlineData("i want you to open my downloads | 0.9", "word", IntentAction.OpenApp)]
    [InlineData("set the volume to forty | 0.9", "word", IntentAction.SystemSet)]
    [InlineData("type cat videos in the search box | 0.9", "video", IntentAction.Focus)]
    [InlineData("like it | 0.9", "watch", IntentAction.Invoke)]
    public async Task It_runs_without_the_model(string line, string place, IntentAction action)
    {
        var (_, intent) = await Say(line, place);
        Assert.Equal((IntentKind.Command, action), (intent.Kind, intent.Action));
    }

    /// <summary>"Home" was heard right at 0.26, and dropped. Hands-free it may be anybody's word.</summary>
    [Theory]
    [InlineData("Home | 0.26", Activation.PushToTalk, true)]
    [InlineData("Home | 0.05", Activation.PushToTalk, false)]
    [InlineData("Go home | 0.06", Activation.HandsFree, false)]
    public async Task A_whole_command_heard_unsurely_is_asked_about_while_the_key_is_held(string line, Activation how, bool asks)
    {
        var (_, intent) = await Say(line, "page", how);
        Assert.Equal(asks, intent.Kind == IntentKind.Command && intent.Args[CommandEngine.AskFirstArg]?.GetValue<bool>() == true);
        if (!asks) Assert.True(intent.Kind == IntentKind.None || intent.Confidence < 0.10); // Block 9 drops that
    }

    /// <summary>The grammar knows "point five", for a list, and "twelve" as a number on the screen.</summary>
    [Theory]
    [InlineData("Twelve point five divided by five equals | 0.9")]
    [InlineData("Subtract Five from twenty, | 0.9")]
    [InlineData("Divide a hundred by four, | 0.9")]
    public async Task A_sum_is_read_as_it_is_heard(string line)
    {
        var (_, intent) = await Say(line, "calc");
        Assert.Equal((IntentKind.Command, IntentAction.PressKeys), (intent.Kind, intent.Action));
    }

    [Fact]
    public async Task What_is_not_there_is_said_so()
    {
        var (_, intent) = await Say("close spotify | 0.9", "page");
        Assert.Equal((IntentKind.None, SlmEscalation.ReasonNothingToDo), (intent.Kind, intent.Args["reason"]!.GetValue<string>()));
        Assert.Equal("Spotify is not open", intent.Args[SlmEscalation.WhyArg]!.GetValue<string>());
    }

    [Theory]
    [InlineData("restart the computer | 0.95", "desk")]
    // "Read the first story" is the first thing of the page on this branch (PageItems), and is opened.
    public async Task A_guess_and_a_switch_off_ask_first(string line, string place)
    {
        var (_, intent) = await Say(line, place);
        Assert.True(intent.Args[CommandEngine.AskFirstArg]!.GetValue<bool>());
    }

    [Fact]
    public async Task While_dictating_the_same_words_are_typed()
    {
        var run = new Run(assist: new Down(), data: AsShipped);
        await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse("dictation mode | 0.95"), Places["note"]);
        foreach (var said in (string[])["save the file", "scroll more", "the volume is fifty", "go back to the previous page"])
        {
            var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse($"{said} | 0.9"), Places["note"]);
            Assert.Equal((said, IntentKind.Dictation, ""), (said, results[^1].intent!.Kind, results[^1].intent!.Args["reason"]?.GetValue<string>() ?? ""));
        }
    }

    /// <summary>"Close the door to the garden" is no command either, so nothing is left out of what was dictated.</summary>
    [Theory]
    [InlineData("could you close the door to the garden for me", null)] // asked: type it, or do it?
    [InlineData("can you please send me the file", "Can you please send me the file")]
    [InlineData("i want you to call me back", "I want you to call me back")]
    public async Task Polite_words_that_are_dictated_are_typed(string said, string? typed)
    {
        var run = new Run(assist: new Down(), data: AsShipped);
        await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse("dictation mode | 0.95"), Places["note"]);
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse($"{said} | 0.9"), Places["note"]);
        var intent = Assert.Single(results).intent!;
        if (typed is null) Assert.True(intent.Kind == IntentKind.None && intent.Args[UnderstandPipeline.TypeOrDoArg]!.GetValue<bool>());
        else Assert.StartsWith(typed, intent.Args["text"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Further_steps_follow_without_the_model()
    {
        var (run, first) = await Say("type cat videos in the search box and press enter | 0.9", "video");
        Assert.Equal((IntentAction.Focus, "Search", "Edit"), (first.Action, first.Target!.Name, first.Target.ControlType)); // the button beside it is called so too
        var typed = Places["video"] with { FocusedField = new FocusedField("Search", "Edit", FieldKind.PlainText, false) };
        var actions = new List<IntentAction>();
        for (var intent = first; intent is not null && actions.Count < 6;)
        {
            var next = await run.Pipeline.NextStepAsync(Result(intent), typed);
            intent = next.Intents.Count > 0 ? next.Intents[0] : null;
            if (intent is not null) actions.Add(intent.Action);
        }
        Assert.Equal([IntentAction.PressKeys, IntentAction.TypeText, IntentAction.PressKeys], actions);
    }

    /// <summary>Notepad may ask about the changes when it is closed, or keep them and close.</summary>
    [Theory]
    [InlineData("unsaved", true)]
    [InlineData("desk", false)]
    public async Task What_is_only_there_at_times_is_pressed_when_it_is(string after, bool asked)
    {
        var (run, first) = await Say("close without saving | 0.95", "word");
        Assert.Equal((IntentAction.CloseWindow, 2), (first.Action, first.Args[SlmEscalation.PlanStepsArg]!.GetValue<int>()));
        var next = await run.Pipeline.NextStepAsync(Result(first), Places[after]);
        if (asked) Assert.Equal((IntentAction.Invoke, "Don't Save"), (Assert.Single(next.Intents).Action, next.Intents[0].Target!.Name));
        else Assert.Equal(("", SayKeys.PlanDone), (next.Notice ?? "", next.Say?.Key));
        Assert.Equal(asked ? 1 : 0, next.Intents.Count);
    }

    [Theory]
    [InlineData("150%")]
    [InlineData("150% (Recommended)")]
    public async Task What_is_chosen_from_a_list_is_found_when_it_is_open(string line)
    {
        var (run, first) = await Say("change the scale to one hundred fifty percent | 0.95", "display");
        Assert.Equal((IntentAction.Invoke, "Scale"), (first.Action, first.Target!.Name));
        var open = Places["display"] with { Controls = [.. Places["display"].Controls, C("125%", "ListItem", 320, 500, ControlPattern.SelectionItem), C(line, "ListItem", 340, 500, ControlPattern.SelectionItem), C("175%", "ListItem", 360, 500, ControlPattern.SelectionItem)] };
        var next = await run.Pipeline.NextStepAsync(Result(first), open);
        Assert.Equal((IntentAction.Invoke, line), (Assert.Single(next.Intents).Action, next.Intents[0].Target!.Name));
    }

    private static ActionResult Result(Intent intent) => new()
    {
        TMs = 20_000, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = intent.SnapshotId,
        Action = intent.Action, Target = intent.Target, Status = ActionStatus.Done, Verified = true, Method = ExecMethod.Keyboard,
        StateBefore = null, StateAfter = null, Error = null, Sensitive = false, Say = null, Undo = null, ExecMs = 1, VerifyMs = 0,
    };
}
