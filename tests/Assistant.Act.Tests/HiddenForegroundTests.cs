using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>
/// Live run, 14 Dec 2026: Copilot hides its window when it is closed and stays the foreground
/// window, hidden. The next five "close this window" went to that hidden window, each "closed" in
/// 0 ms, while the windows in view were never touched. Here a hidden window is a handle with a
/// process that is not in the fake's window list (Exists is false), as IsWindowVisible sees it.
/// </summary>
public class HiddenForegroundTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);
    private const nint Copilot = 50;

    /// <summary>Outlook (window 1) in view; Copilot's hidden window (50, copilotapp) is the foreground window.</summary>
    private static (FakePlatform Fake, FakeUiElement Hidden) CopilotHiddenInFront()
    {
        var fake = new FakePlatform();
        fake.Windows.ProcessIds[Copilot] = 500;
        fake.Windows.ProcessNames[500] = "copilotapp";
        var hidden = new FakeUiElement
        {
            Name = "Copilot", ControlType = "Window", WindowHandle = Copilot, ProcessId = 500, WindowState = WindowVisual.Normal,
        };
        fake.Tree.Windows[Copilot] = hidden;
        fake.Windows.ForegroundHandle = Copilot;
        return (fake, hidden);
    }

    private static async Task<(ActOutcome Outcome, ActContext Context)> Close(FakePlatform fake)
    {
        var context = fake.Context(Intents.Command(IntentAction.CloseWindow));
        var outcome = await new CloseWindowHandler(fake.Platform).ExecuteAsync(context, CancellationToken.None).WaitAsync(Wait);
        return (outcome, context);
    }

    private static ScreenSnapshot ReadOn(string process, string app) =>
        Screens.Outlook() with { FocusedApp = new FocusedApp(process, app, ""), FocusedField = null };

    [Fact]
    public void Seen_in_front_is_the_foreground_window_while_it_is_shown()
    {
        IWindowManager windows = new FakePlatform().Windows;

        Assert.Equal((nint)1, windows.SeenInFront());
    }

    [Fact]
    public void A_hidden_foreground_window_gives_the_frontmost_window_in_view_not_the_desktop_or_this_process()
    {
        var fake = new FakeWindowManager();
        fake.Add(3, 300, "explorer", "Program Manager", "Progman");
        fake.Add(4, Environment.ProcessId, "Assistant.Voice", "Voice Island", "HwndWrapper");
        fake.Add(2, 200, "WINWORD", "Report.docx - Word", "OpusApp");
        fake.Add(1, 100, "OUTLOOK", "Inbox - Outlook", "rctrl_renwnd32");
        fake.ProcessIds[Copilot] = 500;
        fake.ForegroundHandle = Copilot;
        IWindowManager windows = fake;

        Assert.True(FrontWindows.ForegroundIsHidden(windows));
        Assert.Equal((nint)2, windows.SeenInFront());
        Assert.Equal((nint)1, FrontWindows.Seen(windows, h => h != 2)); // Win32 also skips tool windows
    }

    [Fact]
    public void A_hidden_foreground_window_with_nothing_in_view_gives_none()
    {
        var fake = new FakeWindowManager();
        fake.Add(3, 300, "explorer", "Program Manager", "Progman");
        fake.ProcessIds[Copilot] = 500;
        fake.ForegroundHandle = Copilot;

        Assert.Equal((nint)0, ((IWindowManager)fake).SeenInFront());
    }

    [Fact]
    public async Task Close_this_window_with_copilot_hidden_in_front_closes_the_window_in_view()
    {
        // The screen was read from Outlook, the window in view (LiveScreenModel uses SeenInFront).
        var (fake, hidden) = CopilotHiddenInFront();
        fake.Window.OnClose = () => fake.Windows.Remove(1);

        var (outcome, context) = await Close(fake);

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.True(outcome.Verified);
        Assert.Equal(SayKeys.WindowClosed, outcome.Say!.Key);
        Assert.Equal(["BringToFront:1"], fake.Windows.Calls);
        Assert.Equal(["CloseWindow"], fake.Window.Calls);
        Assert.Empty(hidden.Calls);
        Assert.Contains(context.Notes, n => n.Contains("active window was hidden (copilotapp)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_window_in_view_of_another_app_than_the_intent_is_not_brought_forward()
    {
        var (fake, hidden) = CopilotHiddenInFront();
        fake.Screen = ReadOn("WINWORD.EXE", "Word");

        var (outcome, _) = await Close(fake);

        Assert.Equal(ActionStatus.Blocked, outcome.Status);
        Assert.Equal(ActionErrors.FocusChanged, outcome.Error);
        Assert.Empty(fake.Windows.Calls);
        Assert.Empty(fake.Window.Calls);
        Assert.Empty(hidden.Calls);
    }

    [Fact]
    public async Task Closing_a_window_that_is_already_hidden_is_target_gone_not_closed()
    {
        // As in the live run: the screen read was the hidden Copilot window itself.
        var (fake, hidden) = CopilotHiddenInFront();
        fake.Screen = ReadOn("copilotapp.exe", "Copilot");

        var (outcome, context) = await Close(fake);

        Assert.Equal(ActionStatus.Failed, outcome.Status);
        Assert.Equal(ActionErrors.TargetGone, outcome.Error);
        Assert.Equal("hidden", outcome.StateBefore);
        Assert.Empty(hidden.Calls);
        Assert.Empty(fake.Windows.Calls);
        Assert.Contains(context.Notes, n => n.Contains("already hidden", StringComparison.Ordinal));
    }
}
