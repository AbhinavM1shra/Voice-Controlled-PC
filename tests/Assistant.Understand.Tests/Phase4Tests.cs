using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Assist.Context;
using Assistant.Understand.Config;
using Assistant.Understand.Commands;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// Phase 4 (11 Dec 2026), Block 6b: a plan stops and says why after a failed after-check; plan.done
/// and plan.stopped; the read-back of what is left on a later step;
/// a safe first step that starts while the rest decodes; settings routing with a named tool; the page-then-control hint.
/// </summary>
public class Phase4Tests
{
    private static SlmToolCall Call(string name, string arguments = "{}") => SlmTools.Call(name, JsonValue.Create(arguments));

    /// <summary>Answers each request in turn; the first round's calls stream in (OnCall) before the reply, and the reply can be held.</summary>
    private sealed class Answers(params SlmToolCall[][] rounds) : ILanguageAssist
    {
        private int _next;
        public List<SlmToolRequest> Requests { get; } = [];
        /// <summary>Set: the first reply waits for it after its first call has streamed.</summary>
        public TaskCompletionSource? Hold { get; set; }
        /// <summary>Set: the first call as it streamed, when the whole reply writes it a little differently.</summary>
        public SlmToolCall? FirstStreamed { get; set; }
        public bool IsAvailable => true;
        public string Model => "fake-qwen3";
        public bool SupportsTools => true;
        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => Task.FromResult<SlmReply?>(new SlmReply("0", 0.9));

