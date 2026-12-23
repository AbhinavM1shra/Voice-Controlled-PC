using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
using Assistant.Act.Platform.Windows;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>
/// Stage 3 of the new UI, step 6 (23 Dec 2026): the program all this runs in can have a window of its own, which is used by voice
/// like any other. Its status bar and overlays still are not.
/// </summary>
public class HostProgramTests
{
    private const nint Main = 40, Bar = 41;
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);
    private static readonly InstalledApps Apps = new([new InstalledApp("Voice control", HostProgram.Shortcut, ["voice control"])]);

    /// <summary>Outlook in front, our bar over it, and our main window hidden, unless it is shown.</summary>
    private static (FakePlatform Fake, ActPlatform Platform, List<string> Asked) Ours(bool comesToTheFront = true, bool shown = false)
    {
        var fake = new FakePlatform();
        fake.Windows.Add(Bar, Environment.ProcessId, "Assistant.App", "Voice control");
        fake.Windows.Overlays = [Bar];
        var asked = new List<string>();
        if (shown) Show();
        return (fake, fake.Platform with { Host = new HostProgram("Voice control", () => { asked.Add("show"); Show(); }) }, asked);

        void Show()
        {
            fake.Windows.Add(Main, Environment.ProcessId, "Assistant.App", "Voice control");
            if (comesToTheFront) fake.Windows.ForegroundHandle = Main;
        }
    }

    private static async Task<ActOutcome> Run(FakePlatform fake, IActionHandler handler, IntentAction action, string app = "voice control") =>
        await handler.ExecuteAsync(fake.Context(Intents.Command(action, args: new JsonObject { ["app"] = app })), CancellationToken.None).WaitAsync(Wait);

    [Theory]
    [InlineData(IntentAction.OpenApp)]
    [InlineData(IntentAction.SwitchApp)]
    public async Task Open_asks_the_program_to_show_its_hidden_window(IntentAction action)
    {
        var (fake, platform, asked) = Ours();
        // Another app's window with the same words must not be taken for it.
        fake.Windows.Add(60, 600, "chrome", "voice control - Search");
        var outcome = await Run(fake, action == IntentAction.OpenApp ? new OpenAppHandler(platform, Apps) : new SwitchAppHandler(platform, Apps), action);
        Assert.Equal((ActionStatus.Done, true, SayKeys.AppSwitched), (outcome.Status, outcome.Verified, outcome.Say!.Key));
        Assert.Equal(["show"], asked);
        Assert.Equal(Main, fake.Windows.ForegroundHandle);
        Assert.Empty(fake.Launcher.Started);
    }

    [Fact]
    public async Task When_windows_keeps_it_behind_it_is_brought_to_the_front()
    {
        var (fake, platform, _) = Ours(comesToTheFront: false);
        var outcome = await Run(fake, new OpenAppHandler(platform, Apps), IntentAction.OpenApp);
        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Contains($"BringToFront:{Main}", fake.Windows.Calls);
    }

    [Fact]
    public async Task In_front_already_there_is_nothing_to_do()
    {
        var (fake, platform, asked) = Ours(shown: true);
        Assert.Equal(ActionStatus.Already, (await Run(fake, new OpenAppHandler(platform, Apps), IntentAction.OpenApp)).Status);
        Assert.Empty(asked);
        // The bar is not the window that was asked for.
        fake.Windows.ForegroundHandle = Bar;
        fake.Windows.Remove(Main);
        Assert.Equal(ActionStatus.Done, (await Run(fake, new OpenAppHandler(platform, Apps), IntentAction.OpenApp)).Status);
        Assert.Equal(["show"], asked);
    }

    [Fact]
    public void Our_window_can_be_the_one_in_view_and_the_bar_never_is()
    {
        var (fake, _, _) = Ours(shown: true);
        var windows = (IWindowManager)fake.Windows;
        fake.Windows.ProcessIds[70] = 700; // a window that is hidden and still the active one
        fake.Windows.ForegroundHandle = 70;
        fake.Windows.Windows.RemoveAll(w => w.ProcessId != Environment.ProcessId);
        Assert.Equal(Main, windows.SeenInFront());
        fake.Windows.Overlays = null; // the console: every window of this process is an overlay
        Assert.Equal((nint)0, windows.SeenInFront());
    }

    [Fact]
    public async Task Our_own_password_boxes_are_never_filled_in()
    {
        var (fake, platform, _) = Ours(shown: true);
        fake.Screen = Screens.Outlook(field: new FocusedField("Password", "Edit", FieldKind.PlainText, IsPassword: true)) with { FocusedApp = new FocusedApp("Assistant.App.exe", "Voice control", "Voice control") };
        var context = fake.Context(Intents.Command(IntentAction.TypeText, args: new JsonObject { ["text"] = "secret" }));
        var outcome = await new TypeTextHandler(platform).ExecuteAsync(context, CancellationToken.None).WaitAsync(Wait);
        Assert.Equal((ActionStatus.Blocked, ActionErrors.NotEnabled), (outcome.Status, outcome.Error));
        Assert.Empty(fake.Input.Typed);
    }

    [Fact]
    public void What_the_program_says_about_its_window_is_read_like_what_ui_automation_says()
    {
        HostControl Control(string name, string type, bool offscreen = false, ControlPattern? pattern = null, params HostControl[] inside) =>
            new(name, type, "", [1, 2, 3, 4], pattern is { } p ? [p] : [], Enabled: true, offscreen, IsPassword: false, inside);
        var window = Control("Voice control", "Window", inside:
        [
            Control("", "Pane", inside: [Control("Hands-free", "CheckBox", pattern: ControlPattern.Toggle) with { Toggled = true }, Control("Below", "Button", offscreen: true, ControlPattern.Invoke)]),
            Control("Words", "Text", offscreen: true),
            Control("", "Button", pattern: ControlPattern.Invoke),
        ]);
        var unnamed = new List<ScreenReading.SeenControl>();
        // The window itself and what has no name are left out; what can't be seen only when it is asked for, but words always count.
        Assert.Equal(["Hands-free", "Words"], ScreenReading.Seen(window, offscreenToo: false, unnamed).Select(c => c.Name));
        Assert.Equal("checked", ScreenReading.Seen(window, offscreenToo: false)[0].State);
        Assert.Equal("Button", Assert.Single(unnamed).ControlType);
        Assert.Equal(["Hands-free", "Below", "Words"], ScreenReading.Seen(window, offscreenToo: true).Select(c => c.Name));
    }
}
