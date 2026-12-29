using System.Text.Json.Nodes;
using Assistant.Act.Safety;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

public class SafetyGateTests
{
    private static readonly SafetyGate Gate = new();

    [Theory]
    [InlineData(1.0, GateDecision.Run)]
    [InlineData(0.75, GateDecision.Run)]
    [InlineData(0.7499, GateDecision.Ask)]
    [InlineData(0.70, GateDecision.Ask)]
    [InlineData(0.60, GateDecision.Ask)]
    [InlineData(0.5999, GateDecision.Drop)]
    [InlineData(0.0, GateDecision.Drop)]
    public void Command_confidence_bands(double confidence, GateDecision expected)
    {
        Assert.Equal(expected, Gate.Decide(Intents.Command(IntentAction.Invoke, confidence, Intents.Send)));
    }

    [Fact]
    public void Kind_none_is_dropped_however_confident()
    {
        Assert.Equal(GateDecision.Drop, Gate.Decide(Intents.NoneKind(1.0)));
    }

    [Fact]
    public void Clarify_runs_however_unsure()
    {
        Assert.Equal(GateDecision.Run, Gate.Decide(Intents.Clarify(0.1)));
    }

    [Theory]
    [InlineData(0.95)]
    [InlineData(0.7)]
    [InlineData(0.1)]
    public void Dictation_passes_through_by_default(double confidence)
    {
        Assert.Equal(GateDecision.Run, Gate.Decide(Intents.Dictation("hello", confidence)));
    }

    [Theory]
    [InlineData(0.75, GateDecision.Run)]
    [InlineData(0.74, GateDecision.Ask)]
    [InlineData(0.60, GateDecision.Ask)]
    [InlineData(0.59, GateDecision.Drop)]
    public void Gate_dictation_applies_the_command_bands(double confidence, GateDecision expected)
    {
        var gate = new SafetyGate(new SafetyOptions { GateDictation = true });
        Assert.Equal(expected, gate.Decide(Intents.Dictation("hello", confidence)));
    }

    [Fact]
    public void Defaults_are_075_and_060_with_dictation_ungated()
    {
        var options = new SafetyOptions();
        Assert.Equal(0.75, options.RunAt); // 0.85 until 29 Dec 2026
        Assert.Equal(0.60, options.AskAt);
        Assert.False(options.GateDictation);
    }

    [Fact]
    public void Thresholds_come_from_the_options()
    {
        var gate = new SafetyGate(new SafetyOptions { RunAt = 0.9, AskAt = 0.5 });
        Assert.Equal(GateDecision.Ask, gate.Decide(Intents.Command(IntentAction.Invoke, 0.88, Intents.Send)));
        Assert.Equal(GateDecision.Ask, gate.Decide(Intents.Command(IntentAction.Invoke, 0.5, Intents.Send)));
        Assert.Equal(GateDecision.Drop, gate.Decide(Intents.Command(IntentAction.Invoke, 0.49, Intents.Send)));
    }
}

/// <summary>Block 9's risk rules: what never runs without a yes, however sure Part 2 is.</summary>
public class SafetyGateRiskTests
{
    private static readonly SafetyGate Gate = new(new SafetyOptions { RiskWords = ["send", "delete", "sign out", "pay"] });

    private static IntentTarget Control(string name, string type = "Button") => new("c9", name, type, "Outlook");

    [Theory]
    [InlineData("Send")]
    [InlineData("Send now")]
    [InlineData("Send/Receive")]
    [InlineData("Delete all")]
    [InlineData("Sign out")]
    [InlineData("Pay £20")]
    public void An_invoke_on_a_risky_control_asks_however_confident(string name)
    {
        var verdict = Gate.Judge(Intents.Command(IntentAction.Invoke, 0.98, Control(name)));
        Assert.Equal(new GateVerdict(GateDecision.Ask, GateReasons.RiskyControl), verdict);
    }

    [Theory]
    [InlineData("Sent Items")]
    [InlineData("PayPal")]
    [InlineData("Undelete")]
    [InlineData("Sign")]
    [InlineData("Bold")]
    public void Other_names_run_whole_words_only(string name)
    {
        Assert.Equal(GateDecision.Run, Gate.Decide(Intents.Command(IntentAction.Invoke, 0.98, Control(name))));
    }

