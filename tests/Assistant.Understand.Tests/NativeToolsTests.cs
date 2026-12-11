using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Config;
using Assistant.Understand.Commands;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// Phase 2 (10 Dec 2026): the settings catalog, and the planner's native tools (system_get,
/// system_set, open), offered only with slm.native_tools on.
/// </summary>
public class NativeToolsTests
{
    // Context v2 off in both (on by default since 10 Dec, 18:27): these compare the native tools with the step tools alone.
    private static readonly UnderstandData On = Run.Data with { Config = ConfigLoader.WithSwitches(Run.Data.Config, "slm.native_tools,-slm.context_v2") };
    private static readonly UnderstandData Off = Run.Data with { Config = Run.Data.Config with { Slm = Run.Data.Config.Slm with { NativeTools = false, ContextV2 = false } } };

    private static SlmPlanner Planner(UnderstandData data)
    {
        var t = data.Config.Thresholds;
        var prompt = new SlmPrompt(new ActionCatalog(data.Commands), data.Config.Slm);
        return new SlmPlanner(data.Config.Slm, prompt, new LevenshteinControlMatcher(t.PartialNameFactor, t.PhoneticScore), t, data.Config.AppAliases)
        {
            Settings = data.Settings,
        };
    }

    private static SlmToolCall Call(string name, string arguments) => SlmTools.Call(name, JsonValue.Create(arguments));

    private static IEnumerable<string> Names(JsonArray tools) => tools.Select(t => t!["function"]!["name"]!.GetValue<string>());

    // ---- settings catalog --------------------------------------------------------------------

    [Fact]
    public void Shipped_catalog_has_about_sixty_settings_uris()
    {
        var pages = Run.Data.Settings.Pages;
        Assert.InRange(pages.Count, 55, 90);
        Assert.All(pages, p => Assert.StartsWith("ms-settings:", p.Uri));
        Assert.Equal(pages.Count, pages.Select(p => p.Uri).Distinct().Count());
    }

    [Theory]
    [InlineData("bluetooth settings", "ms-settings:bluetooth")]
    [InlineData("open the display page", "ms-settings:display")]
    [InlineData("Sound", "ms-settings:sound")]
    [InlineData("sound devices", "ms-settings:sound-devices")]
    [InlineData("wifi", "ms-settings:network-wifi")]
    [InlineData("Wi-Fi settings", "ms-settings:network-wifi")]
    [InlineData("default apps", "ms-settings:defaultapps")]
    [InlineData("night light", "ms-settings:nightlight")]
    [InlineData("windows update", "ms-settings:windowsupdate")]
    [InlineData("settings", "ms-settings:")]
    [InlineData("Bluetooth & devices", "ms-settings:bluetooth")]
    public void Catalog_finds_pages_by_what_people_say(string said, string uri) =>
        Assert.Equal(uri, Run.Data.Settings.Find(said)?.Uri);

    [Theory]
    [InlineData("notepad")]
    [InlineData("calculator")]
    [InlineData("")]
    public void Catalog_finds_nothing_for_apps(string said) => Assert.Null(Run.Data.Settings.Find(said));

    [Fact]
    public void Catalog_refuses_a_uri_that_is_not_ms_settings() =>
        Assert.Throws<InvalidDataException>(() => SettingsCatalog.Parse("- {name: Evil, uri: \"cmd.exe\", say: [evil]}"));

    // ---- tools and prompt --------------------------------------------------------------------

    [Fact]
    public void Off_offers_the_same_tools_and_prompt_as_before()
    {
        Assert.True(Run.Data.Config.Slm.NativeTools); // on by default since 10 Dec, 13:17
        var planner = Planner(Off);
        Assert.Equal(["open_app", "window", "click", "focus_field", "type_text", "press_keys", "scroll", "select_all", "format", "ask_user"], Names(planner.Tools()));
        Assert.DoesNotContain("system_set", planner.System);
        Assert.Contains("\"turn the volume up a lot\" -> press_keys(keys=\"volume_up\", times=10)", planner.System);
    }

    [Fact]
    public void On_adds_three_tools_after_the_others_and_stays_the_same()
    {
        var planner = Planner(On);
        var tools = planner.Tools();
        Assert.Equal(["system_get", "system_set", "open"], Names(tools).Skip(10));
        Assert.Equal(tools.ToJsonString(), planner.Tools().ToJsonString());
        Assert.Equal(planner.System, planner.System);
        Assert.StartsWith(Planner(Off).System[..200], planner.System);
        Assert.Contains("system_set(property=\"volume\", value=\"20\")", planner.System);
        var properties = tools[11]!["function"]!["parameters"]!["properties"]!["property"]!["enum"]!.AsArray().Select(v => v!.GetValue<string>());
        Assert.Equal(SlmPlanner.SystemProperties, properties);
    }

