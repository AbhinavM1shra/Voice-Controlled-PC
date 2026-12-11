using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Assist.Context;
using Assistant.Understand.Commands;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>
/// Phase 3 (10 Dec 2026, slm.context_v2, off by default): the screen tree, the state and windows
/// lines, retrieval (CATALOG, EXAMPLES), the pattern-typed ui_* tools and ui_find, the streamed
/// tool calls, and the re-plans (after ui_find; after a window change).
/// </summary>
public class ContextV2Tests
{
    private static readonly UnderstandData On = Run.Data with { Config = ConfigLoader.WithSwitches(Run.Data.Config, "slm.context_v2") };
    private static readonly UnderstandData Off = Run.Data with { Config = ConfigLoader.WithSwitches(Run.Data.Config, "-slm.context_v2") };

    private static SlmPlanner Planner(UnderstandData data)
    {
        var t = data.Config.Thresholds;
        var prompt = new SlmPrompt(new ActionCatalog(data.Commands), data.Config.Slm);
        return new SlmPlanner(data.Config.Slm, prompt, new LevenshteinControlMatcher(t.PartialNameFactor, t.PhoneticScore), t, data.Config.AppAliases)
        {
            Settings = data.Settings,
            Retrieval = data.Config.Slm.ContextV2 ? new Retrieval(data.Settings, data.Config.KnownApps, data.Examples) : Retrieval.Empty,
        };
    }

    private static SlmToolCall Call(string name, string arguments = "{}") => SlmTools.Call(name, JsonValue.Create(arguments));

    private static IEnumerable<string> Names(JsonArray tools) => tools.Select(t => t!["function"]!["name"]!.GetValue<string>());

    private static ControlInfo C(string id, string name, string type, ControlPattern[] patterns, string? landmark = "content", string? state = null, bool enabled = true) =>
        new(id, name, type, "", [100, 100, 40, 20], patterns, enabled) { Landmark = landmark, State = state };

    /// <summary>A Settings-like screen: navigation on the left, the page's switches and a slider in the content.</summary>
    private static ScreenSnapshot Settings() => new FakeScreenModel(new ScriptedClock(9_000), FakeApp.Outlook).Current with
    {
        FocusedApp = new FocusedApp("SystemSettings", "Settings", "Settings"),
        FocusedField = null,
        Controls =
        [
            C("c1", "Settings", "Window", [ControlPattern.Window]),
            C("c2", "Back", "Button", [ControlPattern.Invoke], "title_bar"),
            C("c3", "System", "ListItem", [ControlPattern.SelectionItem], "navigation", "selected"),
            C("c4", "Bluetooth & devices", "ListItem", [ControlPattern.SelectionItem], "navigation"),
            C("c5", "Night light", "Button", [ControlPattern.Toggle], "content", "unchecked"),
            C("c6", "Brightness", "Slider", [ControlPattern.RangeValue], "content", "value=100"),
            C("c7", "Display resolution", "ComboBox", [ControlPattern.ExpandCollapse], "content", "collapsed"),
            C("c8", "Advanced display", "Button", [ControlPattern.Invoke], "content"),
            C("c9", "Greyed out", "Button", [ControlPattern.Invoke], "content", enabled: false),
            C("c10", "Night light", "Button", [ControlPattern.Toggle], "content", "unchecked"),
        ],
        OpenApps = ["Settings", "Notepad", "Calculator"],
        MinimizedApps = ["Calculator"],
    };

    // ---- the switch --------------------------------------------------------------------------

    [Fact]
    public void Shipped_on_and_turned_off_by_switch()
    {
        Assert.True(Run.Data.Config.Slm.ContextV2); // on by default since 10 Dec, 18:27
        Assert.False(Off.Config.Slm.ContextV2);
        Assert.True(On.Config.Slm.ContextV2);
        Assert.False(ConfigLoader.WithSwitches(On.Config, "-slm.context_v2").Slm.ContextV2);
        Assert.InRange(Run.Data.Config.Slm.StepBudgetMs, 200, 20000);
    }

