using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>28 Dec 2026: args.window, the title of the window that is meant, where the app has several.</summary>
public class WindowByTitleTests
{
    private static async Task<(ActOutcome Outcome, FakePlatform Fake)> Go(IntentAction action, string app, string? title, params string[] chrome)
    {
        var fake = new FakePlatform();
        var args = new JsonObject { ["app"] = app };
        if (title is not null) args[OpenWindow.Arg] = title;
        fake.Windows.Add(20, 400, "Weather", "Weather");
        for (var i = 0; i < chrome.Length; i++) fake.Windows.Add(10 + i, 300, "chrome", chrome[i], "Chrome_WidgetWin_1");
        var installed = new InstalledApps([new InstalledApp("Google Chrome", "chrome.lnk", ["chrome"])]);
        IActionHandler handler = action == IntentAction.OpenApp ? new OpenAppHandler(fake.Platform, installed) : new SwitchAppHandler(fake.Platform, installed);
        return (await handler.ExecuteAsync(fake.Context(Intents.Command(action, args: args)), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)), fake);
    }

    [Theory]
    [InlineData("Quarterly report", 11)]
    [InlineData("Quarterly report for the board meeting…", 12)] // a long title as the snapshot cuts it
    [InlineData("quarterly REPORT", 11)]
    [InlineData("(1) BBC News", 10)]                             // it counts something else by now
    [InlineData("board meeting on Monday", 12)]                  // it says something more in front of it by now, such as "(1) "
    [InlineData("Weather", 13)]                                  // not the app of that name, which was used last
    [InlineData(null, 10)]
    public async Task That_very_window_comes_to_the_front(string? title, int window)
    {
        foreach (var action in new[] { IntentAction.SwitchApp, IntentAction.OpenApp })
        {
            var (outcome, fake) = await Go(action, "google chrome", title,
                "BBC News - Google Chrome", "Quarterly report - Google Chrome", "Quarterly report for the board meeting on Monday - Google Chrome", "Weather - Google Chrome");
            Assert.Equal(ActionStatus.Done, outcome.Status);
            Assert.Equal((nint)window, fake.Windows.ForegroundHandle);
            Assert.Empty(fake.Launcher.Started);
        }
    }

    [Fact]
    public async Task A_window_that_is_gone_is_not_replaced_by_another_one_of_the_app()
    {
        foreach (var action in new[] { IntentAction.SwitchApp, IntentAction.OpenApp })
        {
            var (outcome, fake) = await Go(action, "google chrome", "Quarterly report", "BBC News - Google Chrome", "Weather - Google Chrome");
            Assert.Equal(ActionErrors.AppNotFound, outcome.Error);
            Assert.Equal((nint)1, fake.Windows.ForegroundHandle);
            Assert.Empty(fake.Launcher.Started);
        }
    }

    [Fact]
    public async Task The_only_window_of_the_app_has_a_new_title_now()
    {
        var (outcome, fake) = await Go(IntentAction.SwitchApp, "google chrome", "Quarterly report", "Budget - Google Chrome");
        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal((nint)10, fake.Windows.ForegroundHandle);
    }
}
