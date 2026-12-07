using Assistant.Contracts;

namespace Assistant.Act.Safety;

/// <summary>What Block 9 decides for one intent.</summary>
public enum GateDecision
{
    /// <summary>Act now.</summary>
    Run,
    /// <summary>Ask the user first (status needs_confirm).</summary>
    Ask,
    /// <summary>Do nothing, silently (status dropped).</summary>
    Drop,
}

/// <summary>Block 9 thresholds.</summary>
public sealed record SafetyOptions
{
    /// <summary>A command at or above this confidence runs.</summary>
    public double RunAt { get; init; } = 0.85;

    /// <summary>A command at or above this (and below <see cref="RunAt"/>) is asked about; below it, dropped.</summary>
    public double AskAt { get; init; } = 0.60;

    /// <summary>False (default): dictation always runs, since typing can be undone. True: dictation gets the command bands.</summary>
    public bool GateDictation { get; init; }
}

/// <summary>
/// Block 9: decides on the intent's kind and confidence only, nothing else. Kind none is
/// dropped, clarify runs (the executor asks the question), commands go by the confidence bands,
/// and dictation runs unless <see cref="SafetyOptions.GateDictation"/> is set.
/// </summary>
public sealed class SafetyGate(SafetyOptions? options = null)
{
    // Confidences are rounded to a few decimals; this keeps 0.85 from reading as 0.8499999.
    private const double Epsilon = 1e-9;

    public SafetyOptions Options { get; } = options ?? new SafetyOptions();

    public GateDecision Decide(Intent intent) => intent.Kind switch
    {
        IntentKind.None => GateDecision.Drop,
        IntentKind.Clarify => GateDecision.Run,
        IntentKind.Dictation when !Options.GateDictation => GateDecision.Run,
        _ => ByConfidence(intent.Confidence),
    };

    private GateDecision ByConfidence(double confidence) =>
        confidence >= Options.RunAt - Epsilon ? GateDecision.Run
        : confidence >= Options.AskAt - Epsilon ? GateDecision.Ask
        : GateDecision.Drop;
}
