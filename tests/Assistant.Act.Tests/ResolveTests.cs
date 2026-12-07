using System.Text.Json.Nodes;
using Assistant.Act.Platform;
using Assistant.Act.Resolve;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>Finding the target and the pre-flight checks (Phase 3), with fakes.</summary>
public class ResolveTests
{
    // ---- Target kind -----------------------------------------------------------------------

    [Theory]
    [InlineData(IntentAction.CloseWindow, TargetKind.Window)]
    [InlineData(IntentAction.MinimizeWindow, TargetKind.Window)]
    [InlineData(IntentAction.GoBack, TargetKind.Window)]
    [InlineData(IntentAction.Copy, TargetKind.FocusedField)]
    [InlineData(IntentAction.NewLine, TargetKind.FocusedField)]
    [InlineData(IntentAction.TypeText, TargetKind.FocusedField)]
    [InlineData(IntentAction.Invoke, TargetKind.Control)]
    [InlineData(IntentAction.Toggle, TargetKind.Control)]
    public void Target_kind_follows_commands_yaml(IntentAction action, TargetKind expected)
    {
        var fake = new FakePlatform();
        Assert.Equal(expected, ActionTargets.Classify(fake.Context(Intents.Command(action, target: Intents.Send))));
    }

    [Fact]
    public void A_window_typed_target_is_the_foreground_window()
    {
        var fake = new FakePlatform();
        var target = new IntentTarget("c1", "Report.docx - Word", "Window", "Word");
        Assert.Equal(TargetKind.Window, ActionTargets.Classify(fake.Context(Intents.Command(IntentAction.Invoke, target: target))));
    }

    [Fact]
    public void Focus_with_a_direction_is_the_focused_field_and_scroll_without_target_the_window()
    {
        var fake = new FakePlatform();
        var next = Intents.Command(IntentAction.Focus, args: new JsonObject { ["direction"] = "next" });
        Assert.Equal(TargetKind.FocusedField, ActionTargets.Classify(fake.Context(next)));
        Assert.Equal(TargetKind.Window, ActionTargets.Classify(fake.Context(Intents.Command(IntentAction.Scroll))));
        Assert.Equal(TargetKind.None, ActionTargets.Classify(fake.Context(Intents.Command(IntentAction.OpenApp))));
    }

    [Fact]
    public void A_target_that_is_the_snapshots_focused_field_resolves_to_the_focused_element()
    {
        var fake = new FakePlatform();
        var body = new IntentTarget("c4", "Message body", "Document", "Outlook");
        Assert.Equal(TargetKind.FocusedField, ActionTargets.Classify(fake.Context(Intents.Command(IntentAction.Invoke, target: body))));
    }

    // ---- Finding the control ---------------------------------------------------------------

    [Fact]
    public async Task Current_snapshot_finds_the_control_by_automation_id_first()
    {
        var fake = new FakePlatform();
        fake.AddControl("Send", "Button");                                      // same name, wrong id
        var real = fake.AddControl("Send (Ctrl+Enter)", "Button", "SendButton"); // the snapshot's automation_id

        var found = await new ElementResolver(fake.Platform)
            .ResolveAsync(fake.Context(Intents.Command(IntentAction.Invoke, target: Intents.Send)), TargetKind.Control, default);

        Assert.Same(real, found);
        Assert.Equal(new ElementQuery("SendButton", null, "Button"), fake.Tree.Queries[0]);
    }

    [Fact]
    public async Task Falls_back_to_name_and_type_then_name_alone()
    {
        var fake = new FakePlatform();
        var split = fake.AddControl("Send", "SplitButton");

        var found = await new ElementResolver(fake.Platform)
            .ResolveAsync(fake.Context(Intents.Command(IntentAction.Invoke, target: Intents.Send)), TargetKind.Control, default);

        Assert.Same(split, found);
        Assert.Equal(
            [new ElementQuery("SendButton", null, "Button"), new ElementQuery(null, "Send", "Button"), new ElementQuery(null, "Send", null)],
            fake.Tree.Queries.Take(3));
    }

    [Fact]
    public async Task An_old_snapshot_searches_by_name_only_and_notes_it()
    {
        var fake = new FakePlatform();
        var send = fake.AddControl("Send", "Button", "SendButton");
        var context = fake.Context(Intents.Command(IntentAction.Invoke, target: Intents.Send, snapshotId: -1));

        var found = await new ElementResolver(fake.Platform).ResolveAsync(context, TargetKind.Control, default);

        Assert.Same(send, found);
        Assert.DoesNotContain(fake.Tree.Queries, q => q.AutomationId is not null);
        Assert.Contains(context.Notes, n => n.Contains("by name"));
    }

    [Fact]
    public async Task A_control_that_never_appears_gives_null_after_the_find_timeout()
    {
        var fake = new FakePlatform();

        var found = await new ElementResolver(fake.Platform)
            .ResolveAsync(fake.Context(Intents.Command(IntentAction.Invoke, target: Intents.Send)), TargetKind.Control, default);

        Assert.Null(found);
        Assert.True(fake.Tree.Queries.Count > 3, "it should keep looking until the timeout");
    }