    [Fact]
    public void Off_offers_no_ui_tools_and_the_same_prompt()
    {
        var planner = Planner(Off);
        Assert.DoesNotContain(Names(planner.Tools()), n => n.StartsWith("ui_", StringComparison.Ordinal));
        Assert.DoesNotContain("ui_toggle", planner.System);
        Assert.DoesNotContain("STATE:", planner.User("turn on night light", Settings(), new PipelineState()));
    }

    [Fact]
    public void On_adds_the_ui_tools_after_the_native_ones_and_keeps_click()
    {
        var names = Names(Planner(On).Tools()).ToList();
        Assert.Equal(["ui_invoke", "ui_toggle", "ui_set_value", "ui_select", "ui_expand", "ui_scroll_to", "ui_find"], names.TakeLast(7));
        Assert.Contains("click", names);
        Assert.Contains("focus_field", names);
        Assert.True(names.IndexOf("open") < names.IndexOf("ui_invoke"));
    }

    [Fact]
    public void The_system_prompt_and_tools_do_not_depend_on_what_was_heard()
    {
        // Retrieval goes in the user part: the prefix the server caches stays the same.
        var planner = Planner(On);
        var system = planner.System;
        var tools = planner.Tools().ToJsonString();
        _ = planner.User("turn on night light", Settings(), new PipelineState());
        _ = planner.User("open notepad and type hello", Settings(), new PipelineState());
        Assert.Equal(system, planner.System);
        Assert.Equal(tools, planner.Tools().ToJsonString());
    }

    // ---- the user part -----------------------------------------------------------------------

    [Fact]
    public void User_part_has_state_windows_controls_catalog_examples_and_the_words()
    {
        var planner = Planner(On);
        planner.SystemStatus = () => "volume 20%, not muted, brightness 100%";
        var user = planner.User("turn on night light", Settings(), new PipelineState());

        Assert.Contains("STATE: app Settings, window \"Settings\", focused field none, volume 20%, not muted, brightness 100%", user);
        Assert.Contains("WINDOWS: Settings, Notepad, Calculator (minimised)", user);
        Assert.Contains("- togglebutton \"Night light\" unchecked", user);
        Assert.Contains("CATALOG", user);
        Assert.DoesNotContain("EXAMPLES", user); // no solved example is about night light
        Assert.Contains("EXAMPLES (similar requests, solved):\n\"", planner.User("open notepad and write a note", Settings(), new PipelineState()));
        Assert.EndsWith("HEARD: \"turn on night light\"\n", user);
        Assert.True(user.IndexOf("STATE:", StringComparison.Ordinal) < user.IndexOf("CONTROLS", StringComparison.Ordinal));
    }

    // ---- screen tree -------------------------------------------------------------------------

    [Fact]
    public void Tree_groups_by_landmark_and_drops_disabled_duplicates_and_the_window()
    {
        var tree = ScreenTree.Render(Settings(), "turn on night light");
        var title = tree.IndexOf("[TITLE BAR]", StringComparison.Ordinal);
        var nav = tree.IndexOf("[NAVIGATION]", StringComparison.Ordinal);
        var content = tree.IndexOf("[CONTENT]", StringComparison.Ordinal);
        Assert.True(title >= 0 && title < nav && nav < content);
        Assert.DoesNotContain("Greyed out", tree);
        Assert.Single(tree.Split('\n'), l => l.Contains("\"Night light\"", StringComparison.Ordinal));
        Assert.DoesNotContain("\"Settings\"", tree);
        Assert.Contains("- slider \"Brightness\" value=100", tree);
        Assert.Contains("- listitem \"System\" selected", tree);
    }

    [Fact]
    public void Tree_puts_the_controls_that_fit_the_words_first_in_their_group()
    {
        var tree = ScreenTree.Render(Settings(), "make the screen dimmer");
        var content = tree[tree.IndexOf("[CONTENT]", StringComparison.Ordinal)..];
        Assert.StartsWith("[CONTENT]\n- slider \"Brightness\"", content);
    }

