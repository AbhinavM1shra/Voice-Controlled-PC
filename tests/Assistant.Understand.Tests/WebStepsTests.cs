using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>27 Dec 2026: 17:11:43, a search that was typed and not sent; 17:11:07, a plan for Chrome that began with a new tab in the app in front.</summary>
public class WebStepsTests
{
    private static ScreenSnapshot Screen(FakeApp app, bool searchBox = false, params string[] open)
    {
        var screen = new FakeScreenModel(new ScriptedClock(9_000), app).Current;
        var controls = screen.Controls.Where(c => !c.Name.Contains("search", StringComparison.OrdinalIgnoreCase) || c.Name.Contains("address", StringComparison.OrdinalIgnoreCase)).ToList();
        if (searchBox) controls.Add(new ControlInfo("c90", "Search for products, brands and more", "Edit", "", [100, 100, 600, 40], [ControlPattern.Value], true) { Landmark = "content" });
        return screen with { Controls = controls, OpenApps = open.Length > 0 ? open : screen.OpenApps };
    }

    private static PlannedStep Key(string keys) => new(SlmPlanner.PressKeys, new() { ["keys"] = keys });
    private static PlannedStep Type(string text) => new(SlmPlanner.TypeText, new() { ["text"] = text });
    private static PlannedStep Search(string words) => new(SlmPlanner.SearchPage, new() { ["query"] = words });

    private static string Plan(string heard, ScreenSnapshot screen, params PlannedStep[] steps) => string.Join("; ", SlmPlanner.KeepSaid(steps, heard, out _, screen: screen).Select(SlmPlanner.Describe));

    [Theory]
    [InlineData("search for smartphones here", "ctrl+l", true, "search for “smartphones”")] // the shop's own box
    [InlineData("search for smartphones here", "ctrl+f", true, "search for “smartphones”")]
    [InlineData("search for smartphones", "ctrl+l", false, "press Ctrl+L; type “smartphones”; press Enter")]
    [InlineData("search google for smartphones", "ctrl+l", true, "press Ctrl+L; type “smartphones”; press Enter")]
    [InlineData("look up smartphones", "ctrl+t", true, "press Ctrl+T; type “smartphones”; press Enter")]
    [InlineData("find smartphones on this page", "ctrl+f", true, "press Ctrl+F; type “smartphones”")] // it is found while it is typed
    [InlineData("search this page for smartphones", "ctrl+f", true, "press Ctrl+F; type “smartphones”")]
    [InlineData("type smartphones into the search box", "ctrl+l", true, "press Ctrl+L; type “smartphones”")]
    public void A_search_is_sent(string heard, string keys, bool box, string steps) =>
        Assert.Equal(steps, Plan(heard, Screen(FakeApp.Chrome, box), Key(keys), Type("smartphones")));

    [Fact]
    public void In_a_search_box_that_was_clicked_too()
    {
        var focus = new PlannedStep(SlmPlanner.FocusField, new() { ["name"] = "Search for products, brands and more" });
        Assert.EndsWith("; type “smartphones”; press Enter", Plan("search for smartphones", Screen(FakeApp.Chrome, true), focus, Type("smartphones")));
        // Sent already: nothing is added.
        Assert.Equal("press Ctrl+L; type “smartphones”; press Enter", Plan("search for smartphones", Screen(FakeApp.Chrome), Key("ctrl+l"), Type("smartphones"), Key("enter")));
    }

    [Theory]
    [InlineData("open a new tab in chrome and search for smartphones", "chrome")]
    [InlineData("open a new tab in edge and search for smartphones", "edge")]
    public void With_another_app_in_front_the_browser_comes_first(string heard, string browser)
    {
        var plan = Plan(heard, Screen(FakeApp.Outlook), Key("ctrl+t"), Search("smartphones"));
        Assert.StartsWith($"open {browser}; press Ctrl+T; ", plan);
        Assert.StartsWith("press Ctrl+T; ", Plan(heard, Screen(FakeApp.Chrome), Key("ctrl+t"), Search("smartphones")));
    }

    [Fact]
    public void The_browser_that_is_open_when_none_was_named()
    {
        Assert.StartsWith("open Google Chrome; ", Plan("search for smartphones", Screen(FakeApp.Outlook, false, "Outlook", "Google Chrome"), Search("smartphones")));
        // The app in front has a search box of its own.
        Assert.Equal("search for “smartphones”", Plan("search for smartphones", Screen(FakeApp.Outlook, true, "Outlook", "Google Chrome"), Search("smartphones")));
        // Neither open nor named: as before.
        Assert.Equal("search for “smartphones”", Plan("search for smartphones", Screen(FakeApp.Outlook, false, "Outlook"), Search("smartphones")));
        // A new tab in a program that has tabs.
        Assert.Equal("press Ctrl+T", Plan("open a new tab please", Screen(FakeApp.Outlook, false, "Outlook", "Google Chrome"), Key("ctrl+t")));
    }
}
