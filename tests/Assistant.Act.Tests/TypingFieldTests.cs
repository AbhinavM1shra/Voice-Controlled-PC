using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>23 Dec 2026 (act.check_field): a plan that clicked a field types only when that field has the cursor.</summary>
public class TypingFieldTests
{
    private static readonly int[] SubjectAt = [200, 100, 600, 30];

    private static Intent Type(string name = "Subject", string type = "Edit", int[]? rect = null, bool alone = true)
    {
        var into = new JsonObject { ["name"] = name, ["control_type"] = type, ["alone"] = alone };
        if (rect is not null) into["rect"] = new JsonArray([.. rect.Select(v => (JsonNode?)JsonValue.Create(v))]);
        return Intents.Command(IntentAction.TypeText, args: new JsonObject { ["text"] = "hello", ["into"] = into });
    }

    private static async Task<(ActOutcome Outcome, ActContext Context)> Run(FakePlatform fake, Intent intent)
    {
        var context = fake.Context(intent);
        return (await new TypeTextHandler(fake.Platform).ExecuteAsync(context, default), context);
    }

    [Fact]
    public async Task It_types_when_the_field_has_the_cursor()
    {
        var fake = new FakePlatform();
        fake.Tree.Focused = fake.AddControl("Subject", "Edit", rect: SubjectAt);

        var (outcome, _) = await Run(fake, Type(rect: SubjectAt));

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal(["hello"], fake.Input.Typed);
    }

    [Fact]
    public async Task A_field_that_takes_the_cursor_late_is_waited_for()
    {
        var fake = new FakePlatform();
        var subject = fake.AddControl("Subject", "Edit", rect: SubjectAt);
        _ = Task.Run(async () => { await Task.Delay(15); fake.Tree.Focused = subject; });

        var (outcome, _) = await Run(fake, Type(rect: SubjectAt));

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal(["hello"], fake.Input.Typed);
    }

    [Fact]
    public async Task A_field_without_the_cursor_is_given_it_once()
    {
        var fake = new FakePlatform();
        var subject = fake.AddControl("Subject", "Edit", rect: SubjectAt);
        subject.OnFocus = () => fake.Tree.Focused = subject;

        var (outcome, _) = await Run(fake, Type(rect: SubjectAt));

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal(["SetFocus"], subject.Calls);
        Assert.Equal(["hello"], fake.Input.Typed);
    }

    [Fact]
    public async Task When_another_box_keeps_the_cursor_nothing_is_typed()
    {
        var fake = new FakePlatform(); // the message body has the cursor
        fake.AddControl("Subject", "Edit", rect: SubjectAt);

        var (outcome, _) = await Run(fake, Type(rect: SubjectAt));

        Assert.Equal(ActionStatus.Failed, outcome.Status);
        Assert.Equal(ActionErrors.FieldNotFocused, outcome.Error);
        Assert.Null(outcome.Verified); // nothing was done, so the plan may ask the model once more
        Assert.Contains("Subject", outcome.Say!.Args["why"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Empty(fake.Input.Typed);
    }

    [Fact]
    public async Task Another_field_with_the_same_name_is_not_it()
    {
        var fake = new FakePlatform();
        fake.Tree.Focused = fake.AddControl("Name", "Edit", rect: [200, 100, 300, 30]);
        fake.AddControl("Name", "Edit", rect: [200, 300, 300, 30]);

        var (outcome, _) = await Run(fake, Type("Name", rect: [200, 300, 300, 30], alone: false));

        Assert.Equal(ActionErrors.FieldNotFocused, outcome.Error);
        Assert.Empty(fake.Input.Typed);
    }

    [Fact]
    public async Task A_box_that_drops_its_hint_when_it_has_the_cursor_is_known_by_its_place()
    {
        var fake = new FakePlatform();
        fake.Tree.Focused = fake.AddControl("", "Edit", rect: SubjectAt); // it was "Search" before the click

        var (outcome, _) = await Run(fake, Type("Search", "ComboBox", SubjectAt));

        Assert.Equal(ActionStatus.Done, outcome.Status);
    }

    [Fact]
    public async Task The_part_of_the_field_that_takes_the_text_counts_as_the_field()
    {
        var fake = new FakePlatform();
        var box = fake.AddControl("To", "ComboBox", rect: SubjectAt);
        fake.Tree.Focused = new FakeUiElement { Name = "", ControlType = "Edit", Parent = box };

        var (outcome, _) = await Run(fake, Type("To", "ComboBox", SubjectAt));

        Assert.Equal(ActionStatus.Done, outcome.Status);
    }

    [Fact]
    public async Task When_the_cursor_cannot_be_read_it_types_as_before()
    {
        var fake = new FakePlatform();
        fake.Tree.Focused = null;

        var (outcome, context) = await Run(fake, Type(rect: SubjectAt));

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Contains(context.Notes, n => n.Contains("typed anyway", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Dictation_is_typed_wherever_the_cursor_is()
    {
        var fake = new FakePlatform();
        var (outcome, _) = await Run(fake, Intents.Dictation("hello"));

        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Equal(["hello"], fake.Input.Typed);
    }

    /// <summary>Ours (28 Dec 2026): a chat app names its box after the person, and the app writes no names into its log.</summary>
    [Fact]
    public async Task The_name_of_the_field_stays_out_of_the_apps_log()
    {
        var fake = new FakePlatform();
        fake.AddControl("Message Rahul Sharma", "Edit", rect: SubjectAt);
        var intent = Type("Message Rahul Sharma", rect: SubjectAt);
        var (outcome, context) = await Run(fake, intent);

        var result = new ActionResult
        {
            TMs = 1, IntentId = 1, UtteranceId = 1, SnapshotId = 1, Action = intent.Action, Target = null, Status = outcome.Status, Verified = null, Method = ExecMethod.None,
            StateBefore = null, StateAfter = null, Error = outcome.Error, Sensitive = false, Say = outcome.Say, Undo = null, ExecMs = 1, VerifyMs = 0,
        };
        Assert.Contains("Rahul", ActLog.Line(result, null, context.Notes, keepsNames: true).ToJsonString(), StringComparison.Ordinal);
        var app = ActLog.Line(result, null, context.Notes, keepsNames: false).ToJsonString();
        Assert.DoesNotContain("Rahul", app, StringComparison.Ordinal);
        Assert.Contains("the cursor is not in", app, StringComparison.Ordinal);
    }
}
