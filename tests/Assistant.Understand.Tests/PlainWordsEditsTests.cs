using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>29 Dec 2026: lines and paragraphs, find and replace, VS Code's own commands, answering emails, and several orders in one sentence.</summary>
public partial class PlainWordsTests
{
    [Theory]
    [InlineData("note", "copy this line", "home; shift+end; ctrl+c")]
    [InlineData("note", "copy the first line", "ctrl+home; shift+end; ctrl+c")]
    [InlineData("note", "cut this paragraph", "ctrl+down; ctrl+shift+up; ctrl+x")]
    [InlineData("note", "delete this paragraph", "ctrl+down; ctrl+shift+up; backspace")]
    [InlineData("note", "delete this word", "ctrl+right; ctrl+shift+left; backspace")]
    [InlineData("note", "delete the first line", "ctrl+home; shift+down; backspace")]
    [InlineData("note", "duplicate this line", "home; shift+end; ctrl+c; end; enter; ctrl+v")]
    [InlineData("note", "select the first word", "ctrl+home; ctrl+shift+right")]
    [InlineData("note", "cut everything", "ctrl+a; ctrl+x")]
    [InlineData("note", "paste it at the end", "ctrl+end; ctrl+v")]
    [InlineData("note", "put the cursor at the end", "ctrl+end")]
    [InlineData("note", "move the cursor to the start of the line", "home")]
    [InlineData("note", "undo the last three changes", "ctrl+z x3")]
    [InlineData("note", "leave a blank line", "enter x2")]
    [InlineData("note", "delete everything after this", "ctrl+shift+end; backspace")]
    [InlineData("note", "delete everything above the cursor", "ctrl+shift+home; backspace")]
    [InlineData("code", "delete this line", "ctrl+shift+k")]
    [InlineData("code", "move this line down", "alt+down")]
    [InlineData("word", "move this paragraph up", "alt+shift+up")]
    [InlineData("files", "delete this paragraph", "-")]
    public void Lines_words_and_paragraphs(string place, string said, string does) => Assert.Equal(does, Reads(place, said));

    [Theory]
    [InlineData("note", "find and replace", "ctrl+h")]
    [InlineData("docs", "find and replace", "ctrl+h")]
    [InlineData("note", "replace cat with dog", "ctrl+h; type cat; tab; ctrl+a; type dog; click Replace all")]
    [InlineData("note", "replace all cats with dogs", "ctrl+h; type cats; tab; ctrl+a; type dogs; click Replace all")]
    [InlineData("note", "replace it with something else", "-")]
    [InlineData("note", "change the font to arial", "-")]
    [InlineData("page", "find and replace", "-")] // Ctrl+H opens the history there, and "and replace" is nothing to look for
    [InlineData("page", "replace cat with dog", "-")]
    [InlineData("files", "find and replace", "-")]
    public void Find_and_replace(string place, string said, string does) => Assert.Equal(does, Reads(place, said));

    [Theory]
    [InlineData("word", "add a comment", "ctrl+alt+m")]
    [InlineData("word", "add a link", "ctrl+k")]
    [InlineData("word", "how many words are there", "ctrl+shift+g")]
    [InlineData("docs", "word count", "ctrl+shift+c")]
    [InlineData("word", "double spacing", "ctrl+2")]
    [InlineData("word", "set the line spacing to one and a half", "ctrl+5")]
    [InlineData("word", "make this all caps", "ctrl+shift+a")]
    [InlineData("code", "make this upper case", "ctrl+shift+p; type Transform to Uppercase; enter")]
    [InlineData("page", "add a comment", "-")]
    public void What_word_has_a_key_for(string place, string said, string does) => Assert.Equal(does, Reads(place, said));

