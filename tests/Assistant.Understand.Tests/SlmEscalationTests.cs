using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>Block 6b with a fake SLM: when it is asked, the menu it picks from, and what its picks may become.</summary>
public class SlmEscalationTests
{
    private static Run CommandMode(FakeAssist assist, UnderstandData? data = null, FakeApp app = FakeApp.Outlook)
    {
        var run = new Run(app: app, assist: assist, data: data);
        run.Screen.SetFieldFocused(false);
        return run;
    }

    private static string? Reason(Intent intent) => intent.Args["reason"]?.GetValue<string>();

    private static string Rejected(Intent intent) => intent.Args["slm_rejected"]!.GetValue<string>();

    // ---- When it is asked ------------------------------------------------------------------

    [Fact]
    public async Task No_match_escalates_and_a_picked_command_runs()
    {
        var assist = FakeAssist.Command("click Send");
        var (decision, intent) = await CommandMode(assist).SayAsync("please send | 0.95");

        Assert.Single(assist.Calls);
        Assert.Equal("no_match", assist.Calls[0].Reason);
        Assert.Equal(Mode.Command, decision.Mode);
        Assert.Equal(IntentKind.Command, intent!.Kind);
        Assert.Equal(IntentAction.Invoke, intent.Action);
        Assert.Equal("Send", intent.Target!.Name);
        Assert.Equal("slm", intent.Args["source"]!.GetValue<string>());
        Assert.Equal(42, intent.Args["slm_latency_ms"]!.GetValue<long>());
        Assert.Equal("fake-slm", intent.Args["model"]!.GetValue<string>());
        Assert.Equal(0.855, intent.Confidence); // speech 0.95 x model 0.9
    }

    [Fact]
    public async Task A_command_without_a_control_gets_its_target_and_args_from_commands_yaml()
    {
        var assist = FakeAssist.Command("scroll down");
        var (_, intent) = await CommandMode(assist).SayAsync("go down a bit | 0.95");
        Assert.Equal(IntentAction.Scroll, intent!.Action);
        Assert.Equal("down", intent.Args["direction"]!.GetValue<string>());
        Assert.NotNull(intent.Target); // the focused window, as for "scroll down"
    }

    [Fact]
    public async Task Not_said_alone_escalates_and_a_plan_travels_in_args()
    {
        var assist = FakeAssist.Picking("plan", "click Attach File", "scroll down");
        var (_, intent) = await CommandMode(assist).SayAsync("click attach file and then scroll down | 0.95");

        Assert.Equal("not_said_alone", assist.Calls.Single().Reason);
        Assert.Equal(IntentKind.None, intent!.Kind);   // contract v1 has no kind "plan"
        Assert.Equal(SlmEscalation.ReasonPlanNeedsV2, Reason(intent));
        var steps = intent.Args["steps"]!.AsArray();
        Assert.Equal(2, steps.Count);
        Assert.Equal("invoke", steps[0]!["action"]!.GetValue<string>());
        Assert.Equal("Attach File", steps[0]!["target"]!["name"]!.GetValue<string>());
        Assert.Equal("down", steps[1]!["args"]!["direction"]!.GetValue<string>());
    }

    [Fact]
    public async Task No_control_match_escalates_and_can_clarify_with_a_question_from_the_menu()
    {
        var assist = FakeAssist.Picking("clarify", "click Send", "go to Sent Items");
        var (_, intent) = await CommandMode(assist).SayAsync("click here | 0.95");

        Assert.Equal("no_control_match", assist.Calls.Single().Reason);
        Assert.Equal(IntentKind.Clarify, intent!.Kind);
        Assert.Equal(IntentAction.AskUser, intent.Action);
        Assert.Equal("Did you mean click Send, or go to Sent Items?", intent.Args["question"]!.GetValue<string>());
        var options = intent.Args["options"]!.AsArray();
        Assert.Equal(["c1", "c3"], options.Select(o => o!["control_id"]!.GetValue<string>()));
    }

