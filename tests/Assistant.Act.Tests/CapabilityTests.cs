using System.Text.Json.Nodes;
using Assistant.Act.Capabilities;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>Phase 2 (10 Dec 2026): the capability registry, value parsing, the system_get / system_set / open handlers, and packaged-app frames.</summary>
public class CapabilityTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    /// <summary>A capability held in memory. <see cref="Sticks"/> false: a set that does not show in the read-back.</summary>
    private sealed class Fake(CapabilityInfo info, SystemValue? value) : ISystemCapability
    {
        public CapabilityInfo Info { get; } = info;
        public SystemValue? Value { get; private set; } = value;
        public bool Sticks { get; set; } = true;
        public bool Readable { get; set; } = true;
        public List<SystemValue> Sets { get; } = [];
        public int Lowered { get; private set; }

        public SystemValue? Read() => Readable ? Value : null;

        public void Set(SystemValue value)
        {
            Sets.Add(value);
            if (Sticks && Info.Kind != CapabilityKind.Action) Value = value;
        }

        public void Lower(SystemValue value)
        {
            Lowered++;
            Set(value);
        }
    }

    private static Fake Volume(int percent = 40) => new(new("volume", "Speaker volume", ["volume to 50"], CapabilityKind.Percent), SystemValue.Of(percent));
    private static Fake DarkMode(bool on = false) => new(new("dark_mode", "Dark mode", ["dark mode on"], CapabilityKind.OnOff), SystemValue.Of(on));
    private static Fake Media() => new(new("media", "Media keys", ["next song"], CapabilityKind.Action, Choices: ["play_pause", "next", "previous"]), null);

    private static CapabilityRegistry Registry(params ISystemCapability[] capabilities) =>
        new(capabilities) { VerifyWait = TimeSpan.FromMilliseconds(30), VerifyPoll = TimeSpan.FromMilliseconds(5) };

    private static async Task<ActOutcome> Run(IActionHandler handler, FakePlatform fake, IntentAction action, JsonObject args) =>
        await handler.ExecuteAsync(fake.Context(Intents.Command(action, args: args)), CancellationToken.None).WaitAsync(Wait);

    private static string Arg(SayMessage? say, string name) => say!.Args[name]!.GetValue<string>();

    // ---- what can only be read (29 Dec 2026) -----------------------------------------------------

    [Theory]
    [InlineData(73, true, true, "73%, charging")]
    [InlineData(100, true, false, "100%, plugged in")]
    [InlineData(11, false, false, "11%, not charging")]
    [InlineData(null, true, true, "charging")]
    public async Task The_battery_is_read(int? percent, bool pluggedIn, bool charging, string value)
    {
        var fake = new FakePlatform();
        var battery = new BatteryCapability(() => new BatteryCapability.PowerStatus(percent, pluggedIn, charging));

        var outcome = await Run(new SystemGetHandler(fake.Platform, Registry(battery)), fake, IntentAction.SystemGet, new JsonObject { ["property"] = "battery" });

        Assert.Equal((ActionStatus.Done, SayKeys.SystemValue), (outcome.Status, outcome.Say!.Key));
        Assert.Equal(("battery", value), (Arg(outcome.Say, "property"), Arg(outcome.Say, "value")));
    }

    [Fact]
    public async Task A_pc_without_a_battery_says_that_it_cannot_be_read()
    {
        var fake = new FakePlatform();
        var outcome = await Run(new SystemGetHandler(fake.Platform, Registry(new BatteryCapability(() => null))), fake, IntentAction.SystemGet, new JsonObject { ["property"] = "battery" });
        Assert.Equal((ActionStatus.Failed, SayKeys.FailedSystem), (outcome.Status, outcome.Say!.Key));
    }

    [Fact]
    public async Task What_can_only_be_read_is_never_set()
    {
        var clock = new ClockCapability("time", "The time", "what time is it", now => now.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture), () => new DateTime(2026, 12, 29, 7, 42, 0));
        var fake = new FakePlatform();

        var read = await Run(new SystemGetHandler(fake.Platform, Registry(clock)), fake, IntentAction.SystemGet, new JsonObject { ["property"] = "time" });
        var set = await Run(new SystemSetHandler(fake.Platform, Registry(clock)), fake, IntentAction.SystemSet, new JsonObject { ["property"] = "time", ["value"] = "08:00" });

        Assert.Equal("07:42", Arg(read.Say, "value"));
        Assert.Equal((ActionStatus.Failed, ActionErrors.PatternMissing), (set.Status, set.Error));
    }

    // ---- parsing -----------------------------------------------------------------------------

    [Theory]
    [InlineData("50", 50)]
    [InlineData("50%", 50)]
    [InlineData("30 percent", 30)]
    [InlineData("fifty", 50)]
    [InlineData("seventy-five", 75)]
    [InlineData("half", 50)]
    [InlineData("max", 100)]
    [InlineData("minimum", 0)]
    [InlineData("150", 100)]
    [InlineData("0.3", 30)]
    public void Percent_reads_numbers_words_and_names(string said, int expected) =>
        Assert.Equal(expected, SystemRequest.Percent(said));

    [Theory]
    [InlineData("loud")]
    [InlineData("")]
    [InlineData("two hundred and blue")]
    public void Percent_is_null_for_anything_else(string said) => Assert.Null(SystemRequest.Percent(said));

    [Theory]
    [InlineData("+10", 10)]
    [InlineData("-20", -20)]
    [InlineData("up", 10)]
    [InlineData("down", -10)]
    [InlineData("a bit more", 5)]
    [InlineData("a lot less", -30)]
    [InlineData("down twenty", -20)]
    public void Change_reads_signed_numbers_and_words(string said, int expected) =>
        Assert.Equal(expected, SystemRequest.Change(said));

    [Theory]
    [InlineData("on", true)]
    [InlineData("Enable", true)]
    [InlineData("off", false)]
    [InlineData("false", false)]
    public void OnOff_reads_the_usual_words(string said, bool expected) => Assert.Equal(expected, SystemRequest.OnOff(said));

    [Fact]
    public void Target_is_clamped_and_relative_to_the_current_value()
    {
        var info = Volume().Info;
        Assert.Equal(100, SystemRequest.Target(info, null, JsonValue.Create("+30"), SystemValue.Of(90), out _)!.Percent);
        Assert.Equal(0, SystemRequest.Target(info, null, JsonValue.Create(-50), SystemValue.Of(20), out _)!.Percent);
        Assert.Equal(50, SystemRequest.Target(info, JsonValue.Create(50), null, null, out _)!.Percent);
    }

    [Fact]
    public void Target_explains_what_is_wrong()
    {
        Assert.Null(SystemRequest.Target(Volume().Info, JsonValue.Create("loud"), null, null, out var problem));
        Assert.Contains("0 to 100", problem);
        Assert.Null(SystemRequest.Target(Volume().Info, null, JsonValue.Create("up"), null, out problem));
        Assert.Contains("cannot be read", problem);
        Assert.Null(SystemRequest.Target(Media().Info, JsonValue.Create("rewind"), null, null, out problem));
        Assert.Contains("play_pause", problem);
    }

    [Fact]
    public void Toggle_flips_the_current_state() =>
        Assert.True(SystemRequest.Target(DarkMode().Info, JsonValue.Create("toggle"), null, SystemValue.Of(false), out _)!.On);

    [Fact]
    public void Agrees_allows_two_points_of_rounding()
    {
        Assert.True(SystemRequest.Agrees(SystemValue.Of(50), SystemValue.Of(49)));
        Assert.False(SystemRequest.Agrees(SystemValue.Of(50), SystemValue.Of(46)));
        Assert.False(SystemRequest.Agrees(SystemValue.Of(true), SystemValue.Of(false)));
        Assert.False(SystemRequest.Agrees(SystemValue.Of(50), null));
    }

    [Fact]
    public void Values_say_themselves()
    {
        Assert.Equal("50%", SystemValue.Of(50).ToString());
        Assert.Equal("on", SystemValue.Of(true).ToString());
        Assert.Equal("next", new SystemValue(Choice: "next").ToString());
    }

    // ---- registry ----------------------------------------------------------------------------

    [Fact]
    public void Registry_finds_by_name_in_any_spelling()
    {
        var registry = Registry(Volume(), DarkMode());
        Assert.Same(registry.Find("dark_mode"), registry.Find("Dark Mode"));
        Assert.Same(registry.Find("dark_mode"), registry.Find("dark-mode"));
        Assert.Null(registry.Find("wifi"));
        Assert.Equal(["dark_mode", "volume"], registry.All.Select(i => i.Name));
    }

    [Fact]
    public void Input_schemas_follow_the_kind()
    {
        Assert.Equal(100, Volume().Info.InputSchema()["maximum"]!.GetValue<int>());
        Assert.Equal(3, ((JsonArray)DarkMode().Info.InputSchema()["enum"]!).Count);
        Assert.Equal(3, ((JsonArray)Media().Info.InputSchema()["enum"]!).Count);
    }

    [Fact]
    public async Task Set_reads_back_and_verifies()
    {
        var volume = Volume(40);
        var result = await Registry(volume).SetAsync("volume", JsonValue.Create("50"), null);
        Assert.True(result.Verified);
        Assert.Equal(40, result.Before!.Percent);
        Assert.Equal(50, result.After!.Percent);
    }

    [Fact]
    public async Task Set_that_does_not_stick_is_not_verified()
    {
        var volume = Volume(40);
        volume.Sticks = false;
        var result = await Registry(volume).SetAsync("volume", JsonValue.Create(50), null);
        Assert.False(result.Verified);
        Assert.Equal(40, result.After!.Percent);
    }

    // ---- handlers ----------------------------------------------------------------------------

    [Fact]
    public async Task System_get_says_the_value()
    {
        var fake = new FakePlatform();
        var outcome = await Run(new SystemGetHandler(fake.Platform, Registry(Volume(35))), fake, IntentAction.SystemGet, new() { ["property"] = "volume" });
        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal(SayKeys.SystemValue, outcome.Say!.Key);
        Assert.Equal("35%", Arg(outcome.Say, "value"));
    }

    [Fact]
    public async Task System_get_of_an_unknown_property_fails()
    {
        var fake = new FakePlatform();
        var outcome = await Run(new SystemGetHandler(fake.Platform, Registry(Volume())), fake, IntentAction.SystemGet, new() { ["property"] = "wifi" });
        Assert.Equal(ActionStatus.Failed, outcome.Status);
        Assert.Equal(SayKeys.FailedSystem, outcome.Say!.Key);
    }

    [Fact]
    public async Task System_set_says_the_read_back()
    {
        var fake = new FakePlatform();
        var outcome = await Run(new SystemSetHandler(fake.Platform, Registry(Volume(40))), fake, IntentAction.SystemSet,
            new() { ["property"] = "volume", ["value"] = "50" });
        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.True(outcome.Verified);
        Assert.Equal("50%", Arg(outcome.Say, "value"));
        Assert.Equal("40%", outcome.StateBefore);
        Assert.Equal("50%", outcome.StateAfter);
    }

    [Fact]
    public async Task System_set_to_the_value_it_has_is_already()
    {
        var fake = new FakePlatform();
        var outcome = await Run(new SystemSetHandler(fake.Platform, Registry(DarkMode(on: true))), fake, IntentAction.SystemSet,
            new() { ["property"] = "dark_mode", ["value"] = "on" });
        Assert.Equal(ActionStatus.Already, outcome.Status);
    }

    /// <summary>22 Dec 2026: a volume set to a level is to be heard (it unmutes); one only turned down stays muted.</summary>
    [Theory]
    [InlineData(null, "-2", 1)]
    [InlineData(null, "+2", 0)]
    [InlineData("30", null, 0)]
    public async Task Only_a_change_downwards_is_a_lowering(string? value, string? change, int lowered)
    {
        var volume = new Fake(new("volume", "Volume", ["volume up"], CapabilityKind.Percent), SystemValue.Of(50));
        var result = await Registry(volume).SetAsync("volume", value, change);
        Assert.True(result.Verified);
        Assert.Equal(lowered, volume.Lowered);
    }

    [Fact]
    public async Task System_set_that_does_not_stick_fails_not_changed()
    {
        var fake = new FakePlatform();
        var volume = Volume(40);
        volume.Sticks = false;
        var outcome = await Run(new SystemSetHandler(fake.Platform, Registry(volume)), fake, IntentAction.SystemSet,
            new() { ["property"] = "volume", ["change"] = "+20" });
        Assert.Equal(ActionStatus.Failed, outcome.Status);
        Assert.Equal(ActionErrors.NotChanged, outcome.Error);
        Assert.Equal(60, volume.Sets.Single().Percent);
    }

    [Fact]
    public async Task System_set_of_an_action_is_done_without_a_read_back()
    {
        var fake = new FakePlatform();
        var media = Media();
        var outcome = await Run(new SystemSetHandler(fake.Platform, Registry(media)), fake, IntentAction.SystemSet,
            new() { ["property"] = "media", ["value"] = "next" });
        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal(SayKeys.SystemDone, outcome.Say!.Key);
        Assert.Equal("next", media.Sets.Single().Choice);
    }

    [Fact]
    public async Task System_set_with_a_bad_value_sets_nothing()
    {
        var fake = new FakePlatform();
        var volume = Volume();
        var outcome = await Run(new SystemSetHandler(fake.Platform, Registry(volume)), fake, IntentAction.SystemSet,
            new() { ["property"] = "volume", ["value"] = "loud" });
        Assert.Equal(ActionStatus.Failed, outcome.Status);
        Assert.Empty(volume.Sets);
    }

    [Fact]
    public async Task Open_starts_a_settings_page_and_waits_for_settings()
    {
        var fake = new FakePlatform();
        fake.Launcher.OnStart = _ =>
        {
            fake.Windows.Add(7, 700, "ApplicationFrameHost", "Settings", "ApplicationFrameWindow");
            fake.Windows.ForegroundHandle = 7;
        };
        var outcome = await Run(new OpenHandler(fake.Platform), fake, IntentAction.Open,
            new() { ["uri"] = "ms-settings:bluetooth", ["name"] = "Bluetooth & devices" });
        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal(SayKeys.SettingsOpened, outcome.Say!.Key);
        Assert.Equal(["ms-settings:bluetooth"], fake.Launcher.Started);
    }

    [Theory]
    [InlineData("https://example.com")]
    [InlineData("ms-settings:display & calc.exe")]
    public async Task Open_starts_only_settings_uris(string uri)
    {
        var fake = new FakePlatform();
        var outcome = await Run(new OpenHandler(fake.Platform), fake, IntentAction.Open, new() { ["uri"] = uri });
        Assert.Equal(ActionStatus.Failed, outcome.Status);
        Assert.Empty(fake.Launcher.Started);
    }

    [Fact]
    public void Handler_set_has_the_new_actions()
    {
        var set = HandlerSet.Create(new FakePlatform().Platform, capabilities: Registry(Volume()));
        Assert.IsType<SystemGetHandler>(set[IntentAction.SystemGet]);
        Assert.IsType<SystemSetHandler>(set[IntentAction.SystemSet]);
        Assert.IsType<OpenHandler>(set[IntentAction.Open]);
    }

    // ---- packaged apps -----------------------------------------------------------------------

    private static readonly TopWindow CalculatorFrame = new(5, 500, "ApplicationFrameHost", "Calculator", "ApplicationFrameWindow");
    private static readonly TopWindow PhotosFrame = new(6, 500, "ApplicationFrameHost", "Photos - IMG_001.jpg", "ApplicationFrameWindow");
    private static readonly TopWindow Notepad = new(8, 800, "Notepad", "notes.txt - Notepad", "Notepad");

    [Fact]
    public void A_frame_is_its_child_process()
    {
        Assert.Equal("CalculatorApp", AppFrames.RealProcess(CalculatorFrame, ["ApplicationFrameHost", "CalculatorApp"]));
        Assert.Equal("ApplicationFrameHost", AppFrames.RealProcess(CalculatorFrame, []));
        Assert.Equal("Notepad", AppFrames.RealProcess(Notepad, ["Other"]));
    }

    [Fact]
    public void Packaged_apps_are_found_by_process_or_by_title_when_minimised()
    {
        var windows = new[] { Notepad, PhotosFrame, CalculatorFrame };
        IEnumerable<string> Children(TopWindow w) => w.Handle == 6 ? ["Microsoft.Photos"] : []; // Calculator minimised: no child
        Assert.Same(PhotosFrame, AppFrames.Find(windows, "photos", Children));
        Assert.Same(CalculatorFrame, AppFrames.Find(windows, "calculator", Children));
        Assert.Same(Notepad, AppFrames.Find(windows, "notepad", Children));
        Assert.Null(AppFrames.Find(windows, "word", Children));
        Assert.Null(AppFrames.Find(windows, "ca", Children));
    }

    [Fact]
    public void A_frame_whose_app_is_known_is_not_matched_by_title()
    {
        // A Photos frame showing "Calculator.png" is not Calculator.
        var frame = new TopWindow(9, 500, "ApplicationFrameHost", "Calculator.png - Photos", "ApplicationFrameWindow");
        Assert.False(AppFrames.IsApp("calculator", frame, "Microsoft.Photos"));
    }
}
