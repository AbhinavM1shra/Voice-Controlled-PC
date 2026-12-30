using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Commands;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// 28 Dec 2026: "switch to voice click test", the title of an open window. Asked with four windows open, one model took it for a
/// setting to turn on and opened Settings, the other brought up any window of that app. The titles are now looked at first.
/// </summary>
public class WindowTitlesTests
{
    private static readonly OpenWindow Notes = new("Obsidian", "Plans for spring") { Recent = 4 };
    private static readonly OpenWindow News = new("Google Chrome", "BBC News") { Recent = 1 };
    private static readonly OpenWindow Report = new("Google Chrome", "Quarterly report 2026") { Recent = 2 };
    private static readonly OpenWindow Script = new("Windows PowerShell", "Backup menu test") { Recent = 3 };

    private static ScreenSnapshot Screen(OpenWindow front, IReadOnlyList<ControlInfo>? controls = null, params OpenWindow[] more)
    {
        var process = front.App == "Google Chrome" ? "chrome.exe" : front.App.ToLowerInvariant() + ".exe";
        return new()
        {
            TMs = 10_000, SnapshotId = 7, FocusedApp = new(process, front.App, $"{front.Title} - {front.App}"), FocusedField = null, ListState = ListState.None,
            Controls = controls ?? [], OpenWindows = [front with { Recent = null }, .. new[] { Notes, News, Report, Script }.Concat(more).Where(w => w.Title != front.Title)],
        };
    }

    private static ControlInfo Tab(string id, string name) => new(id, name, "TabItem", "", [100, 10, 40, 20], [ControlPattern.SelectionItem], true);

