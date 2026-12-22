using System.Text.Json.Nodes;
using Assistant.Act.Handlers;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>
/// Review of 9 Dec, the rest of issue 2: Block 10 runs one action at a time, so a command spoken
/// while it is still typing waits in the queue. Moving to another app before it runs makes the
/// focus watcher read the screen again; the queued intent's snapshot was then no longer the
/// latest, PreFlight skipped focus_changed, and the action went to whatever app was in front.
/// Now Block 10 checks against the app of the intent's own snapshot (the screen model keeps its
/// recent snapshots), and a chain step after an open or a switch against the app that step
/// brought to the front.
/// </summary>
public class QueuedFocusTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    /// <summary>The first type_text holds the queue until <c>release</c> is set; <c>started</c> completes once it types.</summary>
    private static (FakePlatform Fake, StaticScreen Screen, TaskCompletionSource Started, ManualResetEventSlim Release) Busy()
    {
        var fake = new FakePlatform();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new ManualResetEventSlim();
        fake.Input.OnType = cancel =>
        {
            if (started.TrySetResult()) release.Wait(cancel);
        };
        return (fake, new StaticScreen(fake.Screen), started, release);
    }

    private static ScreenSnapshot TeamsSnapshot(int snapshotId) => Screens.Outlook(snapshotId) with
    {
        FocusedApp = new FocusedApp("ms-teams.exe", "Teams", "Chat"),
        Controls = [],
    };

    [Fact]
    public async Task A_dictation_queued_behind_typing_is_not_typed_into_the_app_switched_to_meanwhile()
    {
        var (fake, screen, started, release) = Busy();
        using var t = new TestExecutor(HandlerSet.Create(fake.Platform), screen: screen);

        var first = t.Executor.Run(Intents.Dictation("Dear team,"));
        await started.Task.WaitAsync(Wait);
        var second = t.Executor.Run(Intents.Dictation("the report is attached.")); // snapshot 900: Outlook
        // While the first sentence is still being typed, the user moves to Teams; the focus watcher reads it.
        fake.FocusOtherApp("ms-teams", 300, 3);
        screen.Current = TeamsSnapshot(901);
        release.Set();

        await first.WaitAsync(Wait);
        var result = await second.WaitAsync(Wait);

        ContractSchema.AssertValid(result);
        Assert.Equal(ActionStatus.Blocked, result.Status);
        Assert.Equal(ActionErrors.FocusChanged, result.Error);
        Assert.Equal(["Dear team,"], fake.Input.Typed);
    }

    [Fact]
    public async Task A_queued_dictation_still_runs_when_only_a_newer_snapshot_of_the_same_app_came_in()
    {
        var (fake, screen, started, release) = Busy();
        using var t = new TestExecutor(HandlerSet.Create(fake.Platform), screen: screen);

        var first = t.Executor.Run(Intents.Dictation("Dear team,"));
        await started.Task.WaitAsync(Wait);
        var second = t.Executor.Run(Intents.Dictation("the report is attached."));
        screen.Current = Screens.Outlook(snapshotId: 901); // the next utterance read Outlook again
        release.Set();

        await first.WaitAsync(Wait);
        var result = await second.WaitAsync(Wait);

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.Equal(["Dear team,", " the report is attached."], fake.Input.Typed); // a space after our own dictation in this field
    }

    [Fact]
    public async Task A_snapshot_the_screen_model_has_forgotten_falls_back_to_skipping_the_check()
    {
        // A screen model without history (Find answers only for Current) knows nothing older: as before 9 Dec.
        var (fake, _, started, release) = Busy();
        var screen = new ForgetfulScreen(fake.Screen);
        using var t = new TestExecutor(HandlerSet.Create(fake.Platform), screen: screen);

        var first = t.Executor.Run(Intents.Dictation("Dear team,"));
        await started.Task.WaitAsync(Wait);
        var second = t.Executor.Run(Intents.Dictation("the report is attached."));
        screen.Current = Screens.Outlook(snapshotId: 901);
        release.Set();

        await first.WaitAsync(Wait);
        var result = await second.WaitAsync(Wait);

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.Contains(ReadLog(t).Last(), n => n.Contains("focus_changed check skipped", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_chain_step_after_a_switch_checks_the_app_the_switch_brought_up()
    {
        // "switch to word and copy": both parts were made from snapshot 900 (Outlook), same utterance.
        var fake = new FakePlatform();
        fake.Windows.Add(2, 200, "WINWORD", "Report.docx - Word", "OpusApp");
        var screen = new StaticScreen(fake.Screen); // the focus watcher has not read Word yet
        using var t = new TestExecutor(HandlerSet.Create(fake.Platform), screen: screen);
        var utterance = 4242;

        var switched = await t.Executor.Run(Intents.Command(IntentAction.SwitchApp, args: new JsonObject { ["app"] = "word" }) with { UtteranceId = utterance }).WaitAsync(Wait);
        var copied = await t.Executor.Run(Intents.Command(IntentAction.Copy) with { UtteranceId = utterance }).WaitAsync(Wait);

        Assert.Equal(ActionStatus.Done, switched.Status);
        Assert.Equal(ActionStatus.Done, copied.Status);
        Assert.Equal(["Ctrl+C"], fake.Input.Pressed);
    }

    [Fact]
    public async Task A_chain_step_is_blocked_if_the_user_left_the_app_the_switch_brought_up()
    {
        var fake = new FakePlatform();
        fake.Windows.Add(2, 200, "WINWORD", "Report.docx - Word", "OpusApp");
        var screen = new StaticScreen(fake.Screen);
        using var t = new TestExecutor(HandlerSet.Create(fake.Platform), screen: screen);
        var utterance = 4243;

        var switched = await t.Executor.Run(Intents.Command(IntentAction.SwitchApp, args: new JsonObject { ["app"] = "word" }) with { UtteranceId = utterance }).WaitAsync(Wait);
        fake.FocusOtherApp("ms-teams", 300, 3); // before the next step runs
        screen.Current = TeamsSnapshot(901);
        var copied = await t.Executor.Run(Intents.Command(IntentAction.Copy) with { UtteranceId = utterance }).WaitAsync(Wait);

        Assert.Equal(ActionStatus.Done, switched.Status);
        Assert.Equal(ActionStatus.Blocked, copied.Status);
        Assert.Equal(ActionErrors.FocusChanged, copied.Error);
        Assert.Empty(fake.Input.Pressed);
    }

    [Fact]
    public async Task The_app_a_switch_brought_up_counts_only_for_the_rest_of_its_utterance()
    {
        var fake = new FakePlatform();
        fake.Windows.Add(2, 200, "WINWORD", "Report.docx - Word", "OpusApp");
        var screen = new StaticScreen(fake.Screen);
        using var t = new TestExecutor(HandlerSet.Create(fake.Platform), screen: screen);

        await t.Executor.Run(Intents.Command(IntentAction.SwitchApp, args: new JsonObject { ["app"] = "word" }) with { UtteranceId = 4244 }).WaitAsync(Wait);
        // A later utterance made from the Outlook snapshot (the screen model has not read Word): Word is in front.
        var copied = await t.Executor.Run(Intents.Command(IntentAction.Copy) with { UtteranceId = 4245 }).WaitAsync(Wait);

        Assert.Equal(ActionStatus.Blocked, copied.Status);
        Assert.Equal(ActionErrors.FocusChanged, copied.Error);
    }

    /// <summary>
    /// 22 Dec 2026 (live run 15:28): an app was opened by voice, then the user moved to another one. A gesture carries the
    /// last utterance's id, so 281 of them were held to the opened app and blocked. A gesture is for the app of its own
    /// snapshot; pointing while speaking is still a step of what was said.
    /// </summary>
    [Theory]
    [InlineData(IntentSource.VisionGesture, 901, true)]
    [InlineData(IntentSource.VisionGesture, 900, false)] // the app changed after the gesture's own screen read
    [InlineData(IntentSource.SpeechPointer, 901, false)]
    public async Task A_gesture_after_a_spoken_switch_is_for_the_app_in_front_when_it_was_made(IntentSource source, int snapshotId, bool runs)
    {
        var fake = new FakePlatform();
        fake.Windows.Add(2, 200, "WINWORD", "Report.docx - Word", "OpusApp");
        var screen = new StaticScreen(fake.Screen);
        using var t = new TestExecutor(HandlerSet.Create(fake.Platform), screen: screen);
        const int utterance = 4246;

        await t.Executor.Run(Intents.Command(IntentAction.SwitchApp, args: new JsonObject { ["app"] = "word" }) with { UtteranceId = utterance }).WaitAsync(Wait);
        fake.FocusOtherApp("ms-teams", 300, 3);
        screen.Current = TeamsSnapshot(901);
        var gesture = await t.Executor.Run(Intents.Command(IntentAction.Copy) with { UtteranceId = utterance, SnapshotId = snapshotId, Source = source }).WaitAsync(Wait);

        Assert.Equal(runs ? ActionStatus.Done : ActionStatus.Blocked, gesture.Status);
        Assert.Equal(runs ? ["Ctrl+C"] : [], fake.Input.Pressed);
    }

    [Fact]
    public async Task A_gesture_between_two_spoken_steps_does_not_change_the_app_they_are_for()
    {
        var fake = new FakePlatform();
        fake.Windows.Add(2, 200, "WINWORD", "Report.docx - Word", "OpusApp");
        var screen = new StaticScreen(fake.Screen);
        using var t = new TestExecutor(HandlerSet.Create(fake.Platform), screen: screen);
        const int utterance = 4247;
        Intent Switch(string app) => Intents.Command(IntentAction.SwitchApp, args: new JsonObject { ["app"] = app }) with { UtteranceId = utterance };

        await t.Executor.Run(Switch("word")).WaitAsync(Wait);
        await t.Executor.Run(Switch("outlook") with { Source = IntentSource.VisionGesture }).WaitAsync(Wait);
        var copied = await t.Executor.Run(Intents.Command(IntentAction.Copy) with { UtteranceId = utterance }).WaitAsync(Wait);

        Assert.Equal(ActionErrors.FocusChanged, copied.Error); // Outlook is in front; the spoken steps are for Word
        Assert.Empty(fake.Input.Pressed);
    }

    [Fact]
    public void Recent_snapshots_keep_the_last_ones_and_forget_the_oldest()
    {
        var recent = new Platform.RecentSnapshots(capacity: 2);
        recent.Add(Screens.Outlook(1));
        recent.Add(Screens.Outlook(2));
        recent.Add(Screens.Outlook(3));

        Assert.Null(recent.Find(1));
        Assert.Equal(2, recent.Find(2)!.SnapshotId);
        Assert.Equal(3, recent.Find(3)!.SnapshotId);
    }

    private static List<List<string>> ReadLog(TestExecutor t) =>
        [.. File.ReadAllLines(t.LogPath).Select(l => JsonNode.Parse(l)!["notes"]!.AsArray().Select(n => n!.GetValue<string>()).ToList())];

    /// <summary>A screen model that keeps no history: <see cref="IScreenModel.Find"/>'s default.</summary>
    private sealed class ForgetfulScreen(ScreenSnapshot snapshot) : IScreenModel
    {
        public ScreenSnapshot Current { get; set; } = snapshot;
    }
}
