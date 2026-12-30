using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Assist.V2;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// The short planner (slm.planner: v2, 19 Dec 2026): a short request with solved examples as turns, one
/// line per step back, read into the same step tools as the first planner.
/// </summary>
public class ShortPlannerTests
{
    private static readonly UnderstandData V2 = Run.Data with { Config = Run.Data.Config with { Slm = Run.Data.Config.Slm with { Planner = PlannerVersion.V2 } } };

    private static ShortPlanner Short(UnderstandData? data = null) => new((data ?? V2).Config.Slm, V2.Settings, V2.ShortExamples, V2.ShortApps);

    private static SlmPlanner Planner => new Run(data: V2).Pipeline.Escalation.Planner;

    /// <summary>The answer's lines through the real checks, as "tool value ...".</summary>
    private static string Steps(string answer, string heard = "")
    {
        var calls = heard.Length == 0 ? Short().Read(answer) : Short().Read(answer, heard);
        var steps = Planner.Read(calls, out var problem);
        return steps is null ? $"refused: {problem}" : string.Join(" > ", steps.Select(s =>
            $"{s.Tool} {string.Join(' ', s.Args.Where(a => a.Key is not ("recipe" or "select_only")).Select(a => a.Value!.ToString()))}".Trim()));
    }

    internal sealed class Lines(params string[] answers) : ILanguageAssist
    {
        private int _next;
        public List<SlmToolRequest> Requests { get; } = [];
        public bool IsAvailable => true;
        public string Model => "fake-qwen3.5";
        public bool SupportsTools => true;
        public string Remark { get; init; } = "yes";
        public double HowSure { get; init; } = 0.9;
        public bool Cut { get; init; }
        public string? Names { get; init; } = "yes";
        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => Task.FromResult(request.Ask switch
        {
            SlmAsk.Remark => new SlmReply(Remark, HowSure),
            SlmAsk.NamesWindow => Names is null ? null : new SlmReply(Names, 0.9),
            _ => new SlmReply("0", 0.9),
        });