    [Theory]
    [InlineData("Don't Save")]   // Word, Excel
    [InlineData("Don’t save")]   // a typographic apostrophe
    [InlineData("Do not save")]
    public void Dont_save_on_a_save_prompt_asks_first(string name)
    {
        // understand.yaml's "don't save" reaches the gate as "dont save" (TextNorm drops apostrophes).
        var gate = new SafetyGate(new SafetyOptions { RiskWords = ["dont save", "do not save"] });

        Assert.Equal(new GateVerdict(GateDecision.Ask, GateReasons.RiskyControl), gate.Judge(Intents.Command(IntentAction.Invoke, 0.98, Control(name))));
        Assert.Equal(GateDecision.Run, gate.Decide(Intents.Command(IntentAction.Invoke, 0.98, Control("Save"))));
    }

    [Fact]
    public void Only_invoke_is_checked_against_the_risk_list()
    {
        Assert.Equal(GateDecision.Run, Gate.Decide(Intents.Command(IntentAction.Toggle, 0.98, Control("Delete after sending", "CheckBox"))));
        Assert.Equal(GateDecision.Run, Gate.Decide(Intents.Command(IntentAction.Focus, 0.98, Control("Send"))));
    }

    [Fact]
    public void Click_send_on_whatsapp_at_098_asks_first()
    {
        // The grammar's own "click send" (said with "on whatsapp" or not) used to run at once.
        var verdict = Gate.Judge(Intents.Command(IntentAction.Invoke, 0.98, Intents.Send));
        Assert.Equal(GateDecision.Ask, verdict.Decision);
    }

    [Fact]
    public void A_block_6b_pick_asks_only_for_its_own_risk()
    {
        var args = new JsonObject { ["source"] = "slm", ["model"] = "fake" };
        var bold = new IntentTarget("c2", "Bold", "Button", "Word");
        Assert.Equal(new GateVerdict(GateDecision.Run, null), Gate.Judge(Intents.Command(IntentAction.Invoke, 0.99, bold, args)));
        Assert.Equal(new GateVerdict(GateDecision.Ask, GateReasons.RiskyControl), Gate.Judge(Intents.Command(IntentAction.Invoke, 0.99, Intents.Send, args)));
    }

    [Fact]
    public void A_near_command_match_always_asks_first()
    {
        // Block 5 took "make that bold" for the words "make that world" (args.near_heard).
        var args = new System.Text.Json.Nodes.JsonObject { [SafetyGate.NearHeardArg] = "make that world" };
        var verdict = Gate.Judge(Intents.Command(IntentAction.Format, 0.99, null, args));
        Assert.Equal(new GateVerdict(GateDecision.Ask, GateReasons.NearCommand), verdict);
    }

    [Fact]
    public void Close_window_always_asks_first()
    {
        var verdict = Gate.Judge(Intents.Command(IntentAction.CloseWindow, 0.99));
        Assert.Equal(new GateVerdict(GateDecision.Ask, GateReasons.CloseWindow), verdict);
    }

    [Fact]
    public void Below_the_ask_band_a_risky_command_is_still_dropped()
    {
        var verdict = Gate.Judge(Intents.Command(IntentAction.Invoke, 0.59, Intents.Send));
        Assert.Equal(new GateVerdict(GateDecision.Drop, GateReasons.LowConfidence), verdict);
    }

    [Fact]
    public void A_plain_command_in_the_ask_band_says_confidence()
    {
        var verdict = Gate.Judge(Intents.Command(IntentAction.Invoke, 0.7, Control("Bold")));
        Assert.Equal(new GateVerdict(GateDecision.Ask, GateReasons.Confidence), verdict);
    }

    [Fact]
    public void Kind_none_and_dictation_are_not_risky()
    {
        Assert.Equal(GateDecision.Drop, Gate.Decide(Intents.NoneKind(0.99)));
        Assert.Equal(GateDecision.Run, Gate.Decide(Intents.Dictation("send it to everyone", 0.99)));
        Assert.Null(Gate.RiskOf(Intents.Dictation("delete", 0.99)));
    }

