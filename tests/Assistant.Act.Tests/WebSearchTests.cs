using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>23 Dec 2026 (act.one_step_search): the browser, a new tab, the words and Enter in one step.</summary>
public class WebSearchTests
{
    /// <summary>Edge behind Outlook. Ctrl+T gives a new tab with the cursor in the address bar; Enter loads a page.</summary>
    private sealed class Edge
    {
        public FakePlatform Fake { get; } = new();
        public FakeUiElement AddressBar { get; } = new() { Name = "Address and search bar", ControlType = "Edit" };
        public FakeUiElement Page { get; } = new() { Name = "Weather", ControlType = "Document" };
        public bool TabTakesCursor { get; set; } = true;
        public bool CtrlLWorks { get; set; } = true;

        public Edge(bool inFront = true)
        {
            Title("Weather - Microsoft Edge");
            if (inFront) Fake.Windows.ForegroundHandle = 5;
            Fake.Tree.Focused = Page;
            Fake.Screen = Fake.Screen with { FocusedApp = new FocusedApp(inFront ? "msedge.exe" : "OUTLOOK.EXE", inFront ? "Edge" : "Outlook", "") };
            Fake.Input.OnPress = chord =>
            {
                switch (string.Join('+', chord))
                {
                    case "Ctrl+T":
                        Title("New tab - Microsoft Edge");
                        if (TabTakesCursor) Fake.Tree.Focused = AddressBar;
                        break;
                    case "Ctrl+L" when CtrlLWorks:
                        Fake.Tree.Focused = AddressBar;
                        break;
                    case "Enter":
                        Title("cheap flights - Search - Microsoft Edge");
                        break;
                }
            };
        }

        private void Title(string title)
        {
            Fake.Windows.Remove(5);
            Fake.Windows.Add(5, 500, "msedge", title, "Chrome_WidgetWin_1");
        }

        public async Task<(ActOutcome Outcome, ActContext Context)> Search(string? app = null, bool newTab = true)
        {
            var args = new JsonObject { ["web"] = "cheap flights", ["new_tab"] = newTab };
            if (app is not null) args["app"] = app;
            var context = Fake.Context(Intents.Command(IntentAction.Open, args: args));
            return (await new OpenHandler(Fake.Platform, InstalledApps.None).ExecuteAsync(context, default), context);
        }
    }

    [Fact]
    public async Task From_another_app_the_browser_is_brought_up_and_searched()
    {
        var edge = new Edge(inFront: false);
        var (outcome, context) = await edge.Search("edge");

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.True(outcome.Verified);
        Assert.Equal(SayKeys.WebSearched, outcome.Say!.Key);
        Assert.Equal(["Ctrl+T", "Delete", "Enter"], edge.Fake.Input.Pressed);
        Assert.Equal(["cheap flights"], edge.Fake.Input.Typed);
        Assert.Equal("msedge", context.InFront!.Process); // the plan's later steps are for the browser
    }

    [Fact]
    public async Task In_the_tab_in_front_it_uses_the_address_bar()
    {
        var edge = new Edge();
        var (outcome, _) = await edge.Search(newTab: false);

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal(["Ctrl+L", "Delete", "Enter"], edge.Fake.Input.Pressed);
    }

    [Fact]
    public async Task A_new_tab_that_leaves_the_cursor_elsewhere_gets_ctrl_l()
    {
        var edge = new Edge { TabTakesCursor = false };
        var (outcome, _) = await edge.Search();

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal(["Ctrl+T", "Ctrl+L", "Delete", "Enter"], edge.Fake.Input.Pressed);
    }

    [Fact]
    public async Task When_the_address_bar_never_has_the_cursor_nothing_is_typed()
    {
        var edge = new Edge { TabTakesCursor = false, CtrlLWorks = false };
        var (outcome, _) = await edge.Search();

        Assert.Equal(ActionStatus.Failed, outcome.Status);
        Assert.Equal(ActionErrors.FieldNotFocused, outcome.Error);
        Assert.Empty(edge.Fake.Input.Typed);
        Assert.DoesNotContain("Enter", edge.Fake.Input.Pressed);
    }

    [Fact]
    public async Task With_no_browser_in_front_and_none_named_nothing_is_pressed()
    {
        var edge = new Edge(inFront: false);
        var (outcome, _) = await edge.Search();

        Assert.Equal(ActionStatus.Blocked, outcome.Status);
        Assert.Empty(edge.Fake.Input.Pressed);
        Assert.Empty(edge.Fake.Input.Typed);
    }

    [Fact]
    public async Task A_held_key_blocks_it()
    {
        var edge = new Edge();
        edge.Fake.Input.Held = () => ["ctrl"];
        var (outcome, _) = await edge.Search();

        Assert.Equal(ActionErrors.KeysHeld, outcome.Error);
        Assert.Empty(edge.Fake.Input.Pressed);
    }
}