        public Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            if (request.Prewarm) return Task.FromResult<SlmToolReply?>(new SlmToolReply([], ""));
            Requests.Add(request);
            var answer = _next < answers.Length ? answers[_next++] : "none";
            return Task.FromResult<SlmToolReply?>(new SlmToolReply(request.ReadLines?.Invoke(answer) ?? [], answer) { Cut = Cut });
        }
    }

    private static async Task<Intent> Say(Lines assist, string line, UnderstandData data)
    {
        var run = new Run(assist: assist, data: data);
        run.Screen.SetFieldFocused(false);
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse(line), run.Screen.Current);
        var intent = results[^1].intent!;
        ContractSchema.AssertValid(intent);
        return intent;
    }

    [Fact]
    public void Understand_yaml_uses_the_short_planner_and_the_goal_check_is_off()
    {
        var slm = UnderstandData.Load().Config.Slm;
        Assert.Equal(PlannerVersion.V2, slm.Planner);
        Assert.False(slm.GoalAgent);
        Assert.NotEmpty(V2.ShortExamples);
        Assert.Contains(V2.ShortExamples, e => e.Core);
    }

    [Theory]
    [InlineData("open notepad", "open_app notepad")]
    [InlineData("open bluetooth settings", "open bluetooth settings")]
    [InlineData("open windows update", "open windows update")]
    [InlineData("open music folder", "open music")]
    [InlineData("open downloads", "open downloads")]
    [InlineData("minimize", "window minimize")]
    [InlineData("close it", "window close")]
    [InlineData("maximize slack", "window maximize slack")]
    [InlineData("click Send (button)", "click Send")]
    [InlineData("type hello world", "type_text hello world")]
    [InlineData("keys ctrl+s", "press_keys ctrl+s")]
    [InlineData("keys tab x3", "press_keys tab 3")]
    [InlineData("win+l", "press_keys win+l")]
    [InlineData("enter", "press_keys enter")]
    [InlineData("scroll down 5", "scroll down 5")]
    [InlineData("scroll up", "scroll up")]
    [InlineData("style bold", "format bold")]
    [InlineData("style heading 1", "format heading_1")]
    [InlineData("style center", "press_keys ctrl+e")]
    [InlineData("style bigger", "format bigger")]
    [InlineData("style smaller", "format smaller")]
    [InlineData("settings printers", "open printers")]
    [InlineData("volume 40", "system_set volume 40")]
    [InlineData("volume +20", "system_set volume +20")]
    [InlineData("brightness -10%", "system_set brightness -10")]
    [InlineData("setting volume 30", "system_set volume 30")]
    [InlineData("mute on", "system_set mute on")]
    [InlineData("unmute", "system_set mute off")]
    [InlineData("media play_pause", "system_set media play_pause")]
    [InlineData("media pause", "system_set media play_pause")]
    [InlineData("switch dark mode on", "system_set dark_mode on")]
    [InlineData("switch light mode on", "system_set dark_mode off")]
    [InlineData("switch night light on", "open night light > ui_toggle night light on")]
    [InlineData("read volume", "system_get volume")]
    [InlineData("read battery", "system_get battery")] // what the model answers to "how much battery is left", though its page has no such thing
    [InlineData("calc 12*7", "open_app calculator > press_keys escape > type_text 12*7=")]
    [InlineData("calc programmer", "open_app calculator > press_keys alt+4")]
    [InlineData("new_folder reports", "press_keys ctrl+shift+n > type_text reports > press_keys enter")]
    [InlineData("rename draft > final", "ui_select draft > press_keys f2 > type_text final > press_keys enter")]
    [InlineData("copy this", "press_keys ctrl+c")]
    [InlineData("ask Which one?", "ask_user Which one?")]
    // 29 Dec 2026: words that are no step on the page, for things that are. "refresh Gmail" used to be thrown away.
    [InlineData("refresh Gmail", "press_keys f5")]
    [InlineData("reload", "press_keys f5")]
    [InlineData("undo", "press_keys ctrl+z")]
    [InlineData("redo", "press_keys ctrl+y")]
    [InlineData("save", "press_keys ctrl+s")]
    [InlineData("print this page", "press_keys ctrl+p")]
    [InlineData("paste", "press_keys ctrl+v")]
    [InlineData("back", "press_keys alt+left")]
    [InlineData("go back", "press_keys alt+left")]
    [InlineData("go to the previous page", "press_keys alt+left")]
    [InlineData("forward", "press_keys alt+right")]
    [InlineData("go forward", "press_keys alt+right")]
    [InlineData("zoom in", "press_keys ctrl+plus")]
    [InlineData("zoom out", "press_keys ctrl+minus")]
    [InlineData("pause the video", "system_set media play_pause")]
    [InlineData("play", "system_set media play_pause")]
    [InlineData("stop music", "system_set media play_pause")]
    [InlineData("select all", "press_keys ctrl+a")]
    [InlineData("select Second result", "click Second result")]
    [InlineData("tick Remember me", "click Remember me")]
    [InlineData("tap OK", "click OK")]
    [InlineData("enter hello there", "type_text hello there")]
    [InlineData("go to Gmail", "open_app Gmail")]
    public void Each_step_line_is_its_step_tool(string line, string steps) => Assert.Equal(steps, Steps(line));

    [Theory]
    [InlineData("minimize outlook", "close outlook", "window close outlook")]             // it was answered so on 28 Dec 2026
    [InlineData("minimize", "close this window", "window close")]
    [InlineData("maximize", "quit this", "window close")]
    [InlineData("minimize outlook", "hide outlook", "window minimize outlook")]
    [InlineData("restore", "exit full screen", "window restore")]                          // no word for closing the window
    [InlineData("media next", "play the video", "system_set media play_pause")]
    [InlineData("media previous", "resume the song", "system_set media play_pause")]
    [InlineData("media next", "play the next song", "system_set media next")]
    [InlineData("media previous", "play that one again", "system_set media previous")]
    public void What_the_words_say_goes_before_a_near_miss(string answer, string heard, string steps) => Assert.Equal(steps, Steps(answer, heard));

    /// <summary>"Close outlook" heard as "those outlook": only the app is named, so what should happen to it is a guess.</summary>
    [Theory]
    [InlineData("those outlook | 0.95", "close outlook", true)]
    [InlineData("get rid of outlook | 0.95", "close outlook", false)]
    [InlineData("put outlook out of sight | 0.95", "minimize outlook", false)]
    public async Task A_window_step_nobody_asked_for_in_words_is_asked_about(string line, string answer, bool asks)
    {
        var intent = await Say(new Lines(answer), line, V2);
        Assert.Equal(IntentKind.Command, intent.Kind);
        Assert.Equal(asks, intent.Args[Assistant.Understand.Commands.CommandEngine.AskFirstArg]?.GetValue<bool>() ?? false);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("None.")]
    [InlineData("")]
    [InlineData("none\nopen notepad")]
    public void None_is_no_step(string answer) => Assert.Empty(Short().Read(answer));

    [Fact]
    public void A_plan_is_one_line_per_step_and_stops_at_the_next_example()
    {
        Assert.Equal("open_app notepad > type_text hello > press_keys ctrl+s", Steps("open notepad\ntype hello\nkeys ctrl+s\nSaid: something else\nclose"));
        Assert.Equal("open_app notepad", Steps("open notepad\nopen notepad"));
        Assert.Equal("press_keys tab > press_keys tab", Steps("keys tab\nkeys tab"));
    }

    [Theory]
    [InlineData("frobnicate the thing")]
    [InlineData("keys banana")]
    [InlineData("volume loud")]
    public void A_line_that_is_no_step_is_refused_not_guessed(string line) => Assert.StartsWith("refused", Steps(line), StringComparison.Ordinal);

    [Theory]
    [InlineData("hide this window", "close word", "window minimize word")]
    [InlineData("close this window", "close word", "window close word")]
    [InlineData("open the notification settings", "settings system", "open Notifications")]
    [InlineData("please tell everyone that i said hello", "type please tell everyone that i said hello", "")]
    [InlineData("mute the laptop", "mute off", "system_set mute on")]
    [InlineData("turn mute off", "mute off", "system_set mute off")]
    [InlineData("type it in", "type it in", "ask_user What should I write?")]
    [InlineData("write the meeting is moved to friday", "type the meeting is moved to friday", "type_text the meeting is moved to friday")]
    [InlineData("delete all my photos", "keys ctrl+a\nkeys delete", "")]
    [InlineData("delete all my files", "keys ctrl+a\nkeys ctrl+backspace", "")]
    [InlineData("delete all of this text", "keys ctrl+a\nkeys delete", "press_keys ctrl+a > press_keys delete")]
    public void The_words_decide_where_they_are_plain(string heard, string answer, string steps) => Assert.Equal(steps, Steps(answer, heard));

    private static int Kept(string answer, string heard, bool whole = true) =>
        SlmPlanner.KeepSaid(Planner.Read(Short().Read(answer, heard), out _)!, heard, out _, relatedClicks: true, whole: whole).Count;

    [Fact]
    public void A_window_step_on_the_app_that_was_named_is_kept_when_it_is_the_whole_plan()
    {
        Assert.Equal(1, Kept("close calculator", "i don't need the calculator any more"));
        Assert.Equal(0, Kept("close calculator", "i don't need the calculator any more", whole: false)); // an early first step
        Assert.Equal(0, Kept("minimize outlook", "go back to chrome")); // an app nobody named
        Assert.Equal(1, Kept("minimize word\nopen chrome", "go from word to chrome")); // beside another step: as before
    }

    [Fact]
    public void A_size_step_needs_no_word_of_the_buttons_name()
    {
        Assert.Equal(1, Kept("style bigger", "i can hardly read this make it larger"));
        Assert.Equal(0, Kept("click Increase Font Size", "i can hardly read this make it larger"));
    }

    [Fact]
    public void The_request_is_short_and_its_fixed_part_is_the_same_every_time()
    {
        var run = new Run(data: V2);
        var one = run.Pipeline.Escalation.ShortRequest("turn it down a bit", run.Screen.Current, run.Pipeline.State);
        var two = run.Pipeline.Escalation.ShortRequest("open the calculator and write hello", run.Screen.Current, run.Pipeline.State);
        var core = V2.ShortExamples.Count(e => e.Core);
        Assert.Equal(one.SystemPrompt, two.SystemPrompt);
        Assert.Equal(one.Turns.Take(core), two.Turns.Take(core));
        Assert.Empty(one.Tools);
        Assert.True(one.Turns.Count <= core + V2.Config.Slm.ShortExamples);
        Assert.EndsWith("Said: turn it down a bit", one.UserPrompt, StringComparison.Ordinal);
        Assert.Contains("Send (button)", one.UserPrompt, StringComparison.Ordinal);
        // About 4 characters a token: the first planner's request is about 4,500 tokens.
        // 6000 until 23 Dec 2026; the two website steps and their example are about 200 more (the median answer took no longer).
        Assert.InRange(one.SystemPrompt.Length + one.UserPrompt.Length + one.Turns.Sum(t => t.User.Length + t.Assistant.Length), 1, 6300);
    }

    [Fact]
    public void The_controls_that_fit_the_words_are_kept_when_there_is_no_room_for_all()
    {
        var data = V2 with { Config = V2.Config with { Slm = V2.Config.Slm with { ShortControls = 1 } } };
        var run = new Run(data: data);
        Assert.Contains("On screen: Send (button)\n", run.Pipeline.Escalation.ShortRequest("press send", run.Screen.Current, run.Pipeline.State).UserPrompt, StringComparison.Ordinal);
    }

    [Fact]
    public void An_example_with_the_same_words_is_never_sent()
    {
        var some = V2.ShortExamples.First(e => !e.Core);
        Assert.DoesNotContain(Short().Turns(some.Say), t => t.User == $"Said: {some.Say}");
    }

    [Fact]
    public async Task One_request_makes_the_whole_plan()
    {
        var assist = new Lines("open notepad\ntype hello there");
        var intent = await Say(assist, "could you start notepad for me and put hello there in it | 0.95", V2);
        Assert.Equal(IntentAction.OpenApp, intent.Action);
        Assert.Single(assist.Requests);
        Assert.Equal(ShortPlanner.ChatSystem, assist.Requests[0].SystemPrompt);
    }

    [Fact]
    public async Task An_answer_that_is_no_step_is_asked_for_once_more()
    {
        var assist = new Lines("frobnicate", "open notepad");
        var intent = await Say(assist, "could you get notepad going for me please | 0.95", V2);
        Assert.Equal(IntentAction.OpenApp, intent.Action);
        Assert.Equal(2, assist.Requests.Count);
        Assert.Contains("frobnicate", assist.Requests[1].UserPrompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task V1_still_sends_tools_and_no_turns()
    {
        var assist = new Lines();
        await Say(assist, "could you get notepad going for me please | 0.95", Run.Data);
        Assert.NotEmpty(assist.Requests);
        Assert.All(assist.Requests, r => Assert.True(r.Tools.Count > 10 && r.Turns.Count == 0 && r.ReadLines is null));
    }

    // ---- Open windows and the apps' own steps (19 Dec 2026) ------------------------------------

    private static ScreenSnapshot CalculatorInFront => new FakeScreenModel(new ScriptedClock(0), FakeApp.Calculator).Current with
    {
        OpenWindows = [new OpenWindow("Calculator", ""), new OpenWindow("Notepad", "note.txt"), new OpenWindow("Word", "Letter to landlord.docx") { Minimized = true, Recent = 1 }],
    };

    private static string Asked(string heard, ScreenSnapshot screen) => Short().User(heard, screen, new Run(data: V2).Pipeline.State);

    [Fact]
    public void The_other_open_windows_are_listed_once_after_the_one_in_front() =>
        Assert.StartsWith("In front: Calculator\nAlso open: Notepad (note.txt), Word (Letter to landlord.docx, hidden)\n", Asked("go back to my note", CalculatorInFront), StringComparison.Ordinal);

    [Fact]
    public void An_apps_own_steps_come_before_its_controls_and_hold_back_the_ones_they_cover()
    {
        var asked = Asked("what is 12 times 7", CalculatorInFront);
        Assert.Contains("Calculator steps: calc ", asked, StringComparison.Ordinal);
        Assert.DoesNotContain("Equals (", asked, StringComparison.Ordinal);
        Assert.DoesNotContain("Clear (", asked, StringComparison.Ordinal);
        Assert.Contains("Programmer (button)", asked, StringComparison.Ordinal); // no step covers it
        Assert.True(asked.IndexOf("Calculator steps:", StringComparison.Ordinal) < asked.IndexOf("On screen:", StringComparison.Ordinal));
    }

    [Fact]
    public void An_app_named_in_the_words_brings_its_steps_and_examples_and_no_other_app_does()
    {
        var outlook = new FakeScreenModel(new ScriptedClock(0)).Current;
        Assert.Contains("Calculator steps:", Asked("work it out on the calculator", outlook), StringComparison.Ordinal);
        Assert.DoesNotContain(" steps:", Asked("press send", outlook), StringComparison.Ordinal);
        Assert.Contains(Short().Turns("7 and 8 please", CalculatorInFront), t => t.User.StartsWith("In front: Calculator\n", StringComparison.Ordinal));
        Assert.DoesNotContain(Short().Turns("press send", outlook), t => t.User.StartsWith("In front:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("open note", "Notepad")]                  // the start of an open app's name
    [InlineData("open letter", "Word")]                   // in an open window's title
    [InlineData("open excel", "excel")]                   // a real app stays, open or not
    [InlineData("open word (letter)", "Word")]            // the way it is listed
    [InlineData("open zebra", "zebra")]                   // nothing open fits
    public void A_name_that_is_no_app_means_the_open_window_it_fits(string answer, string app)
    {
        var steps = Planner.AimAtApps(Planner.Read(Short().Read(answer), out _)!, CalculatorInFront);
        Assert.Equal(app, Assert.Single(steps).Text("app"));
    }

    [Fact]
    public void Every_apps_example_is_made_of_steps_the_planner_takes()
    {
        Assert.NotEmpty(V2.ShortApps);
        foreach (var example in V2.ShortApps.SelectMany(a => a.Examples))
            Assert.True(Planner.Read(Short().Read(example.Steps), out var problem) is { Count: > 0 }, $"{example.Say}: {problem}");
    }

    // ---- What only the screen can tell (19 Dec 2026, goal bench) --------------------------------

    private static string OnScreen(string answer, string heard, ScreenSnapshot screen)
    {
        var planner = new ShortPlanner(V2.Config.Slm, V2.Settings, V2.ShortExamples, V2.ShortApps, new HashSet<string> { "word", "chrome", "calculator" });
        var steps = Planner.Read(planner.Read(answer, heard, screen), out var problem);
        return steps is null ? $"refused: {problem}" : string.Join(" > ", steps.Select(s =>
            $"{s.Tool} {string.Join(' ', s.Args.Where(a => a.Key is not ("recipe" or "select_only")).Select(a => a.Value!.ToString()))}".Trim()));
    }

    private static ScreenSnapshot With(params OpenWindow[] others) => CalculatorInFront with { OpenWindows = [new OpenWindow("Calculator", ""), .. others] };

    private static readonly OpenWindow Note = new("Notepad", "note.txt");
    private static readonly OpenWindow Rota = new("Excel", "rota");
    private static readonly OpenWindow Code = new("Visual Studio Code", "ActionCatalog.cs");

    /// <summary>
    /// Since 25 Dec 2026 the list has every "Delete" of a window, so that each has a number. The model is told exactly what it was told before: measured with
    /// all 676 sentences of the planner benches and up to ten times as many controls.
    /// </summary>
    [Theory]
    [InlineData(FakeApp.Outlook)]
    [InlineData(FakeApp.Word)]
    [InlineData(FakeApp.Calculator)]
    public void Further_controls_of_the_same_name_change_nothing_for_the_model(FakeApp app)
    {
        var once = new FakeScreenModel(new ScriptedClock(9_500), app).Current;
        var again = Enumerable.Range(1, 12).SelectMany(row => once.Controls.Where(c => c.Patterns.Count > 0 && !c.Patterns.Contains(ControlPattern.Window)).Select(c => c with { Rect = [c.Rect[0], c.Rect[1] + 40 * row, c.Rect[2], c.Rect[3]] }));
        var many = once with { Controls = [.. once.Controls, .. again.Select((c, i) => c with { Id = $"c{once.Controls.Count + i + 1}" })] };
        Assert.True(many.Controls.Count > 4 * once.Controls.Count);
        var menu = new SlmPrompt(new ActionCatalog(V2.Commands), V2.Config.Slm);
        Assert.Equal(menu.Menu(once).Select(m => (m.Label, m.Control?.Id)), menu.Menu(many).Select(m => (m.Label, m.Control?.Id)));
        foreach (var heard in (string[])["send it and close the window", "make the text bold", "seven times eight", $"click {once.Controls[^1].Name}"])
        {
            var (one, two) = (new UnderstandPipeline(V2, new ScriptedClock(10_000)), new UnderstandPipeline(V2, new ScriptedClock(10_000)));
            var (a, b) = (one.Escalation.ShortRequest(heard, once, one.State), two.Escalation.ShortRequest(heard, many, two.State));
            Assert.Equal(a.UserPrompt, b.UserPrompt);
            Assert.Equal(a.Turns, b.Turns);
            Assert.Equal(one.Escalation.Planner.User(heard, once, one.State), two.Escalation.Planner.User(heard, many, two.State));
        }
    }

    [Fact]
    public void The_window_before_is_the_one_used_last_and_never_the_next_one_behind()
    {
        Assert.Equal("open_app Notepad", OnScreen("last_app", "bring it back", With(Code, Note with { Recent = 1 }, Rota with { Recent = 2 })));
        Assert.Equal("open_app Excel", OnScreen("last_app", "bring it back", With(Note with { Recent = 2 }, Code, Rota with { Minimized = true, Recent = 1 })));
        Assert.Equal("ask_user Which window: Visual Studio Code, Notepad?", OnScreen("last_app", "bring it back", With(Code, Note))); // nothing is known: ask
        Assert.Equal("ask_user Which window: Notepad, Excel?", OnScreen("last_app", "bring it back", With(Note with { Recent = 1 }, Rota with { Minimized = true, Recent = 2 }))); // either could be meant
        Assert.Equal("open_app Notepad", OnScreen("last_app", "bring it back", With(Note)));
        Assert.Equal("ask_user Which window should I open?", OnScreen("last_app", "bring it back", With()));
        Assert.Equal("open_app word", OnScreen("last_app", "leave chrome and go back to word", With(Note))); // the app that was named
    }

    [Theory]
    [InlineData("turn it down and go back to my note", "Notepad")]  // the start of the app's name
    [InlineData("go back to the rota", "Excel")]                    // in the title
    public void A_window_the_words_name_is_the_one_to_go_back_to(string heard, string app) =>
        Assert.EndsWith($"open_app {app}", OnScreen("last_app", heard, With(Code with { Recent = 1 }, Note, Rota)), StringComparison.Ordinal);

    [Theory]
    [InlineData("open visual studio code", "bring back what i was working on", "no", "open_app Notepad")]   // the model's guess gives way
    [InlineData("open visual studio code", "back to my programming", "yes", "open_app Visual Studio Code")] // the words say what is in it
    [InlineData("last_app", "back to my emails", "yes", "ask_user Which window: Notepad, Visual Studio Code?")] // named, and not open
    [InlineData("last_app", "bring back what i was working on", "no", "open_app Notepad")]
    [InlineData("open visual studio code", "bring back what i was working on", null, "open_app Notepad")]   // no answer: as if not named
    [InlineData("open notepad", "go back to my note", null, "open_app Notepad")]                            // plainly named: not asked
    public async Task A_window_the_words_do_not_plainly_name_is_asked_about(string answer, string heard, string? names, string steps)
    {
        var screen = With(Code, Note with { Recent = 1 });
        var read = await WindowGuess.SettleAsync(new Lines { Names = names }, Short().Read(answer, heard, screen), heard, screen, CancellationToken.None);
        Assert.Equal(steps, string.Join(" > ", Planner.Read(read, out _)!.Select(s => $"{s.Tool} {string.Join(' ', s.Args.Select(a => a.Value!.ToString()))}")), ignoreCase: true);
    }

    /// <summary>28 Dec 2026, asked on the laptop with these windows open: the current model's and the trained one's answers.</summary>
    [Theory]
    [InlineData("switch Google Chrome (Voice click test) on\nclick pricing", "switch to voice click test and click pricing", "open_app Google Chrome Voice click test > click pricing")]
    [InlineData("switch Voice click test on\nclick pricing", "switch to voice click test and click pricing", "open_app Google Chrome Voice click test > click pricing")]
    [InlineData("click Google Chrome (Voice click test)\nclick pricing", "switch to voice click test and click pricing", "open_app Google Chrome Voice click test > click pricing")]
    [InlineData("open google chrome\nclick pricing", "switch to voice click test and click pricing", "open_app Google Chrome Voice click test > click pricing")]
    [InlineData("switch Voice click test on\nclick file", "switch to voice menu test and click file", "open_app Windows PowerShell Voice menu test > click file")] // the other window
    [InlineData("open windows powershell\nclick file", "switch to voice menu test and click file", "open_app Windows PowerShell Voice menu test > click file")]
    [InlineData("switch Google Chrome (BBC News, hidden) on", "back to the headlines", "open_app Google Chrome BBC News")]                   // the model's reading
    [InlineData("open google chrome", "open chrome", "open_app google chrome")]                                                            // no title said: any window of it
    [InlineData("switch bluetooth on", "turn on bluetooth", "open bluetooth > ui_toggle bluetooth on")]
    [InlineData("click Equals", "click equals", "click Equals")]
    public void A_step_on_a_window_of_the_list_goes_to_that_window(string answer, string heard, string steps) =>
        Assert.Equal(steps, OnScreen(answer, heard, With(new OpenWindow("Google Chrome", "BBC News") { Minimized = true }, new OpenWindow("Google Chrome", "Voice click test"), new OpenWindow("Windows PowerShell", "Voice menu test"))));

    [Fact]
    public void Another_window_of_the_app_in_front_is_gone_to()
    {
        var screen = With(new OpenWindow("Calculator", "Exchange rates"));
        Assert.Equal("open_app Calculator Exchange rates", OnScreen("open calculator", "switch to the exchange rates", screen));
        var steps = Planner.AimAtApps(Planner.Read(Short().Read("switch Exchange rates on\nclick clear", "switch to exchange rates and click clear", screen), out _)!, screen);
        Assert.Equal(["Exchange rates", null], steps.Select(s => s.Text(OpenWindow.Arg)));
        var bound = Planner.Bind(steps[0], screen, out _)!;
        Assert.Equal((IntentAction.OpenApp, "Exchange rates"), (bound.Action, bound.Args[OpenWindow.Arg]?.GetValue<string>()));
    }

    [Fact]
    public void Reopening_a_tab_where_there_are_none_or_opening_what_is_in_front_means_the_window_before()
    {
        Assert.Equal("open_app Notepad", OnScreen("keys ctrl+shift+t", "bring back what i had", With(Note)));
        Assert.Equal("open_app Notepad", OnScreen("open calculator", "bring back what i had", With(Note)));
        Assert.Equal("press_keys ctrl+shift+t", OnScreen("keys ctrl+shift+t", "bring back the tab i had", With(Note)));
        Assert.Equal("open_app calculator", OnScreen("open calculator", "go to the calculator", With(Note)));
    }

    private static ScreenSnapshot Explorer(params string[] listed) => CalculatorInFront with
    {
        FocusedApp = CalculatorInFront.FocusedApp with { Name = "File Explorer" },
        Controls = [.. listed.Select((n, i) => new ControlInfo($"c{i + 1}", n, "ListItem", "", [0, 0, 10, 10], [ControlPattern.SelectionItem], true))],
    };

    [Fact]
    public void A_file_moved_to_a_folder_that_is_not_listed_gets_the_folder_made_first()
    {
        const string make = "press_keys ctrl+shift+n > type_text archive > press_keys enter";
        const string move = "ui_select notes > press_keys ctrl+x > ui_select archive > press_keys enter > press_keys ctrl+v > press_keys alt+up";
        Assert.Equal($"{make} > {move}", OnScreen("move notes > archive", "put the notes in archive", Explorer("notes", "old")));
        Assert.Equal($"{make} > {move}", OnScreen("new_folder archive\nmove notes > archive", "put the notes in a new folder archive", Explorer("notes", "old"))); // once
        Assert.Equal(move, OnScreen("move notes > archive", "put the notes in archive", Explorer("notes", "Archives")));
    }

    [Fact]
    public void Files_are_changed_in_an_open_File_Explorer_window_and_without_one_the_person_is_asked()
    {
        const string make = "press_keys ctrl+shift+n > type_text invoices > press_keys enter";
        var folder = new OpenWindow("File Explorer", "Letters");
        Assert.Equal(make, OnScreen("new_folder invoices", "create a folder named invoices", Explorer("notes")));
        Assert.Equal($"open_app File Explorer > {make}", OnScreen("new_folder invoices", "create a folder named invoices", With(Note, folder with { Minimized = true })));
        Assert.Equal("ask_user In which folder? Open it, then say that again.", OnScreen("new_folder invoices", "create a folder named invoices", With(Note)));
        Assert.StartsWith("ask_user ", OnScreen("delete old", "get rid of the old file", With(Note)), StringComparison.Ordinal);
        Assert.Equal($"open documents > {make}", OnScreen("open documents\nnew_folder invoices", "open my documents and create a folder named invoices", With(Note))); // the plan opens one
    }

    private static List<PlannedStep> MoveSteps() => [.. Planner.Read(Short().Read("move notes > archive", "put the notes in archive"), out _)!];

    private static int KeptOn(IReadOnlyList<PlannedStep> steps, string heard, ScreenSnapshot? screen) =>
        SlmPlanner.KeepSaid(steps, heard, out _, relatedClicks: true, screen: screen).Count;

    [Fact]
    public void Enter_opens_the_folder_a_file_is_moved_to_only_in_File_Explorer()
    {
        const string heard = "put the notes in archive";
        var move = MoveSteps();
        Assert.Equal(6, KeptOn(move, heard, Explorer("notes", "archive")));
        Assert.Equal(5, KeptOn(move, heard, CalculatorInFront)); // another app in front: Enter is left out, as it always was
        Assert.Equal(5, KeptOn(move, heard, null));
        PlannedStep explorer = new("open_app", new JsonObject { ["app"] = "File Explorer" }), word = new("open_app", new JsonObject { ["app"] = "word" });
        Assert.Equal(7, KeptOn([explorer, .. move], heard, CalculatorInFront)); // the plan goes there first
        Assert.Equal(6, KeptOn([word, .. move], heard, Explorer("notes", "archive"))); // the plan leaves it first
    }

    [Fact]
    public void An_enter_nobody_asked_for_is_left_out_everywhere_else()
    {
        var explorer = Explorer("notes", "archive");
        PlannedStep enter = new("press_keys", new JsonObject { ["keys"] = "enter" }), send = new("ui_select", new JsonObject { ["target"] = "archive" });
        Assert.Equal(0, KeptOn([enter], "that message took me ages", CalculatorInFront)); // sending a message, submitting a form
        Assert.Equal(0, KeptOn([enter], "that message took me ages", explorer));
        Assert.Equal(1, KeptOn([send, enter], "look at the archive", explorer)); // selected, but nothing is being moved
        var move = MoveSteps();
        Assert.Equal(0, KeptOn([move[3]], "that took me ages", explorer)); // a recipe's Enter out of its place
        Assert.Equal(1, KeptOn([move[2], move[3]], "look at the archive", explorer));
    }

    // ---- Remarks, and short sentences (19 Dec 2026) ---------------------------------------------

    [Theory]
    [InlineData("no", 0.97, true)]
    [InlineData("No.", 0.8, true)]
    [InlineData("no", 0.6, false)]   // not sure: the plan runs
    [InlineData("yes", 0.99, false)]
    [InlineData("nouser", 0.99, false)]
    [InlineData("no", null, true)]   // a runtime that reports no probabilities
    public void Only_a_sure_no_is_a_remark(string answer, double? probability, bool remark) =>
        Assert.Equal(remark, RemarkCheck.IsRemark(new SlmReply(answer, probability)));

    [Theory]
    [InlineData("the room looked empty without it at the time | 0.95", "no", IntentKind.None)]
    [InlineData("could you get notepad going for me please | 0.95", "yes", IntentKind.Command)]
    [InlineData("open the thing i use for my notes please | 0.95", "no", IntentKind.Command)] // an order: never asked about
    public async Task A_remark_gets_no_steps(string line, string answer, IntentKind kind)
    {
        var assist = new Lines("open notepad") { Remark = answer };
        Assert.Equal(kind, (await Say(assist, line, V2)).Kind);
    }

    /// <summary>27 Dec 2026, 17:05:36, :42 and :47: three times the same words, dropped, done, and dropped. A close call asks.</summary>
    [Theory]
    [InlineData(0.80, true)]
    [InlineData(0.87, true)]
    [InlineData(0.90, false)] // it is sure
    public async Task Close_to_a_remark_it_asks_first(double sure, bool asks)
    {
        var intent = await Say(new Lines("scroll down") { Remark = "no", HowSure = sure }, "could the page go a bit lower | 0.97", V2);
        Assert.Equal(asks ? IntentKind.Command : IntentKind.None, intent.Kind);
        if (asks) Assert.InRange(intent.Confidence, 0.60, 0.84); // Block 9 asks between those
    }

    [Fact]
    public async Task The_same_words_again_are_meant_for_the_PC()
    {
        var run = new Run(assist: new Lines("scroll down", "scroll down", "scroll down") { Remark = "no" }, data: V2);
        run.Screen.SetFieldFocused(false);
        const string words = "could the page go a bit lower | 0.97";
        Assert.Equal(IntentKind.None, (await run.SayAsync(words)).Intent!.Kind);
        var second = (await run.SayAsync(words)).Intent!;
        Assert.Equal((IntentKind.Command, 0.97), (second.Kind, second.Confidence));
        // Other words are another matter.
        Assert.Equal(IntentKind.None, (await run.SayAsync("could the garden go a bit greener | 0.97")).Intent!.Kind);
    }

    [Fact]
    public void No_answer_to_the_remark_question_stops_nothing() => Assert.False(RemarkCheck.IsRemark(null));

    private static readonly string[][] Verbs = [["make"], ["get", "rid", "of"], ["silence"]];

    [Fact]
    public void The_words_that_name_a_step_are_read_from_the_page()
    {
        foreach (var word in (string[])["open", "close", "click", "scroll", "redo", "undo", "print", "screenshot", "stop", "pause", "rename", "mute"])
            Assert.Contains(word, ShortPlanner.StepWords);
        foreach (var word in (string[])["none", "the", "name", "my", "thanks"]) Assert.DoesNotContain(word, ShortPlanner.StepWords);
        Assert.True(ShortPlanner.IsOrder("Open the letter", Verbs));
        Assert.True(ShortPlanner.IsOrder("make the note say goodbye", Verbs));
        Assert.True(ShortPlanner.IsOrder("get rid of the old file", Verbs));
        Assert.False(ShortPlanner.IsOrder("get well soon", Verbs));
        Assert.True(ShortPlanner.IsOrder("silence everything", Verbs));
        Assert.False(ShortPlanner.IsOrder("silence makes me nervous", Verbs)); // a thing with its own verb
        Assert.False(ShortPlanner.IsOrder("new shoes always hurt", Verbs)); // what a key does, not a step's name
    }

    [Fact]
    public void Mute_as_the_whole_plan_needs_no_word_for_sound()
    {
        Assert.Equal(1, Kept("mute on", "hush now"));
        Assert.Equal(0, Kept("mute on", "turn on do not disturb")); // a Windows setting was named
        Assert.Equal(0, Kept("mute off", "switch bluetooth off"));
    }

    [Fact]
    public void A_snapshot_with_open_windows_fits_the_contract() => ContractSchema.AssertValid(CalculatorInFront);

    private sealed class Server : HttpMessageHandler
    {
        public List<JsonObject> Bodies { get; } = [];
        public string Answer { get; init; } = """{"choices":[{"message":{"content":"open notepad\ntype hi"}}],"usage":{"prompt_tokens":812}}""";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var json = """{"data":[{"id":"OpenVINO/Qwen3.5-4B-int4-ov"}]}""";
            if (request.Method == HttpMethod.Post)
            {
                Bodies.Add((JsonObject)JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!);
                json = Answer;
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    [Theory]
    [InlineData("open notepad\ntype hi th", "length", true, 1)]      // the half line is dropped
    [InlineData("open notepad\ntype hi\n", "length", true, 2)]       // cut between lines: both are whole
    [InlineData("click Night light click Night light cl", "length", true, 0)]
    [InlineData("open notepad\ntype hi", "stop", false, 2)]
    public async Task An_answer_out_of_room_loses_the_line_it_was_writing(string answer, string finish, bool cut, int steps)
    {
        var server = new Server { Answer = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["finish_reason"] = finish, ["message"] = new JsonObject { ["content"] = answer } }) }.ToJsonString() };
        using var assist = new OpenVinoAssist(V2.Config.Slm, server);
        Assert.True(await assist.WaitForCheckAsync(TimeSpan.FromSeconds(5)));
        var run = new Run(data: V2);
        var reply = await assist.CallToolsAsync(run.Pipeline.Escalation.ShortRequest("start notepad and write hi", run.Screen.Current, run.Pipeline.State), CancellationToken.None);
        Assert.Equal((cut, steps), (reply!.Cut, reply.Calls.Count));
        Assert.Equal(ShortPlanner.MaxTokens("start notepad and write hi"), server.Bodies[^1]["max_tokens"]!.GetValue<int>());
    }

    [Theory]
    [InlineData("yes", SlmEscalation.ReasonInvalid)]
    [InlineData("no", SlmEscalation.ReasonNotACommand)] // a remark: nothing to say about it
    public async Task Nothing_whole_in_a_cut_off_answer_is_told_to_the_person(string remark, string reason)
    {
        var intent = await Say(new Lines("") { Remark = remark, Cut = true }, "these colours hurt my eyes do something about them | 0.95", V2);
        Assert.Equal((IntentKind.None, reason), (intent.Kind, intent.Args["reason"]!.GetValue<string>()));
        if (reason == SlmEscalation.ReasonInvalid) Assert.Equal(SlmEscalation.RejectedKind.CutOff, intent.Args[SlmEscalation.RejectedKindArg]!.GetValue<string>());
    }

    [Fact]
    public async Task The_whole_steps_of_a_cut_off_answer_run() =>
        Assert.Equal(IntentAction.OpenApp, (await Say(new Lines("open notepad") { Cut = true }, "could you get notepad going for me please | 0.95", V2)).Action);

    [Fact]
    public void There_is_room_for_every_example_and_for_all_the_words_said()
    {
        foreach (var e in V2.ShortExamples) Assert.True(ShortPlanner.MaxTokens(e.Say) * 2 >= e.Steps.Length, e.Say); // 2 characters a token is far more than it takes
        Assert.True(ShortPlanner.MaxTokens(string.Join(' ', Enumerable.Repeat("word", 100))) > 300);
        Assert.True(ShortPlanner.MaxTokens("the screen is too dark turn it up") < 60);
    }

    [Fact]
    public async Task The_server_gets_turns_no_tools_and_thinking_off()
    {
        var server = new Server();
        using var assist = new OpenVinoAssist(V2.Config.Slm, server);
        Assert.True(await assist.WaitForCheckAsync(TimeSpan.FromSeconds(5)));
        var run = new Run(data: V2);
        var request = run.Pipeline.Escalation.ShortRequest("start notepad and write hi", run.Screen.Current, run.Pipeline.State);
        var reply = await assist.CallToolsAsync(request, CancellationToken.None);
        Assert.Equal(["open_app", "type_text"], reply!.Calls.Select(c => c.Name));
        Assert.Equal(812, reply.PromptTokens);
        var body = server.Bodies[^1];
        Assert.False(body.ContainsKey("tools"));
        Assert.False(body["chat_template_kwargs"]!["enable_thinking"]!.GetValue<bool>());
        var roles = ((JsonArray)body["messages"]!).Select(m => m!["role"]!.GetValue<string>()).ToList();
        Assert.Equal("system", roles[0]);
        Assert.Equal("user", roles[^1]);
        Assert.Equal(2 + (2 * request.Turns.Count), roles.Count);
    }
}
