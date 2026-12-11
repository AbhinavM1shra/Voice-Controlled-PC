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
    /// <summary>press_keys with a chord in <see cref="SafetyOptions.RiskKeys"/> (Alt+F4, Ctrl+Enter, Delete, ...). Added 2026-12-09.</summary>
    public const string RiskyKeys = "risky_keys";
    /// <summary>
    /// Words said in a text field that may be text or a command ("could you open the door to the
    /// garden"): Block 5 marks the intent <c>args.type_or_do</c>; the question is "Do that, or type it?"
    /// (a no leaves it; "type that" types the words). Added 2026-12-10, Phase 4.
    /// </summary>
    public const string TypeOrDo = "type_or_do";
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

    /// <summary>An exact app name (open_app / switch_app) runs from AskAt up without asking (practice-run gap 5, 10 Dec).</summary>
    public bool RunExactAppNames { get; init; } = true;

    /// <summary>
    /// Phase 4 (safety.confirm_risky_only, off by default): block 6b's picks no longer ask just for
    /// being the model's: each step asks only for its own risk (a risky control, close_window, risky
    /// keys) or, as before, for unsure speech (below <see cref="RunAt"/>). A plan's later step runs
    /// when it is safe; the first risky one asks once, and the yes covers the rest of the plan.
    /// </summary>
    public bool ConfirmRiskyOnly { get; init; }

    /// <summary>
    /// press_keys chords that always ask first (2026-12-09, review issue 5), as wire names joined
    /// by "+", modifiers first: they close, send or delete. Any chord whose key is delete counts too.
    /// </summary>
    public IReadOnlyCollection<string> RiskKeys { get; init; } =
    [
        "alt+f4", "ctrl+f4", "ctrl+w", "ctrl+q", "ctrl+enter", "alt+s", "ctrl+d", "ctrl+shift+w",
    ];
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
        if (Options.RunExactAppNames && IsExactAppName(intent)) return new(GateDecision.Run, null);
        return intent.Confidence >= Options.RunAt - Epsilon
            ? new(GateDecision.Run, null)
            : new(GateDecision.Ask, GateReasons.Confidence);
    }

    /// <summary>
    /// A later step of a 6b plan the user said yes to (issue 7): the yes answered the 6b and
    /// confidence questions for every step, so only the other risks ask again (a risky control,
    /// close_window, risky keys). Below <see cref="SafetyOptions.AskAt"/> it is still dropped.
    /// </summary>
    public GateVerdict JudgeApprovedStep(Intent intent)
    {
        if (intent.Kind != IntentKind.Command) return Judge(intent);
        if (intent.Confidence < Options.AskAt - Epsilon) return new(GateDecision.Drop, GateReasons.LowConfidence);
        // Phase 4 (confirm_risky_only): the one yes came before the first risky step, with the rest read back: it covers them.
        if (Options.ConfirmRiskyOnly && IsSlm(intent)) return new(GateDecision.Run, null);
        return RiskOf(intent, ignoreSlm: true) is { } risk ? new(GateDecision.Ask, risk) : new(GateDecision.Run, null);
    }

    /// <summary>Why this command always asks first, or null: 6b's pick, close_window, a risky control (invoke or click_number), or risky keys.</summary>
    public string? RiskOf(Intent intent, bool ignoreSlm = false)
    {
        if (intent.Kind != IntentKind.Command) return null;
        if (!ignoreSlm && IsTypeOrDo(intent)) return GateReasons.TypeOrDo;
        if (!ignoreSlm && !Options.ConfirmRiskyOnly && IsSlm(intent)) return GateReasons.Slm;
        if (intent.Action == IntentAction.CloseWindow) return GateReasons.CloseWindow;
        if (intent.Action == IntentAction.PressKeys && IsRiskyChord(intent)) return GateReasons.RiskyKeys;
        if (intent.Action is IntentAction.Invoke or IntentAction.ClickNumber && intent.Target?.Name is { Length: > 0 } name && IsRisky(name)) return GateReasons.RiskyControl;
        return null;
    }

    /// <summary>
    /// open_app or switch_app naming an app exactly as Part 2 knows it (practice-run gap 5, 10 Dec
    /// 2026): no heard_app (which marks a sound-alike, "open nodepad"), not 6b's pick. Such a command
    /// runs from <see cref="SafetyOptions.AskAt"/> up instead of asking below <see cref="SafetyOptions.RunAt"/>:
    /// in the practice run every "open notepad" asked, and opening an app is easy to undo.
    /// </summary>
    public static bool IsExactAppName(Intent intent) =>
        intent is { Kind: IntentKind.Command, Action: IntentAction.OpenApp or IntentAction.SwitchApp }
        && intent.Args["app"] is JsonValue app && app.TryGetValue<string>(out var name) && name.Length > 0
        && intent.Args["heard_app"] is null
        && !(intent.Args["source"] is JsonValue source && source.TryGetValue<string>(out var s) && s == "slm");

    /// <summary>Block 5 was unsure whether these words in a text field were text or a command (args.type_or_do).</summary>
    public static bool IsTypeOrDo(Intent intent) => intent.Args[TypeOrDoArg] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    /// <summary>The intent arg Block 5 sets when it is unsure: text or a command.</summary>
    public const string TypeOrDoArg = "type_or_do";

    /// <summary>Block 6b's pick (args.source "slm").</summary>
    public static bool IsSlm(Intent intent) => intent.Args["source"] is JsonValue source && source.TryGetValue<string>(out var s) && s == "slm";

    /// <summary>press_keys: the chord is in <see cref="SafetyOptions.RiskKeys"/>, or its key is delete.</summary>
    public bool IsRiskyChord(Intent intent)
    {
        if (intent.Args["keys"] is not JsonArray keys) return false;
        var names = keys.Select(k => k is JsonValue v && v.TryGetValue<string>(out var s) ? s : "").ToList();
        return names.Contains("delete") || Options.RiskKeys.Contains(string.Join('+', names), StringComparer.Ordinal);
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
