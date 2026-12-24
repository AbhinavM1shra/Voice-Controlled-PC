using System.Text.Json.Nodes;
using Assistant.Act.Capabilities;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform.Windows;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Seen = Assistant.Act.Platform.Windows.ScreenReading.SeenControl;

namespace Assistant.Act.Tests;

/// <summary>
/// Phase 3 (10 Dec 2026, slm.context_v2): the detailed screen read (landmarks, states, merged
/// text, ui_find's scoring), the set_value and scroll_to handlers, and the state line.
/// </summary>
public class ContextV2Tests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);
    private static readonly IntentTarget Slider = new("c4", "Brightness", "Slider", "Settings");
    private static readonly IntentTarget Box = new("c5", "File name", "Edit", "Notepad");
    private static readonly IntentTarget Row = new("c6", "Night light", "ListItem", "Settings");

    private static async Task<ActOutcome> Run(FakePlatform fake, IActionHandler handler, IntentAction action, IntentTarget target, JsonObject? args = null) =>
        await handler.ExecuteAsync(fake.Context(Intents.Command(action, target: target, args: args)), CancellationToken.None).WaitAsync(Wait);

    // ---- landmarks ---------------------------------------------------------------------------

    [Theory]
    [InlineData("TitleBar", "", "", Landmarks.TitleBar)]
    [InlineData("Window", "Save as", "", Landmarks.Dialog)]
    [InlineData("MenuBar", "Application", "", Landmarks.Menu)]
    [InlineData("ToolBar", "Formatting", "", Landmarks.Menu)]
    [InlineData("Pane", "Ribbon", "", Landmarks.Menu)]
    [InlineData("Tree", "Folders", "", Landmarks.Navigation)]
    [InlineData("Tab", "", "", Landmarks.Navigation)]
    [InlineData("Pane", "Navigation pane", "", Landmarks.Navigation)]
    [InlineData("List", "", "NavPane", Landmarks.Navigation)]
    [InlineData("Button", "Save", "", null)]
    [InlineData("Pane", "Document", "", null)]
    public void A_node_starts_a_landmark_by_its_role_and_name(string type, string name, string id, string? expected) =>
        Assert.Equal(expected, Landmarks.Starts(type, name, id, isRoot: false));

    [Fact]
    public void The_root_is_content_and_a_dialog_keeps_its_children()
    {
        Assert.Equal(Landmarks.Content, Landmarks.Starts("Window", "Notepad", "", isRoot: true));
        Assert.Equal(Landmarks.Dialog, Landmarks.Inherit(Landmarks.Dialog, Landmarks.Menu));
        Assert.Equal(Landmarks.Menu, Landmarks.Inherit(Landmarks.Content, Landmarks.Menu));
        Assert.Equal(Landmarks.Navigation, Landmarks.Inherit(Landmarks.Navigation, null));
    }

    [Theory]
    [InlineData("CheckBox", true, null, null, null, null, false, "checked")]
    [InlineData("Button", false, null, null, null, null, false, "unchecked")]
    [InlineData("TreeItem", null, true, null, null, null, false, "expanded")]
    [InlineData("TabItem", null, null, true, null, null, false, "selected")]
    [InlineData("ListItem", null, null, false, null, null, false, null)]
    [InlineData("Slider", null, null, null, 50.04, null, false, "value=50")]
    [InlineData("ComboBox", null, false, null, null, "Arial", false, "collapsed, value=\"Arial\"")]
    [InlineData("Edit", null, null, null, null, "secret", true, null)]
    [InlineData("Document", null, null, null, null, "a whole letter", false, null)]
    [InlineData("Edit", null, null, null, null, "two\nlines", false, null)]
    public void State_says_what_is_worth_telling(string type, bool? toggled, bool? expanded, bool? selected, double? range, string? value, bool password, string? expected) =>
        Assert.Equal(expected, Landmarks.State(type, toggled, expanded, selected, range, value, password));

    [Fact]
    public void Text_runs_of_one_parent_merge_into_one_label()
    {
        Seen Text(string name, int parent, string landmark = Landmarks.Content) => new(name, "Text", "", [0, 0, 10, 10], [], true, false, landmark, null, parent);
        var merged = Landmarks.MergeText([Text("Turn on", 3), Text("night", 3), Text("light", 3), Text("Other", 4), Text("Menu", 4, Landmarks.Menu)]);
        Assert.Equal(["Turn on night light", "Other", "Menu"], merged.Select(m => m.Name));
    }

    [Fact]
    public void Detailed_choice_keeps_labels_and_gives_the_same_name_again_at_the_end()
    {
        var window = new Seen("Settings", "Window", "", [0, 0, 1000, 800], [ControlPattern.Window], true, false, Landmarks.Content);
        Seen[] seen =
        [
            new("Night light", "Button", "", [100, 100, 40, 20], [ControlPattern.Toggle], true, false, Landmarks.Content, "unchecked", 0),
            new("Night light", "Button", "", [100, 140, 40, 20], [ControlPattern.Toggle], true, false, Landmarks.Content, "unchecked", 0),
            new("Night light", "Button", "", [101, 140, 42, 22], [ControlPattern.Toggle], true, false, Landmarks.Content, "unchecked", 0), // the same one again
            new("Brightness", "Slider", "", [100, 200, 200, 20], [ControlPattern.RangeValue], true, false, Landmarks.Content, "value=100", 0),
            new("Change brightness", "Text", "", [100, 180, 100, 20], [], true, false, Landmarks.Content, null, 0),
            new("Change brightness", "Text", "", [100, 400, 100, 20], [], true, false, Landmarks.Content, null, 4), // text that can't be pressed: once is enough
            new("Off screen label", "Text", "", [100, 1800, 100, 20], [], true, true, Landmarks.Content, null, 0),
        ];
        var controls = Landmarks.Choose(window, seen, focus: null, max: 10, maxText: 5);
        // 25 Dec 2026: each has a number, also with the same name. The first of each name stand first, as they did before.
        Assert.Equal([("c1", "Settings"), ("c2", "Brightness"), ("c3", "Night light"), ("c4", "Change brightness"), ("c5", "Night light")], controls.Select(c => (c.Id, c.Name)));
        Assert.Equal([140, 100], controls.Where(c => c.Name == "Night light").Select(c => c.Rect[1])); // the nearer one to the middle of the window is the first
        Assert.Contains(controls, c => c.Name == "Change brightness" && c.Patterns.Count == 0);
        Assert.DoesNotContain(controls, c => c.Name == "Off screen label");
        Assert.Equal("value=100", controls.Single(c => c.Name == "Brightness").State);
        Assert.Equal(controls.Count, controls.Select(c => c.Id).Distinct().Count());
    }

    [Theory]
    [InlineData("night light", "Night light", 1.0)]
    [InlineData("night light", "Night light settings", 0.9)]
    [InlineData("bright", "Brightness", 0.9)] // a word of 4+ letters matches the start of one
    [InlineData("bluetooth", "Bluetooth & devices", 0.9)]
    [InlineData("wifi", "Bluetooth", 0.0)]
    public void Find_scores_by_the_words_of_the_query(string query, string name, double expected) =>
        Assert.Equal(expected, Landmarks.Score(query, name), 2);

    // ---- set_value, scroll_to ----------------------------------------------------------------

    [Fact]
    public async Task Set_value_moves_a_slider_and_verifies()
    {
        var fake = new FakePlatform();
        var slider = fake.AddControl("Brightness", "Slider");
        slider.RangeState = (100, 0, 100);

        var outcome = await Run(fake, new SetValueHandler(fake.Platform), IntentAction.SetValue, Slider, new() { ["value"] = "70" });

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal(SayKeys.ValueSet, outcome.Say!.Key);
        Assert.Equal(70, slider.RangeState!.Value.Value);
        Assert.Equal(("100", "70"), (outcome.StateBefore, outcome.StateAfter));
        Assert.Equal(IntentAction.SetValue, outcome.Undo!.Action);
    }

    [Fact]
    public async Task Set_value_on_a_slider_already_there_does_nothing()
    {
        var fake = new FakePlatform();
        var slider = fake.AddControl("Brightness", "Slider");
        slider.RangeState = (70, 0, 100);

        var outcome = await Run(fake, new SetValueHandler(fake.Platform), IntentAction.SetValue, Slider, new() { ["value"] = "70%" });

        Assert.Equal(ActionStatus.Already, outcome.Status);
        Assert.Empty(slider.Calls);
    }

    [Fact]
    public async Task Set_value_that_does_not_stick_is_not_changed()
    {
        var fake = new FakePlatform();
        var slider = fake.AddControl("Brightness", "Slider");
        slider.RangeState = (100, 0, 100);
        slider.ValueSticks = false;

        var outcome = await Run(fake, new SetValueHandler(fake.Platform), IntentAction.SetValue, Slider, new() { ["value"] = "30" });

        Assert.Equal(ActionStatus.Failed, outcome.Status);
        Assert.Equal(SayKeys.FailedNotChanged, outcome.Say!.Key);
    }

    [Fact]
    public async Task Set_value_types_into_a_box_and_keeps_the_text_out_of_the_log()
    {
        var fake = new FakePlatform();
        var box = fake.AddControl("File name", "Edit");
        box.TextValue = "untitled";

        var outcome = await Run(fake, new SetValueHandler(fake.Platform), IntentAction.SetValue, Box, new() { ["value"] = "budget" });

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal("budget", box.TextValue);
        Assert.True(outcome.Sensitive);
        Assert.Equal("8 chars", outcome.StateBefore);
        Assert.DoesNotContain("budget", outcome.StateAfter);
    }

    [Fact]
    public async Task Set_value_on_a_control_without_a_value_is_refused()
    {
        var fake = new FakePlatform();
        fake.AddControl("File name", "Edit");

        var outcome = await Run(fake, new SetValueHandler(fake.Platform), IntentAction.SetValue, Box, new() { ["value"] = "budget" });

        Assert.NotEqual(ActionStatus.Done, outcome.Status);
    }

    [Fact]
    public async Task Scroll_to_uses_the_scroll_item_pattern()
    {
        var fake = new FakePlatform();
        var row = fake.AddControl("Night light", "ListItem");
        row.CanScrollIntoView = true;

        var outcome = await Run(fake, new ScrollToHandler(fake.Platform), IntentAction.ScrollTo, Row);

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal(SayKeys.ScrolledTo, outcome.Say!.Key);
        Assert.Equal(["ScrollIntoView"], row.Calls);
    }

    [Fact]
    public async Task Scroll_to_without_the_pattern_fails()
    {
        var fake = new FakePlatform();
        fake.AddControl("Night light", "ListItem");

        var outcome = await Run(fake, new ScrollToHandler(fake.Platform), IntentAction.ScrollTo, Row);

        Assert.NotEqual(ActionStatus.Done, outcome.Status);
    }

    [Fact]
    public void Both_handlers_are_registered()
    {
        var fake = new FakePlatform();
        var set = HandlerSet.Create(fake.Platform);
        Assert.IsType<SetValueHandler>(set[IntentAction.SetValue]);
        Assert.IsType<ScrollToHandler>(set[IntentAction.ScrollTo]);
    }

    // ---- state line --------------------------------------------------------------------------

    [Fact]
    public void State_line_says_volume_mute_and_brightness()
    {
        Assert.Equal("volume 20%, not muted, brightness 100%", SystemStatus.Describe(SystemValue.Of(20), SystemValue.Of(false), SystemValue.Of(100)));
        Assert.Equal("volume 5%, muted", SystemStatus.Describe(SystemValue.Of(5), SystemValue.Of(true), null));
        Assert.Null(SystemStatus.Describe(null, null, null));
    }
}
