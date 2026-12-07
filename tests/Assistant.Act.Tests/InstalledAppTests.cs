using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>
/// Block 10 with Block 12's app index: open_app and switch_app also know installed apps by their
/// Start-menu shortcut, for apps the app table does not list ("open spotify").
/// </summary>
public class InstalledAppTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    private const string SpotifyLink = @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Spotify.lnk";
    private const string CodeLink = @"C:\Users\me\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Visual Studio Code.lnk";

    private static readonly InstalledApps Apps = new([
        new InstalledApp("Spotify", SpotifyLink, ["spotify"]),
        new InstalledApp("Visual Studio Code", CodeLink, ["visual studio code", "vs code"]),
    ]);

    private static async Task<ActOutcome> Run(FakePlatform fake, IActionHandler handler, IntentAction action, string app)
    {
        var context = fake.Context(Intents.Command(action, args: new JsonObject { ["app"] = app }));
        return await handler.ExecuteAsync(context, CancellationToken.None).WaitAsync(Wait);
    }

    private static string App(ActOutcome outcome) => outcome.Say!.Args["app"]!.GetValue<string>();

    [Fact]
    public async Task Open_starts_the_shortcut_and_waits_for_a_new_window()
    {
        var fake = new FakePlatform();
        fake.Launcher.OnStart = _ => fake.Windows.Add(7, 700, "Spotify", "Spotify Premium", "Chrome_WidgetWin_1");

        var outcome = await Run(fake, new OpenAppHandler(fake.Platform, Apps), IntentAction.OpenApp, "Spotify");

        Assert.Equal([SpotifyLink], fake.Launcher.Started);
        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.True(outcome.Verified);
        Assert.Equal(SayKeys.AppOpened, outcome.Say!.Key);
        Assert.Equal("Spotify", App(outcome));
    }

    [Fact]
    public async Task Any_alias_finds_it()
    {
        var fake = new FakePlatform();
        fake.Launcher.OnStart = _ => fake.Windows.Add(8, 800, "Code", "Welcome - Visual Studio Code", "Chrome_WidgetWin_1");

        var outcome = await Run(fake, new OpenAppHandler(fake.Platform, Apps), IntentAction.OpenApp, "vs  code");

        Assert.Equal([CodeLink], fake.Launcher.Started);
        Assert.Equal("Visual Studio Code", App(outcome));
    }

    [Fact]
    public async Task Already_open_switches_instead_of_starting_another()
    {
        var fake = new FakePlatform();
        fake.Windows.Add(7, 700, "Spotify", "Spotify Premium", "Chrome_WidgetWin_1");

        var outcome = await Run(fake, new OpenAppHandler(fake.Platform, Apps), IntentAction.OpenApp, "spotify");

        Assert.Empty(fake.Launcher.Started);
        Assert.Equal(SayKeys.AppSwitched, outcome.Say!.Key);
    }

    [Fact]
    public async Task The_app_table_comes_first()
    {
        var fake = new FakePlatform();
        fake.Launcher.OnStart = _ => fake.Windows.Add(5, 500, "Notepad", "Untitled - Notepad", "Notepad");
        var withNotepadLink = new InstalledApps([new InstalledApp("Notepad", @"C:\x\Notepad.lnk", ["notepad"])]);

        await Run(fake, new OpenAppHandler(fake.Platform, withNotepadLink), IntentAction.OpenApp, "notepad");

        Assert.Equal(["notepad.exe"], fake.Launcher.Started);
    }

    [Fact]
    public async Task No_window_is_app_didnt_open_and_no_index_is_app_not_found()
    {
        var fake = new FakePlatform();

        var silent = await Run(fake, new OpenAppHandler(fake.Platform, Apps), IntentAction.OpenApp, "spotify");
        Assert.Equal(ActionErrors.AppDidntOpen, silent.Error);

        var other = new FakePlatform();
        var unknown = await Run(other, new OpenAppHandler(other.Platform), IntentAction.OpenApp, "spotify");
        Assert.Equal(ActionErrors.AppNotFound, unknown.Error);
    }

    [Fact]
    public async Task Switch_finds_the_window_by_display_name()
    {
        var fake = new FakePlatform();
        fake.Windows.Add(8, 800, "Code", "AppHandlers.cs - voice - Visual Studio Code", "Chrome_WidgetWin_1");

        var outcome = await Run(fake, new SwitchAppHandler(fake.Platform, Apps), IntentAction.SwitchApp, "vs code");

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal("Visual Studio Code", App(outcome));
        Assert.Equal((nint)8, fake.Windows.Foreground());
    }

    [Fact]
    public void The_handler_set_passes_the_index_on()
    {
        var fake = new FakePlatform();
        var set = HandlerSet.Create(fake.Platform, Apps);
        Assert.IsType<OpenAppHandler>(set[IntentAction.OpenApp]);
        Assert.Equal(2, Apps.Count);
        Assert.Equal("Spotify", Apps.Find("SPOTIFY")!.Name);
        Assert.Null(Apps.Find("slack"));
    }
}
