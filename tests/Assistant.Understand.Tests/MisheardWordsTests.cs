using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Commands;
using Assistant.Understand.Tests.Support;
using Assistant.Understand.Text;

namespace Assistant.Understand.Tests;

/// <summary>
/// 29 Dec 2026: commands said with the talk key held of which a word or two was heard as another (<see cref="MisheardWords"/>). The wrong
/// hearings are those of an Indian English test voice.
/// </summary>
public class MisheardWordsTests
{
    private static async Task<Intent> Say(string line, string place, Activation how = Activation.PushToTalk)
    {
        var run = new Run(assist: new PlainWordsTests.Down(), data: Run.OnlyBySound(PlainWordsTests.AsShipped));
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse(line) with { Activation = how }, PlainWordsTests.Places[place]);
        ContractSchema.AssertValid(results[^1].intent!);
        return results[^1].intent!;
    }

    private static string? Meant(Intent intent) => intent.Args[UnderstandPipeline.MeantArg]?.GetValue<string>();

    // ---- what was meant ------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Show all winners.", "code", "show all windows", IntentAction.PressKeys)]
    [InlineData("We start the computer.", "desk", "restart the computer", IntentAction.PressKeys)]
    [InlineData("Goes the dab.", "page", "close the tab", IntentAction.PressKeys)]
    [InlineData("Could you please close the stab?", "page", "close this tab", IntentAction.PressKeys)]
    [InlineData("left a line.", "word", "left align", IntentAction.PressKeys)]
    [InlineData("They leave the last word.", "note", "delete the last word", IntentAction.PressKeys)]
    [InlineData("Turn on blue tools.", "desk", "turn on bluetooth", IntentAction.Open)]
    [InlineData("Turnbu to Than", "desk", "turn bluetooth on", IntentAction.Open)]          // the gaps between the words went elsewhere
    [InlineData("Block the screen.", "desk", "lock the screen", IntentAction.PressKeys)]
    [InlineData("Quote the next tab", "page", "go to the next tab", IntentAction.PressKeys)]
    [InlineData("Willowed", "page", "reload", IntentAction.PressKeys)]
    [InlineData("Skipper had ten seconds.", "watch", "skip ahead ten seconds", IntentAction.PressKeys)]
    [InlineData("Compose a new male", "mail", "compose a new mail", IntentAction.Invoke)]
    [InlineData("Compose he meant.", "mail", "compose email", IntentAction.Invoke)]
    [InlineData("Open the email from Citibank.", "mail", "open the email from city bank", IntentAction.Invoke)]
    [InlineData("opened the email from a share", "mail", "open the email from asha rao", IntentAction.Invoke)]
    [InlineData("Obin Sport", "page", "open sport", IntentAction.Invoke)]
    [InlineData("Open the S code", "desk", "open vs code", IntentAction.OpenApp)]
    [InlineData("Turn a night light.", "desk", "turn on night light", IntentAction.Open)]
    [InlineData("Turn and do not disturb.", "desk", "turn on do not disturb", IntentAction.Open)]
    [InlineData("Turn blue to sun.", "desk", "turn bluetooth on", IntentAction.Open)]       // "turn" was heard right
    // "Go to the first tad" is the first thing of the page on this branch (PageItems), whatever it is called.
    [InlineData("Close without sealing.", "note", "close without saving", IntentAction.CloseWindow)]
    [InlineData("And you.", "note", "undo", IntentAction.Undo)]                             // it is always heard so
    [InlineData("Switch to", "page", "switch tab", IntentAction.PressKeys)]
    [InlineData("Switch to", "note", "switch tab", IntentAction.PressKeys)]
    [InlineData("Underlying this", "word", "underline this", IntentAction.PressKeys)]
    public async Task A_word_heard_as_another_is_asked_about(string heard, string place, string meant, IntentAction action)
    {
        var intent = await Say($"{heard} | 0.8", place);
        Assert.Equal((IntentKind.Command, action, meant), (intent.Kind, intent.Action, Meant(intent)));
        Assert.True(intent.Args[CommandEngine.AskFirstArg]!.GetValue<bool>());
    }

    [Fact]
    public async Task What_does_no_harm_and_sounds_just_so_runs_at_once()
    {
        var intent = await Say("cool down | 0.94", "page");
        Assert.Equal((IntentAction.Scroll, "scroll down"), (intent.Action, Meant(intent)));
        Assert.Null(intent.Args[CommandEngine.AskFirstArg]);
    }

    /// <summary>"Opened" and "pressed" are the words themselves, in another form.</summary>
    [Fact]
    public async Task Another_form_of_the_word_is_the_same_order() => Assert.Equal("press back", Meant(await Say("i would be grateful if you pressed back | 0.92", "page")));

    /// <summary>The recogniser writes "switch to" for "switch tab", and is not sure of it at all.</summary>
    [Fact]
    public async Task What_is_usually_heard_wrong_counts_however_unsure_it_was() => Assert.Equal("switch tab", Meant(await Say("switch to | 0.15", "page")));

    /// <summary>One small word was heard badly ("the" at 0.21); the rest was not.</summary>
    [Fact]
    public async Task One_word_heard_badly_does_not_count_against_the_others()
    {
        var run = new Run(assist: new PlainWordsTests.Down(), data: Run.OnlyBySound(PlainWordsTests.AsShipped));
        var speech = new FakeSpeechSource(new ScriptedClock(10_000)).Parse("said the brightness to sixty | 0.21") with { Activation = Activation.PushToTalk };
        speech = speech with { Words = [.. speech.Words.Select((w, i) => w with { Conf = i == 1 ? 0.21 : 0.9 })] };
        var results = await run.Pipeline.ProcessAllAsync(speech, PlainWordsTests.Places["desk"]);
        Assert.Equal((IntentAction.SystemSet, "set the brightness to sixty"), (results[^1].intent!.Action, Meant(results[^1].intent!)));
    }

    // ---- what was not ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("where are my files", "page")]
    [InlineData("are you listening", "page")]
    [InlineData("is it hot in here", "page")]                   // no search for the weather
    [InlineData("the other one", "page")]
    [InlineData("go to the next step", "page")]                 // not "tab"
    [InlineData("turn a page", "page")]
    [InlineData("switch to", "word")]                           // no tabs here
    [InlineData("click unsubscribe", "watch")]                  // not "subscribe", which is there
    [InlineData("mute my mic", "page")]                         // not "mute my music"
    [InlineData("open the editor", "desk")]                     // not Twitter
    [InlineData("open hindi", "desk")]
    [InlineData("open the game", "desk")]
    [InlineData("nine times", "calc")]                          // not "minimize this"
    [InlineData("sort by date", "files")]                       // said right, and the app cannot
    [InlineData("send it", "mail")]
    [InlineData("shrink this", "note")]                         // not "print this"
    [InlineData("there are too many tabs, this one can go", "page")]
    [InlineData("Turnway fire.", "desk")]                       // wifi on as well as wifi off
    [InlineData("Dop.", "page")]                                // "top" as well as "stop"
    public async Task Words_that_were_heard_right_or_could_be_two_things_stay_as_they_are(string heard, string place)
    {
        var intent = await Say($"{heard} | 0.92", place);
        Assert.Equal((IntentKind.None, (string?)null), (intent.Kind, Meant(intent)));
    }

    [Theory]
    [InlineData("Show all winners. | 0.8", Activation.HandsFree)]   // somebody else's words, maybe
    [InlineData("Show all winners. | 0.2", Activation.PushToTalk)]
    public async Task Hands_free_or_hardly_heard_nothing_is_guessed(string line, Activation how) => Assert.Equal(IntentKind.None, (await Say(line, "code", how)).Kind);

    /// <summary>Whether the words to search for were heard right nobody can tell, so they are no reason to guess.</summary>
    [Fact]
    public async Task Words_to_write_are_never_changed()
    {
        var intent = await Say("goes to github.com and search for lofty music | 0.8", "page");
        Assert.Null(Meant(intent));
    }

    // ---- how things sound -----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("a line", "align", 0)]
    [InlineData("male", "mail", 0)]
    [InlineData("we start", "restart", 0.25)]
    [InlineData("goes", "close", 0.25)]
    [InlineData("opened", "open", 0.5)]
    [InlineData("course", "close", 0.75)]
    public void Sounds_apart(string heard, string meant, double apart) =>
        Assert.Equal(apart, MisheardWords.Distance(MisheardWords.SoundOf(heard.Split(' ')), MisheardWords.SoundOf(meant.Split(' '))), 3);

    // ---- "press centre" --------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("type weather in mumbai in press centre", "type weather in mumbai and press enter")]
    [InlineData("type hello an press enter", "type hello and press enter")]
    [InlineData("search for shoes and hit center.", "search for shoes and hit enter")]
    [InlineData("press centre", "press enter")]
    [InlineData("type hello and press enter", "type hello and press enter")]
    [InlineData("open the press centre page", "open the press centre page")]
    public void Press_centre_at_the_end_is_press_enter(string heard, string right) =>
        Assert.Equal(right, HeardEnter.Right(new FakeSpeechSource(new ScriptedClock(1)).Parse($"{heard} | 0.9"), PlainWordsTests.Places["page"]).Text);

    [Fact]
    public async Task Then_it_is_pressed_and_not_typed()
    {
        var run = new Run(assist: new PlainWordsTests.Down(), data: Run.OnlyBySound(PlainWordsTests.AsShipped));
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse("Type weather in Mumbai in press centre | 0.9"), PlainWordsTests.Places["note"]);
        Assert.Equal([IntentAction.TypeText, IntentAction.PressKeys], results.Select(r => r.intent!.Action));
    }
}