    [Theory]
    [InlineData("code", "go to the terminal", "ctrl+shift+p; type Terminal: Focus Terminal; enter")]
    [InlineData("code", "clear the terminal", "ctrl+shift+p; type Terminal: Clear; enter")]
    [InlineData("code", "hide the sidebar", "ctrl+b")]
    [InlineData("code", "show the explorer", "ctrl+shift+e")]
    [InlineData("code", "show the problems", "ctrl+shift+m")]
    [InlineData("code", "go to definition", "f12")]
    [InlineData("code", "find all references", "shift+f12")]
    [InlineData("code", "rename this variable", "f2")]
    [InlineData("code", "next error", "f8")]
    [InlineData("code", "start debugging", "f5")]
    [InlineData("code", "split the editor", "ctrl+shift+p; type View: Split Editor Right; enter")]
    [InlineData("code", "save all", "ctrl+k; s")]
    [InlineData("code", "reopen the closed file", "ctrl+shift+t")]
    [InlineData("code", "build the project", "ctrl+shift+b")]
    [InlineData("page", "go to definition", "-")]
    [InlineData("page", "next error", "-")]
    [InlineData("files", "hide the preview pane", "alt+p")]
    [InlineData("files", "show the details pane", "alt+shift+p")]
    [InlineData("page", "hide the sidebar", "-")] // Escape does nothing to it
    public void Vs_code_and_side_panes(string place, string said, string does) => Assert.Equal(does, Reads(place, said));

    /// <summary>Ctrl+C in a console, with nothing selected, ends the program that runs there.</summary>
    [Theory]
    [InlineData("console", "copy this", "ctrl+shift+c")]
    [InlineData("console", "copy everything", "ctrl+shift+a; ctrl+shift+c")]
    [InlineData("code", "copy this", "ctrl+shift+c")] // the cursor is in its terminal
    [InlineData("note", "copy this", "ctrl+c")]
    [InlineData("page", "paste it in notepad", "to Notepad; ctrl+v")]
    [InlineData("page", "paste this into word", "to Word; ctrl+v")]
    public void Copying_and_pasting(string place, string said, string does) => Assert.Equal(does, Reads(place, said));

    [Theory]
    [InlineData("copy the output", "ctrl+c", "ctrl+shift+c")]
    [InlineData("stop the program", "ctrl+c", "ctrl+c")]
    [InlineData("press control c", "ctrl+c", "ctrl+c")]
    public void The_models_copying_ends_no_program_either(string said, string planned, string keys)
    {
        var steps = NewTab.Fix([new PlannedStep(SlmPlanner.PressKeys, new System.Text.Json.Nodes.JsonObject { ["keys"] = planned })], said, Places["console"], new HashSet<string>());
        Assert.Equal(keys, Assert.Single(steps).Text("keys"));
    }

    [Theory]
    [InlineData("letter", "reply", "click Reply")]
    [InlineData("letter", "reply saying i will be late", "click Reply; type I will be late")]
    [InlineData("letter", "reply saying thank you", "click Reply; type Thank you")] // "thank you" is not said to the app
    [InlineData("letter", "reply with thank you", "click Reply; type Thank you")]
    [InlineData("letter", "reply that i am coming", "click Reply; type I am coming")]
    [InlineData("letter", "write a reply saying i am busy", "click Reply; type I am busy")]
    [InlineData("letter", "reply with a summary of the report", "-")] // the model's to write
    [InlineData("letter", "reply to asha", "click Reply ?")] // whose email is open is not among the controls: asked
    [InlineData("letter", "reply to all", "nothing: There is no “Reply all” button here")]
    [InlineData("letter", "forward this to ravi", "click Forward at 600; type Ravi")] // the browser has a "Forward" of its own
    [InlineData("letter", "go back to the inbox", "click Inbox 3 unread")]
    [InlineData("mail", "reply to asha", "click Asha Rao, Lunch on Friday?, 9:12; as_said")]
    [InlineData("mail", "reply to asha saying i will be there", "click Asha Rao, Lunch on Friday?, 9:12; as_said; type I will be there")]
    [InlineData("mail", "answer the email from the bank", "click City Bank, Your statement is ready, 8:40; as_said")]
    [InlineData("mail", "open asha's email", "click Asha Rao, Lunch on Friday?, 9:12")]
    [InlineData("mail", "reply to priya", "nothing: I see no email from Priya here")]
    [InlineData("mail", "reply to this", "nothing: There is no “Reply” button here. Open the email first")]
    [InlineData("mail", "show my sent mail", "click Sent")]
    [InlineData("chats", "reply to asha", "click Asha Rao See you at six 9:12")]
    [InlineData("chats", "reply to asha saying ok", "click Asha Rao See you at six 9:12; type Ok; click Send")]
    [InlineData("chats", "reply saying i will call you", "type I will call you; click Send")]
    [InlineData("chats", "tell asha to call me please", "click Asha Rao See you at six 9:12; type Call me please; click Send")]
    [InlineData("page", "reply to asha", "-")]
    [InlineData("note", "reply saying hello", "-")]
    public void Answering(string place, string said, string does) => Assert.Equal(does, Reads(place, said));