    [Fact]
    public void Tree_keeps_the_best_and_says_how_many_more()
    {
        var screen = Settings() with
        {
            Controls = [.. Enumerable.Range(1, 60).Select(i => C($"c{i}", $"Option {i}", "Button", [ControlPattern.Invoke])), C("c99", "Night light", "Button", [ControlPattern.Toggle])],
        };
        var tree = ScreenTree.Render(screen, "turn on night light", max: 10);
        Assert.Contains("\"Night light\"", tree);
        Assert.Contains("+51 more", tree);
        Assert.Equal(10, tree.Split('\n').Count(l => l.StartsWith("- ", StringComparison.Ordinal)));
    }

    [Fact]
    public void Tree_stays_within_its_character_budget()
    {
        var screen = Settings() with
        {
            Controls = [.. Enumerable.Range(1, 60).Select(i => C($"c{i}", $"A rather long control name number {i} here", "Button", [ControlPattern.Invoke]))],
        };
        var tree = ScreenTree.Render(screen, "press it", max: 60, budget: 600);
        Assert.True(tree.Length <= 600, $"{tree.Length} chars");
        Assert.Contains("more", tree);
    }

    [Fact]
    public void Words_bring_their_synonyms()
    {
        Assert.Contains("brightness", ScreenTree.Words("make it dimmer"));
        Assert.Contains("wireless", ScreenTree.Words("turn off wifi"));
        Assert.DoesNotContain("the", ScreenTree.Words("the volume"));
    }

    // ---- retrieval ---------------------------------------------------------------------------

    [Fact]
    public void Shipped_examples_load()
    {
        Assert.InRange(Run.Data.Examples.Count, 50, 400);
        Assert.All(Run.Data.Examples, e => Assert.False(string.IsNullOrWhiteSpace(e.Plan)));
    }

    [Fact]
    public void Nearest_examples_never_include_the_request_itself()
    {
        PlanExample[] examples =
        [
            new("turn on night light", "open(target=\"night light\")"),
            new("turn off night light please", "open(target=\"night light\")"),
            new("open notepad", "open_app(app=\"notepad\")"),
        ];
        var retrieval = new Retrieval(SettingsCatalog.Empty, [], examples);
        var nearest = retrieval.Nearest("Turn on night light.");
        Assert.DoesNotContain(nearest, e => e.Say == "turn on night light");
        Assert.Equal("turn off night light please", nearest[0].Say);
    }

