using Assistant.Contracts;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

public class CommandCatalogTests
{
    private static readonly CommandCatalog Catalog = Run.Data.Commands;

    [Fact]
    public void Has_about_45_commands()
    {
        Assert.InRange(Catalog.Commands.Count(c => !c.Hidden), 55, 100); // 41 plus the ported short forms, default mode, the format_* commands, sound, brightness and pages, and the windows' own keys
    }

    [Theory]
    // apps and windows
    [InlineData("open notepad", "open_app")]
    [InlineData("switch to outlook", "switch_app")]
    [InlineData("close this", "close_window")]
    [InlineData("minimise window", "minimize_window")]
    [InlineData("go back", "go_back")]
    // controls
    [InlineData("click send", "click_control")]
    [InlineData("press send", "click_control")]
    [InlineData("check bold", "check_control")]
    [InlineData("expand attach file", "expand_control")]
    // scrolling and focus
    [InlineData("scroll up", "scroll_up")]
    [InlineData("scroll down", "scroll_down")]
    [InlineData("next field", "next_field")]
    [InlineData("previous field", "previous_field")]
    // editing
    [InlineData("select that", "select_that")]
    [InlineData("delete that", "delete_that")]
    [InlineData("copy", "copy")]
    [InlineData("paste", "paste")]
    [InlineData("undo that", "undo")]
    // assistant control
    [InlineData("stop", "stop")]
    [InlineData("pause listening", "pause_listening")]
    [InlineData("clean mode", "clean_mode")]
    [InlineData("verbatim mode", "verbatim_mode")]
    [InlineData("show changes", "show_changes")]
    [InlineData("restore that", "restore_that")]
    [InlineData("captions on", "captions_on")]
    [InlineData("captions off", "captions_off")]
    // lists
    [InlineData("start list", "list_start_bullet")]
    [InlineData("start numbered list", "list_start_numbered")]
    [InlineData("next item", "list_next")]
    [InlineData("indent", "list_indent")]
    [InlineData("outdent", "list_outdent")]
    [InlineData("exit list", "list_end")]
    [InlineData("new paragraph", "new_paragraph")]
    [InlineData("new line", "new_line")]
    public void Phrase_matches_the_expected_command(string phrase, string commandId)
    {
        var tokens = new Text.Normalizer(4, 3).Normalize(phrase.Split(' ')).Tokens;
        var matches = Routing.PhraseMatcher.FindAll(tokens, Catalog.LiveIn(RouterMode.Normal), Run.Data.Config.DeicticWords);
        var best = Routing.PhraseMatcher.Best(matches, ListState.Numbered);

        Assert.NotNull(best);
        Assert.True(best.IsFull);
        Assert.Equal(commandId, best.Command.Id);
    }

    [Fact]
    public void List_commands_are_only_valid_in_the_right_states()
    {
        Assert.True(Catalog["list_start_numbered"].IsValidIn(ListState.None));
        Assert.False(Catalog["list_start_numbered"].IsValidIn(ListState.Bullet));
        Assert.False(Catalog["list_next"].IsValidIn(ListState.None));
        Assert.True(Catalog["list_next"].IsValidIn(ListState.Numbered));
        Assert.True(Catalog["click_control"].IsValidIn(ListState.Bullet));
    }

    [Fact]
    public void Missing_valid_states_is_rejected()
    {
        const string yaml = """
            - id: oops
              patterns: ["do it"]
              action: invoke
            """;
        var error = Assert.Throws<InvalidDataException>(() => CommandCatalog.Parse(yaml));
        Assert.Contains("valid_states", error.Message);
    }

    [Theory]
    [InlineData("explode", "any", "explode")]
    [InlineData("invoke", "sideways", "sideways")]
    public void Bad_values_are_rejected(string action, string state, string culprit)
    {
        var yaml = $"""
            - id: oops
              patterns: ["do it"]
              action: {action}
              valid_states: [{state}]
            """;
        var error = Assert.Throws<InvalidDataException>(() => CommandCatalog.Parse(yaml));
        Assert.Contains(culprit, error.Message);
    }

    [Fact]
    public void A_pattern_used_twice_is_rejected()
    {
        const string yaml = """
            - id: one
              patterns: ["do it"]
              action: invoke
              valid_states: [any]
            - id: two
              patterns: ["do it"]
              action: toggle
              valid_states: [any]
            """;
        Assert.Throws<InvalidDataException>(() => CommandCatalog.Parse(yaml));
    }

    [Fact]
    public void Two_slots_in_one_pattern_is_rejected()
    {
        Assert.Throws<InvalidDataException>(() => CommandPattern.Parse("move <control> to <control>"));
    }

    [Fact]
    public void Args_keep_their_types()
    {
        Assert.True(Catalog["captions_on"].Args["enabled"]!.GetValue<bool>());
        Assert.Equal("numbered", Catalog["list_start_numbered"].Args["list_type"]!.GetValue<string>());
    }
}
