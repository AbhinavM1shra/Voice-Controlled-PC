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
/// 28 Dec 2026: words that are no command but sound like one (<see cref="MisheardCommand"/>), said with the talk key held. The
/// wrong hearings here are of the kinds seen: another first sound, a word cut elsewhere, a lost ending.
/// </summary>
public class MisheardTests
{
    /// <summary>A model that says nothing, or is not there.</summary>
    private sealed class Silent(bool there = true, params SlmToolCall[] calls) : ILanguageAssist
    {
        public int Asked { get; private set; }
        public bool IsAvailable => there;
        public string Model => "fake-qwen3.5";
        public bool SupportsTools => true;

        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => Task.FromResult<SlmReply?>(new SlmReply("0", 0.9));

        public Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            if (request.Prewarm) return Task.FromResult<SlmToolReply?>(new SlmToolReply([], ""));
            Asked++;
            return Task.FromResult<SlmToolReply?>(new SlmToolReply(calls, calls.Length == 0 ? "none" : ""));
        }
    }

    private static readonly MisheardCommand Commands = new(Run.Data.Commands, Run.Data.Config);

    private static ScreenSnapshot Browser(params string[] controls) => new()
    {
        TMs = 1, SnapshotId = 1, FocusedApp = new FocusedApp("chrome.exe", "Google Chrome", "News - Google Chrome"), FocusedField = null, ListState = ListState.None,
        Controls =
        [
            new ControlInfo("c1", "News - Google Chrome", "Window", "", [0, 0, 1000, 800], [ControlPattern.Window], true),
            .. controls.Select((n, i) => new ControlInfo($"c{i + 2}", n, "Hyperlink", "", [0, 40 * i, 100, 40 * i + 30], [ControlPattern.Invoke], true)),
        ],
        OpenWindows = [new OpenWindow("Google Chrome", "News")],
    };

    private static async Task<(Intent Intent, Silent Model)> Say(string line, Silent? model = null, ScreenSnapshot? screen = null)
    {
        model ??= new Silent();
        var run = new Run(assist: model, data: Run.OnlyBySound(Run.PlannerOnly));
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse(line), screen ?? Browser("Downloads", "Settings"));
        var intent = results[^1].intent!;
        ContractSchema.AssertValid(intent);
        return (intent, model);
    }

    private static bool AsksFirst(Intent intent) => intent.Args[CommandEngine.AskFirstArg]?.GetValue<bool>() == true;

    // ---- the comparison ----------------------------------------------------------------------------

    [Theory]
    [InlineData("goes this stab", "close this tab")]
    [InlineData("loss everything", "close everything")]
    [InlineData("lows everything", "close everything")]
    [InlineData("close this winder", "close this window")]
    [InlineData("minimize this wind up", "minimize this window")]
    [InlineData("presenter", "press enter")]
    [InlineData("press and dot", "press enter")]
    [InlineData("page town", "page down")]
    [InlineData("link downloads", "click downloads")]
    [InlineData("quick settings please", "click settings")]
    [InlineData("stroll down", "scroll down")]
    [InlineData("oh pen calculator", "open calculator")]
    [InlineData("which to chrome", "switch to chrome")]
    [InlineData("post everything", "close everything")]
    [InlineData("who's this window", "close this window")]
    [InlineData("assenter", "press enter")]
    [InlineData("cool down", "scroll down")] // "bold on" is as near, and too short to tell
    [InlineData("claude down", "scroll down")]
    [InlineData("elect all", "select all")]
    [InlineData("your numbers", "show numbers")] // "clear numbers" is as near, and none are shown
    [InlineData("lows google chrome", "close google chrome")] // it is open
    [InlineData("loss chrome", "close chrome")]
    [InlineData("post this tab", "close this tab")] // people post things too, but no tabs
    [InlineData("like downloads", "click downloads")]
    public void A_command_heard_wrongly_is_found_by_its_sound(string heard, string meant) =>
        Assert.Equal(meant, Commands.Of(heard, Browser("Downloads", "Settings"), Run.Data.Config.Thresholds.MisheardAskFrom)?.Phrase);

    [Theory]
    [InlineData("make it brighter")]
    [InlineData("thanks for the update")]
    [InlineData("i will call you later")]
    [InlineData("what time is it")]
    [InlineData("find the invoice")]
    [InlineData("send it to priya")]
    [InlineData("this is not working")]
    [InlineData("share this window")]
    [InlineData("rename this folder")]
    [InlineData("copy everything")] // it starts with an order: these are the words
    [InlineData("delete everything")]
    [InlineData("quit chrome")]
    [InlineData("start a timer")]
    [InlineData("that is great")]
    [InlineData("keep it")] // "copy it" has other vowels
    [InlineData("cat")] // too short to say
    [InlineData("yes")]
    [InlineData("sixty five")]
    [InlineData("so i told them that we would close this window of opportunity soon")]
    [InlineData("you go to labs")] // "italics off" is nearest
    [InlineData("jordan")] // "scroll down"
    [InlineData("switch to note add")] // OneNote ends like it, but does not begin like it; the model finds Notepad
    [InlineData("lows downloads")] // "close downloads", which is not "click downloads"
    [InlineData("lows notepad")] // it has no window
    [InlineData("sort everything")] // what people also tell a computer to do
    [InlineData("duplicate this window")]
    [InlineData("subscribe")]
    [InlineData("switch to the files")] // "switch to photos", but for the name
    [InlineData("open the notes")] // the "the" is no part of a name
    [InlineData("open the code")]
    [InlineData("open steak")] // "chrome" begins like "crow"
    [InlineData("open a new page")] // "open a new tab"
    public void Other_words_sound_like_none(string heard) =>
        Assert.Null(Commands.Of(heard, Browser("Downloads", "Settings"), Run.Data.Config.Thresholds.MisheardAskFrom));

    [Fact]
    public void A_name_is_compared_by_itself_too() =>
        Assert.Null(Commands.Of("click download", Browser("Reload"), Run.Data.Config.Thresholds.MisheardAskFrom));

    [Fact]
    public void Post_it_is_never_paste_it_before_the_model_was_asked() =>
        Assert.Null(Commands.Of("post it", Browser(), Run.Data.Config.Thresholds.MisheardSureFrom));

    [Fact]
    public void Tabs_are_only_there_in_a_browser() =>
        Assert.Null(Commands.Of("goes this stab", Browser() with { FocusedApp = new FocusedApp("notepad.exe", "Notepad", "note.txt") }, Run.Data.Config.Thresholds.MisheardAskFrom));

    [Theory]
    [InlineData("close", "KLaS")]
    [InlineData("every", "aFaRa")]
    [InlineData("window", "WaNTa")]
    [InlineData("chrome", "KRaM")]
    [InlineData("switch", "SWaX")]
    [InlineData("which", "WaX")]
    [InlineData("chat", "XaT")]
    public void The_sound_of_a_word_marks_its_vowels(string word, string sound) => Assert.Equal(sound, PhoneticKey.Phrase([word]));

    // ---- what comes of it -----------------------------------------------------------------------------

    [Fact]
    public async Task It_is_asked_about_at_once_when_it_sounds_nearly_the_same()
    {
        var (intent, model) = await Say("loss everything | 0.7");

        Assert.Equal(IntentAction.CloseWindow, intent.Action);
        Assert.True(AsksFirst(intent));
        Assert.True(intent.Args[UnderstandPipeline.SoundsLikeArg]!.GetValue<double>() >= 0.9);
        Assert.Equal(0, model.Asked);
    }

    /// <summary>"Low's visual studio code" on 28 Dec 2026: the model minimised it.</summary>
    [Fact]
    public async Task Closing_an_app_that_is_open_is_asked_about()
    {
        var (intent, model) = await Say("lows google chrome | 0.8");

        Assert.Equal((IntentKind.Command, IntentAction.CloseWindow), (intent.Kind, intent.Action));
        Assert.True(AsksFirst(intent));
        Assert.Equal(0, model.Asked);
    }

    [Fact]
    public async Task A_command_for_the_browser_is_found_too()
    {
        var (intent, _) = await Say("goes this stab | 0.7");

        Assert.Equal(IntentAction.PressKeys, intent.Action);
        Assert.Equal(["ctrl", "w"], intent.Args["keys"]!.AsArray().Select(k => k!.GetValue<string>()));
        Assert.Equal("close this tab", intent.Args[SlmEscalation.SaysArg]!.GetValue<string>());
        Assert.True(AsksFirst(intent));
    }

    [Fact]
    public async Task The_model_is_asked_first_when_it_sounds_only_much_like_it()
    {
        var (intent, model) = await Say("ink downloads | 0.8");

        Assert.Equal(1, model.Asked);
        Assert.Equal(IntentAction.Invoke, intent.Action);
        Assert.Equal("Downloads", intent.Target!.Name);
        Assert.True(AsksFirst(intent));
    }

    /// <summary>"Open the door" was asked about as "open store" at once.</summary>
    [Fact]
    public async Task The_model_is_asked_first_when_the_order_was_heard_right_and_only_the_app_was_not()
    {
        var (asked, model) = await Say("switch to crown | 0.9", new Silent(), Browser("Downloads") with { OpenWindows = [new OpenWindow("Google Chrome", "News"), new OpenWindow("Notepad", "note.txt")] });
        Assert.Equal((1, "chrome", true), (model.Asked, asked.Args["app"]?.GetValue<string>(), AsksFirst(asked)));

        (asked, model) = await Say("which to chrome | 0.9");
        Assert.Equal((0, "chrome", true), (model.Asked, asked.Args["app"]?.GetValue<string>(), AsksFirst(asked)));
    }

    [Fact]
    public void An_app_that_is_not_there_is_not_meant()
    {
        var screen = Browser();
        Assert.Equal("open skype", Commands.Of("open snipe", screen, 0.78)?.Phrase);
        var here = Run.Data.WithApps(["Snipping Tool", "Microsoft Word", "Word"]);
        Assert.Null(new MisheardCommand(here.Commands, here.Config).Of("open snipe", screen, 0.78));
        Assert.Equal("open word", new MisheardCommand(here.Commands, here.Config).Of("oh pen word", screen, 0.78)?.Phrase);
    }

    [Fact]
    public async Task What_the_model_makes_of_the_words_comes_first()
    {
        var (intent, _) = await Say("ink downloads | 0.8", new Silent(true, SlmTools.Call("press_keys", JsonValue.Create("""{"keys":"ctrl+j"}"""))));

        Assert.Equal(IntentAction.PressKeys, intent.Action);
        Assert.Null(intent.Args[UnderstandPipeline.SoundsLikeArg]);
    }

    [Fact]
    public async Task Without_the_model_it_is_asked_about_too()
    {
        var (intent, _) = await Say("ink downloads | 0.8", new Silent(there: false));

        Assert.Equal("Downloads", intent.Target!.Name);
        Assert.True(AsksFirst(intent));
    }

    [Theory]
    [InlineData("page town | 0.8", false)]
    [InlineData("page town | 0.4", true)] // the words were unsure as well
    [InlineData("stroll town | 0.8", false)]
    [InlineData("crawl down | 0.8", false)]
    [InlineData("claude down | 0.8", true)] // it sounds only much like "scroll down"
    public async Task What_does_no_harm_runs_when_it_was_heard_surely(string line, bool asks)
    {
        var (intent, _) = await Say(line);

        Assert.True(intent.Action is IntentAction.Scroll || intent.Args["keys"]?.ToJsonString() == "[\"page_down\"]", intent.ToString());
        Assert.Equal(asks, AsksFirst(intent));
    }

    [Theory]
    [InlineData("open the calculator | 0.95")]
    [InlineData("open the calculator | 0.95 | hands_free")]
    [InlineData("open my calculator please | 0.95")]
    public async Task Small_words_are_no_mishearing_and_nothing_is_asked(string line)
    {
        var (intent, model) = await Say(line);

        Assert.Equal("calculator", intent.Args["app"]!.GetValue<string>());
        Assert.False(AsksFirst(intent));
        Assert.Null(intent.Args[UnderstandPipeline.SoundsLikeArg]);
        Assert.Equal(0, model.Asked);
    }

    [Theory]
    [InlineData("copy this | 0.9", "[\"ctrl\",\"c\"]")]
    [InlineData("copy it | 0.9", "[\"ctrl\",\"c\"]")]
    [InlineData("make this bold | 0.9", null)]
    public async Task This_and_it_are_that(string line, string? keys)
    {
        var (intent, model) = await Say(line);

        Assert.Equal(IntentKind.Command, intent.Kind);
        if (keys is not null && intent.Action == IntentAction.PressKeys) Assert.Equal(keys, intent.Args["keys"]!.ToJsonString());
        Assert.False(AsksFirst(intent));
        Assert.Equal(0, model.Asked);
    }

    [Fact]
    public async Task Hands_free_nothing_is_guessed()
    {
        var (intent, _) = await Say("loss everything | 0.9 | hands_free");

        Assert.Equal(IntentKind.None, intent.Kind);
    }

    [Fact]
    public async Task Type_that_types_what_was_heard()
    {
        var run = new Run(assist: new Silent(), data: Run.OnlyBySound(Run.PlannerOnly));
        await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse("loss everything | 0.7"), Browser());

        Assert.Equal("loss everything", run.Pipeline.State.LastHeard!.Text);
    }
}