    [Fact]
    public void Catalog_finds_the_settings_page_and_the_property()
    {
        var retrieval = new Retrieval(Run.Data.Settings, ["notepad", "calculator"], []);
        Assert.Contains(retrieval.Catalog("turn on night light"), l => l.Contains("Night light", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(retrieval.Catalog("make the screen dimmer"), l => l.Contains("brightness", StringComparison.Ordinal));
        Assert.StartsWith("app \"notepad\"", retrieval.Catalog("open notepad")[0]);
        Assert.Empty(retrieval.Catalog("zzz qqq"));
    }

    [Fact]
    public void Bm25_ranks_rarer_words_higher()
    {
        var bm25 = new Bm25<string>([("a", "open the settings"), ("b", "open the bluetooth settings"), ("c", "open notepad")]);
        Assert.Equal("b", bm25.Top(["bluetooth", "settings"], 3)[0].Item);
        Assert.Empty(bm25.Top(["nothing"], 3));
    }

    [Fact]
    public void Examples_parse_from_yaml()
    {
        var examples = Retrieval.ParseExamples("- {say: \"open notepad\", plan: \"open_app(app=\\\"notepad\\\")\"}\n- {say: \"\", plan: \"x\"}\n");
        Assert.Equal("open notepad", Assert.Single(examples).Say);
    }

    // ---- reading and checking the ui tools ---------------------------------------------------

    [Fact]
    public void Ui_tools_are_refused_when_off()
    {
        Assert.Null(Planner(Off).Read([Call("ui_toggle", """{"target":"Night light"}""")], out var problem));
        Assert.Contains("ui_toggle", problem);
    }

    [Theory]
    [InlineData("ui_toggle", """{"target":"Night light","state":"sideways"}""")]
    [InlineData("ui_set_value", """{"target":"Brightness"}""")]
    [InlineData("ui_expand", """{"target":"Display resolution","action":"wiggle"}""")]
    [InlineData("ui_invoke", "{}")]
    [InlineData("ui_find", "{}")]
    public void Bad_ui_calls_are_refused(string name, string arguments) =>
        Assert.Null(Planner(On).Read([Call(name, arguments)], out _));

    // ---- binding the ui tools ----------------------------------------------------------------

    private static BoundStep Bind(string name, string arguments, ScreenSnapshot? screen = null)
    {
        var planner = Planner(On);
        var step = Assert.Single(planner.Read([Call(name, arguments)], out var read)!);
        Assert.Null(read);
        var bound = planner.Bind(step, screen ?? Settings(), out var problem);
        Assert.Null(problem);
        return bound!;
    }

    [Fact]
    public void Ui_toggle_binds_to_the_switch_with_its_state()
    {
        var bound = Bind("ui_toggle", """{"target":"Night light","state":"on"}""");
        Assert.Equal(IntentAction.Toggle, bound.Action);
        Assert.Equal("Night light", bound.Target!.Name);
        Assert.Equal("on", bound.Args["state"]!.GetValue<string>());
    }

    [Fact]
    public void Ui_set_value_binds_to_the_slider()
    {
        var bound = Bind("ui_set_value", """{"target":"brightness","value":"70"}""");
        Assert.Equal(IntentAction.SetValue, bound.Action);
        Assert.Equal("Brightness", bound.Target!.Name);
        Assert.Equal("70", bound.Args["value"]!.GetValue<string>());
    }

    [Fact]
    public void Ui_select_ui_expand_ui_invoke_and_ui_scroll_to_bind()
    {
        Assert.Equal((IntentAction.Invoke, "Bluetooth & devices"), Pair(Bind("ui_select", """{"target":"Bluetooth & devices"}""")));
        Assert.Equal((IntentAction.Expand, "Display resolution"), Pair(Bind("ui_expand", """{"target":"Display resolution"}""")));
        Assert.Equal((IntentAction.Collapse, "Display resolution"), Pair(Bind("ui_expand", """{"target":"Display resolution","action":"close"}""")));
        Assert.Equal((IntentAction.Invoke, "Advanced display"), Pair(Bind("ui_invoke", """{"target":"Advanced display"}""")));
        Assert.Equal((IntentAction.ScrollTo, "Advanced display"), Pair(Bind("ui_scroll_to", """{"target":"Advanced display"}""")));

        static (IntentAction, string) Pair(BoundStep b) => (b.Action, b.Target!.Name);
    }

    [Fact]
    public void Ui_invoke_on_a_switch_toggles_it()
    {
        Assert.Equal(IntentAction.Toggle, Bind("ui_invoke", """{"target":"Night light"}""").Action);
    }

    [Fact]
    public void A_control_not_on_screen_does_not_bind()
    {
        var planner = Planner(On);
        var step = Assert.Single(planner.Read([Call("ui_toggle", """{"target":"Bluetooth"}""")], out _)!);
        Assert.Null(planner.Bind(step, Settings(), out var problem));
        Assert.Contains("Bluetooth", problem);
    }

    [Fact]
    public void Ui_set_value_text_that_was_never_said_is_dropped()
    {
        var steps = Planner(On).Read([Call("ui_set_value", """{"target":"File name","value":"quarterly secret plans"}""")], out _)!;
        Assert.Empty(SlmPlanner.KeepSaid(steps, "name the file budget", out _));
    }

    // ---- streamed tool calls -----------------------------------------------------------------

    /// <summary>The chunks OVMS 2026.5 sent for "open notepad and type hello" (10 Dec), shortened.</summary>
    private static readonly string[] Chunks =
    [
        """data: {"choices":[{"index":0,"delta":{"reasoning_content":"\n\n"},"finish_reason":null}],"usage":null}""",
        """data: {"choices":[{"index":0,"delta":{"tool_calls":[{"id":"a","type":"function","index":0,"function":{"name":"open_app"}}]},"finish_reason":null}]}""",
        """data: {"choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"function":{"arguments":"{\""}}]},"finish_reason":null}]}""",
        """data: {"choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"function":{"arguments":"app\": \"notepad\"}"}}]},"finish_reason":null}]}""",
        """data: {"choices":[{"index":0,"delta":{"tool_calls":[{"id":"b","type":"function","index":1,"function":{"name":"type_text"}}]},"finish_reason":null}]}""",
        """data: {"choices":[{"index":0,"delta":{"tool_calls":[{"index":1,"function":{"arguments":"{\"text\": \"hello\"}"}}]},"finish_reason":null}]}""",
        """data: {"choices":[{"index":0,"delta":{},"finish_reason":"tool_calls"}]}""",
        """data: {"choices":[],"usage":{"prompt_tokens":212,"completion_tokens":45}}""",
        "",
        "data: [DONE]",
    ];

    [Fact]
    public void Stream_completes_each_call_when_the_next_starts()
    {
        var stream = new ToolCallStream();
        var when = new List<(int Line, string Name)>();
        for (var i = 0; i < Chunks.Length; i++)
        {
            foreach (var call in stream.Feed(Chunks[i])) when.Add((i, call.Name));
        }
        Assert.Equal([(4, "open_app"), (6, "type_text")], when);
        Assert.Equal("notepad", stream.Completed[0].Arguments!["app"]!.GetValue<string>());
        Assert.Equal("hello", stream.Completed[1].Arguments!["text"]!.GetValue<string>());
        Assert.True(stream.Ended);
        Assert.True(stream.Finished);
        Assert.Equal(212, stream.PromptTokens);
    }

    [Fact]
    public void Stream_cut_short_keeps_only_complete_calls_until_finished()
    {
        var stream = new ToolCallStream();
        foreach (var line in Chunks.Take(5)) stream.Feed(line);
        Assert.Equal(["open_app"], stream.Completed.Select(c => c.Name));
        Assert.False(stream.Ended);
        Assert.Equal(["type_text"], stream.Finish().Select(c => c.Name)); // the end of the stream ends the last one
        Assert.Empty(stream.Finish());
    }

    [Fact]
    public void Stream_ignores_other_lines_and_bad_json()
    {
        var stream = new ToolCallStream();
        Assert.Empty(stream.Feed(": keep-alive"));
        Assert.Empty(stream.Feed("data: {not json"));
        Assert.Empty(stream.Feed("""data: {"choices":[{"delta":{"content":"none"},"finish_reason":null}]}"""));
        Assert.Equal("none", stream.Content);
        Assert.Empty(stream.Feed("data: [DONE]"));
        Assert.Empty(stream.Completed);
    }

    // ---- ui_find and the re-plans in the plan queue ------------------------------------------

    /// <summary>Answers each request in turn and keeps the prompts.</summary>
    private sealed class Answers(params SlmToolCall[][] rounds) : ILanguageAssist
    {
        private int _next;
        public List<SlmToolRequest> Requests { get; } = [];
        public bool IsAvailable => true;
        public string Model => "fake-qwen3";
        public bool SupportsTools => true;
        public Task<SlmReply?> CompleteAsync(SlmRequest request, CancellationToken ct) => Task.FromResult<SlmReply?>(new SlmReply("0", 0.9));

        public Task<SlmToolReply?> CallToolsAsync(SlmToolRequest request, CancellationToken ct)
        {
            if (request.Prewarm) return Task.FromResult<SlmToolReply?>(new SlmToolReply([], ""));
            Requests.Add(request);
            var calls = _next < rounds.Length ? rounds[_next++] : [];
            foreach (var call in calls) request.OnCall?.Invoke(call);
            return Task.FromResult<SlmToolReply?>(new SlmToolReply(calls, calls.Length == 0 ? "none" : ""));
        }
    }

    private sealed class Finder(params ControlInfo[] hits) : IControlSearch
    {
        public List<string> Queries { get; } = [];

        public Task<IReadOnlyList<ControlInfo>> FindAsync(string query, int max, TimeSpan budget, CancellationToken ct)
        {
            Queries.Add(query);
            return Task.FromResult<IReadOnlyList<ControlInfo>>([.. hits.Take(max)]);
        }
    }

    private static async Task<(Run Run, IReadOnlyList<Intent> Intents)> Say(Answers assist, string line, IControlSearch? search = null)
    {
        var run = new Run(app: FakeApp.Word, assist: assist, data: On);
        run.Pipeline.Escalation.Search = search;
        run.Screen.SetFieldFocused(false);
        var speech = new FakeSpeechSource(new ScriptedClock(10_000)).Parse(line);
        var results = await run.Pipeline.ProcessAllAsync(speech, run.Screen.Current);
        foreach (var (_, intent) in results) ContractSchema.AssertValid(intent!);
        return (run, [.. results.Select(r => r.intent!)]);
    }

    [Fact]
    public async Task Plans_are_streamed_with_a_step_budget()
    {
        var assist = new Answers([Call("ui_toggle", """{"target":"Bold","state":"on"}""")]);
        _ = await Say(assist, "turn on bold | 0.9");
        var request = Assert.Single(assist.Requests);
        Assert.True(request.Stream);
        Assert.Equal(On.Config.Slm.StepBudgetMs, request.StepBudgetMs);
        Assert.Contains("STATE:", request.UserPrompt);
    }

    [Fact]
    public async Task A_plan_that_starts_with_ui_find_searches_then_plans_again_with_what_it_found()
    {
        var finder = new Finder(C("f1", "Bold", "Button", [ControlPattern.Toggle], "menu", "unchecked"));
        var assist = new Answers(
            [Call("ui_find", """{"query":"bold"}""")],
            [Call("ui_toggle", """{"target":"Bold","state":"on"}""")]);

        var (_, intents) = await Say(assist, "turn on bold | 0.9", finder);

        Assert.Equal(["bold"], finder.Queries);
        Assert.Equal(2, assist.Requests.Count);
        Assert.Contains("FOUND for \"bold\" (use these names):\n- togglebutton \"Bold\" unchecked [menu]", assist.Requests[1].UserPrompt);
        var intent = Assert.Single(intents);
        Assert.Equal(IntentAction.Toggle, intent.Action);
        Assert.Equal("Bold", intent.Target!.Name);
    }

    [Fact]
    public async Task Ui_find_that_finds_nothing_says_so_and_a_second_ui_find_is_not_followed()
    {
        var assist = new Answers(
            [Call("ui_find", """{"query":"sparkles"}""")],
            [Call("ui_find", """{"query":"glitter"}""")]);

        var (_, intents) = await Say(assist, "turn on sparkles | 0.9", new Finder());

        Assert.Contains("FOUND for \"sparkles\": nothing", assist.Requests[1].UserPrompt);
        Assert.Equal(2, assist.Requests.Count);
        Assert.NotEqual(IntentAction.Toggle, Assert.Single(intents).Action);
    }

    private static ActionResult Done(Intent intent) => new()
    {
        TMs = 20_000, IntentId = intent.IntentId, UtteranceId = intent.UtteranceId, SnapshotId = intent.SnapshotId,
        Action = intent.Action, Target = intent.Target, Status = ActionStatus.Done, Verified = null, Method = ExecMethod.Keyboard,
        StateBefore = null, StateAfter = null, Error = null, Sensitive = false, Say = null, Undo = null, ExecMs = 1, VerifyMs = 0,
    };

    [Fact]
    public async Task A_control_missing_after_a_window_change_is_planned_again_once_on_the_new_window()
    {
        var assist = new Answers(
            [Call("switch_app", """{"app":"outlook"}"""), Call("ui_invoke", """{"target":"Send it now"}""")],
            [Call("ui_invoke", """{"target":"Send"}""")]);
        var (run, first) = await Say(assist, "switch to outlook and press send | 0.9");
        var switched = Assert.Single(first);
        Assert.Contains(switched.Action, new[] { IntentAction.SwitchApp, IntentAction.OpenApp }); // Outlook is not in the fake's open list

        run.Screen.Focus(FakeApp.Outlook);
        var next = await run.Pipeline.NextStepAsync(Done(switched), run.Screen.Current);

        Assert.Equal(2, assist.Requests.Count);
        Assert.Contains("(the window changed)", assist.Requests[1].UserPrompt);
        var send = Assert.Single(next.Intents);
        Assert.Equal(IntentAction.Invoke, send.Action);
        Assert.Equal("Send", send.Target!.Name);
        ContractSchema.AssertValid(send);
    }

    // ---- desktop run fixes (10 Dec, evening) -------------------------------------------------

    [Fact]
    public void Retrieval_needs_more_than_one_shared_word()
    {
        var retrieval = new Retrieval(Run.Data.Settings, Run.Data.Config.KnownApps, Run.Data.Examples);
        Assert.Equal("", retrieval.Part("that was a really good movie last night"));
        Assert.DoesNotContain("Settings page \"Settings\"", retrieval.Part("send my love to everyone at home"));
        Assert.Contains("Night light", retrieval.Part("turn on night light"));
        Assert.Contains("EXAMPLES", retrieval.Part("open notepad and type hello"));
    }

    [Theory]
    [InlineData("turn the volume down")]
    [InlineData("mute the sound")]
    [InlineData("switch to dark mode")]
    [InlineData("set the brightness to 40")]
    public async Task A_short_system_setting_phrase_in_a_text_field_is_a_command_with_context_v2(string words)
    {
        var assist = new Answers([Call("system_set", """{"property":"volume","change":"down"}""")]);
        var run = new Run(app: FakeApp.Outlook, assist: assist, data: On);
        run.Screen.SetFieldFocused(true);
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse($"{words} | 0.95"), run.Screen.Current);
        Assert.DoesNotContain(results, r => r.intent?.Action == IntentAction.TypeText);
        Assert.Single(assist.Requests);
    }

    [Fact]
    public async Task Without_context_v2_the_same_phrase_in_a_text_field_is_text()
    {
        var assist = new Answers();
        var run = new Run(app: FakeApp.Outlook, assist: assist, data: Off);
        run.Screen.SetFieldFocused(true);
        var results = await run.Pipeline.ProcessAllAsync(new FakeSpeechSource(new ScriptedClock(10_000)).Parse("turn the volume down | 0.95"), run.Screen.Current);
        Assert.Contains(results, r => r.intent?.Action == IntentAction.TypeText);
    }

    [Fact]
    public async Task A_first_ui_step_naming_a_control_not_on_screen_searches_with_the_words_heard()
    {
        var finder = new Finder(C("f1", "Scientific Calculator", "ListItem", [ControlPattern.SelectionItem], "navigation"));
        var assist = new Answers(
            [Call("ui_expand", """{"target":"Standard Calculator mode"}""")],
            [Call("ui_select", """{"target":"Scientific Calculator"}""")]);

        var (_, intents) = await Say(assist, "switch the calculator to scientific mode | 0.9", finder);

        Assert.Equal(["switch calculator scientific mode"], finder.Queries);
        Assert.Contains("FOUND for", assist.Requests[1].UserPrompt);
        Assert.Equal(2, assist.Requests.Count);
        // The fake finder's control is not on the fake screen either: the plan stops there, asked nothing.
        Assert.NotEqual(IntentAction.Invoke, Assert.Single(intents).Action);
    }

    [Fact]
    public void A_none_call_is_read_as_no_plan_with_context_v2()
    {
        Assert.Empty(Planner(On).Read([Call("none")], out var problem)!);
        Assert.Null(problem);
        Assert.Null(Planner(Off).Read([Call("none")], out _)); // as before with it off
    }

    [Fact]
    public void System_set_with_a_state_is_read_as_its_value_with_context_v2()
    {
        var step = Assert.Single(Planner(On).Read([Call("system_set", """{"property":"mute","state":"off"}""")], out var problem)!);
        Assert.Null(problem);
        Assert.Equal("off", step.Text("value"));
    }
}