    [Fact]
    public void Without_a_risk_list_close_window_still_asks()
    {
        var gate = new SafetyGate();
        Assert.Equal(GateDecision.Run, gate.Decide(Intents.Command(IntentAction.Invoke, 0.98, Intents.Send)));
        Assert.Equal(GateDecision.Ask, gate.Decide(Intents.Command(IntentAction.CloseWindow, 0.98)));
    }
}

/// <summary>Practice-run gaps 1, 3 and 5 (10 Dec 2026): Block 9 no longer asks for an exact app name, and no drop is wordless.</summary>
public class PracticeRunGateTests
{
    private static readonly SafetyGate Gate = new();

    [Theory]
    [InlineData(IntentAction.OpenApp, 0.70)]
    [InlineData(IntentAction.SwitchApp, 0.61)]
    public void An_exact_app_name_runs_in_the_ask_band(IntentAction action, double confidence)
    {
        var verdict = Gate.Judge(Intents.Command(action, confidence, null, new JsonObject { ["app"] = "notepad" }));
        Assert.Equal(new GateVerdict(GateDecision.Run, null), verdict);
    }

    [Fact]
    public void A_sound_alike_app_name_still_asks()
    {
        var args = new JsonObject { ["app"] = "notepad", ["heard_app"] = "nodepad", ["match_score"] = 0.85 };
        Assert.Equal(new GateVerdict(GateDecision.Ask, GateReasons.Confidence), Gate.Judge(Intents.Command(IntentAction.OpenApp, 0.75, null, args)));
    }

    [Fact]
    public void A_low_confidence_app_name_and_closing_an_app_keep_their_rules()
    {
        Assert.Equal(new GateVerdict(GateDecision.Drop, GateReasons.LowConfidence),
            Gate.Judge(Intents.Command(IntentAction.OpenApp, 0.5, null, new JsonObject { ["app"] = "notepad" })));
        // Close is still asked about, whatever the app.
        Assert.Equal(GateDecision.Ask, Gate.Decide(Intents.Command(IntentAction.CloseWindow, 0.99, null, new JsonObject { ["app"] = "notepad" })));
    }

    [Fact]
    public void The_option_turns_it_off()
    {
        var gate = new SafetyGate(new SafetyOptions { RunExactAppNames = false });
        Assert.Equal(GateDecision.Ask, gate.Decide(Intents.Command(IntentAction.OpenApp, 0.7, null, new JsonObject { ["app"] = "notepad" })));
    }

    [Fact]
    public void A_command_below_the_ask_band_says_not_caught()
    {
        var low = Intents.Command(IntentAction.Invoke, 0.4, Intents.Send);
        Assert.Equal(SayKeys.FailedNotCaught, Act.Execution.HeardHint.ForDrop(low, GateReasons.LowConfidence)!.Key);
        Assert.Null(Act.Execution.HeardHint.ForDrop(Intents.Dictation("hi", 0.2), GateReasons.LowConfidence));
    }

    [Theory]
    [InlineData("volume_up", SayKeys.FailedNotSupportedYet)]
    [InlineData("show_help", SayKeys.HelpShown)]
    public void A_command_v1_lacks_is_no_longer_silent(string v2Action, string key)
    {
        var args = new JsonObject { ["heard"] = "louder", ["matched_phrase"] = "louder", ["reason"] = "needs_v2_action", ["v2_action"] = v2Action };
        var say = Act.Execution.HeardHint.For(Intents.Make(IntentKind.None, IntentAction.None, 0.9, null, args, 900))!;
        Assert.Equal(key, say.Key);
        if (key == SayKeys.FailedNotSupportedYet) Assert.Equal("volume_up", say.Args["action"]!.GetValue<string>());
    }

}

/// <summary>15 Dec 2026 (soft speech): a command said on its own word for word (args.exact_phrase) has lower bands.</summary>
public class ExactPhraseGateTests
{
    private static readonly SafetyGate Gate = new(new SafetyOptions { RiskWords = ["send", "delete"] });

    private static JsonObject Exact() => new() { [SafetyGate.ExactPhraseArg] = true };

    [Theory]
    [InlineData(0.55, GateDecision.Run)]
    [InlineData(0.50, GateDecision.Run)]
    [InlineData(0.40, GateDecision.Ask)]
    [InlineData(0.10, GateDecision.Ask)]
    [InlineData(0.09, GateDecision.Drop)]
    public void An_exact_phrase_has_lower_bands(double confidence, GateDecision expected)
    {
        Assert.Equal(expected, Gate.Decide(Intents.Command(IntentAction.Scroll, confidence, null, Exact())));
    }

