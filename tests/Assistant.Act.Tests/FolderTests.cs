using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Safety;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>29 Dec 2026: "open downloads" opens the folder, and "switch to spotify" opens it when it has no window.</summary>
public sealed class FolderTests
{
    private const string Explorer = "CabinetWClass";
    private static readonly InstalledApps Apps = new([new InstalledApp("Spotify", "spotify.lnk", ["spotify"]), new InstalledApp("Music", "music.lnk", ["music"])]);

    private static async Task<ActOutcome> Open(FakePlatform fake, string name, InstalledApps? apps = null) =>
        await new OpenAppHandler(fake.Platform, apps).ExecuteAsync(fake.Context(Intents.Command(IntentAction.OpenApp, args: new JsonObject { ["app"] = name })), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

    private static Intent Switch(string app, bool orOpen) =>
        Intents.Command(IntentAction.SwitchApp, args: orOpen ? new JsonObject { ["app"] = app, [SwitchAppHandler.OrOpenArg] = true } : new JsonObject { ["app"] = app });

    [Theory]
    [InlineData("downloads", "Downloads", "shell:Downloads")]
    [InlineData("my downloads folder", "Downloads", "shell:Downloads")]
    [InlineData("the download folder", "Downloads", "shell:Downloads")]
    [InlineData("My Documents", "Documents", "shell:Personal")]
    [InlineData("pictures", "Pictures", "shell:My Pictures")]
    [InlineData("videos", "Videos", "shell:My Video")]
    [InlineData("recycle bin", "Recycle Bin", "shell:RecycleBinFolder")]
    [InlineData("my computer", "This PC", "shell:MyComputerFolder")]
    [InlineData("this pc", "This PC", "shell:MyComputerFolder")]
    public async Task A_folder_everybody_has_opens(string said, string name, string place)
    {
        var fake = new FakePlatform();
        fake.Launcher.OnStart = _ => { fake.Windows.Add(6, 800, "explorer", $"{name} - File Explorer", Explorer); fake.Windows.ForegroundHandle = 6; };

        var outcome = await Open(fake, said);

        Assert.Equal([place], fake.Launcher.Started);
        Assert.Equal((ActionStatus.Done, name), (outcome.Status, outcome.Say!.Args["app"]!.GetValue<string>()));
    }

    [Theory]
    [InlineData("picture")]
    [InlineData("document")]
    [InlineData("my")]
    [InlineData("the folder")]
    [InlineData("holiday folder")]
    public async Task Other_words_are_no_folder(string said)
    {
        var fake = new FakePlatform();
        Assert.Equal(ActionErrors.AppNotFound, (await Open(fake, said)).Error);
        Assert.Empty(fake.Launcher.Started);
    }

    [Fact]
    public async Task One_that_is_open_already_comes_to_the_front()
    {
        var fake = new FakePlatform();
        fake.Windows.Add(5, 800, "explorer", "Documents - File Explorer", Explorer);
        fake.Windows.Add(6, 800, "explorer", "Downloads and 2 more tabs - File Explorer", Explorer);
        fake.Windows.Add(7, 300, "chrome", "Downloads", "Chrome_WidgetWin_1");

        await Open(fake, "downloads");

        Assert.Empty(fake.Launcher.Started);
        Assert.Equal(6, fake.Windows.ForegroundHandle);
    }

    [Fact]
    public async Task It_may_open_as_a_tab_of_a_window_that_was_there_or_have_another_name()
    {
        var tab = new FakePlatform();
        tab.Windows.Add(5, 800, "explorer", "Documents - File Explorer", Explorer);
        tab.Launcher.OnStart = _ => { tab.Windows.Remove(5); tab.Windows.Add(5, 800, "explorer", "Downloads and 1 more tab - File Explorer", Explorer); tab.Windows.ForegroundHandle = 5; };
        Assert.Equal(ActionStatus.Done, (await Open(tab, "downloads")).Status);

        var german = new FakePlatform();
        german.Windows.Add(5, 800, "explorer", "Dokumente", Explorer);
        german.Launcher.OnStart = _ => { german.Windows.Add(6, 800, "explorer", "Bilder", Explorer); german.Windows.ForegroundHandle = 6; };
        Assert.Equal(ActionStatus.Done, (await Open(german, "pictures")).Status);
    }

    [Fact]
    public async Task An_installed_app_of_that_name_goes_first()
    {
        var fake = new FakePlatform();
        fake.Launcher.OnStart = _ => { fake.Windows.Add(6, 800, "music", "Music", "Music"); fake.Windows.ForegroundHandle = 6; };
        await Open(fake, "music", Apps);
        Assert.Equal(["music.lnk"], fake.Launcher.Started);
    }

    [Fact]
    public async Task Switching_to_an_app_without_a_window_opens_it_when_the_words_were_that()
    {
        var fake = new FakePlatform();
        fake.Launcher.OnStart = _ => { fake.Windows.Add(9, 900, "Spotify", "Spotify Premium", "Chrome_WidgetWin_1"); fake.Windows.ForegroundHandle = 9; };
        var handler = new SwitchAppHandler(fake.Platform, Apps);

        var toClose = await handler.ExecuteAsync(fake.Context(Switch("spotify", orOpen: false)), CancellationToken.None);
        Assert.Equal(ActionErrors.AppNotFound, toClose.Error);
        Assert.Empty(fake.Launcher.Started);

        var said = await handler.ExecuteAsync(fake.Context(Switch("spotify", orOpen: true)), CancellationToken.None);
        Assert.Equal(ActionStatus.Done, said.Status);
        Assert.Equal(["spotify.lnk"], fake.Launcher.Started);

        await handler.ExecuteAsync(fake.Context(Switch("spotify", orOpen: true)), CancellationToken.None); // it is open now
        Assert.Single(fake.Launcher.Started);
    }

    [Fact]
    public void Opening_it_gets_the_time_that_takes()
    {
        var options = new ExecutorOptions();
        Assert.Equal(options.OpenAppTimeout, options.TimeoutFor(Switch("spotify", orOpen: true)));
        Assert.Equal(options.ActionTimeout, options.TimeoutFor(Switch("spotify", orOpen: false)));
    }

    [Fact]
    public async Task Zooming_uses_the_number_pads_keys_and_locking_the_pc_asks_first()
    {
        var fake = new FakePlatform();
        var zoom = Intents.Command(IntentAction.PressKeys, args: new JsonObject { ["keys"] = new JsonArray("ctrl", "plus") });
        await new PressKeysHandler(fake.Platform).ExecuteAsync(fake.Context(zoom), CancellationToken.None);
        Assert.Equal(["Ctrl+Plus"], fake.Input.Pressed);

        var gate = new SafetyGate(new SafetyOptions());
        Assert.True(gate.IsRiskyChord(Intents.Command(IntentAction.PressKeys, args: new JsonObject { ["keys"] = new JsonArray("win", "l") })));
        Assert.False(gate.IsRiskyChord(zoom));
    }

    [Theory]
    [InlineData("shift", "period", "Shift+Period")] // YouTube plays faster
    [InlineData("shift", "comma", "Shift+Comma")]
    [InlineData("ctrl", "slash", "Ctrl+Slash")] // VS Code comments a line out
    public async Task Signs_can_be_pressed_with_a_key_held(string held, string sign, string pressed)
    {
        var fake = new FakePlatform();
        await new PressKeysHandler(fake.Platform).ExecuteAsync(fake.Context(Intents.Command(IntentAction.PressKeys, args: new JsonObject { ["keys"] = new JsonArray(held, sign) })), CancellationToken.None);
        Assert.Equal([pressed], fake.Input.Pressed);
    }
}
