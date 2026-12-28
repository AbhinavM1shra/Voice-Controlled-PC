using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// Phase 3 recipes (slm.recipes, 18 Dec 2026): calculate and files, expanded into Calculator's and
/// File Explorer's own keys. On in understand.yaml since 19 Dec 2026.
/// </summary>
public class RecipeTests
{
    private static SlmToolCall Call(string name, string arguments) => SlmTools.Call(name, JsonValue.Create(arguments));

    private static SlmPlanner Planner(bool on) =>
        new Run(data: Run.Data with { Config = Run.Data.Config with { Slm = Run.Data.Config.Slm with { Recipes = on } } }).Pipeline.Escalation.Planner;

    private static string Show(IEnumerable<PlannedStep> steps) => string.Join(" > ", steps.Select(SlmPlanner.Describe));

    [Fact]
    public void On_by_default_and_the_tools_are_offered_only_when_on()
    {
        Assert.True(Run.Data.Config.Slm.Recipes);
        static bool Has(JsonArray tools, string name) => tools.Any(t => t?["function"]?["name"]?.GetValue<string>() == name);
        Assert.False(Has(Planner(false).Tools(), SlmPlanner.Calculate));
        Assert.True(Has(Planner(true).Tools(), SlmPlanner.Calculate));
        Assert.True(Has(Planner(true).Tools(), SlmPlanner.Files));
        Assert.DoesNotContain("Recipe tools", Planner(false).System, StringComparison.Ordinal);
        Assert.Contains("Recipe tools", Planner(true).System, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("12*7", "12*7")]
    [InlineData("12 times 7", "12*7")]
    [InlineData("250 ÷ 5", "250/5")]
    [InlineData("sqrt(144)", "144@")]
    [InlineData("80*15%", "80*0.15")]
    [InlineData("12.5%", "0.125")]
    [InlineData("+15", "+15")]
    [InlineData("hello", null)]
    public void A_sum_becomes_calculator_keys(string expression, string? keys) =>
        Assert.Equal(keys, SlmPlanner.CalculatorKeys(expression));

    [Fact]
    public void Calculate_opens_calculator_clears_and_types_the_sum()
    {
        var steps = Planner(true).Read([Call("calculate", """{"expression":"12*7"}""")], out var problem);
        Assert.Null(problem);
        Assert.NotNull(steps);
        Assert.Equal(["open_app", "press_keys", "type_text"], steps.Select(s => s.Tool));
        Assert.Equal("escape", steps![1].Text("keys"));
        Assert.Equal("12*7=", steps[2].Text("text"));
    }

    [Fact]
    public void A_sum_that_starts_with_an_operator_goes_on_from_the_number_shown()
    {
        var steps = Planner(true).Read([Call("calculate", """{"expression":"+15"}""")], out _)!;
        Assert.DoesNotContain(steps, s => s.Tool == "press_keys");
        Assert.Equal("+15=", steps[^1].Text("text"));
    }

    [Theory]
    [InlineData("""{"mode":"programmer"}""", "alt+4")]
    [InlineData("""{"mode":"standard"}""", "alt+1")]
    [InlineData("""{"clear":true}""", "escape")]
    public void Modes_and_clear_are_calculator_keys(string args, string keys) =>
        Assert.Equal(keys, Planner(true).Read([Call("calculate", args)], out _)![^1].Text("keys"));

    [Theory]
    [InlineData("""{"action":"new_folder","name":"reports"}""", "press_keys ctrl+shift+n > type_text reports > press_keys enter")]
    [InlineData("""{"action":"rename","name":"draft.txt","to":"final.txt"}""", "ui_select draft.txt > press_keys f2 > type_text final > press_keys enter")]
    [InlineData("""{"action":"delete","name":"old.txt"}""", "ui_select old.txt > press_keys delete")]
    [InlineData("""{"action":"copy","name":"plan"}""", "ui_select plan > press_keys ctrl+c > press_keys ctrl+v")]
    [InlineData("""{"action":"move","name":"notes","to":"archive"}""", "ui_select notes > press_keys ctrl+x > ui_select archive > press_keys enter > press_keys ctrl+v > press_keys alt+up")]
    public void File_actions_are_explorer_keys(string args, string expected)
    {
        var steps = Planner(true).Read([Call("files", args)], out var problem);
        Assert.Null(problem);
        var shown = string.Join(" > ", steps!.Select(s => $"{s.Tool} {s.Text("keys") ?? s.Text("text") ?? s.Text("target")}"));
        Assert.Equal(expected, shown);
    }

    [Theory]
    [InlineData("files", """{"action":"rename","name":"draft"}""")]
    [InlineData("files", """{"action":"shred","name":"draft"}""")]
    [InlineData("calculate", """{"expression":"hello"}""")]
    public void A_recipe_call_missing_what_it_needs_is_refused(string tool, string args)
    {
        Assert.Null(Planner(true).Read([Call(tool, args)], out var problem));
        Assert.NotNull(problem);
    }

    [Fact]
    public void A_file_is_selected_never_opened()
    {
        // 18 Dec 2026 (goal bench): the click on a file opened it in Notepad, and Delete went there.
        var steps = Planner(true).Read([Call("files", """{"action":"delete","name":"old.txt"}""")], out _)!;
        Assert.True(steps[0].Args[SlmPlanner.SelectOnlyArg]?.GetValue<bool>());
        Assert.All(steps, s => Assert.True(SlmPlanner.FromRecipe(s)));
    }

    [Fact]
    public void Two_recipes_fit_in_one_plan() =>
        Assert.Equal(9, Planner(true).Read([Call("files", """{"action":"new_folder","name":"archive"}"""), Call("files", """{"action":"move","name":"notes","to":"archive"}""")], out _)!.Count);

    // ---- 19 Dec 2026: what the all-on2 goal run left ----

    [Theory]
    [InlineData("files", """{"action":"create_folder","folder":"reports"}""", "press_keys ctrl+shift+n > type_text reports > press_keys enter")]
    [InlineData("files", """{"op":"move","file":"notes","destination":"archive</parameter>"}""", "ui_select notes > press_keys ctrl+x > ui_select archive > press_keys enter > press_keys ctrl+v > press_keys alt+up")]
    [InlineData("files", """{"action":"trash","target":"old.txt"}""", "ui_select old.txt > press_keys delete")]
    [InlineData("files", """{"action":"rename","source":"draft.txt","new_name":"final.txt"}""", "ui_select draft.txt > press_keys f2 > type_text final > press_keys enter")]
    [InlineData("calculator", """{"expr":"12*7"}""", "open_app calculator > press_keys escape > type_text 12*7=")]
    [InlineData("new_folder", """{"name":"reports"}""", "press_keys ctrl+shift+n > type_text reports > press_keys enter")]
    public void Recipe_calls_under_other_names_are_read(string tool, string args, string expected)
    {
        var steps = Planner(true).Read([Call(tool, args)], out var problem);
        Assert.Null(problem);
        var shown = string.Join(" > ", steps!.Select(s => $"{s.Tool} {s.Text("keys") ?? s.Text("text") ?? s.Text("target") ?? s.Text("app")}"));
        Assert.Equal(expected, shown);
    }

    [Fact]
    public void A_recipe_counts_as_one_asked_step()
    {
        var steps = Planner(true).Read([Call("calculate", """{"expression":"19*3"}""")], out _)!;
        Assert.Equal(3, steps.Count);
        Assert.Equal(1, SlmPlanner.Asked(steps));
        // "work out 19 times 3 and write the answer in my note": two parts, one asked, so cover_all asks again.
        Assert.True(SlmPlanner.Asked(steps) < SlmPlanner.Parts("work out 19 times 3 and write the answer in my note").Count);
        var two = Planner(true).Read([Call("files", """{"action":"new_folder","name":"a"}"""), Call("files", """{"action":"delete","name":"b"}""")], out _)!;
        Assert.Equal(2, SlmPlanner.Asked(two));
    }

    [Fact]
    public void A_button_that_only_shares_number_is_not_related()
    {
        var said = Text.TextNorm.Simplify("double the number").Split(' ').ToHashSet(StringComparer.Ordinal);
        Assert.True(SlmPlanner.Unrelated(new PlannedStep("ui_invoke", new JsonObject { ["target"] = "Euler's number" }), said));
    }

    [Theory]
    [InlineData("that calculation took me ages", true)]
    [InlineData("press enter", false)]
    [InlineData("submit the form", false)]
    public void Enter_alone_needs_words_that_ask_for_it(string words, bool dropped)
    {
        PlannedStep enter = new("press_keys", new JsonObject { ["keys"] = "enter" });
        Assert.Equal(dropped ? 0 : 1, SlmPlanner.KeepSaid([enter], words, out _, relatedClicks: true).Count);
        Assert.Single(SlmPlanner.KeepSaid([enter], words, out _)); // off: kept, as before
    }

    [Fact]
    public void Enter_after_typing_is_kept()
    {
        PlannedStep type = new("type_text", new JsonObject { ["text"] = "weather in delhi" });
        PlannedStep enter = new("press_keys", new JsonObject { ["keys"] = "enter" });
        Assert.Equal(2, SlmPlanner.KeepSaid([type, enter], "look up weather in delhi", out _, relatedClicks: true).Count);
    }

    [Fact]
    public void A_call_written_whole_in_its_name_is_read()
    {
        // 19 Dec 2026 (goal bench all-on3): the model sent the whole call as the name, with no arguments.
        var given = new SlmToolCall("files(action=\"new_folder\", name=\"photos\")\n</parameter", new JsonObject(), "{}");
        var steps = Planner(true).Read([given, new SlmToolCall("files(action='new_folder', name='music')", new JsonObject(), "{}")], out var problem);
        Assert.Null(problem);
        Assert.Equal(["photos", "music"], steps!.Where(s => s.Tool == "type_text").Select(s => s.Text("text")));
        Assert.Equal(2, SlmPlanner.Asked(steps!));
    }

    [Theory]
    [InlineData("i can't hear anything", "volume")]
    [InlineData("i can't hear anything", "mute")]
    [InlineData("make everything darker", "dark_mode")]
    public void System_steps_named_in_other_words_are_kept(string words, string property)
    {
        PlannedStep step = new("system_set", new JsonObject { ["property"] = property, ["value"] = "on" });
        Assert.Single(SlmPlanner.KeepSaid([step], words, out _));
    }

    [Theory]
    [InlineData("put the calculator back in standard mode", "standard")]
    [InlineData("switch the calculator to scientific mode", "scientific")]
    [InlineData("make the calculator basic again", "standard")]
    [InlineData("show 12 in binary on the calculator", null)]
    [InlineData("switch to scientific mode", null)]
    public void Calculator_modes_named_in_words(string words, string? mode)
    {
        Assert.Equal(mode, SlmPlanner.CalculatorModeAsked(words));
        if (mode is null) return;
        var steps = SlmPlanner.CalculatorModeSteps(mode);
        Assert.Equal(["open_app", "press_keys"], steps.Select(s => s.Tool));
        Assert.True(SlmPlanner.FromRecipe(steps[^1]));
    }

    [Theory]
    [InlineData("press_keys", "keys", "ctrl+a", true)]
    [InlineData("press_keys", "keys", "Ctrl+End", true)]
    [InlineData("click", "name", "New", true)]
    [InlineData("click", "name", "View", true)]
    [InlineData("press_keys", "keys", "delete", false)]
    [InlineData("click", "name", "Status bar", false)]
    public void Steps_that_only_get_ready_are_half_done(string tool, string key, string value, bool half) =>
        Assert.Equal(half, SlmPlanner.HalfDone(new PlannedStep(tool, new JsonObject { [key] = value })));

    [Theory]
    [InlineData("hide the status bar", "off")]
    [InlineData("show the status bar again", "on")]
    [InlineData("open the view menu", null)]
    [InlineData("turn it on and off", null)]
    [InlineData("click on bold", null)]
    [InlineData("turn on the status bar", "on")]
    public void Clicks_get_the_way_the_words_say(string words, string? state)
    {
        PlannedStep click = new("click", new JsonObject { ["name"] = "Status bar" });
        Assert.Equal(state, SlmPlanner.WithStateFromWords([click], words)[0].Text("state"));
    }

    // ---- 19 Dec 2026: what all-on5 left ----

    [Fact]
    public void A_click_on_an_open_apps_name_switches_to_it()
    {
        var run = new Run(app: FakeApp.Outlook);
        var screen = run.Screen.Current with { OpenApps = ["Outlook", "Notepad", "Calculator"] };
        var steps = run.Pipeline.Escalation.Planner.AimAtApps([new PlannedStep("click", new JsonObject { ["name"] = "Notepad" })], screen);
        Assert.Equal("switch_app", Assert.Single(steps).Tool);
        Assert.Equal("Notepad", steps[0].Text("app"));
    }

    private static ControlInfo Control(string id, string name, string type, params ControlPattern[] patterns) =>
        new(id, name, type, "", [0, 0, 10, 10], patterns, true);

    private static SlmPlanner Related(bool on) =>
        new Run(data: Run.Data with { Config = Run.Data.Config with { Slm = Run.Data.Config.Slm with { RelatedClicks = on } } }).Pipeline.Escalation.Planner;

    private static ScreenSnapshot On(params ControlInfo[] controls) => new Run().Screen.Current with { Controls = controls };

    // 19 Dec 2026 (desktop bench all-on6): the page's button is bound in either state, and Block 10 presses it
    // only when it offers what was asked for.
    [Theory]
    [InlineData("ui_toggle", "target", "night light", "on", "Turn on now")]
    [InlineData("ui_toggle", "target", "night light", "on", "Turn off now")]
    [InlineData("ui_toggle", "target", "Night light", "off", "Turn on now")]
    [InlineData("click", "name", "Turn on now", "on", "Turn off now")] // pressed already: its name has flipped
    [InlineData("ui_invoke", "target", "Turn off now", "off", "Turn off now")]
    public void Night_light_is_its_turn_on_now_button(string tool, string key, string name, string state, string shown)
    {
        var screen = On(Control("c1", "Night light", "Button", ControlPattern.Invoke), Control("c2", shown, "Button", ControlPattern.Invoke),
            Control("c3", "Schedule night light", "Button", ControlPattern.Toggle));
        PlannedStep step = new(tool, new JsonObject { [key] = name, ["state"] = state });
        var bound = Related(true).Bind(step, screen, out _)!;
        Assert.Equal(IntentAction.Toggle, bound.Action);
        Assert.Equal("c2", bound.Target!.ControlId);
        Assert.Equal(state, bound.Args["state"]!.GetValue<string>());
        Assert.NotNull(bound.Args[FlipLabel.Arg]);
        // off: bound as before, never with the label arg
        Assert.Null(Related(false).Bind(step, screen, out _)?.Args[FlipLabel.Arg]);
    }

    [Fact]
    public void A_label_that_names_the_thing_is_its_switch()
    {
        var screen = On(Control("c1", "Hide ruler", "Button", ControlPattern.Invoke), Control("c2", "Disable spell check", "Button", ControlPattern.Invoke));
        PlannedStep ruler = new("click", new JsonObject { ["name"] = "ruler", ["state"] = "on" });
        Assert.Equal("c1", Related(true).Bind(ruler, screen, out _)!.Target!.ControlId);
        PlannedStep spelling = new("ui_toggle", new JsonObject { ["target"] = "spell check", ["state"] = "off" });
        Assert.Equal("c2", Related(true).Bind(spelling, screen, out _)!.Target!.ControlId);
    }

    [Fact]
    public void A_label_button_is_not_taken_for_something_else()
    {
        var button = Control("c1", "Turn on now", "Button", ControlPattern.Invoke);
        PlannedStep wifi = new("ui_toggle", new JsonObject { ["target"] = "wifi", ["state"] = "on" });
        Assert.Null(Related(true).Bind(wifi, On(button), out _)); // nothing on the page is called wifi
        // a real switch by that name is the control
        var bound = Related(true).Bind(wifi, On(button, Control("c2", "wifi", "Button", ControlPattern.Toggle)), out _)!;
        Assert.Equal("c2", bound.Target!.ControlId);
        Assert.Null(bound.Args[FlipLabel.Arg]);
        // two that fit: neither is guessed
        var two = On(button, Control("c2", "Enable", "Button", ControlPattern.Invoke), Control("c3", "Night light", "Text"));
        PlannedStep night = new("ui_toggle", new JsonObject { ["target"] = "night light", ["state"] = "on" });
        Assert.Null(Related(true).Bind(night, two, out _)?.Args[FlipLabel.Arg]);
    }

    [Theory]
    [InlineData("Turn on now", true, "", "Turn off now")]
    [InlineData("Turn off now", false, "", "Turn on now")]
    [InlineData("Disable extension", false, "extension", "Enable extension")]
    [InlineData("Show ruler", true, "ruler", "Hide ruler")]
    public void Labels_that_say_what_pressing_does(string name, bool offers, string what, string opposite) =>
        Assert.Equal(new FlipLabel(offers, what, opposite), FlipLabel.Parse(name));

    [Theory]
    [InlineData("Show")]
    [InlineData("Turn")]
    [InlineData("Status bar")]
    [InlineData("")]
    public void Other_names_are_not_such_labels(string name) => Assert.Null(FlipLabel.Parse(name));

    [Theory]
    [InlineData("show the status bar again", "Status bar", "on")]
    [InlineData("hide the status bar", "Status bar", "off")]
    [InlineData("turn on word wrap please", "Word wrap", "on")]
    [InlineData("open the view menu", null, null)] // the menu was all
    [InlineData("show the line numbers", null, null)] // not in this menu
    public void The_open_menus_item_is_the_one_the_words_left_name(string words, string? item, string? state)
    {
        var screen = On(Control("c1", "File", "MenuItem", ControlPattern.ExpandCollapse), Control("c2", "View", "MenuItem", ControlPattern.ExpandCollapse),
            Control("c3", "Zoom", "MenuItem", ControlPattern.ExpandCollapse), Control("c4", "Status bar", "MenuItem", ControlPattern.Toggle),
            Control("c5", "Word wrap", "MenuItem", ControlPattern.Toggle), Control("c6", "Text editor", "Document"));
        PlannedStep view = new("click", new JsonObject { ["name"] = "View" });
        var step = Related(true).MenuItemLeft([view], words, screen);
        Assert.Equal(item, step?.Text("name"));
        Assert.Equal(state, step?.Text("state"));
        Assert.Null(Related(false).MenuItemLeft([view], words, screen));
        // only straight after a menu was opened
        Assert.Null(Related(true).MenuItemLeft([view, new PlannedStep("click", new JsonObject { ["name"] = "Zoom in" })], words, screen));
    }

    // 28 Dec 2026: since 25 Dec every copy is on the snapshot, and two of a name were taken for two to choose between: a plan then used neither.
    [Fact]
    public void A_menu_item_that_is_there_twice_is_still_found()
    {
        var screen = On(Control("c1", "View", "MenuItem", ControlPattern.ExpandCollapse), Control("c2", "Status bar", "MenuItem", ControlPattern.Toggle),
            Control("c9", "Status bar", "MenuItem", ControlPattern.Toggle));
        PlannedStep view = new("click", new JsonObject { ["name"] = "View" });
        Assert.Equal("Status bar", Related(true).MenuItemLeft([view], "show the status bar", screen)?.Text("name"));
        // Two different ones that fit the same are still no answer.
        Assert.Null(Related(true).MenuItemLeft([view], "show the bar", On(Control("c1", "View", "MenuItem", ControlPattern.ExpandCollapse),
            Control("c2", "Status bar", "MenuItem", ControlPattern.Toggle), Control("c3", "Ribbon bar", "MenuItem", ControlPattern.Toggle))));
    }

    [Fact]
    public void A_button_named_for_what_it_does_is_still_used_when_it_is_there_twice()
    {
        PlannedStep ruler = new("ui_toggle", new JsonObject { ["target"] = "ruler", ["state"] = "off" });
        var screen = On(Control("c1", "Hide ruler", "Button", ControlPattern.Invoke), Control("c9", "Hide ruler", "Button", ControlPattern.Invoke));
        var bound = Related(true).Bind(ruler, screen, out _);
        Assert.Equal((IntentAction.Toggle, "c1"), (bound?.Action, bound?.Target?.ControlId));
    }

    [Fact]
    public void A_sum_is_not_the_answer_written_down()
    {
        const string words = "work out 19 times 3 and write the answer in my note";
        var sum = Planner(true).Read([Call("calculate", """{"expression":"19*3"}""")], out _)!;
        Assert.Equal(["write the answer in my note"], SlmPlanner.PartsLeft(words, sum, "Calculator"));
        PlannedStep keyed = new("type_text", new JsonObject { ["text"] = "19*3=" });
        Assert.Equal(["write the answer in my note"], SlmPlanner.PartsLeft(words, [.. sum, keyed], "Calculator"));
        PlannedStep answer = new("type_text", new JsonObject { ["text"] = "57" });
        Assert.Empty(SlmPlanner.PartsLeft(words, [.. sum, answer], "Notepad"));
    }

    [Fact]
    public void Parts_run_or_already_in_front_are_not_left()
    {
        PlannedStep type = new("type_text", new JsonObject { ["text"] = "hello" });
        PlannedStep volume = new("system_set", new JsonObject { ["property"] = "volume", ["change"] = -10 });
        Assert.Empty(SlmPlanner.PartsLeft("open notepad and type hello", [type], "Notepad")); // open_app was skipped: in front already
        Assert.Empty(SlmPlanner.PartsLeft("milk eggs and bread", [], "Notepad"));
        Assert.Equal(["go back to my note"], SlmPlanner.PartsLeft("turn the volume down and go back to my note", [volume], "Calculator"));
    }

    [Theory]
    [InlineData("write a shopping list with milk eggs and bread", 0)]
    [InlineData("save the note", 1)]
    public void Saving_needs_words_that_ask_for_it(string words, int kept)
    {
        PlannedStep save = new("press_keys", new JsonObject { ["keys"] = "ctrl+s" });
        Assert.Equal(kept, SlmPlanner.KeepSaid([save], words, out _, relatedClicks: true).Count);
        Assert.Single(SlmPlanner.KeepSaid([save], words, out _)); // off: kept, as before
    }

    [Theory]
    [InlineData("turn on night light", "night light")]
    [InlineData("turn on the night light schedule", "Schedule night light")]
    public void A_side_setting_not_said_is_not_the_control(string words, string target)
    {
        PlannedStep toggle = new("ui_toggle", new JsonObject { ["target"] = "Schedule night light", ["state"] = "on" });
        Assert.Equal(target, SlmPlanner.WithoutUnsaidQualifiers([toggle], words)[0].Text("target"));
    }
}