        public async Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            if (request.Prewarm) return new SlmToolReply([], "");
            Requests.Add(request);
            var calls = _next < rounds.Length ? rounds[_next++] : [];
            if (calls.Length > 0) request.OnCall?.Invoke(Requests.Count == 1 && FirstStreamed is { } streamed ? streamed : calls[0]);
            if (Hold is { } hold && Requests.Count == 1) await hold.Task.ConfigureAwait(false);
            foreach (var call in calls.Skip(1)) request.OnCall?.Invoke(call);
            return new SlmToolReply(calls, calls.Length == 0 ? "none" : "");
        }
    }

    private static async Task<(Run Run, Intent Intent)> Say(Answers assist, string line, FakeApp app = FakeApp.Word, UnderstandData? data = null)
    {
        var run = new Run(app: app, assist: assist, data: data);
        run.Screen.SetFieldFocused(false);
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse(line), run.Screen.Current);
        var intent = Assert.Single(results).intent!;
        ContractSchema.AssertValid(intent);
        return (run, intent);
    }

    private static ActionResult Result(Intent intent, ActionStatus status, bool? verified = null, string? error = null, string? stateAfter = null) => new()
    {
        TMs = 20_000, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = intent.SnapshotId,
        Action = intent.Action, Target = intent.Target, Status = status, Verified = verified, Method = ExecMethod.Keyboard,
        StateBefore = null, StateAfter = stateAfter, Error = error, Sensitive = false, Say = null, Undo = null, ExecMs = 1, VerifyMs = 0,
    };

    private static async Task<PlanNext> Next(Run run, ActionResult result)
    {
        run.Screen.SetFieldFocused(true);
        var next = await run.Pipeline.NextStepAsync(result, run.Screen.Current);
        foreach (var i in next.Intents) ContractSchema.AssertValid(i);
        return next;
    }

    // ---- failed after-checks stop the plan and say why -----------------------------------------

    private static readonly SlmToolCall[] OpenTypeSave =
        [Call("open_app", """{"app":"notepad"}"""), Call("type_text", """{"text":"dear sam"}"""), Call("press_keys", """{"keys":"ctrl+s"}""")];

    [Fact]
    public async Task Typing_that_failed_its_check_stops_the_plan_without_asking_the_model_again()
    {
        var assist = new Answers(OpenTypeSave, [Call("type_text", """{"text":"dear sam"}""")]);
        var (run, first) = await Say(assist, "could you pop open notepad write dear sam and then save it | 0.95");
        var typing = Assert.Single((await Next(run, Result(first, ActionStatus.Done))).Intents);
        Assert.Equal(IntentAction.TypeText, typing.Action);

        var next = await Next(run, Result(typing, ActionStatus.Failed, verified: false, ActionErrors.NotChanged, "the field does not show the text"));

        Assert.Empty(next.Intents);
        Assert.Single(assist.Requests); // typing again could double the text
        Assert.Equal("Stopped at step 2 of 3: type “dear sam”: the field does not show the text. Should I think more about it? Say yes.", next.Notice);
        Assert.Equal(SayKeys.PlanStopped, next.Say!.Key);
        Assert.Equal(2, next.Say.Args["step"]!.GetValue<int>());
        Assert.Equal(3, next.Say.Args["of"]!.GetValue<int>());
        Assert.Equal("the field does not show the text", next.Say.Args["why"]!.GetValue<string>());
        // 17 Dec 2026: and for the field log, codes only.
        Assert.Equal(new PlanStop(first.IntentId, 2, 3, "type_text", "after_check:not_changed"), next.Stop);
    }

    private static readonly SlmToolCall[] SaveThenNewTab = [Call("press_keys", """{"keys":"ctrl+s"}"""), Call("press_keys", """{"keys":"ctrl+n"}""")];

    [Fact]
    public async Task A_failed_check_stops_the_plan()
    {
        var on = new Answers(SaveThenNewTab, [Call("press_keys", """{"keys":"ctrl+s"}""")]);
        var (runOn, firstOn) = await Say(on, "save this and give me a fresh window please | 0.95");
        var stopped = await Next(runOn, Result(firstOn, ActionStatus.Failed, verified: false, ActionErrors.NotChanged, "no new tab or window appeared"));
        Assert.Empty(stopped.Intents);
        Assert.Single(on.Requests);
        Assert.Equal(SayKeys.PlanStopped, stopped.Say!.Key);
    }

    [Fact]
    public async Task The_last_step_done_says_plan_done()
    {
        var assist = new Answers(SaveThenNewTab);
        var (run, first) = await Say(assist, "save this and give me a fresh window please | 0.95");
        var second = Assert.Single((await Next(run, Result(first, ActionStatus.Done))).Intents);
        Assert.Null((await Next(run, Result(first, ActionStatus.Done)) is { } none ? none.Say : null)); // a stale result: nothing
        var end = await Next(run, Result(second, ActionStatus.Done));
        Assert.Empty(end.Intents);
        Assert.Equal(SayKeys.PlanDone, end.Say!.Key);
        Assert.Equal(2, end.Say.Args["steps"]!.GetValue<int>());
    }

    // ---- the rest read back on a later step, early start -------------------

    [Fact]
    public async Task A_later_step_carries_the_rest_of_the_plan_read_back()
    {
        var assist = new Answers([Call("press_keys", """{"keys":"ctrl+s"}"""), Call("press_keys", """{"keys":"ctrl+n"}"""), Call("press_keys", """{"keys":"ctrl+p"}""")]);
        var (run, first) = await Say(assist, "save this then open a fresh window and print it | 0.95");
        var second = Assert.Single((await Next(run, Result(first, ActionStatus.Done))).Intents);
        Assert.Equal("Press Ctrl+N, then press Ctrl+P", second.Args[SlmEscalation.ReadBackArg]!.GetValue<string>());
    }

    [Fact]
    public async Task A_safe_first_step_starts_before_the_rest_has_decoded()
    {
        var hold = new TaskCompletionSource();
        var assist = new Answers([Call("open_app", """{"app":"calculator"}"""), Call("window", """{"action":"maximize"}""")]) { Hold = hold };
        var (run, first) = await Say(assist, "bring up the calculator for me and make it really big | 0.95", data: Run.PlannerOnly); // slm.cover_all waits for the whole plan

        Assert.Equal(IntentAction.OpenApp, first.Action);
        Assert.True(first.Args["slm_early_start"]!.GetValue<bool>());
        Assert.False(hold.Task.IsCompleted); // the model is still answering

        var waiting = Next(run, Result(first, ActionStatus.Done));
        hold.SetResult();
        var second = Assert.Single((await waiting).Intents);
        Assert.Equal(IntentAction.MaximizeWindow, second.Action);
        Assert.Equal(2, second.Args[SlmEscalation.PlanStepArg]!.GetValue<int>());
        Assert.Equal(2, second.Args[SlmEscalation.PlanStepsArg]!.GetValue<int>());
    }

    [Fact]
    public async Task The_rest_follows_an_early_step_the_whole_plan_writes_differently()
    {
        // 14 Dec 2026: the rest of the plan was dropped without a word when its step 1 was not
        // written exactly like the step already started.
        var hold = new TaskCompletionSource();
        var assist = new Answers([Call("open_app", """{"app":"Calculator"}"""), Call("window", """{"action":"maximize"}""")])
        {
            Hold = hold,
            FirstStreamed = Call("open_app", """{"app":"calculator"}"""),
        };
        var (run, first) = await Say(assist, "bring up the calculator for me and make it really big | 0.95", data: Run.PlannerOnly);
        Assert.True(first.Args["slm_early_start"]!.GetValue<bool>());

        var waiting = Next(run, Result(first, ActionStatus.Done));
        hold.SetResult();
        var second = Assert.Single((await waiting).Intents);
        Assert.Equal(IntentAction.MaximizeWindow, second.Action);
    }

    /// <summary>Runs a whole plan, every step done: what each step did ("press_keys ctrl+t", "type_text youtube").</summary>
    private static async Task<List<string>> Walk(Run run, Intent first)
    {
        var did = new List<string>();
        var intent = first;
        for (var n = 0; n < 12; n++)
        {
            did.Add(ContractEnum.ToWire(intent.Action) + (intent.Args["keys"] is JsonArray keys ? " " + string.Join("+", keys.Select(k => k!.GetValue<string>()))
                : intent.Args["text"] is JsonValue text ? " " + text.GetValue<string>()
                : intent.Args["app"] is JsonValue app ? " " + app.GetValue<string>().ToLowerInvariant() : ""));
            var next = await Next(run, Result(intent, ActionStatus.Done));
            if (next.Intents.Count == 0) break;
            intent = Assert.Single(next.Intents);
        }
        return did;
    }

    [Fact]
    public async Task The_rest_follows_an_early_step_the_whole_plan_leaves_out()
    {
        // 17 Dec 2026: with Chrome in front, step 1 open_app(chrome) started early. The whole plan leaves that
        // step out (Chrome is in front already), so it started with Ctrl+L, not the step running, and all the rest
        // was dropped: Chrome came to the front, "done", and nothing else happened.
        var hold = new TaskCompletionSource();
        var assist = new Answers([Call("open_app", """{"app":"chrome"}"""), Call("go_to_website", """{"address":"weather in bangalore"}""")]) { Hold = hold };
        var (run, first) = await Say(assist, "bring up chrome for me and look up the weather in bangalore | 0.95", FakeApp.Chrome);
        Assert.True(first.Args["slm_early_start"]!.GetValue<bool>());
        hold.SetResult();

        var did = await Walk(run, first);

        Assert.Equal(["press_keys ctrl+l", "type_text weather in bangalore", "press_keys enter"], did.Skip(1));
    }

    [Fact]
    public async Task A_second_app_follows_an_early_step_for_the_app_in_front()
    {
        // 17 Dec 2026: the whole plan, without the app in front, started with open_app too (Notepad), and was taken
        // for the step already running: Notepad was never opened.
        var hold = new TaskCompletionSource();
        var assist = new Answers([Call("open_app", """{"app":"chrome"}"""), Call("open_app", """{"app":"notepad"}""")]) { Hold = hold };
        var (run, first) = await Say(assist, "bring up chrome for me and also notepad | 0.95", FakeApp.Chrome);
        Assert.True(first.Args["slm_early_start"]!.GetValue<bool>());
        hold.SetResult();

        Assert.Equal(["open_app notepad"], (await Walk(run, first)).Skip(1));
    }

    [Fact]
    public async Task An_early_step_runs_as_the_checks_change_it()
    {
        // 17 Dec 2026: open_app("New Tab") is Ctrl+T after the checks, but early start sent it as written (no app is
        // called New Tab). Ctrl+T is not a step that starts early, so the whole plan is waited for.
        var hold = new TaskCompletionSource();
        var assist = new Answers([Call("open_app", """{"app":"New Tab"}"""), Call("go_to_website", """{"address":"youtube"}""")]) { Hold = hold };
        var saying = Say(assist, "get me a fresh tab and take me to youtube | 0.95", FakeApp.Chrome);
        await Task.Delay(200); // an early start has returned by now; otherwise the whole plan is waited for
        hold.SetResult();
        var (run, first) = await saying;

        Assert.Null(first.Args["slm_early_start"]);
        // 21 Dec 2026: the bare name is typed as written (no ".com" added); the browser finds the site.
        Assert.Equal(["press_keys ctrl+t", "press_keys ctrl+l", "type_text youtube", "press_keys enter"], await Walk(run, first));
    }

    [Fact]
    public async Task A_rest_that_cannot_follow_an_early_step_is_said_not_done()
    {
        // 17 Dec 2026: the rest was dropped and the plan said "done" after step 1. Now it says only step 1 ran.
        var hold = new TaskCompletionSource();
        var assist = new Answers([Call("press_keys", """{"keys":"ctrl+n"}"""), Call("window", """{"action":"maximize"}""")])
        {
            Hold = hold,
            FirstStreamed = Call("open_app", """{"app":"calculator"}"""),
        };
        var (run, first) = await Say(assist, "bring up the calculator for me and make it really big | 0.95", data: Run.PlannerOnly);
        Assert.True(first.Args["slm_early_start"]!.GetValue<bool>());
        hold.SetResult();

        var end = await Next(run, Result(first, ActionStatus.Done));

        Assert.Empty(end.Intents);
        Assert.Equal($"Only step 1 ran: the rest of the plan started with another step. {SlmEscalation.ThinkOfferLine}", end.Notice);
        Assert.Equal(new PlanStop(first.IntentId, 1, 1, "open_app", "rest_other_start"), end.Stop);
    }

    [Fact]
    public async Task No_early_start_with_unsure_words()
    {
        var assist = new Answers([Call("open_app", """{"app":"calculator"}"""), Call("window", """{"action":"maximize"}""")]);
        var (_, first) = await Say(assist, "bring up the calculator for me and make it really big | 0.80");
        Assert.Null(first.Args["slm_early_start"]);
        Assert.Equal("Open calculator, then maximize the window", first.Args[SlmEscalation.ReadBackArg]!.GetValue<string>());
    }

    [Fact]
    public async Task A_risky_first_step_is_not_started_early()
    {
        var assist = new Answers([Call("press_keys", """{"keys":"alt+f4"}"""), Call("open_app", """{"app":"calculator"}""")]);
        var (_, first) = await Say(assist, "close this window and bring up the calculator for me | 0.95");
        Assert.Null(first.Args["slm_early_start"]);
    }

    // ---- settings routing ------------------------------------------------------------------------

    private static readonly Retrieval Catalog = new(Run.Data.Settings, Run.Data.Config.KnownApps, Run.Data.Examples);

    [Theory]
    [InlineData("set the volume to 40", "system_set")]
    [InlineData("turn the brightness down a bit", "system_set")]
    [InlineData("switch on dark mode", "system_set")]
    [InlineData("open the display settings", "open")]
    [InlineData("show me the bluetooth page", "open")]
    [InlineData("turn on night light", null)]                         // a page with a set verb: open it, then its switch
    [InlineData("mute the sound", null)]                              // two properties fit
    [InlineData("set the volume to 40 and open display settings", null)] // more than one step
    [InlineData("open notepad", null)]                                // an app, not a setting
    [InlineData("what a lovely bright day", null)]                    // no verb
    public void Routing_needs_one_strong_match_and_a_verb_of_its_kind(string words, string? tool) =>
        Assert.Equal(tool, Catalog.Route(words));

    [Fact]
    public async Task The_model_is_sent_the_named_tool()
    {
        var assist = new Answers([Call("system_set", """{"property":"volume","value":"40"}""")]);
        _ = await Say(assist, "could you possibly set the speakers volume to about forty for me | 0.95", app: FakeApp.Outlook);
        Assert.Equal("system_set", Assert.Single(assist.Requests).ToolChoice);
    }

    // ---- night light: the page, then its switch ------------------------------------------------

    [Fact]
    public void A_settings_page_in_the_catalog_says_its_controls_come_after_it_opens()
    {
        Assert.Contains("Settings page \"Night light\": open(target=\"night light\"), then ui_toggle or ui_set_value on its controls",
            Catalog.Part("turn on night light"));
        Assert.Contains(Run.Data.Examples, e => e.Plan.Contains("open(") && e.Plan.Contains("ui_toggle("));
    }
}

