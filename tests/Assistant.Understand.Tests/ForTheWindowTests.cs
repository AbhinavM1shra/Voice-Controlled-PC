using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// 28 Dec 2026: right after the start the app's own console is in front, and everything said for a window was refused. The words now
/// go to the window behind it, so it has to be known, without the model, which words are for a window.
/// </summary>
public class ForTheWindowTests
{
    private static readonly ScreenSnapshot Console = new()
    {
        TMs = 10_000, SnapshotId = 7, FocusedApp = new("WindowsTerminal.exe", "Windows Terminal", "Windows PowerShell"), FocusedField = null,
        ListState = ListState.None, Controls = [], OpenWindows = [new OpenWindow("Windows Terminal", "Windows PowerShell"), new OpenWindow("Google Chrome", "News - Google Chrome")],
    };

    private static bool ForTheWindow(string line, Run? run = null) =>
        (run ?? new Run(assist: new FakeAssist(_ => null), data: Run.WithSites)).Pipeline.IsForTheWindow(new FakeSpeechSource(new ScriptedClock(10_000)).Parse(line), Console,
            (action, args) => action is not (IntentAction.OpenApp or IntentAction.SwitchApp or IntentAction.SystemSet or IntentAction.Stop) && args["keys"]?[0]?.ToString() != "win");

    [Theory]
    [InlineData("scroll down | 0.9")]
    [InlineData("click file | 0.9")]                    // named by its grammar, though the console has no File
    [InlineData("go back | 0.9")]
    [InlineData("close this window | 0.9")]
    [InlineData("type hello | 0.9")]
    [InlineData("next tab | 0.9")]                      // only the model reads it here; a browser is behind
    [InlineData("make the text bigger | 0.9")]
    [InlineData("can you scroll down a bit more | 0.9")]
    public void Words_for_a_window(string line) => Assert.True(ForTheWindow(line));

    [Theory]
    [InlineData("open notepad | 0.9")]
    [InlineData("switch to chrome | 0.9")]
    [InlineData("volume up | 0.9")]
    [InlineData("show desktop | 0.9")]
    [InlineData("what can i say | 0.9")]                // the bar's own help
    [InlineData("switch to news | 0.9")]                // the title of the window behind, which comes to the front by it
    [InlineData("google the weather in pune | 0.9")]    // opens the browser itself
    [InlineData("open youtube | 0.9")]
    [InlineData("what is the capital of france | 0.9")]
    [InlineData("hello | 0.9")]
    [InlineData("scroll down | 0.2")]
    public void Words_for_none(string line) => Assert.False(ForTheWindow(line));

    [Fact]
    public void Asleep_nothing_is()
    {
        var run = new Run(assist: new FakeAssist(_ => null), data: Run.WithSites);
        run.Say("go to sleep | 0.95");
        Assert.False(ForTheWindow("scroll down | 0.9", run));
    }
}
