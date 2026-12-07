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