/// <summary>Phase 4 (10 Dec, 22:09): unsure words in a text field reach 6b's plan, whose first step asks "Do that, or type it?".</summary>
public class TypeOrDoPlanTests
{
    private sealed class Answers(SlmToolCall[] calls) : ILanguageAssist
    {
        public bool IsAvailable => true;
        public string Model => "fake-qwen3";
        public bool SupportsTools => true;
        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => Task.FromResult<SlmReply?>(new SlmReply("0", 0.9));
        public Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            if (request.Prewarm) return Task.FromResult<SlmToolReply?>(new SlmToolReply([], ""));
            foreach (var call in calls) request.OnCall?.Invoke(call);
            return Task.FromResult<SlmToolReply?>(new SlmToolReply(calls, ""));
        }
    }

    private static async Task<Intent> Plan(string words)
    {
        var assist = new Answers([SlmTools.Call("press_keys", JsonValue.Create("""{"keys":"ctrl+w"}"""))]);
        var run = new Run(app: FakeApp.Outlook, assist: assist);
        run.Screen.SetFieldFocused(true);
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse($"{words} | 0.95"), run.Screen.Current);
        var intent = Assert.Single(results).intent!;
        ContractSchema.AssertValid(intent);
        return intent;
    }

    [Fact]
    public async Task Unsure_words_give_a_first_step_that_asks_and_sure_ones_do_not()
    {
        var unsure = await Plan("could you close the door to the garden for me");
        Assert.Equal("slm", unsure.Args["source"]!.GetValue<string>());
        Assert.True(unsure.Args[UnderstandPipeline.TypeOrDoArg]!.GetValue<bool>());

        var sure = await Plan("could you close this tab for me");
        Assert.Null(sure.Args[UnderstandPipeline.TypeOrDoArg]);
    }
}