    [Fact]
    public async Task The_app_name_goes_into_args()
    {
        var assist = FakeAssist.Picking("command", 0.9, "WhatsApp", null, "switch to <app>");
        var (_, intent) = await CommandMode(assist).SayAsync("go over to whatsapp | 0.95");
        Assert.Equal(IntentAction.SwitchApp, intent!.Action);
        Assert.Equal("WhatsApp", intent.Args["app"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(3, 3)]
    [InlineData(5000, null)]   // out of range: the command runs without it
    public async Task An_amount_goes_into_args_when_the_command_takes_one(int said, int? expected)
    {
        var assist = FakeAssist.Picking("command", 0.9, null, said, "scroll down");
        var (_, intent) = await CommandMode(assist).SayAsync("go down a bit | 0.95");
        Assert.Equal(IntentAction.Scroll, intent!.Action);
        Assert.Equal(expected, intent.Args["amount"]?.GetValue<int>());
    }

    [Theory]
    [InlineData("thanks for the update | 0.95")]   // the pre-filter: no action word, no control word
    [InlineData("please send | 0.55")]             // the words may be wrong
    [InlineData("next item | 0.95")]               // not_valid_in_state is a deliberate no
    [InlineData("click send | 0.95")]              // the grammar already succeeded
    public async Task These_never_reach_the_slm(string line)
    {
        var assist = FakeAssist.Command("click Send");
        var (_, intent) = await CommandMode(assist).SayAsync(line);
        Assert.Empty(assist.Calls);
        Assert.Null(intent!.Args["source"]);
    }

    [Fact]
    public async Task Dictation_never_reaches_the_slm()
    {
        var assist = FakeAssist.Command("click Send");
        var (decision, intent) = await new Run(assist: assist).SayAsync("please send the report | 0.95");
        Assert.Equal(Mode.Dictation, decision.Mode);
        Assert.Equal(IntentKind.Dictation, intent!.Kind);
        Assert.Empty(assist.Calls);
    }

    [Fact]
    public async Task Sleep_never_reaches_the_slm()
    {
        var assist = FakeAssist.Command("click Send");
        var run = CommandMode(assist);
        await run.SayAsync("go to sleep | 0.95");
        var (decision, intent) = await run.SayAsync("please send | 0.95");
        Assert.Equal(Mode.Sleep, decision.Mode);
        Assert.Null(intent);
        Assert.Empty(assist.Calls);
    }

    [Fact]
    public async Task Unavailable_or_switched_off_means_grammar_only()
    {
        var down = FakeAssist.Command("click Send");
        down.IsAvailable = false;
        var (_, intent) = await CommandMode(down).SayAsync("please send | 0.95");
        Assert.Empty(down.Calls);
        Assert.Equal("no_match", Reason(intent!));
        Assert.Null(intent!.Args["source"]);

        var off = FakeAssist.Command("click Send");
        var run = CommandMode(off);
        run.Pipeline.Escalation.Enabled = false;
        await run.SayAsync("please send | 0.95");
        Assert.Empty(off.Calls);
    }

    [Fact]
    public void Pre_filter_lets_through_action_words_and_control_words()
    {
        var run = new Run();
        var e = run.Pipeline.Escalation;
        Assert.True(e.PassesPreFilter("please send", run.Screen.Current));          // action word
        Assert.True(e.PassesPreFilter("the attachment thing", run.Screen.Current)); // close to "Attach"
        Assert.False(e.PassesPreFilter("thanks for the update", run.Screen.Current));
    }

    // ---- What its answers may become ---------------------------------------------------------

    [Fact]
    public async Task Not_a_command_is_a_silent_kind_none()
    {
        var assist = FakeAssist.Always(FakeAssist.NotACommand());
        var (_, intent) = await CommandMode(assist).SayAsync("send my love to everyone | 0.95");
        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(SlmEscalation.ReasonNotACommand, Reason(intent));
        Assert.Null(intent.Args["question"]);
        Assert.Null(intent.Target);
    }

    [Fact]
    public async Task A_command_with_no_pick_is_not_a_command()
    {
        var assist = FakeAssist.Always(new SlmAnswer("command", [], null, null, 0.9));
        var (_, intent) = await CommandMode(assist).SayAsync("send my love to everyone | 0.95");
        Assert.Equal(SlmEscalation.ReasonNotACommand, Reason(intent!));
    }

    [Fact]
    public async Task A_pick_below_min_answer_confidence_is_a_silent_kind_none()
    {
        var assist = FakeAssist.Picking("command", 0.5, null, null, "click Send");
        var (_, intent) = await CommandMode(assist).SayAsync("please send | 0.95");
        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(SlmEscalation.ReasonNotConfident, Reason(intent));
        Assert.Null(intent.Args["slm_rejected"]);
    }

    public static TheoryData<string, int[], string?, double, string> BadAnswers => new()
    {
        { "command", [99], null, 0.9, "pick 99 is not on the menu" },
        { "command", [0], null, 0.9, "pick 0 is not on the menu" },
        { "command", [1, 2], null, 0.9, "command with 2 picks" },
        { "plan", [1, 2, 3, 4], null, 0.9, "plan with 4 pick(s)" },
        { "plan", [6, 6], null, 0.9, "the same pick twice" },
        { "clarify", [6], null, 0.9, "clarify with fewer than 2 picks" },
        { "maybe", [6], null, 0.9, "unknown result \"maybe\"" },
        { "command", [6], null, 1.7, "confidence 1.7 is not 0 to 1" },
    };

    [Theory]
    [MemberData(nameof(BadAnswers))]
    public async Task Answers_that_do_not_fit_the_menu_are_rejected(string result, int[] picks, string? app, double conf, string why)
    {
        var assist = FakeAssist.Always(new SlmAnswer(result, picks, app, null, conf));
        var (_, intent) = await CommandMode(assist).SayAsync("please send | 0.95");

        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(IntentAction.None, intent.Action);
        Assert.Equal(SlmEscalation.ReasonInvalid, Reason(intent));
        Assert.Equal("no_match", intent.Args["grammar_reason"]!.GetValue<string>());
        Assert.Contains(why, Rejected(intent));
    }

    [Fact]
    public async Task An_app_item_without_an_app_name_is_rejected()
    {
        var assist = FakeAssist.Picking("command", "switch to <app>");
        var (_, intent) = await CommandMode(assist).SayAsync("go over to whatsapp | 0.95");
        Assert.Equal(SlmEscalation.ReasonInvalid, Reason(intent!));
        Assert.Contains("without an app name", Rejected(intent!));
    }

    [Fact]
    public async Task Clarify_needs_a_control_on_each_option()
    {
        var assist = FakeAssist.Picking("clarify", "scroll up", "scroll down");
        var (_, intent) = await CommandMode(assist).SayAsync("scroll it | 0.95");
        Assert.Equal(SlmEscalation.ReasonInvalid, Reason(intent!));
        Assert.Contains("without a control", Rejected(intent!));
    }

    [Fact]
    public async Task A_control_from_this_window_cannot_follow_a_switch_to_another_app()
    {
        var assist = FakeAssist.Picking("plan", 0.9, "WhatsApp", null, "switch to <app>", "click Send");
        var (_, intent) = await CommandMode(assist).SayAsync("click send on whatsapp | 0.95");
        Assert.Equal(SlmEscalation.ReasonInvalid, Reason(intent!));
        Assert.Contains("from the old window", Rejected(intent!));
    }

    /// <summary>The menu only holds valid choices, but the old checks still run on what the picks become.</summary>
    [Theory]
    [InlineData("format_disk", "c1", "{}", "not in commands.yaml")]
    [InlineData("invoke", "c99", "{}", "not an enabled control")]
    [InlineData("toggle", "c1", "{}", "needs pattern toggle")]
    [InlineData("invoke", null, "{}", "needs a control")]
    [InlineData("undo", "c1", "{}", "takes no control")]
    [InlineData("scroll", null, "{\"direction\":\"sideways\"}", "are not one of")]
    [InlineData("scroll", null, "{\"direction\":\"down\",\"colour\":\"red\"}", "are not one of")]
    public void Validation_still_rejects_invented_or_wrong_steps(string action, string? control, string args, string why)
    {
        var run = new Run();
        var response = new SlmResponse("command", [new SlmStep(action, control, JsonNode.Parse(args)!.AsObject())], null, [], 0.9);
        Assert.Contains(why, run.Pipeline.Escalation.Validate(response, run.Screen.Current));
    }

    // ---- Failures never hang or lose the command --------------------------------------------

    [Fact]
    public async Task A_slow_model_times_out_and_the_grammar_result_stands()
    {
        var fast = Run.Data with { Config = Run.Data.Config with { Slm = Run.Data.Config.Slm with { TimeoutMs = 150 } } };
        var assist = FakeAssist.Command("click Send");
        assist.Delay = TimeSpan.FromSeconds(10);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var (_, intent) = await CommandMode(assist, fast).SayAsync("please send | 0.95");

        Assert.True(watch.ElapsedMilliseconds < 3000, $"took {watch.ElapsedMilliseconds} ms");
        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(SlmEscalation.ReasonUnavailable, Reason(intent));
        Assert.Equal("please send", intent.Args["heard"]!.GetValue<string>());
        Assert.Equal("fake-slm", intent.Args["model"]!.GetValue<string>()); // named even with no answer
    }

    [Fact]
    public async Task No_answer_falls_back_to_kind_none()
    {
        var assist = FakeAssist.Always(null);
        var (_, intent) = await CommandMode(assist).SayAsync("please send | 0.95");
        Assert.Equal(SlmEscalation.ReasonUnavailable, Reason(intent!));
    }

    [Fact]
    public async Task A_command_from_the_slm_counts_as_a_recent_command()
    {
        var assist = FakeAssist.Command("click Send");
        var run = CommandMode(assist);
        await run.SayAsync("click attach file | 0.95");
        await run.SayAsync("please send | 0.95");
        await run.SayAsync("please send it again | 0.95");
        Assert.Contains("RECENT COMMANDS: invoke Attach File; invoke Send", assist.Calls[1].UserPrompt);
    }

    // ---- The menu and the prompt -------------------------------------------------------------

    private static IReadOnlyList<string> MenuLabels(ScreenSnapshot screen) =>
        new Run().Pipeline.Escalation.Prompt.Menu(screen).Select(i => i.Label).ToList();

    [Fact]
    public void Menu_has_one_item_per_usable_control_and_the_commands_without_one()
    {
        var run = new Run();
        run.Screen.SetFieldFocused(false);
        var labels = MenuLabels(run.Screen.Current);

        Assert.Contains("click Send", labels);
        Assert.Contains("click Attach File", labels);
        Assert.Contains("expand Attach File", labels);       // Attach File has expand_collapse
        Assert.DoesNotContain("click Sent Items", labels);   // a tree item has no invoke pattern
        Assert.Contains("go to Sent Items", labels);
        Assert.Contains("scroll down", labels);
        Assert.Contains("switch to <app>", labels);
        Assert.Contains("close window", labels);
        Assert.Equal(labels.Count, labels.Distinct().Count());
    }

    [Fact]
    public void Menu_leaves_out_excluded_commands_and_ones_not_valid_now()
    {
        var run = new Run();
        run.Screen.SetFieldFocused(false);
        var labels = MenuLabels(run.Screen.Current);

        Assert.DoesNotContain("pause listening", labels);   // slm.menu_exclude
        Assert.DoesNotContain("command mode", labels);
        Assert.DoesNotContain("next item", labels);         // not valid with no list
        Assert.DoesNotContain("new line", labels);          // acts on a field, and none has focus
        Assert.DoesNotContain(labels, l => l.Contains("wake up"));   // sleep mode only

        run.Screen.SetFieldFocused(true);
        run.Screen.SetListState(ListState.Bullet);
        var inList = MenuLabels(run.Screen.Current);
        Assert.Contains("next item", inList);
        Assert.Contains("new line", inList);
    }

    [Fact]
    public void Menu_never_offers_a_password_field_and_at_most_max_controls()
    {
        var run = new Run();
        var controls = Enumerable.Range(1, 60)
            .Select(i => new ControlInfo($"x{i}", $"Button {i}", "Button", $"B{i}", [i * 10, 0, 10, 10], [ControlPattern.Invoke], true))
            .Append(new ControlInfo("pw", "Password", "Edit", "Pwd", [0, 0, 10, 10], [ControlPattern.Invoke], true))
            .ToList();
        var screen = run.Screen.Current with { Controls = controls };
        var prompt = run.Pipeline.Escalation.Prompt;

        Assert.Equal(50, prompt.Controls(screen).Count);
        var menu = prompt.Menu(screen);
        Assert.DoesNotContain(menu, i => i.Control?.Id == "pw");
        Assert.Equal(50, menu.Count(i => i.Spec.Wire == "invoke"));
        Assert.Equal(Enumerable.Range(1, menu.Count), menu.Select(i => i.Number));

        var user = prompt.User("please send", menu, screen, run.Pipeline.State);
        Assert.Contains("1. open <app>", user);
        Assert.Contains("click Button 1", user);
        Assert.Contains("HEARD: \"please send\"", user);
    }

    [Fact]
    public async Task The_menu_is_in_the_request_and_the_schema_asks_for_numbers()
    {
        var assist = FakeAssist.Command("click Send");
        await CommandMode(assist).SayAsync("please send | 0.95");
        var request = assist.Calls.Single();
        Assert.Contains($"{FakeAssist.Number(request, "click Send")}. click Send", request.UserPrompt);
        Assert.DoesNotContain("MENU", request.SystemPrompt.Replace("numbered MENU", "")); // the menu is live, not cached
        Assert.Equal("integer", request.OutputSchema["properties"]!["pick"]!["items"]!["type"]!.GetValue<string>());
        Assert.Contains("only with scroll", request.SystemPrompt); // amount actions come from commands.yaml
    }

    [Fact]
    public void Parser_accepts_a_fenced_answer_and_rejects_junk()
    {
        var ok = SlmJson.Parse("```json\n{\"result\":\"command\",\"pick\":[6],\"app\":null,\"amount\":3,\"confidence\":0.9}\n```!", out _);
        Assert.Equal([6], ok!.Picks);
        Assert.Equal(3, ok.Amount);
        Assert.Null(SlmJson.Parse("Sure! I would click Send.", out var e1));
        Assert.NotNull(e1);
        Assert.Null(SlmJson.Parse("{\"pick\":[1],\"confidence\":0.9}", out _));                     // no result
        Assert.Null(SlmJson.Parse("{\"result\":\"command\",\"pick\":[1.5],\"confidence\":0.9}", out _)); // not a menu number
        Assert.Null(SlmJson.Parse("{\"result\":\"command\",\"pick\":[\"6\"],\"confidence\":0.9}", out _));
    }

    [Fact]
    public void Model_id_is_found_from_the_alias()
    {
        Assert.Equal("Phi-4-mini-instruct-generic-gpu",
            OpenAiCompatibleAssist.PickModel(["qwen2.5-0.5b", "Phi-4-mini-instruct-generic-gpu"], "phi-4-mini"));
        Assert.Null(OpenAiCompatibleAssist.PickModel(["qwen2.5-0.5b"], "phi-4-mini"));
    }
}