    private static async Task<IReadOnlyList<Intent>> Say(string line, ScreenSnapshot screen)
    {
        var run = new Run(assist: new Down(), data: Run.Data with { Config = Run.Data.Config with { Slm = Run.Data.Config.Slm with { Planner = PlannerVersion.V2 } } });
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse(line), screen);
        foreach (var (_, intent) in results) ContractSchema.AssertValid(intent!);
        return [.. results.Select(r => r.intent!)];
    }

    private static string? Arg(Intent intent, string name) => intent.Args[name]?.ToString();

    private static string? Window(Intent intent) => intent is { Kind: IntentKind.Command, Action: IntentAction.SwitchApp } ? $"{Arg(intent, "app")}: {Arg(intent, OpenWindow.Arg)}" : null;

    /// <summary>The model is down: nothing here may need it.</summary>
    private sealed class Down : ILanguageAssist
    {
        public bool IsAvailable => false;
        public string Model => "";
        public bool SupportsTools => true;
        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => throw new InvalidOperationException("the model was asked");
        public Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct) => throw new InvalidOperationException("the model was asked");
    }

    [Theory]
    [InlineData("switch to quarterly report 2026 | 0.9")]          // all of the title
    [InlineData("switch to quarterly report | 0.9")]               // its beginning
    [InlineData("switch to the quarterly report window | 0.9")]
    [InlineData("switch back to quarterly report | 0.9")]
    [InlineData("go back to my quarterly report | 0.9")]
    [InlineData("go to the quarterly report window | 0.9")]
    [InlineData("bring up the quarterly report | 0.9")]
    [InlineData("show me the quarterly report | 0.9")]
    [InlineData("switch to report 2026 | 0.9")]                    // words from its middle
    [InlineData("switch to quarterly report in chrome | 0.9")]
    [InlineData("please switch to quarterly report | 0.9")]
    public async Task The_window_with_that_title_comes_to_the_front(string line)
    {
        foreach (var front in new[] { Notes, News, Script })
        {
            var intent = Assert.Single(await Say(line, Screen(front)));
            Assert.Equal("Google Chrome: Quarterly report 2026", Window(intent));
            Assert.Equal("switch to “Quarterly report 2026”", Arg(intent, SlmEscalation.SaysArg));
            Assert.True(intent.Args[CommandEngine.ExactPhraseArg]?.GetValue<bool>());
        }
    }

    [Theory]
    [InlineData("switch to backup menu test | 0.9", "Windows PowerShell: Backup menu test")]
    [InlineData("switch to bbc | 0.9", "Google Chrome: BBC News")]
    [InlineData("go back to the bbc news tab | 0.9", "Google Chrome: BBC News")] // the tab a window behind shows is its title
    [InlineData("switch to plans for spring | 0.9", "Obsidian: Plans for spring")] // already in front: nothing to do, and no other window comes up
    public async Task Each_by_its_own_title(string line, string window) => Assert.Equal(window, Window(Assert.Single(await Say(line, Screen(Notes)))));

    [Theory]
    [InlineData("switch to the last tab | 0.9")]
    [InlineData("switch to window two | 0.9")]
    [InlineData("switch to test mode | 0.9")]                      // a setting, though a title begins with "Test mode"
    [InlineData("bring up the menu | 0.9")]                        // said of the window in front, though a title has the word
    [InlineData("show me the news | 0.9")]
    [InlineData("switch to invoices | 0.9")]
    [InlineData("go back to plans for spring | 0.9")]              // it is in front: this may be a link on it
    [InlineData("go back bbc news | 0.9")]
    public async Task Words_that_name_no_open_window_are_left_to_the_model(string line) =>
        Assert.Null(Window(Assert.Single(await Say(line, Screen(Notes, null, new OpenWindow("Notepad", "Test mode results"))))));

    [Fact]
    public async Task Words_that_only_come_close_are_asked_about()
    {
        var intent = Assert.Single(await Say("switch to quarterly resort | 0.9", Screen(Notes)));
        Assert.Equal("Google Chrome: Quarterly report 2026", Window(intent));
        Assert.Equal("quarterly resort", Arg(intent, "heard_app"));
        Assert.Null(intent.Args[CommandEngine.ExactPhraseArg]);
    }

    [Fact]
    public async Task Of_two_that_fit_the_one_used_last_that_is_not_in_front()
    {
        var older = new OpenWindow("Google Chrome", "BBC Weather") { Recent = 9 };
        Assert.Equal("Google Chrome: BBC News", Window(Assert.Single(await Say("switch to bbc | 0.9", Screen(Notes, null, older)))));
        Assert.Equal("Google Chrome: BBC Weather", Window(Assert.Single(await Say("switch to bbc | 0.9", Screen(News, null, older)))));
    }

    [Fact]
    public async Task A_tab_of_the_window_in_front_is_pressed()
    {
        var screen = Screen(Report, [Tab("c1", "Quarterly report 2026"), Tab("c2", "Inbox (3) - sam@example.com - Gmail"), Tab("c3", "Team page"), Tab("c4", "Team page")]);
        foreach (var line in new[] { "switch to gmail | 0.9", "switch to the gmail tab | 0.9", "go to the gmail tab | 0.9", "go back to gmail | 0.9" })
        {
            var intent = Assert.Single(await Say(line, screen));
            Assert.Equal((IntentKind.Command, IntentAction.Invoke, "c2"), (intent.Kind, intent.Action, intent.Target?.ControlId));
        }
        Assert.Equal("Google Chrome: Quarterly report 2026", Window(Assert.Single(await Say("switch to quarterly report | 0.9", screen)))); // the tab it shows already

        var which = Assert.Single(await Say("switch to team page | 0.9", screen));
        Assert.Equal((IntentKind.Clarify, "Which Team page? There are 2: say a number."), (which.Kind, Arg(which, "question")));
    }

    [Fact]
    public async Task An_app_that_is_open_goes_before_a_tab_of_its_name()
    {
        IReadOnlyList<ControlInfo> tabs = [Tab("c1", "Quarterly report 2026"), Tab("c2", "WhatsApp")];
        Assert.Equal("c2", Assert.Single(await Say("switch to whatsapp | 0.9", Screen(Report, tabs))).Target?.ControlId);
        Assert.Equal("whatsapp: ", Window(Assert.Single(await Say("switch to whatsapp | 0.9", Screen(Report, tabs, new OpenWindow("WhatsApp", ""))))));
    }

    [Fact]
    public async Task What_is_said_after_it_is_done_there()
    {
        var both = await Say("switch to quarterly report and scroll down | 0.9", Screen(Notes));
        Assert.Equal(["Google Chrome: Quarterly report 2026", null], both.Select(Window));
        Assert.Equal(IntentAction.Scroll, both[1].Action);

        // A tab of the window that is in front now, after another one has come to the front: it is looked for when its turn comes.
        var screen = Screen(News, [Tab("c1", "BBC News"), Tab("c2", "Team page")]);
        Assert.Equal(2, (await Say("switch to team page and scroll down | 0.9", screen)).Count);
        var first = Assert.Single(await Say("switch to backup menu test and switch to team page | 0.9", screen));
        Assert.Equal(("Windows PowerShell: Backup menu test", "2"), (Window(first), Arg(first, SlmEscalation.PlanStepsArg)));
    }

    [Fact]
    public async Task While_dictating_the_words_are_typed()
    {
        var run = new Run(assist: new Down(), data: Run.Data);
        run.Say("dictation mode | 0.95");
        var (_, intent) = run.Process(new FakeSpeechSource(new ScriptedClock(10_000)).Parse("switch to quarterly report | 0.9"), Screen(Notes) with { FocusedField = new FocusedField("Note", "Edit", FieldKind.PlainText, false) });
        Assert.Equal(IntentKind.Dictation, intent?.Kind);
        await Task.CompletedTask;
    }

    [Theory]
    [InlineData("chapter three", "Chapter 3 - Notes", true)]
    [InlineData("chapter 3", "Chapter three", true)]
    [InlineData("report", "Reporting", false)]                                   // whole words only
    [InlineData("quarterly report for the board", "Quarterly report for the boa…", false)] // a title that was cut: its last word is none
    [InlineData("quarterly report for the", "Quarterly report for the boa…", true)]
    [InlineData("hr", "HR", true)]
    [InlineData("in", "Sign in", false)]
    public void What_fits_a_title(string said, string title, bool fits) =>
        Assert.Equal(fits, WindowTitles.Find(said, Screen(Notes) with { OpenWindows = [Notes, new OpenWindow("Word", title)] }) is { Window.Title: var found } && found == title);

    [Theory]
    [InlineData("switch to quarterly report 2026 and click pricing", "Quarterly report 2026")]
    [InlineData("open bbc news then find the weather", "BBC News")]
    [InlineData("write a quarterly report", null)]
    public void A_title_said_in_full_somewhere_in_a_sentence(string heard, string? title) => Assert.Equal(title, WindowTitles.NamedIn(heard, Screen(Notes))?.Title);
}