/// <summary>Phase 4 desktop run (10 Dec, 22:09): what the plan did against what was asked.</summary>
public class AskedForTests
{
    private static SlmPlanner Planner()
    {
        var data = Run.Data;
        var t = data.Config.Thresholds;
        var prompt = new SlmPrompt(new ActionCatalog(data.Commands), data.Config.Slm);
        return new SlmPlanner(data.Config.Slm, prompt, new LevenshteinControlMatcher(t.PartialNameFactor, t.PhoneticScore), t, data.Config.AppAliases) { Settings = data.Settings };
    }

    private static IReadOnlyList<PlannedStep> Kept(string heard, string tool, string arguments)
    {
        var steps = Planner().Read([SlmTools.Call(tool, JsonValue.Create(arguments))], out _)!;
        return SlmPlanner.KeepSaid(steps, heard, out _);
    }

    [Theory]
    [InlineData("hide the status bar")]
    [InlineData("hide the ribbon")]
    [InlineData("could you collapse the navigation pane")]
    public void Hiding_a_part_of_the_window_does_not_minimise_it(string heard) =>
        Assert.Empty(Kept(heard, "window", """{"action":"minimize"}"""));

    [Fact]
    public void Hiding_the_window_still_minimises_it() =>
        Assert.Single(Kept("hide this window", "window", """{"action":"minimize"}"""));