    [Fact]
    public void Off_rejects_the_native_tools()
    {
        Assert.Null(Planner(Off).Read([Call("system_set", """{"property":"volume","value":"50"}""")], out var problem));
        Assert.Contains("native_tools", problem);
    }

    [Theory]
    [InlineData("system_set", """{"property":"volume","value":"50"}""", null)]
    [InlineData("system_set", """{"property":"dark_mode","value":"on"}""", null)]
    [InlineData("system_set", """{"property":"volume","change":"+10"}""", null)]
    [InlineData("system_set", """{"property":"wifi","value":"on"}""", "property")]
    [InlineData("system_set", """{"property":"volume"}""", "without value or change")]
    [InlineData("system_get", """{"property":"brightness"}""", null)]
    [InlineData("system_get", """{"property":"cpu"}""", "property")]
    [InlineData("open", """{"target":"bluetooth settings"}""", null)]
    [InlineData("open", """{}""", "without target")]
    public void On_reads_and_checks_the_native_tools(string name, string arguments, string? problemPart)
    {
        var steps = Planner(On).Read([Call(name, arguments)], out var problem);
        if (problemPart is null)
        {
            Assert.Null(problem);
            Assert.Equal(name, Assert.Single(steps!).Tool);
        }
        else
        {
            Assert.Null(steps);
            Assert.Contains(problemPart, problem);
        }
    }

    [Fact]
    public void Open_is_not_read_as_open_app_when_on()
    {
        var steps = Planner(On).Read([Call("open", """{"target":"display settings"}""")], out _);
        Assert.Equal("open", Assert.Single(steps!).Tool);
    }

    // ---- binding -----------------------------------------------------------------------------

    private static BoundStep Bind(string name, string arguments)
    {
        var planner = Planner(On);
        var step = Assert.Single(planner.Read([Call(name, arguments)], out _)!);
        var bound = planner.Bind(step, new FakeScreenModel(new ScriptedClock(9_000), FakeApp.Outlook).Current, out var problem);
        Assert.Null(problem);
        return bound!;
    }

    [Fact]
    public void Open_of_a_settings_page_binds_to_its_uri()
    {
        var bound = Bind("open", """{"target":"the bluetooth settings"}""");
        Assert.Equal(IntentAction.Open, bound.Action);
        Assert.Equal("ms-settings:bluetooth", bound.Args["uri"]!.GetValue<string>());
        Assert.Equal("Bluetooth & devices", bound.Args["name"]!.GetValue<string>());
    }

    [Fact]
    public void Open_of_an_app_binds_to_open_app()
    {
        var bound = Bind("open", """{"target":"notepad"}""");
        Assert.Equal(IntentAction.OpenApp, bound.Action);
        Assert.Equal("notepad", bound.Args["app"]!.GetValue<string>());
    }

    [Fact]
    public void System_set_binds_with_its_value()
    {
        var bound = Bind("system_set", """{"property":"Volume","value":"50"}""");
        Assert.Equal(IntentAction.SystemSet, bound.Action);
        Assert.Equal("volume", bound.Args["property"]!.GetValue<string>());
        Assert.Equal("50", bound.Args["value"]!.GetValue<string>());
        Assert.Null(bound.Args["change"]);
    }

    [Fact]
    public void Read_backs_describe_the_native_steps()
    {
        var steps = Planner(On).Read([Call("system_set", """{"property":"dark_mode","value":"on"}"""), Call("open", """{"target":"display"}""")], out _)!;
        Assert.Equal("Set the dark mode to on, then open display", SlmPlanner.ReadBack(steps));
    }

    // ---- a property that was never said -------------------------------------------------------

    [Theory]
    [InlineData("turn on night light", "dark_mode", "on")]
    [InlineData("switch bluetooth off", "mute", "off")]
    [InlineData("turn on the magnifier", "dark_mode", "on")]
    [InlineData("turn on do not disturb", "mute", "on")]
    public void A_system_step_for_a_property_not_said_is_dropped(string heard, string property, string value)
    {
        var steps = Planner(On).Read([Call("system_set", $$"""{"property":"{{property}}","value":"{{value}}"}""")], out _)!;
        Assert.Empty(SlmPlanner.KeepSaid(steps, heard, out var dropped));
        Assert.Single(dropped);
    }

    [Theory]
    [InlineData("switch to dark mode", "dark_mode")]
    [InlineData("make the screen a lot dimmer", "brightness")]
    [InlineData("put the sound at half", "volume")]
    [InlineData("unmute", "mute")]
    [InlineData("skip this song", "media")]
    public void A_system_step_for_a_property_said_is_kept(string heard, string property)
    {
        var steps = Planner(On).Read([Call("system_set", $$"""{"property":"{{property}}","value":"on"}""")], out _)!;
        Assert.Single(SlmPlanner.KeepSaid(steps, heard, out _));
    }
}
