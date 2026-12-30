using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
using Assistant.Act.Safety;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>
/// Phase 4 (11 Dec 2026), Blocks 9 and 10: the after-checks (always on: they check and report),
/// one more try on the other path for an app that opened behind another window, none for typed text (28 Dec 2026),
/// the questions only for risky steps, and the Alt-tap fix for Notepad on 26300.
/// </summary>
public class Phase4Tests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    private static async Task<ActOutcome> Run(FakePlatform fake, IActionHandler handler, Intent intent, ActPlatform? platform = null)
    {
        var context = fake.Context(intent);
        return await handler.ExecuteAsync(context, CancellationToken.None).WaitAsync(Wait);
    }

    private static string Arg(SayMessage? say, string name) => say!.Args[name]!.GetValue<string>();

    // ---- type_text: the field shows the text ---------------------------------------------------

    /// <summary>The focused body has a Value pattern; typing adds to it unless <paramref name="lands"/> is false.</summary>
    private static FakePlatform Field(bool lands = true, string before = "Dear Sam,")
    {
        var fake = new FakePlatform();
        fake.Body.TextValue = before;
        fake.Body.Editor = null; // it says what stands in it, and not where the cursor is
        if (lands) fake.Input.OnType = _ => fake.Body.TextValue += fake.Input.Typed[^1];
        return fake;
    }

    [Fact]
    public async Task Typing_that_shows_in_the_field_is_verified()
    {
        var fake = Field();
        var outcome = await Run(fake, new TypeTextHandler(fake.Platform), Intents.Dictation(" thanks for the notes"));
        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.True(outcome.Verified);
    }

    [Fact]
    public async Task A_field_that_does_not_show_the_text_is_left_as_it_is()
    {
        // An editor on a web page that goes on reporting what was in it at first (21 Dec 2026): setting the field to that and
        // the new words, as was done here until 28 Dec, takes away what was dictated in between.
        var fake = Field(lands: false);
        var outcome = await Run(fake, new TypeTextHandler(fake.Platform), Intents.Dictation(" thanks"));
        Assert.Equal((ActionStatus.Done, false), (outcome.Status, outcome.Verified));
        Assert.Equal("Dear Sam,", fake.Body.TextValue);
        Assert.DoesNotContain("SetValue", fake.Body.Calls);
        Assert.Single(fake.Input.Typed);
    }

    [Fact]
    public async Task Part_of_the_text_landed_so_it_is_not_typed_again()
    {
        var fake = Field(lands: false);
        fake.Input.OnType = _ => fake.Body.TextValue += "tha"; // some keys were lost
        var outcome = await Run(fake, new TypeTextHandler(fake.Platform), Intents.Dictation("thanks"));
        Assert.Equal((ActionStatus.Done, false), (outcome.Status, outcome.Verified));
        Assert.Equal("Dear Sam,tha", fake.Body.TextValue); // no second copy
        Assert.Single(fake.Input.Typed);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)] // a password box is never read
    public async Task Text_that_is_in_the_box_with_the_cursor_now_arrived(bool password, bool arrived)
    {
        // A search box that opens a bigger one at the first key.
        var fake = Field(lands: false, before: "");
        fake.Input.OnType = _ => fake.Tree.Focused = new FakeUiElement { Name = "Search", ControlType = "Edit", TextValue = fake.Input.Typed[^1], IsPassword = password, Parent = fake.Window };
        var outcome = await Run(fake, new TypeTextHandler(fake.Platform), Intents.Dictation("thanks"));
        Assert.Equal((ActionStatus.Done, arrived), (outcome.Status, outcome.Verified));
    }

    [Fact]
    public async Task A_field_without_a_value_pattern_or_a_password_is_not_checked()
    {
        var fake = new FakePlatform(); // the body has no Value pattern
        fake.Body.Editor = null;
        var outcome = await Run(fake, new TypeTextHandler(fake.Platform), Intents.Dictation("hello"));
        Assert.Null(outcome.Verified);

        var secret = Field(lands: false);
        secret.Body.IsPassword = true;
        var hidden = await Run(secret, new TypeTextHandler(secret.Platform), Intents.Dictation("hunter2"));
        Assert.Equal(ActionStatus.Done, hidden.Status);
        Assert.Null(hidden.Verified);
    }

    // ---- press_keys: a chord that opens a tab or window ----------------------------------------

    private static Intent Keys(params string[] keys) =>
        Intents.Command(IntentAction.PressKeys, args: new JsonObject { ["keys"] = new JsonArray([.. keys.Select(k => JsonValue.Create(k))]) });

    [Fact]
    public async Task A_new_tab_that_shows_is_verified()
    {
        var fake = new FakePlatform();
        fake.Input.OnPress = _ => { fake.Windows.Remove(1); fake.Windows.Add(1, 100, "OUTLOOK", "New Tab"); };
        var outcome = await Run(fake, new PressKeysHandler(fake.Platform), Keys("ctrl", "t"));
        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.True(outcome.Verified);
    }

    [Fact]
    public async Task A_new_tab_that_does_not_show_fails()
    {
        var fake = new FakePlatform();
        var failed = await Run(fake, new PressKeysHandler(fake.Platform), Keys("ctrl", "t"));
        Assert.Equal(ActionStatus.Failed, failed.Status);
        Assert.Equal("no new tab or window appeared", Arg(failed.Say, "why"));
        Assert.Single(fake.Input.Pressed); // keys are the only path: not pressed twice
    }

    [Theory]
    [InlineData("New Tab - Google Chrome")]
    [InlineData("New tab - Microsoft Edge")]
    public async Task A_new_tab_from_a_new_tab_cannot_be_seen_and_is_not_a_failure(string title)
    {
        // 17 Dec 2026 live run: Ctrl+T on Chrome's New Tab page looks the same afterwards; it stopped a 5-step plan.
        var fake = new FakePlatform();
        fake.Windows.Remove(1);
        fake.Windows.Add(1, 100, "OUTLOOK", title);
        fake.Windows.ForegroundHandle = 1;
        var outcome = await Run(fake, new PressKeysHandler(fake.Platform), Keys("ctrl", "t"));
        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Null(outcome.Verified);
    }

    [Fact]
    public async Task Other_keys_cannot_be_checked_and_stay_as_they_were()
    {
        var fake = new FakePlatform();
        var outcome = await Run(fake, new PressKeysHandler(fake.Platform), Keys("ctrl", "s"));
        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.Null(outcome.Verified);
    }

    // ---- open_app: in front --------------------------------------------------------------------

    private static FakePlatform Opens(nint handle = 5)
    {
        var fake = new FakePlatform();
        fake.Launcher.OnStart = _ => fake.Windows.Add(handle, 500, "notepad", "Untitled - Notepad", "Notepad");
        return fake;
    }

    private static Intent OpenNotepad() => Intents.Command(IntentAction.OpenApp, args: new JsonObject { ["app"] = "notepad" });

    [Fact]
    public async Task An_app_that_opens_behind_is_brought_up()
    {
        var again = Opens(6);
        var brought = await Run(again, new OpenAppHandler(again.Platform), OpenNotepad());
        Assert.Equal(ActionStatus.Done, brought.Status);
        Assert.Contains("BringToFront:6", again.Windows.Calls);
        Assert.Equal(6, again.Windows.ForegroundHandle);
    }

    [Fact]
    public async Task An_app_that_stays_behind_fails()
    {
        var fake = Opens();
        fake.Windows.BringToFrontWorks = false;
        var outcome = await Run(fake, new OpenAppHandler(fake.Platform), OpenNotepad());
        Assert.Equal(ActionStatus.Failed, outcome.Status);
        Assert.Equal(SayKeys.FailedCheck, outcome.Say!.Key);
        Assert.Equal("it opened behind another window", Arg(outcome.Say, "why"));
    }

    [Fact]
    public async Task An_app_that_opens_in_front_is_done_and_verified()
    {
        var fake = new FakePlatform();
        fake.Launcher.OnStart = _ => { fake.Windows.Add(5, 500, "notepad", "Untitled - Notepad", "Notepad"); fake.Windows.ForegroundHandle = 5; };
        var outcome = await Run(fake, new OpenAppHandler(fake.Platform), OpenNotepad());
        Assert.Equal(ActionStatus.Done, outcome.Status);
        Assert.True(outcome.Verified);
    }

    [Fact]
    public async Task Bring_to_front_of_the_window_already_in_front_sends_no_input()
    {
        // The fake records calls only; the real manager returns at once (no Alt tap, which moved
        // Notepad's focus to its File menu on Windows 26300). Checked here through switch_app.
        var fake = new FakePlatform();
        var outcome = await Run(fake, new SwitchAppHandler(fake.Platform), Intents.Command(IntentAction.SwitchApp, args: new JsonObject { ["app"] = "outlook" }));
        Assert.Equal(ActionStatus.Already, outcome.Status);
        Assert.Empty(fake.Input.Pressed);
    }

    // ---- Block 9: questions only for risky steps -----------------------------------------------

    private static readonly SafetyOptions RiskyOnly = new() { RiskWords = ["send", "delete", "buy", "purchase", "submit"] };

    private static Intent Slm(IntentAction action, double confidence = 0.95, IntentTarget? target = null, JsonObject? args = null)
    {
        var intent = Intents.Command(action, confidence, target, args);
        var a = args ?? new JsonObject();
        a["source"] = "slm";
        return intent with { Args = a };
    }

    [Theory]
    [InlineData(IntentAction.Scroll, null, null, GateDecision.Run, null)]
    [InlineData(IntentAction.Invoke, "Send", null, GateDecision.Ask, GateReasons.RiskyControl)]
    [InlineData(IntentAction.Invoke, "Buy now", null, GateDecision.Ask, GateReasons.RiskyControl)]
    [InlineData(IntentAction.Invoke, "Submit order", null, GateDecision.Ask, GateReasons.RiskyControl)]
    [InlineData(IntentAction.Invoke, "Delete", null, GateDecision.Ask, GateReasons.RiskyControl)]
    [InlineData(IntentAction.Invoke, "Sent Items", null, GateDecision.Run, null)]
    [InlineData(IntentAction.CloseWindow, null, null, GateDecision.Ask, GateReasons.CloseWindow)]
    [InlineData(IntentAction.PressKeys, null, "alt+f4", GateDecision.Ask, GateReasons.RiskyKeys)]
    [InlineData(IntentAction.PressKeys, null, "delete", GateDecision.Ask, GateReasons.RiskyKeys)]
    [InlineData(IntentAction.PressKeys, null, "ctrl+t", GateDecision.Run, null)]
    public void A_6b_step_asks_only_for_its_own_risk(IntentAction action, string? name, string? keys, GateDecision decision, string? reason)
    {
        var args = keys is null ? null : new JsonObject { ["keys"] = new JsonArray([.. keys.Split('+').Select(k => JsonValue.Create(k))]) };
        var target = name is null ? null : new IntentTarget("c2", name, "Button", "Outlook");
        Assert.Equal(new GateVerdict(decision, reason), new SafetyGate(RiskyOnly).Judge(Slm(action, target: target, args: args)));
    }

    [Fact]
    public void Unsure_speech_is_still_asked_about_or_dropped()
    {
        // Narrower since 28 Dec 2026: a plan's click asks below 0.80, a step like scrolling not at all.
        var gate = new SafetyGate(RiskyOnly);
        Assert.Equal(new GateVerdict(GateDecision.Ask, GateReasons.Confidence), gate.Judge(Slm(IntentAction.Invoke, 0.70, new IntentTarget("c2", "Bold", "Button", "Outlook"))));
        Assert.Equal(new GateVerdict(GateDecision.Drop, GateReasons.LowConfidence), gate.Judge(Slm(IntentAction.Scroll, 0.40)));
    }

    /// <summary>The steps of one 6b plan at 0.95.</summary>
    private static List<Intent> Plan(params (IntentAction Action, IntentTarget? Target)[] steps)
    {
        var intents = steps.Select(s => Intents.Command(s.Action, 0.95, s.Target)).ToList();
        var first = intents[0];
        return [.. intents.Select((intent, i) => intent with
        {
            UtteranceId = first.UtteranceId, SnapshotId = first.SnapshotId,
            Args = new JsonObject
            {
                ["source"] = "slm", ["slm_mode"] = "planner", ["direction"] = "down",
                ["plan_id"] = first.IntentId, ["plan_step"] = i + 1, ["plan_steps"] = intents.Count,
            },
        })];
    }

    private static readonly IntentTarget Send = new("c2", "Send", "Button", "Outlook");

    [Fact]
    public async Task A_safe_plan_runs_without_a_question()
    {
        var scroll = new FakeHandler();
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Scroll, scroll)), RiskyOnly, time: new ManualTime());
        foreach (var step in Plan((IntentAction.Scroll, null), (IntentAction.Scroll, null)))
            Assert.Equal(ActionStatus.Done, (await t.Executor.Run(step).WaitAsync(Wait)).Status);
        Assert.Equal(2, scroll.Calls.Count);
        Assert.DoesNotContain(t.Results, r => r.Status == ActionStatus.NeedsConfirm);
    }

    [Fact]
    public async Task Safe_steps_run_first_then_one_question_before_the_first_risky_step_covers_the_rest()
    {
        var scroll = new FakeHandler();
        var invoke = new FakeHandler();
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Scroll, scroll), (IntentAction.Invoke, invoke)), RiskyOnly, time: new ManualTime());
        var plan = Plan((IntentAction.Scroll, null), (IntentAction.Invoke, Send), (IntentAction.Invoke, Send));

        Assert.Equal(ActionStatus.Done, (await t.Executor.Run(plan[0]).WaitAsync(Wait)).Status);
        var asked = await t.Executor.Run(plan[1]).WaitAsync(Wait);
        ContractSchema.AssertValid(asked);
        Assert.Equal(ActionStatus.NeedsConfirm, asked.Status);
        Assert.Equal(GateReasons.RiskyControl, asked.Say!.Args["reason"]!.GetValue<string>());
        Assert.Equal(2, asked.Say.Args["plan_from"]!.GetValue<int>());
        Assert.Equal(SayKeys.ConfirmPlanStep, (await t.Executor.Run(plan[2]).WaitAsync(Wait)).Say!.Key); // waits for that answer
        Assert.Empty(invoke.Calls);

        Assert.Equal(ActionStatus.Done, (await t.Executor.Confirm()!.WaitAsync(Wait)).Status);
        var until = DateTime.UtcNow + Wait;
        while (invoke.Calls.Count < 2 && DateTime.UtcNow < until) await Task.Delay(10);
        Assert.Equal(2, invoke.Calls.Count); // one yes, not a second question for step 3
        Assert.Single(t.Results, r => r.Status == ActionStatus.NeedsConfirm && r.Say?.Key == SayKeys.ConfirmAsk);
    }

    [Fact]
    public async Task A_no_to_the_risky_step_runs_nothing_more()
    {
        var invoke = new FakeHandler();
        using var t = new TestExecutor(TestExecutor.With((IntentAction.Scroll, new FakeHandler()), (IntentAction.Invoke, invoke)), RiskyOnly, time: new ManualTime());
        var plan = Plan((IntentAction.Scroll, null), (IntentAction.Invoke, Send), (IntentAction.Scroll, null));
        await t.Executor.Run(plan[0]).WaitAsync(Wait);
        await t.Executor.Run(plan[1]).WaitAsync(Wait);
        await t.Executor.Run(plan[2]).WaitAsync(Wait);

        var no = t.Executor.Reject();
        Assert.Equal(ActionStatus.Dropped, no!.Status);
        Assert.Empty(invoke.Calls);
        Assert.Contains(t.Results, r => r.IntentId == plan[2].IntentId && r.Status == ActionStatus.Dropped);
    }
}

/// <summary>Phase 4 (10 Dec, 22:09): Block 5's "Do that, or type it?" asks even when only risky steps ask.</summary>
public class TypeOrDoGateTests
{
    [Fact]
    public void Words_block_5_was_unsure_about_always_ask_first()
    {
        var gate = new SafetyGate(new SafetyOptions());
        var intent = Intents.Command(IntentAction.Scroll, 0.95) is var i ? i with { Args = new JsonObject { ["source"] = "slm", [SafetyGate.TypeOrDoArg] = true } } : null!;
        Assert.Equal(new GateVerdict(GateDecision.Ask, GateReasons.TypeOrDo), gate.Judge(intent));
        Assert.Equal(new GateVerdict(GateDecision.Run, null), gate.Judge(intent with { Args = new JsonObject { ["source"] = "slm" } }));
    }
}
