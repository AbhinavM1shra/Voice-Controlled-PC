using System.Text.Json.Nodes;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
using Assistant.Act.Safety;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>
/// Review issue 5 (2026-12-09), Blocks 9 and 10: press_keys, click_number, show_numbers,
/// maximize_window, restore_window, cut and redo, and the risky keys Block 9 asks about first.
/// </summary>
public class CommandBatchTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    private static (FakePlatform Fake, TestExecutor Run) Desktop(SafetyOptions? safety = null, INumberOverlay? overlay = null)
    {
        var fake = new FakePlatform();
        var platform = fake.Platform with { Overlay = overlay };
        return (fake, new TestExecutor(HandlerSet.Create(platform), safety, screen: new StaticScreen(fake.Screen)));
    }

    private static Intent Keys(params string[] keys) =>
        Intents.Command(IntentAction.PressKeys, args: new JsonObject { ["keys"] = new JsonArray([.. keys.Select(k => JsonValue.Create(k))]) });

    private static async Task<ActionResult> Valid(Task<ActionResult> run)
    {
        var result = await run.WaitAsync(Wait);
        ContractSchema.AssertValid(result);
        return result;
    }

    // ---- press_keys -----------------------------------------------------------------------------

    [Theory]
    [InlineData(new[] { "ctrl", "s" }, "Ctrl+S", "Ctrl+S")]
    [InlineData(new[] { "s", "ctrl" }, "Ctrl+S", "Ctrl+S")]               // modifiers first, whatever the order
    [InlineData(new[] { "ctrl", "shift", "n" }, "Ctrl+Shift+N", "Ctrl+Shift+N")]
    [InlineData(new[] { "alt", "tab" }, "Alt+Tab", "Alt+Tab")]
    [InlineData(new[] { "win", "d" }, "Win+D", "Windows+D")]
    [InlineData(new[] { "enter" }, "Enter", "Enter")]
    [InlineData(new[] { "page_down" }, "PageDown", "Page Down")]
    [InlineData(new[] { "f5" }, "F5", "F5")]
    [InlineData(new[] { "ctrl", "0" }, "Ctrl+D0", "Ctrl+0")]
    [InlineData(new[] { "caps_lock" }, "CapsLock", "Caps Lock")]                // 10 Dec 2026: system keys
    [InlineData(new[] { "volume_mute" }, "VolumeMute", "Mute")]
    [InlineData(new[] { "brightness_down" }, "BrightnessDown", "Brightness Down")]
    public async Task Press_keys_presses_the_chord(string[] keys, string pressed, string said)
    {
        var (fake, run) = Desktop();
        using var _ = run;
        // Ctrl+Shift+N opens a window: the check after it looks for a new title.
        if (keys is ["ctrl", "shift", "n"]) fake.Input.OnPress = _ => { fake.Windows.Remove(1); fake.Windows.Add(1, 100, "OUTLOOK", "New window"); };

        // Win+D puts the windows away: the check after it looks for that.
        if (keys is ["win", "d"]) fake.Input.OnPress = _ => { foreach (var w in fake.Windows.TopLevelWindows()) fake.Windows.Minimized.Add(w.Handle); };

        var result = await Valid(run.Executor.Run(Keys(keys)));

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.Equal(ExecMethod.Keyboard, result.Method);
        Assert.Equal([pressed], fake.Input.Pressed);
        Assert.Equal(SayKeys.KeysPressed, result.Say!.Key);
        Assert.Equal(said, result.Say.Args["keys"]!.GetValue<string>());
    }

    [Fact]
    public async Task Press_keys_with_times_taps_the_key_that_many_times()
    {
        var (fake, run) = Desktop();
        using var _ = run;
        var intent = Intents.Command(IntentAction.PressKeys, args: new JsonObject { ["keys"] = new JsonArray("volume_up"), ["times"] = 25 });

        var result = await Valid(run.Executor.Run(intent));

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.Equal(25, fake.Input.Pressed.Count(p => p == "VolumeUp"));
        Assert.Equal("Volume Up x25", result.Say!.Args["keys"]!.GetValue<string>());
    }

    [Fact]
    public async Task An_unknown_key_is_not_supported_and_nothing_is_pressed()
    {
        var (fake, run) = Desktop();
        using var _ = run;

        var result = await Valid(run.Executor.Run(Keys("ctrl", "banana")));

        Assert.Equal(ActionStatus.NotSupported, result.Status);
        Assert.Empty(fake.Input.Pressed);
    }

    [Theory]
    [InlineData("alt", "f4")]
    [InlineData("ctrl", "enter")]
    [InlineData("ctrl", "w")]
    [InlineData("delete")]
    [InlineData("shift", "delete")]
    public async Task Risky_keys_are_asked_about_first(params string[] keys)
    {
        var (fake, run) = Desktop();
        using var _ = run;

        var result = await Valid(run.Executor.Run(Keys(keys)));

        Assert.Equal(ActionStatus.NeedsConfirm, result.Status);
        Assert.Equal(GateReasons.RiskyKeys, result.Say!.Args["reason"]!.GetValue<string>());
        Assert.Empty(fake.Input.Pressed);
    }

    [Fact]
    public async Task Delete_pressed_for_on_a_button_runs_the_press_is_the_yes()
    {
        // Feedback experiment 1 (15 Dec 2026): the feedback panel's delete, after it checked the selection.
        var (fake, run) = Desktop();
        using var _ = run;

        var result = await Valid(run.Executor.Run(Keys("delete") with { Source = IntentSource.Pointer, Confidence = 1 }));

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.Single(fake.Input.Pressed);
        // Said, it still asks.
        Assert.Equal(GateReasons.RiskyKeys, new SafetyGate().RiskOf(Keys("delete")));
        Assert.Null(new SafetyGate().RiskOf(Keys("delete") with { Source = IntentSource.Pointer }));
    }

    [Theory]
    [InlineData("ctrl", "s")]
    [InlineData("enter")]
    [InlineData("alt", "tab")]
    public void Ordinary_keys_are_not_risky(params string[] keys)
    {
        Assert.Null(new SafetyGate().RiskOf(Keys(keys)));
    }

    // ---- click_number ---------------------------------------------------------------------------

    [Fact]
    public async Task Click_number_invokes_the_control_part_2_resolved()
    {
        var (fake, run) = Desktop();
        using var _ = run;
        var attach = fake.AddControl("Attach File", "Button", "AttachFile");
        attach.CanInvoke = true;
        var invoked = false;
        attach.OnInvoke = () => invoked = true;

        var result = await Valid(run.Executor.Run(Intents.Command(IntentAction.ClickNumber,
            target: new IntentTarget("c2", "Attach File", "Button", "Outlook"), args: new JsonObject { ["number"] = 2, ["amount"] = 2 })));

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.Equal(SayKeys.InvokeDone, result.Say!.Key);
        Assert.True(invoked);
    }

    [Fact]
    public async Task Click_number_on_a_risky_control_asks_first_like_click_send()
    {
        var (fake, run) = Desktop(new SafetyOptions { RiskWords = ["send"] });
        using var _ = run;
        fake.AddControl("Send", "Button", "SendButton").CanInvoke = true;

        var result = await Valid(run.Executor.Run(Intents.Command(IntentAction.ClickNumber, target: Intents.Send, args: new JsonObject { ["number"] = 1 })));

        Assert.Equal(ActionStatus.NeedsConfirm, result.Status);
        Assert.Equal(GateReasons.RiskyControl, result.Say!.Args["reason"]!.GetValue<string>());
    }

    // ---- show_numbers ---------------------------------------------------------------------------

    private sealed class FakeOverlay : INumberOverlay
    {
        public List<(int Number, IReadOnlyList<int> Rect)> Shown { get; } = [];

        public bool IsShown { get; private set; }

        public void Show(IReadOnlyList<(int Number, IReadOnlyList<int> Rect)> numbers)
        {
            Shown.Clear();
            Shown.AddRange(numbers);
            IsShown = true;
        }

        public void Hide()
        {
            Shown.Clear();
            IsShown = false;
        }
    }

    private static Intent Numbers(string state) => Intents.Command(IntentAction.ShowNumbers, args: new JsonObject { ["state"] = state });

    [Fact]
    public async Task Show_numbers_without_an_overlay_is_not_supported()
    {
        var (_, run) = Desktop();
        using var _ = run;

        var result = await Valid(run.Executor.Run(Numbers("on")));

        Assert.Equal(ActionStatus.NotSupported, result.Status);
    }

    [Fact]
    public async Task Show_numbers_puts_number_n_on_control_cn_and_hide_takes_them_away()
    {
        var overlay = new FakeOverlay();
        var (_, run) = Desktop(overlay: overlay);
        using var _ = run;

        var shown = await Valid(run.Executor.Run(Numbers("on")));
        Assert.Equal(ActionStatus.Done, shown.Status);
        Assert.Equal(SayKeys.NumbersShown, shown.Say!.Key);
        Assert.Equal(4, shown.Say.Args["count"]!.GetValue<int>());
        Assert.Equal([1, 2, 3, 4], overlay.Shown.Select(n => n.Number));
        Assert.Equal([90, 140, 72, 56], overlay.Shown[1].Rect); // c2, Attach File

        Assert.Equal(ActionStatus.Done, (await Valid(run.Executor.Run(Numbers("off")))).Status);
        Assert.False(overlay.IsShown);
        Assert.Equal(ActionStatus.Already, (await Valid(run.Executor.Run(Numbers("off")))).Status);
    }

    [Fact]
    public void The_window_itself_gets_no_number_on_screen()
    {
        // 16 Dec 2026: the live screen model's c1 is the window; a "1" on its edge would read as a stray label.
        ControlInfo[] controls =
        [
            new("c1", "Document1 - Word", "Window", "", [0, 0, 1000, 800], [ControlPattern.Window], true),
            new("c2", "Bold", "Button", "", [100, 10, 30, 30], [ControlPattern.Toggle], true),
        ];
        Assert.Equal([2], ShowNumbersHandler.Numbered(controls).Select(n => n.Number));
    }

    [Fact]
    public async Task Show_numbers_keeps_the_last_dictation_for_scratch_that()
    {
        var (_, run) = Desktop(overlay: new FakeOverlay());
        using var _ = run;
        await run.Executor.Run(Intents.Dictation("Hello there."));
        var typed = run.Executor.LastTyped;

        await Valid(run.Executor.Run(Numbers("on")));

        Assert.Equal(typed, run.Executor.LastTyped);
    }

    // ---- maximize_window / restore_window ----------------------------------------------------------

    private static Intent Window(IntentAction action) => Intents.Command(action, target: new IntentTarget(null, "Re: Quarterly review - Message", "Window", "Outlook"));

    [Fact]
    public async Task Maximize_then_restore()
    {
        var (fake, run) = Desktop();
        using var _ = run;

        var max = await Valid(run.Executor.Run(Window(IntentAction.MaximizeWindow)));
        Assert.Equal(ActionStatus.Done, max.Status);
        Assert.True(max.Verified);
        Assert.Equal(SayKeys.WindowMaximized, max.Say!.Key);
        Assert.Equal(("normal", "maximized"), (max.StateBefore, max.StateAfter));
        Assert.Equal(IntentAction.RestoreWindow, max.Undo!.Action);
        Assert.Contains((nint)1, fake.Windows.Maximized);

        Assert.Equal(ActionStatus.Already, (await Valid(run.Executor.Run(Window(IntentAction.MaximizeWindow)))).Status);

        var restored = await Valid(run.Executor.Run(Window(IntentAction.RestoreWindow)));
        Assert.Equal(ActionStatus.Done, restored.Status);
        Assert.Equal(SayKeys.WindowRestored, restored.Say!.Key);
        Assert.Equal(IntentAction.MaximizeWindow, restored.Undo!.Action);
        Assert.Empty(fake.Windows.Maximized);

        Assert.Equal(ActionStatus.Already, (await Valid(run.Executor.Run(Window(IntentAction.RestoreWindow)))).Status);
    }

    [Fact]
    public async Task Maximize_uses_the_window_pattern_when_it_works()
    {
        var (fake, run) = Desktop();
        using var _ = run;
        fake.Window.OnSetWindowState = state =>
        {
            if (state == WindowVisual.Maximized) fake.Windows.Maximized.Add(1);
        };

        var result = await Valid(run.Executor.Run(Window(IntentAction.MaximizeWindow)));

        Assert.Equal(ExecMethod.UiAutomation, result.Method);
        Assert.DoesNotContain("Maximize:1", fake.Windows.Calls);
    }

    // ---- cut / redo -------------------------------------------------------------------------------

    [Fact]
    public async Task Cut_presses_ctrl_x_and_is_verified_by_the_clipboard()
    {
        var (fake, run) = Desktop();
        using var _ = run;
        fake.Input.OnPress = chord =>
        {
            if (chord is [Key.Ctrl, Key.X]) fake.Windows.Clipboard++;
        };

        var result = await Valid(run.Executor.Run(Intents.Command(IntentAction.Cut)));

        Assert.Equal(["Ctrl+X"], fake.Input.Pressed);
        Assert.Equal(SayKeys.CutDone, result.Say!.Key);
        Assert.True(result.Verified);
        Assert.Equal(IntentAction.Undo, result.Undo!.Action);
    }

    [Fact]
    public async Task Redo_presses_ctrl_y()
    {
        var (fake, run) = Desktop();
        using var _ = run;

        var result = await Valid(run.Executor.Run(Intents.Command(IntentAction.Redo)));

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.Equal(["Ctrl+Y"], fake.Input.Pressed);
        Assert.Equal(SayKeys.RedoDone, result.Say!.Key);
    }

    // ---- the hint for a number that is not on screen ---------------------------------------------

    [Fact]
    public async Task Click_a_number_that_is_not_on_screen_says_so()
    {
        var (_, run) = Desktop();
        using var _ = run;
        var none = Intents.Make(IntentKind.None, IntentAction.None, 0.95, null,
            new JsonObject { ["heard"] = "click 9", ["reason"] = "no_such_number", ["number"] = 9 }, 900);

        var result = await Valid(run.Executor.Run(none));

        Assert.Equal(ActionStatus.Dropped, result.Status);
        Assert.Equal(SayKeys.FailedNoSuchNumber, result.Say!.Key);
        Assert.Equal(9, result.Say.Args["number"]!.GetValue<int>());
    }
}