    [Theory]
    [InlineData(0.70, GateDecision.Ask)]
    [InlineData(0.55, GateDecision.Drop)]
    public void The_same_command_not_said_word_for_word_keeps_the_usual_bands(double confidence, GateDecision expected)
    {
        Assert.Equal(expected, Gate.Decide(Intents.Command(IntentAction.Scroll, confidence)));
    }

    [Theory]
    [InlineData(0.99, GateDecision.Ask)]
    [InlineData(0.60, GateDecision.Ask)]
    [InlineData(0.55, GateDecision.Drop)]
    public void Close_window_without_the_mark_is_unchanged(double confidence, GateDecision expected)
    {
        Assert.Equal(expected, Gate.Decide(Intents.Command(IntentAction.CloseWindow, confidence)));
    }

    [Theory]
    [InlineData(0.99, GateDecision.Ask)]
    [InlineData(0.60, GateDecision.Ask)]
    [InlineData(0.55, GateDecision.Ask)]
    [InlineData(0.10, GateDecision.Ask)]
    [InlineData(0.09, GateDecision.Drop)]
    public void A_risky_exact_phrase_always_asks(double confidence, GateDecision expected)
    {
        Assert.Equal(expected, Gate.Decide(Intents.Command(IntentAction.Invoke, confidence, Intents.Send, Exact())));
        Assert.Equal(expected, Gate.Decide(Intents.Command(IntentAction.CloseWindow, confidence, null, Exact())));
    }

    [Fact]
    public void Slm_picks_type_or_do_and_sound_alike_apps_are_not_exact_phrases()
    {
        var slm = Exact();
        slm["source"] = "slm";
        var typeOrDo = Exact();
        typeOrDo[SafetyGate.TypeOrDoArg] = true;
        var soundAlike = Exact();
        soundAlike["app"] = "notepad";
        soundAlike["heard_app"] = "nodepad";

        Assert.False(SafetyGate.IsExactPhrase(Intents.Command(IntentAction.Scroll, 0.55, null, slm)));
        Assert.False(SafetyGate.IsExactPhrase(Intents.Command(IntentAction.Scroll, 0.55, null, typeOrDo)));
        Assert.False(SafetyGate.IsExactPhrase(Intents.Command(IntentAction.OpenApp, 0.55, null, soundAlike)));
        Assert.Equal(GateDecision.Ask, Gate.Decide(Intents.Command(IntentAction.Scroll, 0.70, null, slm)));
        Assert.True(SafetyGate.IsExactPhrase(Intents.Command(IntentAction.Scroll, 0.55, null, Exact())));
    }

    [Fact]
    public void Exact_phrase_bands_default_to_050_and_010()
    {
        var options = new SafetyOptions();
        Assert.Equal(0.50, options.RunExactPhrasesAt);
        Assert.Equal(0.10, options.ExactAskAt);
    }

    /// <summary>28 Dec 2026: "press control s" was heard right at 0.38 and dropped. It is asked about, and runs no sooner than before.</summary>
    [Theory]
    [InlineData(0.09, true, GateDecision.Drop)]
    [InlineData(0.38, true, GateDecision.Ask)]
    [InlineData(0.38, false, GateDecision.Drop)]
    [InlineData(0.70, true, GateDecision.Ask)]
    [InlineData(0.90, true, GateDecision.Run)]
    public void Keys_said_word_for_word_are_asked_about_below_the_usual_bar(double confidence, bool exact, GateDecision expected)
    {
        var args = new JsonObject { ["keys"] = new JsonArray("ctrl", "s") };
        if (exact) args[SafetyGate.ExactKeysArg] = true;
        Assert.Equal(expected, Gate.Decide(Intents.Command(IntentAction.PressKeys, confidence, null, args)));
        args = (JsonObject)args.DeepClone();
        args["source"] = "slm"; // a plan's keys are the model's, and not what was said
        if (confidence < 0.6) Assert.Equal(GateDecision.Drop, Gate.Decide(Intents.Command(IntentAction.PressKeys, confidence, null, args)));
    }
}
