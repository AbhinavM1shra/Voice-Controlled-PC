using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
using Assistant.Act.Safety;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>Fixes 1, step 5 (24 Dec 2026): "quit voice control" ends this program, whatever is in front, and never without a yes.</summary>
public class QuitHostTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    private static Intent Quit(double confidence = 0.9) =>
        Intents.Command(IntentAction.CloseWindow, confidence: confidence, args: new JsonObject { ["app"] = "Voice control", [SafetyGate.QuitHostArg] = true }) with { Target = null };

    private static (FakePlatform Fake, TestExecutor Executor, List<string> Asked) Ours(bool canQuit = true)
    {
        var fake = new FakePlatform();
        var asked = new List<string>();
        var platform = fake.Platform with { Host = new HostProgram("Voice control", () => { }) { Quit = canQuit ? () => asked.Add("quit") : null } };
        return (fake, new TestExecutor(HandlerSet.Create(platform)), asked);
    }

    [Theory]
    [InlineData(0.6)]
    [InlineData(0.85)]
    [InlineData(1.0)]
    public async Task It_always_asks_and_quits_only_after_a_yes(double confidence)
    {
        var (fake, executor, asked) = Ours();
        using var _ = executor;
        var question = await executor.Executor.Run(Quit(confidence)).WaitAsync(Wait);
        Assert.Equal((ActionStatus.NeedsConfirm, SayKeys.ConfirmAsk), (question.Status, question.Say!.Key));
        Assert.Equal((GateReasons.QuitHost, "Voice control"), (question.Say.Args["reason"]!.ToString(), question.Say.Args["name"]!.ToString()));
        Assert.Empty(asked);
        // Another window has come in front meanwhile: that is not what was asked about.
        fake.Windows.ForegroundHandle = 0;
        var done = await executor.Executor.Confirm()!.WaitAsync(Wait);
        Assert.Equal(ActionStatus.Done, done.Status);
        Assert.Equal(["quit"], asked);
        // No window was closed for it.
        Assert.DoesNotContain(fake.Windows.Calls, c => c.Contains("Close", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_no_leaves_it_on()
    {
        var (_, executor, asked) = Ours();
        using var __ = executor;
        await executor.Executor.Run(Quit()).WaitAsync(Wait);
        Assert.Equal(ActionStatus.Dropped, executor.Executor.Reject()!.Status);
        Assert.Null(executor.Executor.Confirm());
        Assert.Empty(asked);
    }

    /// <summary>27 Dec 2026: the camera goes off after a yes, and only then.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_camera_goes_off_after_a_yes(bool yes)
    {
        var fake = new FakePlatform();
        var platform = fake.Platform;
        var turned = new List<string>();
        platform.Switches.Turn = name => { turned.Add(name); return true; };
        using var executor = new TestExecutor(HandlerSet.Create(platform));
        var asked = await executor.Executor.Run(Intents.Command(IntentAction.SetMode, confidence: 0.95, args: new JsonObject { [SafetyGate.HostSwitchArg] = "camera_off" }) with { Target = null }).WaitAsync(Wait);
        Assert.Equal((ActionStatus.NeedsConfirm, 0), (asked.Status, turned.Count));
        if (yes) Assert.Equal(ActionStatus.Done, (await executor.Executor.Confirm()!.WaitAsync(Wait)).Status);
        else Assert.Equal(ActionStatus.Dropped, executor.Executor.Reject()!.Status);
        Assert.Equal(yes ? ["camera_off"] : [], turned);
        // Any other mode is as before, and asks nothing.
        Assert.Equal(ActionStatus.Done, (await executor.Executor.Run(Intents.Command(IntentAction.SetMode, confidence: 0.95, args: new JsonObject { ["mode"] = "dictation" }) with { Target = null }).WaitAsync(Wait)).Status);
    }

    [Fact]
    public async Task A_program_that_cannot_be_asked_says_so()
    {
        var (_, executor, _) = Ours(canQuit: false);
        using var __ = executor;
        await executor.Executor.Run(Quit()).WaitAsync(Wait);
        Assert.Equal(ActionStatus.Failed, (await executor.Executor.Confirm()!.WaitAsync(Wait)).Status);
    }

    /// <summary>"Close this window" is what it was, with the same question as before.</summary>
    [Fact]
    public void Any_other_close_is_still_about_the_window_in_front()
    {
        var gate = new SafetyGate();
        Assert.Equal(GateReasons.CloseWindow, gate.Judge(Intents.Command(IntentAction.CloseWindow)).Reason);
        Assert.Equal(new GateVerdict(GateDecision.Ask, GateReasons.QuitHost), gate.Judge(Quit()));
    }
}