    [Fact]
    public void A_tab_of_a_named_app_is_closed_with_ctrl_w_not_the_whole_window()
    {
        var kept = Assert.Single(Kept("could you shut this notepad tab for me", "window", """{"action":"close","app":"notepad"}"""));
        Assert.Equal("press_keys", kept.Tool);
        Assert.Equal("ctrl+w", kept.Text("keys"));
        Assert.Equal("window", Assert.Single(Kept("close notepad", "window", """{"action":"close","app":"notepad"}""")).Tool);
    }

    private sealed class Answers(params SlmToolCall[][] rounds) : ILanguageAssist
    {
        private int _next;
        public int Calls { get; private set; }
        public bool IsAvailable => true;
        public string Model => "fake-qwen3";
        public bool SupportsTools => true;
        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => Task.FromResult<SlmReply?>(new SlmReply("0", 0.9));
        public Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            if (request.Prewarm) return Task.FromResult<SlmToolReply?>(new SlmToolReply([], ""));
            Calls++;
            var calls = _next < rounds.Length ? rounds[_next++] : [];
            foreach (var call in calls) request.OnCall?.Invoke(call);
            return Task.FromResult<SlmToolReply?>(new SlmToolReply(calls, calls.Length == 0 ? "none" : ""));
        }
    }

    private static ActionResult Done(Intent intent) => new()
    {
        TMs = 20_000, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = intent.SnapshotId,
        Action = intent.Action, Target = intent.Target, Status = ActionStatus.Done, Verified = true, Method = ExecMethod.Keyboard,
        StateBefore = null, StateAfter = null, Error = null, Sensitive = false, Say = null, Undo = null, ExecMs = 1, VerifyMs = 0,
    };

    [Theory]
    [InlineData("turn on night light", 2)]   // a state asked for: the rest is planned on the open page
    [InlineData("open night light settings", 1)] // only the page asked for: done
    public async Task A_plan_that_only_opened_the_page_for_a_state_plans_the_rest(string words, int calls)
    {
        var assist = new Answers([SlmTools.Call("open", JsonValue.Create("""{"target":"night light"}"""))], []);
        var run = new Run(app: FakeApp.Outlook, assist: assist, data: Run.PlannerOnly);
        run.Screen.SetFieldFocused(false);
        var first = Assert.Single(await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse($"{words} | 0.95"), run.Screen.Current)).intent!;
        Assert.Equal(IntentAction.Open, first.Action);
        var next = await run.Pipeline.NextStepAsync(Done(first), run.Screen.Current);
        Assert.Equal(calls, assist.Calls);
        Assert.Empty(next.Intents);
        Assert.Equal(calls == 1 ? SayKeys.PlanDone : SayKeys.PlanStopped, next.Say!.Key); // the repair found nothing: said, not silent
    }
}