    [Fact]
    public async Task A_control_that_appears_late_is_found()
    {
        var fake = new FakePlatform();
        var resolving = new ElementResolver(fake.Platform)
            .ResolveAsync(fake.Context(Intents.Command(IntentAction.Invoke, target: Intents.Send)), TargetKind.Control, default);
        await Task.Delay(15);
        var send = fake.AddControl("Send", "Button", "SendButton");

        Assert.Same(send, await resolving);
    }

    [Fact]
    public async Task Window_and_focused_field_need_no_search()
    {
        var fake = new FakePlatform();
        var resolver = new ElementResolver(fake.Platform);
        var context = fake.Context(Intents.Command(IntentAction.Copy));

        Assert.Same(fake.Window, await resolver.ResolveAsync(context, TargetKind.Window, default));
        Assert.Same(fake.Body, await resolver.ResolveAsync(context, TargetKind.FocusedField, default));
        Assert.Empty(fake.Tree.Queries);
    }

    // ---- Pre-flight ------------------------------------------------------------------------

    [Fact]
    public async Task Pre_flight_passes_when_nothing_is_wrong()
    {
        var fake = new FakePlatform();
        Assert.Null(await new PreFlight(fake.Platform).CheckAsync(fake.Context(Intents.Command(IntentAction.Copy)), default));
    }

    [Fact]
    public async Task Focus_changed_blocks_when_another_app_is_in_front()
    {
        var fake = new FakePlatform();
        fake.FocusOtherApp();

        var outcome = await new PreFlight(fake.Platform).CheckAsync(fake.Context(Intents.Command(IntentAction.Copy)), default);

        Assert.Equal(ActionStatus.Blocked, outcome!.Status);
        Assert.Equal(ActionErrors.FocusChanged, outcome.Error);
        Assert.Equal(SayKeys.BlockedFocusChanged, outcome.Say!.Key);
        Assert.Equal("Outlook", outcome.Say.Args["app"]!.GetValue<string>());
    }

    [Fact]
    public async Task Focus_changed_is_skipped_and_noted_when_the_snapshot_moved_on()
    {
        var fake = new FakePlatform();
        fake.FocusOtherApp();
        var context = fake.Context(Intents.Command(IntentAction.Copy, snapshotId: 899));

        Assert.Null(await new PreFlight(fake.Platform).CheckAsync(context, default));
        Assert.Contains(context.Notes, n => n.StartsWith("focus_changed check skipped"));
    }

    [Fact]
    public async Task An_elevated_window_is_blocked_unless_we_are_elevated_too()
    {
        var fake = new FakePlatform();
        fake.Windows.Elevated.Add(100);

        var outcome = await new PreFlight(fake.Platform).CheckAsync(fake.Context(Intents.Command(IntentAction.Copy)), default);
        Assert.Equal(ActionErrors.ElevatedWindow, outcome!.Error);
        Assert.Equal(SayKeys.BlockedElevatedWindow, outcome.Say!.Key);

        fake.Windows.SelfIsElevated = true;
        Assert.Null(await new PreFlight(fake.Platform).CheckAsync(fake.Context(Intents.Command(IntentAction.Copy)), default));
    }

    [Fact]
    public async Task Held_keys_block_after_the_wait()
    {
        var fake = new FakePlatform();
        fake.Input.Held = () => ["ctrl"];

        var outcome = await new PreFlight(fake.Platform).CheckAsync(fake.Context(Intents.Command(IntentAction.Paste)), default);

        Assert.Equal(ActionErrors.KeysHeld, outcome!.Error);
        Assert.Equal(["ctrl"], outcome.Say!.Args["keys"]!.AsArray().Select(n => n!.GetValue<string>()));
    }

    [Fact]
    public async Task Keys_released_within_the_wait_pass()
    {
        var fake = new FakePlatform();
        var checks = 0;
        fake.Input.Held = () => ++checks < 3 ? ["shift"] : [];

        Assert.Null(await new PreFlight(fake.Platform).CheckAsync(fake.Context(Intents.Command(IntentAction.Paste)), default));
    }

    [Theory]
    [InlineData(IntentAction.NewLine, true)]
    [InlineData(IntentAction.NewParagraph, true)]
    [InlineData(IntentAction.TypeText, false)]
    public async Task Enter_in_a_terminal_is_blocked(IntentAction action, bool blocked)
    {
        var fake = new FakePlatform { Screen = Screens.Outlook(field: new FocusedField("Terminal", "Document", FieldKind.Terminal, false)) };

        var outcome = await new PreFlight(fake.Platform).CheckAsync(fake.Context(Intents.Command(action)), default);

        Assert.Equal(blocked ? ActionErrors.TerminalEnter : null, outcome?.Error);
    }

    [Fact]
    public void A_disabled_control_fails_not_enabled()
    {
        var outcome = PreFlight.CheckEnabled(new FakeUiElement { IsEnabled = false }, "Send");
        Assert.Equal(ActionStatus.Failed, outcome!.Status);
        Assert.Equal(ActionErrors.NotEnabled, outcome.Error);
        Assert.Null(PreFlight.CheckEnabled(new FakeUiElement(), "Send"));
    }

    [Theory]
    [InlineData("WINWORD", "WINWORD.EXE", true)]
    [InlineData("outlook", "OUTLOOK.EXE", true)]
    [InlineData("WINWORD", "OUTLOOK.EXE", false)]
    public void Process_names_compare_without_exe_and_case(string a, string b, bool same)
    {
        Assert.Equal(same, PreFlight.SameProcess(a, b));
    }
}