    // ---- several orders in one sentence ------------------------------------------------------------------------------------

    private static string Told(Intent intent) => intent.Kind == IntentKind.Command ? (intent.Args["plan_readback"] ?? intent.Args["says"])?.ToString() ?? "" : "-";

    [Theory]
    [InlineData("page", "select everything and copy it", "select everything, then copy it")]
    [InlineData("page", "go to the next tab and close it", "go to the next tab, then close this tab")]
    [InlineData("page", "close this tab and open a new one", "close this tab, then open a new tab")]
    [InlineData("page", "copy the address and paste it in notepad", "copy the address of this page, then paste it in Notepad")]
    [InlineData("page", "click home and then go back", "open “Home”, then go back")]
    [InlineData("page", "click home then sport", "open “Home”, then click sport")]
    [InlineData("note", "save this and close it", "save this, then close it")]
    // "Select all, copy it and open a new tab" is three commands of the grammar here, one after the other (UnderstandPipeline.Chain).
    [InlineData("note", "open notepad, word and excel", "open notepad, then open word, then open excel")]
    [InlineData("word", "make this bold and italic", "make this bold, then make this italic")]
    [InlineData("word", "turn off wifi and bluetooth", "turn Wi-Fi off, then turn Bluetooth off")]
    [InlineData("word", "open the calculator and work out twelve times nine", "open Calculator, then work out twelve times nine")]
    [InlineData("word", "open downloads and sort by date", "open your Downloads folder, then sort by date")]
    [InlineData("word", "find budget and go to the next one", "find “budget” here, then go to the next one")]
    [InlineData("mail", "open the first email and archive it", "open “Asha Rao, Lunch on Friday?, 9:12”, then archive it")]
    [InlineData("mail", "open the email from asha and reply", "open “Asha Rao, Lunch on Friday?, 9:12”, then reply to it")]
    [InlineData("mail", "open the email from asha and reply saying thank you", "open “Asha Rao, Lunch on Friday?, 9:12”, then reply saying thank you")]
    [InlineData("mail", "reply to asha and say i will be late", "reply to Asha: “I will be late”")]
    [InlineData("letter", "archive this and go back to the inbox", "open “Archive”, then open “Inbox 3 unread”")]
    public async Task Several_orders_in_one_sentence(string place, string said, string told) => Assert.Equal(told, Told((await Say($"{said} | 0.95", place)).Intent));

    /// <summary>What only sounds like it, what waits for the user in between, and what is one thing with an "and" in it.</summary>
    [Theory]
    [InlineData("page", "i went to the shop and bought milk")]
    [InlineData("page", "save the whales and stop the war")]
    [InlineData("page", "copy this and tell me what it means")]
    [InlineData("page", "scroll down and be quiet")]
    [InlineData("page", "click salt and pepper")]
    [InlineData("page", "go back and forth")]
    public async Task These_are_not_read_as_several(string place, string said) => Assert.Equal("-", Told((await Say($"{said} | 0.95", place)).Intent));

    [Fact]
    public async Task One_search_with_an_and_in_it_stays_one()
    {
        var (_, intent) = await Say("search for how to boil and peel an egg | 0.95", "page");
        Assert.Equal("search the web for “how to boil and peel an egg”", Told(intent));
    }

