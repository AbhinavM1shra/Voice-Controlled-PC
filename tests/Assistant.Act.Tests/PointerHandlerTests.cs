using System.Text.Json.Nodes;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
using Assistant.Act.Safety;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>Vision lane, Step 2: the point actions ("click here", "drag this here", "close that") and how Block 9 treats them.</summary>
public class PointerHandlerTests
{
    private static readonly SafetyGate Gate = new(new SafetyOptions { RiskWords = ["send", "delete"] });

    private sealed class RecordingPointer : IPointer
    {
        public nint Under { get; set; } = 1;
        public List<string> Events { get; } = [];
        public Action? OnClick { get; set; }

        public nint WindowAt(int x, int y) => Under;

        public bool Click(int x, int y) => Click(x, y, "left", 1);

        public bool Click(int x, int y, string button, int clicks)
        {
            Events.Add($"{button} x{clicks} {x},{y}");
            OnClick?.Invoke();
            return true;
        }

        public bool Wheel(int x, int y, int notches)
        {
            Events.Add($"wheel {notches} {x},{y}");
            return true;
        }

        public bool CtrlWheel(int x, int y, int notches)
        {
            Events.Add($"ctrl+wheel {notches} {x},{y}");
            return true;
        }

        public bool Down(int x, int y, string button)
        {
            Events.Add($"down {button} {x},{y}");
            return true;
        }

        public bool MoveTo(int x, int y)
        {
            Events.Add($"move {x},{y}");
            return true;
        }

        public bool Up(int x, int y, string button)
        {
            Events.Add($"up {button} {x},{y}");
            return true;
        }

        public IReadOnlyList<int>? WindowRect(nint window) => [0, 0, 1200, 900];
    }

    private static (FakePlatform Fake, RecordingPointer Pointer, TestExecutor Run) Desktop()
    {
        var fake = new FakePlatform();
        var pointer = new RecordingPointer();
        return (fake, pointer, new TestExecutor(HandlerSet.Create(fake.Platform with { Pointer = pointer }), screen: new StaticScreen(fake.Screen)));
    }

    private static Intent Pointed(IntentAction action, IntentTarget? target = null, double confidence = 0.95, params (string Name, JsonNode? Value)[] args)
    {
        var json = new JsonObject { [SafetyGate.ExactPhraseArg] = true, ["deixis"] = "click_here" };
        foreach (var (name, value) in args) json[name] = value;
        return Intents.Command(action, confidence, target, json) with { Source = IntentSource.SpeechPointer };
    }

    [Fact]
    public async Task Click_here_clicks_the_point_with_the_button_and_count_asked()
    {
        var (fake, pointer, run) = Desktop();
        using var _ = run;
        pointer.OnClick = () => fake.Windows.Add(5, 100, "OUTLOOK", "Insert File", "#32770");

        var result = await run.Executor.Run(Pointed(IntentAction.ClickPoint, null, 0.95, ("x", 300), ("y", 200), ("button", "right"), ("clicks", 1)))
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.Equal(ExecMethod.Mouse, result.Method);
        Assert.True(result.Verified);
        Assert.Equal(["right x1 300,200"], pointer.Events);
        ContractSchema.AssertValid(result);
    }

    [Fact]
    public async Task Scroll_here_turns_the_wheel_at_the_point()
    {
        var (_, pointer, run) = Desktop();
        using var _ = run;

        var result = await run.Executor.Run(Pointed(IntentAction.ScrollPoint, null, 0.95, ("x", 640), ("y", 480), ("direction", "down"), ("amount", 3)))
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.Equal(["wheel -3 640,480"], pointer.Events);
        ContractSchema.AssertValid(result);
    }

    [Fact]
    public async Task A_zoom_is_the_wheel_with_ctrl_held()
    {
        var (_, pointer, run) = Desktop();
        using var _ = run;

        var result = await run.Executor.Run(Pointed(IntentAction.ScrollPoint, null, 0.95, ("x", 640), ("y", 480), ("direction", "up"), ("amount", 1), ("modifier", "ctrl")))
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.Equal(["ctrl+wheel 1 640,480"], pointer.Events);
        ContractSchema.AssertValid(result);
    }

    [Fact]
    public async Task A_drag_is_down_move_up()
    {
        var (_, pointer, run) = Desktop();
        using var _ = run;

        foreach (var (action, x, y) in new[] { (IntentAction.PointerDown, 100, 100), (IntentAction.PointerMove, 500, 400), (IntentAction.PointerUp, 500, 400) })
        {
            var result = await run.Executor.Run(Pointed(action, null, 0.95, ("x", x), ("y", y), ("button", "left"))).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(ActionStatus.Done, result.Status);
            ContractSchema.AssertValid(result);
        }
        Assert.Equal(["down left 100,100", "move 500,400", "up left 500,400"], pointer.Events);
    }