/// <summary>Phase 4 desktop run (10 Dec, 22:09): "hide the status bar" clicked View and said done.</summary>
public class MenuFollowUpTests
{
    private sealed class Answers(params SlmToolCall[][] rounds) : ILanguageAssist
    {
        private int _next;
        public int Calls { get; private set; }
        public bool IsAvailable => true;
        public string Model => "fake-qwen3";
        public bool SupportsTools => true;
        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => Task.FromResult<SlmReply?>(new SlmReply("0", 0.9));
        public Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            if (request.Prewarm) return Task.FromResult<SlmToolReply?>(new SlmToolReply([], ""));
            Calls++;
            var calls = _next < rounds.Length ? rounds[_next++] : [];
            foreach (var call in calls) request.OnCall?.Invoke(call);
            return Task.FromResult<SlmToolReply?>(new SlmToolReply(calls, calls.Length == 0 ? "none" : ""));
        }
    }

    [Theory]
    [InlineData("hide the status bar in this app", 2)] // a menu opened for a part of the window: what is left is planned
    [InlineData("go ahead and hit send now", 1)]        // an ordinary click: done
    public async Task A_menu_opened_for_a_part_of_the_window_is_followed_up(string words, int calls)
    {
        var assist = new Answers([SlmTools.Call("click", JsonValue.Create("""{"name":"Send"}"""))], []);
        var run = new Run(app: FakeApp.Outlook, assist: assist, data: Run.PlannerOnly);
        run.Screen.SetFieldFocused(false);
        var first = Assert.Single(await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse($"{words} | 0.95"), run.Screen.Current)).intent!;
        var done = new ActionResult
        {
            TMs = 20_000, IntentId = first.IntentId, UtteranceId = first.UtteranceId, SnapshotId = first.SnapshotId,
            Action = first.Action, Target = first.Target, Status = ActionStatus.Done, Verified = true, Method = ExecMethod.Keyboard,
            StateBefore = null, StateAfter = null, Error = null, Sensitive = false, Say = null, Undo = null, ExecMs = 1, VerifyMs = 0,
        };
        var next = await run.Pipeline.NextStepAsync(done, run.Screen.Current);
        Assert.Equal(calls, assist.Calls);
        Assert.Equal(calls == 1 ? SayKeys.PlanDone : SayKeys.PlanStopped, next.Say!.Key);
        if (calls == 2) Assert.StartsWith("Stopped at step 1 of 1:", next.Notice);
    }
}

