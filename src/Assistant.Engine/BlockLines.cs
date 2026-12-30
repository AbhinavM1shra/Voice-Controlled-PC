using System.Globalization;
using System.Text.Json.Nodes;
using Assistant.Contracts;

namespace Assistant.Voice;

/// <summary>
/// What each block did with one utterance, in plain words, one line per block: Block 5's mode
/// and its four checks, Block 6's grammar match, whether Block 6b asked the model and why not,
/// Block 7's text, and Block 9/10's result. For the voice console; the contract messages
/// themselves are printed with --json. The console shows the words; the log never does.
/// </summary>
public static class BlockLines
{
    /// <summary>Args every intent carries for the log; not worth a column on the console.</summary>
    private static readonly HashSet<string> Quiet = new(StringComparer.Ordinal)
    {
        "heard", "matched_phrase", "match_score", "source", "model", "slm_latency_ms", "reason", "grammar_reason",
        "slm_rejected", "from_utterance_id", "text", "verbatim", "removed", "highlight", "format", "question", "options",
    };

    /// <summary>Blocks 5, 6, 6b and 7 for one mode.decision and its intent.</summary>
    /// <param name="notAsked">Block 6b's reason for not asking the model (null when it asked, or no reason was given).</param>
    public static IReadOnlyList<string> Part2(ModeDecision decision, Intent? intent, string? notAsked)
    {
        var lines = new List<string> { Block5(decision) };
        if (intent is null)
        {
            lines.Add("  Block 6   no intent");
            return lines;
        }
        var fromModel = intent.Args["source"]?.GetValue<string>() == "slm";
        switch (intent.Kind)
        {
            case IntentKind.Dictation:
                lines.Add($"  Block 7   type \"{Arg(intent, "text")}\"");
                break;
            case IntentKind.Command when !fromModel:
                lines.Add($"  Block 6   {Describe(intent)}, confidence {Num(intent.Confidence)}");
                lines.Add($"  Block 6b  not asked: {notAsked ?? "the grammar matched"}");
                break;
            case IntentKind.Command:
                lines.Add($"  Block 6   no grammar match");
                if (intent.Args["as_said"] is not null) lines.Add($"  Block 6b  not asked: read from the words, {Describe(intent)}, confidence {Num(intent.Confidence)}");
                else lines.Add($"  Block 6b  the model picked {Describe(intent)} in {Arg(intent, "slm_latency_ms")} ms, confidence {Num(intent.Confidence)}");
                break;
            case IntentKind.Clarify:
                lines.Add(fromModel ? $"  Block 6b  the model asks: {Arg(intent, "question")}" : $"  Block 6   asks: {Arg(intent, "question")}");
                break;
            default: // kind none
                var reason = fromModel ? Arg(intent, "grammar_reason") : Arg(intent, "reason");
                lines.Add($"  Block 6   no command ({(reason.Length > 0 ? reason : "no reason given")})");
                lines.Add(fromModel
                    ? $"  Block 6b  asked, no command: {Arg(intent, "reason")} after {Arg(intent, "slm_latency_ms")} ms" +
                      (intent.Args["slm_rejected"] is { } why ? $" ({why.GetValue<string>()})" : "")
                    : $"  Block 6b  not asked: {notAsked ?? "no reason given"}");
                break;
        }
        return lines;
    }

    /// <summary>Block 5: command or dictation, and the four checks behind it.</summary>
    public static string Block5(ModeDecision d) =>
        $"  Block 5   {ContractEnum.ToWire(d.Mode)} " +
        $"(known phrase {YesNo(d.Checks.KnownPhrase)}, valid here {YesNo(d.Checks.ValidInState)}, " +
        $"said alone {YesNo(d.Checks.SaidAlone)}, confident {YesNo(d.Checks.Confident)})" +
        (d.Mode == Mode.Dictation ? $", style {ContractEnum.ToWire(d.DictationStyle)}" : "");

    /// <summary>Block 9 (the gate) and Block 10 (the executor) for one action.result.</summary>
    public static string Block9And10(ActionResult r)
    {
        var what = ContractEnum.ToWire(r.Action) + (r.Target is { } t ? $" \"{t.Name}\"" : "");
        var detail = new List<string>();
        if (r.Error is { } error) detail.Add($"error {error}");
        if (BarFeed.Notice(r.Say) is { } notice) detail.Add(notice); // not supported yet, help, didn't catch that (10 Dec)
        if (r.Verified is { } verified) detail.Add(verified ? "checked: it changed" : "checked: no change seen");
        if (r.StateBefore is not null || r.StateAfter is not null) detail.Add($"{r.StateBefore ?? "?"} -> {r.StateAfter ?? "?"}");
        if (r.Status is not (ActionStatus.NeedsConfirm or ActionStatus.Dropped or ActionStatus.Blocked)) detail.Add($"by {ContractEnum.ToWire(r.Method)}");
        var block = r.Status is ActionStatus.NeedsConfirm ? "Block 9" : "Block 9/10";
        return $"  {block,-10} {ContractEnum.ToWire(r.Status)}: {what}{(detail.Count > 0 ? $" ({string.Join(", ", detail)})" : "")}";
    }

    /// <summary>"open_app app=calculator", "invoke \"Send\"".</summary>
    public static string Describe(Intent intent)
    {
        var text = ContractEnum.ToWire(intent.Action);
        if (intent.Target is { } target) text += $" \"{target.Name}\"";
        foreach (var (key, value) in intent.Args)
        {
            if (Quiet.Contains(key) || value is null or JsonObject or JsonArray) continue;
            text += $" {key}={value.ToJsonString().Trim('"')}";
        }
        return text;
    }

    private static string Arg(Intent intent, string key) => intent.Args[key] switch
    {
        null => "",
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        var n => n.ToJsonString(),
    };

    private static string Num(double value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    private static string YesNo(bool value) => value ? "yes" : "no";
}
