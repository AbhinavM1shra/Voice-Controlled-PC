using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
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

/// <summary>Why Block 9 asks first: confirm.ask's <c>args.reason</c>, and the act log's note.</summary>
public static class GateReasons
{
    /// <summary>A command between <see cref="SafetyOptions.AskAt"/> and <see cref="SafetyOptions.RunAt"/>.</summary>
    public const string Confidence = "confidence";
    /// <summary>Block 6b's model chose it (<c>args.source: "slm"</c>).</summary>
    public const string Slm = "slm";
    /// <summary>close_window: unsaved work may go.</summary>
    public const string CloseWindow = "close_window";
    /// <summary>An invoke on a control named in <see cref="SafetyOptions.RiskWords"/> ("Send", "Delete").</summary>
    public const string RiskyControl = "risky_control";
    /// <summary>Dropped: kind none.</summary>
    public const string KindNone = "kind_none";
    /// <summary>Dropped: below <see cref="SafetyOptions.AskAt"/>.</summary>
    public const string LowConfidence = "low_confidence";
}

/// <summary>Block 9's decision and why (null when it simply runs).</summary>
public sealed record GateVerdict(GateDecision Decision, string? Reason);

/// <summary>Block 9 thresholds and risk rules.</summary>
public sealed record SafetyOptions
{
    /// <summary>A command at or above this confidence runs.</summary>
    public double RunAt { get; init; } = 0.85;

    /// <summary>A command at or above this (and below <see cref="RunAt"/>) is asked about; below it, dropped.</summary>
    public double AskAt { get; init; } = 0.60;

    /// <summary>False (default): dictation always runs, since typing can be undone. True: dictation gets the command bands.</summary>
    public bool GateDictation { get; init; }

    /// <summary>
    /// Words and phrases (understand.yaml <c>risk_words</c>): an invoke on a control whose name
    /// holds one as whole words always asks first. Empty by default: whoever builds the gate
    /// passes the list from understand.yaml.
    /// </summary>
    public IReadOnlyCollection<string> RiskWords { get; init; } = [];
}

/// <summary>
/// Block 9: decides on the intent alone. Kind none is dropped, clarify runs (the executor asks
/// the question), dictation runs unless <see cref="SafetyOptions.GateDictation"/> is set.
/// Commands go by the confidence bands, except that a risky command never runs without a yes:
/// block 6b's picks, close_window, and an invoke on a control named in the risk list ask first
/// at any confidence that would otherwise run. Below <see cref="SafetyOptions.AskAt"/> it is
/// dropped as before.
/// </summary>
public sealed class SafetyGate
{
    // Confidences are rounded to a few decimals; this keeps 0.85 from reading as 0.8499999.
    private const double Epsilon = 1e-9;

    private readonly string[][] _riskPhrases;

    public SafetyGate(SafetyOptions? options = null)
    {
        Options = options ?? new SafetyOptions();
        _riskPhrases = Options.RiskWords.Select(Words).Where(w => w.Length > 0).ToArray();
    }

    public SafetyOptions Options { get; }

    public GateDecision Decide(Intent intent) => Judge(intent).Decision;

    public GateVerdict Judge(Intent intent)
    {
        switch (intent.Kind)
        {
            case IntentKind.None:
                return new(GateDecision.Drop, GateReasons.KindNone);
            case IntentKind.Clarify:
                return new(GateDecision.Run, null);
            case IntentKind.Dictation when !Options.GateDictation:
                return new(GateDecision.Run, null);
        }
        if (intent.Confidence < Options.AskAt - Epsilon) return new(GateDecision.Drop, GateReasons.LowConfidence);
        if (RiskOf(intent) is { } risk) return new(GateDecision.Ask, risk);
        return intent.Confidence >= Options.RunAt - Epsilon
            ? new(GateDecision.Run, null)
            : new(GateDecision.Ask, GateReasons.Confidence);
    }

    /// <summary>Why this command always asks first, or null: 6b's pick, close_window, or a risky control.</summary>
    public string? RiskOf(Intent intent)
    {
        if (intent.Kind != IntentKind.Command) return null;
        if (intent.Args["source"] is JsonValue source && source.TryGetValue<string>(out var s) && s == "slm") return GateReasons.Slm;
        if (intent.Action == IntentAction.CloseWindow) return GateReasons.CloseWindow;
        if (intent.Action == IntentAction.Invoke && intent.Target?.Name is { Length: > 0 } name && IsRisky(name)) return GateReasons.RiskyControl;
        return null;
    }

    /// <summary>The name holds a risk word or phrase as whole words: "Send", "Delete all"; not "Sent Items".</summary>
    public bool IsRisky(string controlName)
    {
        var words = Words(controlName);
        return _riskPhrases.Any(phrase => Contains(words, phrase));
    }

    private static bool Contains(string[] words, string[] phrase)
    {
        for (var i = 0; i + phrase.Length <= words.Length; i++)
        {
            if (phrase.AsSpan().SequenceEqual(words.AsSpan(i, phrase.Length))) return true;
        }
        return false;
    }

    /// <summary>
    /// Lower-case words: anything but letters and digits separates them ("Send/Receive" is two),
    /// except apostrophes, which are dropped ("Don't Save" is "dont save"), as TextNorm does to the
    /// risk_words when understand.yaml is loaded.
    /// </summary>
    private static string[] Words(string text) =>
        Regex.Matches(text.ToLowerInvariant().Replace("'", "").Replace("’", ""), @"[\p{L}\p{Nd}]+").Select(m => m.Value).ToArray();
}
