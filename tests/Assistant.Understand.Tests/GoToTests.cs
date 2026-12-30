using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// 28 Dec 2026: "go to YouTube" with a link of that name on Chrome's start page only put the keyboard cursor on the link, so it
/// looked as if nothing had happened. Going to a link, a tab, a button or a folder now presses it.
/// </summary>
public class GoToTests
{
    private static readonly ScreenSnapshot Chrome = new()
    {
        TMs = 10_000, SnapshotId = 7, FocusedApp = new("chrome.exe", "Google Chrome", "New Tab - Google Chrome"), FocusedField = null,
        ListState = ListState.None, Controls = [], OpenWindows = [new OpenWindow("Google Chrome", "New Tab - Google Chrome")],
    };

    private static readonly UnderstandData V2 = Run.WithSites with { Config = Run.WithSites.Config with { Slm = Run.Data.Config.Slm with { Planner = PlannerVersion.V2 } } };

    private static ControlInfo Control(string name, string type, params ControlPattern[] patterns) => new("c1", name, type, "", [100, 10, 40, 20], patterns, true);

    private static async Task<Intent> Say(string line, params ControlInfo[] controls)
    {
        var run = new Run(assist: new Down(), data: V2);
        var speech = new FakeSpeechSource(new ScriptedClock(10_000)).Parse(line);
        return (await run.Pipeline.ProcessAllAsync(speech, Chrome with { Controls = controls })).Single().intent!;
    }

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
    [InlineData("Hyperlink", ControlPattern.Invoke)]
    [InlineData("Button", ControlPattern.Invoke)]
    [InlineData("TabItem", ControlPattern.SelectionItem)]
    [InlineData("TreeItem", ControlPattern.SelectionItem)]
    [InlineData("ListItem", ControlPattern.SelectionItem)]
    [InlineData("MenuItem", ControlPattern.Invoke)]
    public async Task Going_to_something_to_press_presses_it(string type, ControlPattern pattern)
    {
        var intent = await Say("go to downloads | 0.9", Control("Downloads", type, pattern));
        Assert.Equal((IntentKind.Command, IntentAction.Invoke, "Downloads"), (intent.Kind, intent.Action, intent.Target?.Name));
    }

    [Theory]
    [InlineData("go to search | 0.9", "Search", "Edit", ControlPattern.Value)]           // a box gets the cursor
    [InlineData("go to country | 0.9", "Country", "ComboBox", ControlPattern.ExpandCollapse)]
    [InlineData("go to bluetooth | 0.9", "Bluetooth", "Button", ControlPattern.Toggle)]  // and a switch is not flipped by going to it
    [InlineData("focus downloads | 0.9", "Downloads", "Hyperlink", ControlPattern.Invoke)]
    public async Task What_is_not_pressed_gets_the_cursor(string line, string name, string type, ControlPattern pattern)
    {
        var intent = await Say(line, Control(name, type, pattern));
        Assert.Equal((IntentKind.Command, IntentAction.Focus, name), (intent.Kind, intent.Action, intent.Target?.Name));
    }

    [Theory]
    [InlineData("check updates | 0.9", "on")]
    [InlineData("tick the updates box | 0.9", "on")] // "tick" was asked about as a misheard "click"
    [InlineData("uncheck updates | 0.9", "off")]
    [InlineData("untick updates | 0.9", "off")]
    [InlineData("toggle updates | 0.9", null)]
    [InlineData("click updates | 0.9", null)]
    public async Task Ticking_a_box_that_is_ticked_leaves_it_so(string line, string? state)
    {
        var intent = await Say(line, Control("Updates", "CheckBox", ControlPattern.Toggle));
        Assert.Equal((IntentKind.Command, IntentAction.Toggle, "Updates", state), (intent.Kind, intent.Action, intent.Target?.Name, intent.Args["state"]?.GetValue<string>()));
        ContractSchema.AssertValid(intent);
    }

    [Theory]
    [InlineData("check sport | 0.9")]
    [InlineData("check the sport link | 0.9")]
    [InlineData("tick sport | 0.9")]
    public async Task Checking_a_link_presses_it(string line)
    {
        var intent = await Say(line, Control("Sport", "Hyperlink", ControlPattern.Invoke));
        Assert.Equal((IntentKind.Command, IntentAction.Invoke, "Sport"), (intent.Kind, intent.Action, intent.Target?.Name));
    }

    [Fact]
    public async Task A_link_with_that_name_goes_before_the_website()
    {
        var intent = await Say("go to youtube | 0.9", Control("YouTube", "Hyperlink", ControlPattern.Invoke));
        Assert.Equal((IntentAction.Invoke, "YouTube"), (intent.Action, intent.Target?.Name));
    }

    [Theory]
    [InlineData("Text")]
    [InlineData("Document")]
    [InlineData("Image")]
    public async Task A_title_with_that_name_is_nothing_to_go_to(string type)
    {
        var intent = await Say("go to youtube | 0.9", Control("YouTube", type));
        Assert.Equal("youtube.com", intent.Args[SlmEscalation.WebArg]?.GetValue<string>());

        var other = await Say("go to checkout | 0.9", Control("Checkout", type));
        Assert.Equal((IntentKind.None, "no_control_match"), (other.Kind, other.Args["reason"]?.GetValue<string>()));
    }

    [Fact]
    public async Task Words_that_only_OCR_can_read_are_clicked_where_they_are()
    {
        var intent = await Say("go to checkout | 0.95", Control("Checkout", "Text") with { Source = "ocr", SourceConfidence = 0.95 });
        Assert.Equal((IntentAction.Invoke, "Checkout"), (intent.Action, intent.Target?.Name));
    }
}
