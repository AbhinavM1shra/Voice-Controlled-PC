using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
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

    /// <summary>
    /// 29 Dec 2026: Word that has just started reads the clipboard late. After half a second it was the user's own again, and Word "has encountered a problem".
    /// </summary>
    [Fact]
    public async Task A_long_block_stays_on_the_clipboard_until_it_stands_in_the_text()
    {
        const string words = "Thank you all for finishing the project on time, it was a big task.";
        var clipboard = new TextInsertionTests.FakeClipboard();
        var fake = new FakePlatform { Insertion = new TextInsertion(clipboard) { RestoreAfter = TimeSpan.FromMilliseconds(30) } };
        var pasted = false;
        fake.Input.OnPress = keys => pasted |= keys is [Key.Ctrl, Key.V];
        var args = new JsonObject { ["text"] = words, ["verbatim"] = true, ["composed"] = true, ["layout"] = new JsonArray(Block("normal", words)) };

        var typing = Task.Run(() => TypeAsync(fake, args));
        await Task.Delay(400);
        Assert.True(pasted);
        Assert.Equal(words, clipboard.Text); // the box doesn't show it yet
        Assert.False(typing.IsCompleted); // and the next block waits, or it would take the place of this one

        fake.Body.Editor!.Type(words);
        Assert.Equal(ActionStatus.Done, (await typing).Status);
        await fake.Insertion!.SettledAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("the user's own", clipboard.Text);
    }

    /// <summary>29 Dec 2026: Word was busy with a new page and didn't say which box has the cursor. "Make it shorter" could take nothing away then.</summary>
    [Fact]
    public async Task Where_it_was_written_is_asked_again()
    {
        var fake = new FakePlatform { Tree = { Unsure = 2 } };
        Assert.Same(fake.Body, (await TypeAsync(fake, Args())).TypedInto);
    }

    /// <summary>29 Dec 2026: the last item of every written list lost its bullet: "Normal" was given while the cursor still stood in it.</summary>
    [Fact]
    public async Task The_last_item_of_a_list_stays_one()
    {
        var fake = new FakePlatform();
        var args = new JsonObject { ["text"] = "- cake\n- songs", ["verbatim"] = true, ["composed"] = true, ["layout"] = new JsonArray(Block("bullet", "cake"), Block("bullet", "songs")) };
        await TypeAsync(fake, args);
        Assert.Equal(["Enter"], fake.Input.Pressed);
        Assert.Equal(["* ", "cake", "songs"], fake.Input.Typed);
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