/// <summary>14 Dec 2026: Qwen3 closes a call's arguments and then writes more.</summary>
public class ToolArgumentsTailTests
{
    [Theory]
    [InlineData("{\"keys\": \"escape\"}}\n")]
    [InlineData("{\"keys\": \"ctrl+z\"}}\n quarry\n")]
    [InlineData("{\"keys\": \"escape\"}}\n mobility\n mobility\n mobility")]
    public void The_object_written_first_is_the_call(string raw)
    {
        var call = Assistant.Understand.Assist.SlmTools.Call("press_keys", System.Text.Json.Nodes.JsonValue.Create(raw));
        Assert.NotNull(call.Arguments);
        Assert.False(string.IsNullOrEmpty(call.Arguments!["keys"]?.GetValue<string>()));
    }

    [Theory]
    [InlineData("{\"keys\": ")]
    [InlineData("keys: escape")]
    public void Arguments_that_never_close_stay_unreadable(string raw)
    {
        var call = Assistant.Understand.Assist.SlmTools.Call("press_keys", System.Text.Json.Nodes.JsonValue.Create(raw));
        Assert.Null(call.Arguments);
    }
}

/// <summary>14 Dec 2026 live run: "open calculator and make it full screen" pressed Ctrl+Shift+Enter.</summary>
public class KeysForAWindowTests
{
    private static Assistant.Understand.Assist.PlannedStep Keys(string keys) => new("press_keys", new System.Text.Json.Nodes.JsonObject { ["keys"] = keys });
    private static Assistant.Understand.Assist.PlannedStep App(string app) => new("open_app", new System.Text.Json.Nodes.JsonObject { ["app"] = app });

    [Theory]
    [InlineData("open calculator and make it full screen", "maximize")]
    [InlineData("open calculator and maximize it", "maximize")]
    [InlineData("open notepad and minimise it", "minimize")]
    public void Keys_nobody_said_become_the_window_step_the_words_ask_for(string heard, string action)
    {
        var steps = Assistant.Understand.Assist.SlmPlanner.KeepSaid([App("calculator"), Keys("ctrl+shift+enter")], heard, out _);
        Assert.Equal("window", steps[1].Tool);
        Assert.Equal(action, steps[1].Text("action"));
    }

    [Theory]
    [InlineData("press control shift enter and maximize it", "ctrl+shift+enter")]   // the keys were said
    [InlineData("scroll down a bit", "pagedown")]                                   // "down" is no window word
    [InlineData("go back", "alt+left")]                                            // nor is "back"
    public void Keys_that_were_said_or_no_window_words_stay_keys(string heard, string keys)
    {
        var steps = Assistant.Understand.Assist.SlmPlanner.KeepSaid([Keys(keys)], heard, out _);
        Assert.Equal("press_keys", Assert.Single(steps).Tool);
    }
}
