using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Safety;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>Talk and act (21 Dec 2026): text the planner wrote, typed with its layout in Word and Outlook.</summary>
public class ComposedTextTests
{
    private static JsonObject Args(bool confirm = false)
    {
        var args = new JsonObject
        {
            ["text"] = "Thank You\n\nThanks for coming.\n\n- cake\n- songs\n\nSee you soon.",
            ["verbatim"] = true,
            ["composed"] = true,
            ["layout"] = new JsonArray(
                Block("heading_1", "Thank You"), Block("normal", "Thanks for coming."),
                Block("bullet", "cake"), Block("bullet", "songs"), Block("normal", "See you soon.")),
        };
        if (confirm) args["confirm_text"] = true;
        return args;
    }

    private static JsonObject Block(string style, string text) => new() { ["style"] = style, ["text"] = text };

    private static async Task<ActOutcome> TypeAsync(FakePlatform fake, JsonObject args) =>
        await new TypeTextHandler(fake.Platform).ExecuteAsync(fake.Context(Intents.Command(IntentAction.TypeText, args: args)), CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(5));

    [Fact]
    public async Task In_rich_text_each_block_gets_the_editors_own_style()
    {
        var fake = new FakePlatform(); // Outlook's message body: rich text

        var outcome = await TypeAsync(fake, Args());

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal(["Ctrl+Shift+N", "Ctrl+Alt+D1", "Enter", "Ctrl+Shift+N", "Enter", "Enter", "Enter", "Ctrl+Shift+N"], fake.Input.Pressed);
        Assert.Equal(["Thank You", "Thanks for coming.", "* ", "cake", "songs", "See you soon."], fake.Input.Typed);
        Assert.Equal(49 + 4, outcome.TextLength); // the characters and the Enters, for "scratch that"
    }

    [Fact]
    public async Task Elsewhere_the_plain_text_is_typed()
    {
        var fake = new FakePlatform { Screen = Screens.Outlook(field: new FocusedField("Notes", "Edit", FieldKind.PlainText, IsPassword: false)) };

        var outcome = await TypeAsync(fake, Args());

        Assert.Empty(fake.Input.Pressed);
        Assert.Equal(["Thank You\n\nThanks for coming.\n\n- cake\n- songs\n\nSee you soon."], fake.Input.Typed);
        Assert.Equal(ActionStatus.Done, outcome.Status);
    }

    [Fact]
    public void Long_written_text_asks_first_only_when_marked()
    {
        var gate = new SafetyGate();
        Assert.Equal(GateReasons.WrittenText, gate.RiskOf(Intents.Command(IntentAction.TypeText, 0.99, args: Args(confirm: true))));
        Assert.Null(gate.RiskOf(Intents.Command(IntentAction.TypeText, 0.99, args: Args())));
    }
}