    [Fact]
    public async Task The_assistants_own_window_is_never_clicked()
    {
        var (fake, pointer, run) = Desktop();
        using var _ = run;
        fake.Windows.Add(9, Environment.ProcessId, "Assistant.Voice", "Voice bar");
        pointer.Under = 9;

        var result = await run.Executor.Run(Pointed(IntentAction.ClickPoint, null, 0.95, ("x", 10), ("y", 10))).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.NotEqual(ActionStatus.Done, result.Status);
        Assert.Empty(pointer.Events);
    }

    [Fact]
    public async Task A_point_action_without_a_point_fails()
    {
        var (_, pointer, run) = Desktop();
        using var _ = run;

        var result = await run.Executor.Run(Pointed(IntentAction.ClickPoint)).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Empty(pointer.Events);
    }

    [Fact]
    public async Task What_is_this_says_the_name_and_kind_and_touches_nothing()
    {
        var (_, pointer, run) = Desktop();
        using var _ = run;

        var result = await run.Executor.Run(Pointed(IntentAction.Describe, new IntentTarget("c2", "Attach File", "Button", "Outlook"), 0.95, ("kind", "button")))
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.Equal(SayKeys.PointerDescribe, result.Say!.Key);
        Assert.Equal("Attach File", result.Say.Args["name"]!.GetValue<string>());
        Assert.Equal("button", result.Say.Args["kind"]!.GetValue<string>());
        Assert.Empty(pointer.Events);
        ContractSchema.AssertValid(result);
    }

    [Fact]
    public async Task Close_that_on_a_window_behind_closes_that_window_once_said_yes_to()
    {
        var (fake, pointer, run) = Desktop();
        using var _ = run;
        fake.Windows.Add(7, 300, "notepad", "Untitled - Notepad");
        fake.Windows.OnPostClose = h => fake.Windows.Remove(h);
        pointer.Under = 7;
        var intent = Pointed(IntentAction.CloseWindow, new IntentTarget(null, "Untitled - Notepad", "Window", "Notepad"), 0.95,
            ("scope", "window"), ("point", new JsonArray(700, 500)));

        var asked = await run.Executor.Run(intent).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ActionStatus.NeedsConfirm, asked.Status); // as every close_window
        var result = await run.Executor.Confirm()!.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.Contains("PostClose:7", fake.Windows.Calls);
        Assert.Empty(pointer.Events);
    }

    [Fact]
    public async Task Close_that_on_a_tab_middle_clicks_it()
    {
        var (fake, pointer, run) = Desktop();
        using var _ = run;
        fake.Windows.Add(7, 300, "notepad", "Notes.txt - Notepad");
        pointer.Under = 7;
        pointer.OnClick = () =>
        {
            fake.Windows.Remove(7);
            fake.Windows.Add(7, 300, "notepad", "Untitled - Notepad");
        };
        var intent = Pointed(IntentAction.CloseWindow, new IntentTarget(null, "Notes.txt", "TabItem", "Notepad"), 0.95,
            ("scope", "tab"), ("point", new JsonArray(360, 16)));

        Assert.Equal(ActionStatus.NeedsConfirm, (await run.Executor.Run(intent).WaitAsync(TimeSpan.FromSeconds(5))).Status);
        var result = await run.Executor.Confirm()!.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.True(result.Verified);
        Assert.Equal(["middle x1 360,16"], pointer.Events);
    }

    [Theory]
    [InlineData(IntentAction.ClickPoint)]
    [InlineData(IntentAction.PointerDown)]
    [InlineData(IntentAction.Toggle)]
    [InlineData(IntentAction.Invoke)]
    public void Pointing_at_a_risky_control_always_asks(IntentAction action)
    {
        var intent = Pointed(action, Intents.Send, 0.99, ("x", 44), ("y", 168));
        Assert.Equal(new GateVerdict(GateDecision.Ask, GateReasons.RiskyControl), Gate.Judge(intent));
    }

    [Fact]
    public void Pointing_at_a_harmless_control_runs_as_an_exact_phrase()
    {
        var bold = new IntentTarget("c2", "Bold", "Button", "Word");
        Assert.Equal(GateDecision.Run, Gate.Decide(Pointed(IntentAction.ClickPoint, bold, 0.7, ("x", 1), ("y", 1))));
        Assert.Equal(GateDecision.Run, Gate.Decide(Pointed(IntentAction.Toggle, bold, 0.7)));
        // A spoken toggle of a risky name is as before (not asked for the name).
        Assert.Equal(GateDecision.Run, Gate.Decide(Intents.Command(IntentAction.Toggle, 0.95, Intents.Send)));
    }
}
