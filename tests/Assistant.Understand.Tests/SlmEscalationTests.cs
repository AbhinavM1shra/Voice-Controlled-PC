using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Config;
using Assistant.Understand.Tests.Support;

namespace Assistant.Understand.Tests;

/// <summary>Block 6b with a fake SLM: when it is asked, and what its answers may become.</summary>
public class SlmEscalationTests
{
    private static Run CommandMode(FakeAssist assist, UnderstandData? data = null)
    {
        var run = new Run(assist: assist, data: data);
        run.Screen.SetFieldFocused(false);
        return run;
    }

    private static string? Reason(Intent intent) => intent.Args["reason"]?.GetValue<string>();

    // ---- When it is asked ------------------------------------------------------------------

    [Fact]
    public async Task No_match_escalates_and_a_valid_command_runs()
    {
        var assist = FakeAssist.Always(FakeAssist.Command("invoke", "c1"));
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
    public async Task Not_said_alone_escalates_and_a_plan_travels_in_args()
    {
        var plan = new SlmResponse("plan",
        [
            new SlmStep("switch_app", null, new JsonObject { ["app"] = "WhatsApp" }),
            new SlmStep("invoke", null, [], ControlName: "Send"),
        ], null, [], 0.8);
        var assist = FakeAssist.Always(plan);
        var (_, intent) = await CommandMode(assist).SayAsync("click send on whatsapp | 0.95");

        Assert.Equal("not_said_alone", assist.Calls.Single().Reason);
        Assert.Equal(IntentKind.None, intent!.Kind);   // contract v1 has no kind "plan"
        Assert.Equal(SlmEscalation.ReasonPlanNeedsV2, Reason(intent));
        var steps = intent.Args["steps"]!.AsArray();
        Assert.Equal(2, steps.Count);
        Assert.Equal("switch_app", steps[0]!["action"]!.GetValue<string>());
        Assert.Equal("Send", steps[1]!["control_name"]!.GetValue<string>());
    }

    [Fact]
    public async Task No_control_match_escalates_and_can_clarify()
    {
        var clarify = new SlmResponse("clarify", [], "Send, or Sent Items?",
            [new SlmOption("c1", "Send"), new SlmOption("c3", "Sent Items")], 0.6);
        var assist = FakeAssist.Always(clarify);
        var (_, intent) = await CommandMode(assist).SayAsync("click here | 0.95");

        Assert.Equal("no_control_match", assist.Calls.Single().Reason);
        Assert.Equal(IntentKind.Clarify, intent!.Kind);
        Assert.Equal(IntentAction.AskUser, intent.Action);
        Assert.Equal("Send, or Sent Items?", intent.Args["question"]!.GetValue<string>());
        Assert.Equal(2, intent.Args["options"]!.AsArray().Count);
    }

    [Theory]
    [InlineData("thanks for the update | 0.95")]   // the pre-filter: no action word, no control word
    [InlineData("please send | 0.55")]             // the words may be wrong
    [InlineData("next item | 0.95")]               // not_valid_in_state is a deliberate no
    [InlineData("click send | 0.95")]              // the grammar already succeeded
    public async Task These_never_reach_the_slm(string line)
    {
        var assist = FakeAssist.Always(FakeAssist.Command("invoke", "c1"));
        var (_, intent) = await CommandMode(assist).SayAsync(line);
        Assert.Empty(assist.Calls);
        Assert.Null(intent!.Args["source"]);
    }

    [Fact]
    public async Task Dictation_never_reaches_the_slm()
    {
        var assist = FakeAssist.Always(FakeAssist.Command("invoke", "c1"));
        var (decision, intent) = await new Run(assist: assist).SayAsync("please send the report | 0.95");
        Assert.Equal(Mode.Dictation, decision.Mode);
        Assert.Equal(IntentKind.Dictation, intent!.Kind);
        Assert.Empty(assist.Calls);
    }

    [Fact]
    public async Task Sleep_never_reaches_the_slm()
    {
        var assist = FakeAssist.Always(FakeAssist.Command("invoke", "c1"));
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
        var down = FakeAssist.Always(FakeAssist.Command("invoke", "c1"));
        down.IsAvailable = false;
        var (_, intent) = await CommandMode(down).SayAsync("please send | 0.95");
        Assert.Empty(down.Calls);
        Assert.Equal("no_match", Reason(intent!));
        Assert.Null(intent!.Args["source"]);

        var off = FakeAssist.Always(FakeAssist.Command("invoke", "c1"));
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

    // ---- What its answers may become: validation ---------------------------------------------

    [Theory]
    [InlineData("format_disk", "c1", "not in commands.yaml")]  // invented action
    [InlineData("invoke", "c99", "not an enabled control")]    // invented control
    [InlineData("toggle", "c1", "needs pattern toggle")]       // Send cannot be toggled
    [InlineData("invoke", null, "needs a control")]
    [InlineData("undo", "c1", "takes no control")]
    public async Task Invented_or_wrong_steps_are_rejected(string action, string? control, string why)
    {
        var assist = FakeAssist.Always(FakeAssist.Command(action, control));
        var (_, intent) = await CommandMode(assist).SayAsync("please send | 0.95");

        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(IntentAction.None, intent.Action);
        Assert.Equal(SlmEscalation.ReasonInvalid, Reason(intent));
        Assert.Equal("no_match", intent.Args["grammar_reason"]!.GetValue<string>());
        Assert.Contains(why, intent.Args["slm_rejected"]!.GetValue<string>());
    }

    [Fact]
    public async Task Too_many_steps_are_rejected()
    {
        var steps = Enumerable.Range(0, 5).Select(_ => new SlmStep("undo", null, [])).ToList();
        var assist = FakeAssist.Always(new SlmResponse("plan", steps, null, [], 0.9));
        var (_, intent) = await CommandMode(assist).SayAsync("please undo all of it | 0.95");
        Assert.Equal(SlmEscalation.ReasonInvalid, Reason(intent!));
        Assert.Contains("5 steps", intent!.Args["slm_rejected"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("{\"direction\":\"sideways\"}", false)]
    [InlineData("{\"direction\":\"down\",\"amount\":3}", true)]
    [InlineData("{\"direction\":\"down\",\"amount\":5000}", false)]
    [InlineData("{\"direction\":\"down\",\"colour\":\"red\"}", false)]
    public async Task Args_must_be_ones_commands_yaml_allows(string args, bool ok)
    {
        var assist = FakeAssist.Always(FakeAssist.Command("scroll", null, JsonNode.Parse(args)!.AsObject()));
        var (_, intent) = await CommandMode(assist).SayAsync("go down a bit | 0.95");
        if (ok)
        {
            Assert.Equal(IntentAction.Scroll, intent!.Action);
            Assert.Equal(3, intent.Args["amount"]!.GetValue<int>());
            Assert.NotNull(intent.Target); // the focused window, as for "scroll down"
        }
        else
        {
            Assert.Equal(SlmEscalation.ReasonInvalid, Reason(intent!));
        }
    }

    [Fact]
    public async Task Confidence_out_of_range_is_rejected()
    {
        var assist = FakeAssist.Always(FakeAssist.Command("invoke", "c1", conf: 1.7));
        var (_, intent) = await CommandMode(assist).SayAsync("please send | 0.95");
        Assert.Equal(SlmEscalation.ReasonInvalid, Reason(intent!));
    }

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

    // ---- Failures never hang or lose the command --------------------------------------------

    [Fact]
    public async Task A_slow_model_times_out_and_the_grammar_result_stands()
    {
        var fast = Run.Data with { Config = Run.Data.Config with { Slm = Run.Data.Config.Slm with { TimeoutMs = 150 } } };
        var assist = FakeAssist.Always(FakeAssist.Command("invoke", "c1"));
        assist.Delay = TimeSpan.FromSeconds(10);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var (_, intent) = await CommandMode(assist, fast).SayAsync("please send | 0.95");

        Assert.True(watch.ElapsedMilliseconds < 3000, $"took {watch.ElapsedMilliseconds} ms");
        Assert.Equal(IntentKind.None, intent!.Kind);
        Assert.Equal(SlmEscalation.ReasonUnavailable, Reason(intent));
        Assert.Equal("please send", intent.Args["heard"]!.GetValue<string>());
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
        var assist = FakeAssist.Always(FakeAssist.Command("invoke", "c1"));
        var run = CommandMode(assist);
        await run.SayAsync("click attach file | 0.95");
        await run.SayAsync("please send | 0.95");
        await run.SayAsync("please send it again | 0.95");
        Assert.Contains("RECENT COMMANDS: invoke Attach File; invoke Send", assist.Calls[1].UserPrompt);
    }

    // ---- The prompt ------------------------------------------------------------------------

    [Fact]
    public void Fixed_prompt_lists_the_actions_from_commands_yaml()
    {
        var prompt = new Run().Pipeline.Escalation.Prompt;
        foreach (var action in Run.Data.Commands.Commands.Where(c => c.OnlyIn == RouterMode.Normal).Select(c => ContractEnum.ToWire(c.Action)).Distinct())
        {
            Assert.Contains($"- {action}:", prompt.System);
        }
        Assert.DoesNotContain("- type_text:", prompt.System);
        var schemaActions = prompt.OutputSchema()["properties"]!["steps"]!["items"]!["properties"]!["action"]!["enum"]!.AsArray();
        Assert.Contains(schemaActions, a => a!.GetValue<string>() == "invoke");
    }

    [Fact]
    public void Live_prompt_lists_controls_but_never_a_password_field_and_at_most_50()
    {
        var run = new Run();
        var controls = Enumerable.Range(1, 60)
            .Select(i => new ControlInfo($"x{i}", $"Button {i}", "Button", $"B{i}", [i * 10, 0, 10, 10], [ControlPattern.Invoke], true))
            .Append(new ControlInfo("pw", "Password", "Edit", "Pwd", [0, 0, 10, 10], [ControlPattern.Value], true))
            .ToList();
        var screen = run.Screen.Current with { Controls = controls };
        var prompt = run.Pipeline.Escalation.Prompt;

        var listed = prompt.Controls(screen);
        Assert.Equal(50, listed.Count);
        Assert.DoesNotContain(listed, c => c.Id == "pw");
        var user = prompt.User("please send", "no_match", null, screen, run.Pipeline.State);
        Assert.Contains("[x1] Button \"Button 1\" (invoke)", user);
        Assert.Contains("HEARD: \"please send\"", user);
    }

    [Fact]
    public void Parser_accepts_a_fenced_answer_and_rejects_junk()
    {
        var ok = SlmJson.Parse("```json\n{\"result\":\"command\",\"steps\":[{\"action\":\"invoke\",\"control_id\":\"c1\",\"args\":{}}],\"confidence\":0.9}\n```", out _);
        Assert.Equal("c1", ok!.Steps.Single().ControlId);
        Assert.Null(SlmJson.Parse("Sure! I would click Send.", out var e1));
        Assert.NotNull(e1);
        Assert.Null(SlmJson.Parse("{\"steps\":[]}", out _)); // no result
    }

    [Fact]
    public void Model_id_is_found_from_the_alias()
    {
        Assert.Equal("Phi-4-mini-instruct-generic-gpu",
            OpenAiCompatibleAssist.PickModel(["qwen2.5-0.5b", "Phi-4-mini-instruct-generic-gpu"], "phi-4-mini"));
        Assert.Null(OpenAiCompatibleAssist.PickModel(["qwen2.5-0.5b"], "phi-4-mini"));
    }
}
