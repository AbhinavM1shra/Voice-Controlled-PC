using Assistant.Act.Handlers;
using Assistant.Act.Safety;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>
/// Review of 8 Dec: a "yes" to Block 9's question must not act on a different app.
/// In Assistant.Voice every utterance (the "yes" included) starts a new screen read, so by the
/// time the confirmed intent runs its snapshot is never the latest one. PreFlight used to skip
/// focus_changed then, and ElementResolver looked the target up by name in whatever window was in
/// front: the other app's Send was pressed. Now Block 9 keeps the screen it asked on
/// (ActContext.AskedOn) and PreFlight checks the app in front against it.
/// </summary>
public class ReviewReproTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task A_yes_after_switching_apps_does_not_press_Send_in_the_new_app()
    {
        var fake = new FakePlatform();
        var screen = new StaticScreen(Screens.Outlook()); // snapshot 900: Outlook
        using var t = new TestExecutor(HandlerSet.Create(fake.Platform), new SafetyOptions { RiskWords = ["send"] }, screen: screen);

        var asked = await t.Executor.Run(Intents.Command(IntentAction.Invoke, 0.95, Intents.Send)).WaitAsync(Wait);
        Assert.Equal(ActionStatus.NeedsConfirm, asked.Status); // "Send? Say yes or no."

        // The user moves to another app that has its own Send button...
        fake.FocusOtherApp("ms-teams", 300, 3);
        var teams = new FakeUiElement { Name = "Chat | Microsoft Teams", ControlType = "Window", WindowHandle = 3, ProcessId = 300 };
        fake.Tree.Windows[3] = teams;
        var teamsSend = new FakeUiElement { Name = "Send", ControlType = "Button", Parent = teams, ProcessId = 300, CanInvoke = true };
        lock (fake.Tree.Descendants) fake.Tree.Descendants.Add(teamsSend);
        // ...and says "yes": its start of speech reads the screen again, so a newer snapshot is current.
        screen.Current = Screens.Outlook(snapshotId: 901) with { FocusedApp = new FocusedApp("ms-teams.exe", "Teams", "Chat") };

        var result = await t.Executor.Confirm()!.WaitAsync(Wait);

        Assert.Empty(teamsSend.Calls);
        Assert.Equal(ActionStatus.Blocked, result.Status);
        Assert.Equal(ActionErrors.FocusChanged, result.Error);
    }

    [Fact]
    public async Task The_same_yes_is_blocked_while_the_snapshot_is_still_current()
    {
        var fake = new FakePlatform();
        var screen = new StaticScreen(Screens.Outlook());
        using var t = new TestExecutor(HandlerSet.Create(fake.Platform), new SafetyOptions { RiskWords = ["send"] }, screen: screen);

        var asked = await t.Executor.Run(Intents.Command(IntentAction.Invoke, 0.95, Intents.Send)).WaitAsync(Wait);
        Assert.Equal(ActionStatus.NeedsConfirm, asked.Status);
        fake.FocusOtherApp("ms-teams", 300, 3);

        var result = await t.Executor.Confirm()!.WaitAsync(Wait);

        Assert.Equal(ActionStatus.Blocked, result.Status);
        Assert.Equal(ActionErrors.FocusChanged, result.Error);
    }

    [Fact]
    public async Task A_yes_in_the_same_app_still_runs_after_the_screen_was_read_again()
    {
        var fake = new FakePlatform();
        var send = fake.AddControl("Send", "Button", "SendButton");
        send.CanInvoke = true;
        var screen = new StaticScreen(Screens.Outlook());
        using var t = new TestExecutor(HandlerSet.Create(fake.Platform), new SafetyOptions { RiskWords = ["send"] }, screen: screen);

        var asked = await t.Executor.Run(Intents.Command(IntentAction.Invoke, 0.95, Intents.Send)).WaitAsync(Wait);
        Assert.Equal(ActionStatus.NeedsConfirm, asked.Status);
        screen.Current = Screens.Outlook(snapshotId: 901); // the "yes" read Outlook again

        var result = await t.Executor.Confirm()!.WaitAsync(Wait);

        Assert.NotEqual(ActionStatus.Blocked, result.Status);
        Assert.Equal(["Invoke"], send.Calls);
    }

    /// <summary>"Click 9", a "Send" in every row: the one with the number is pressed after the yes, also when the screen has been read so often meanwhile that its own reading is forgotten.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(40)]
    public async Task After_the_yes_the_one_with_the_number_is_pressed(int readings)
    {
        var fake = new FakePlatform();
        var rows = Enumerable.Range(0, 3).Select(i => fake.AddControl("Send", "Button", "SendButton")).ToList();
        for (var i = 0; i < rows.Count; i++) (rows[i].CanInvoke, rows[i].Place) = (true, [900, 200 + 40 * i, 64, 32]);
        var before = Screens.Outlook();
        before = before with { Controls = [.. before.Controls, new ControlInfo("c9", "Send", "Button", "SendButton", [900, 240, 64, 32], [ControlPattern.Invoke], true)] };
        var screen = new StaticScreen(before);
        using var t = new TestExecutor(HandlerSet.Create(fake.Platform), new SafetyOptions { RiskWords = ["send"] }, screen: screen);

        var asked = await t.Executor.Run(Intents.Command(IntentAction.ClickNumber, 0.95, new IntentTarget("c9", "Send", "Button", "Outlook"))).WaitAsync(Wait);
        Assert.Equal(ActionStatus.NeedsConfirm, asked.Status);
        for (var i = 1; i <= readings; i++) screen.Current = Screens.Outlook(snapshotId: 900 + i);
        await t.Executor.Confirm()!.WaitAsync(Wait);

        Assert.Equal([[], ["Invoke"], []], rows.Select(r => r.Calls));
    }

    [Fact]
    public async Task A_screen_model_that_knows_no_app_does_not_block_the_yes()
    {
        // A caller may have no screen model: its snapshot names no app (NoScreen).
        var fake = new FakePlatform();
        var send = fake.AddControl("Send", "Button", "SendButton");
        send.CanInvoke = true;
        var screen = new StaticScreen(Screens.Outlook(snapshotId: 0) with { FocusedApp = new FocusedApp("", "", ""), Controls = [] });
        using var t = new TestExecutor(HandlerSet.Create(fake.Platform), new SafetyOptions { RiskWords = ["send"] }, screen: screen);

        var asked = await t.Executor.Run(Intents.Command(IntentAction.Invoke, 0.95, Intents.Send)).WaitAsync(Wait);
        Assert.Equal(ActionStatus.NeedsConfirm, asked.Status);

        var result = await t.Executor.Confirm()!.WaitAsync(Wait);

        Assert.NotEqual(ActionStatus.Blocked, result.Status);
        Assert.Equal(["Invoke"], send.Calls);
    }
}