    /// <summary>The second order is read on the screen as it is when its turn comes: "Archive" is on the page that was opened.</summary>
    [Fact]
    public async Task A_later_order_is_read_when_its_turn_comes()
    {
        var (run, open) = await Say("open the first email and archive it | 0.95", "mail");
        Assert.Equal((IntentAction.Invoke, "Asha Rao, Lunch on Friday?, 9:12"), (open.Action, open.Target!.Name));
        Assert.True(run.Pipeline.Escalation.StillToCome(Result(open), Places["mail"]) > TimeSpan.Zero); // the page is not there yet
        var archive = Assert.Single((await run.Pipeline.NextStepAsync(Result(open), MorePlaces["letter"])).Intents);
        Assert.Equal((IntentAction.Invoke, "Archive"), (archive.Action, archive.Target!.Name));
    }

    [Fact]
    public async Task The_text_goes_into_the_field_that_the_reply_opens()
    {
        var (run, open) = await Say("reply to asha saying i will be there | 0.95", "mail");
        var reply = Assert.Single((await run.Pipeline.NextStepAsync(Result(open), MorePlaces["letter"])).Intents);
        Assert.Equal((IntentAction.Invoke, "Reply"), (reply.Action, reply.Target!.Name));
        var writing = MorePlaces["letter"] with { FocusedField = new FocusedField("Message Body", "Edit", FieldKind.RichText, false) };
        var text = Assert.Single((await run.Pipeline.NextStepAsync(Result(reply), writing)).Intents);
        Assert.Equal((IntentAction.TypeText, "I will be there"), (text.Action, text.Args["text"]!.GetValue<string>().Trim()));
    }

    /// <summary>"Type youtube" was "Youtube." in the address bar, and "type my report" the file "My report.".</summary>
    [Theory]
    [InlineData("type youtube", "Address and search bar", "youtube")]
    [InlineData("type how old is the eiffel tower", "Search", "how old is the eiffel tower")]
    [InlineData("type bbc dot com", "Address and search bar", "bbc.com")]
    [InlineData("type github dot com slash docs", "Address and search bar", "github.com/docs")]
    [InlineData("type asha rao at example dot com", "Email address", "asharao@example.com")]
    [InlineData("type my report", "File name:", "My report")]
    [InlineData("type lunch on friday", "Subject", "Lunch on Friday")]
    [InlineData("type i will be late", "Type a message", "I will be late.")]
    [InlineData("type it rains", "Search the notes and write a comment", "It rains.")] // it takes sentences
    public async Task An_address_a_search_and_a_name_are_no_sentences(string said, string field, string typed)
    {
        var run = new Run(assist: new Down(), data: AsShipped);
        var screen = Places["page"] with { FocusedField = new FocusedField(field, "Edit", FieldKind.PlainText, false) };
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse($"{said} | 0.95") with { Activation = Activation.PushToTalk }, screen);
        Assert.Equal((IntentAction.TypeText, typed), (results[^1].intent!.Action, results[^1].intent!.Args["text"]!.GetValue<string>()));
    }

    /// <summary>Words into a new tab and Enter are one step, as in the model's plans.</summary>
    [Fact]
    public async Task A_search_in_a_new_tab_is_one_step_here_too()
    {
        var (_, intent) = await Say("open a new tab and type cheap flights to delhi and press enter | 0.95", "page");
        Assert.Equal((IntentAction.Open, "cheap flights to delhi"), (intent.Action, intent.Args["web"]!.GetValue<string>()));
    }

    [Theory]
    [InlineData("could you close this tab please", false)]
    [InlineData("reply saying thank you", true)]
    [InlineData("tell asha to call me please", true)]
    [InlineData("message asha please", false)]
    [InlineData("text size bigger for me please", false)]
    [InlineData("what does it say please", false)]
    public void Polite_words_of_a_message_are_the_messages(string said, bool message) => Assert.Equal(message, Text.Polite.HasMessage(said));
}
