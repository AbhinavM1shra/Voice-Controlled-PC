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
    [InlineData(0.85, GateDecision.Run)]
    [InlineData(0.8499, GateDecision.Ask)]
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
    [InlineData(0.85, GateDecision.Run)]
    [InlineData(0.84, GateDecision.Ask)]
    [InlineData(0.60, GateDecision.Ask)]
    [InlineData(0.59, GateDecision.Drop)]
    public void Gate_dictation_applies_the_command_bands(double confidence, GateDecision expected)
    {
        var gate = new SafetyGate(new SafetyOptions { GateDictation = true });
        Assert.Equal(expected, gate.Decide(Intents.Dictation("hello", confidence)));
    }

    [Fact]
    public void Defaults_are_085_and_060_with_dictation_ungated()
    {
        var options = new SafetyOptions();
        Assert.Equal(0.85, options.RunAt);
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

    [Theory]
    [InlineData(0.78)] // "send my love to everyone at home": the model's click Send
    [InlineData(0.99)]
    public void Every_block_6b_pick_asks_first(double confidence)
    {
        var args = new JsonObject { ["source"] = "slm", ["model"] = "fake" };
        var bold = new IntentTarget("c2", "Bold", "Button", "Word");
        Assert.Equal(new GateVerdict(GateDecision.Ask, GateReasons.Slm), Gate.Judge(Intents.Command(IntentAction.Invoke, confidence, bold, args)));
        Assert.Equal(new GateVerdict(GateDecision.Ask, GateReasons.Slm), Gate.Judge(Intents.Command(IntentAction.Invoke, confidence, Intents.Send, args)));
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
    public void Without_a_risk_list_6b_picks_and_close_window_still_ask()
    {
        var gate = new SafetyGate();
        Assert.Equal(GateDecision.Run, gate.Decide(Intents.Command(IntentAction.Invoke, 0.98, Intents.Send)));
        Assert.Equal(GateDecision.Ask, gate.Decide(Intents.Command(IntentAction.CloseWindow, 0.98)));
        Assert.Equal(GateDecision.Ask, gate.Decide(Intents.Command(IntentAction.Invoke, 0.98, Intents.Send, new JsonObject { ["source"] = "slm" })));
    }
}
