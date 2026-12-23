using System.Text.Encodings.Web;
using System.Text.Json;
using Assistant.Contracts;
using Assistant.Understand.Assist;

namespace Assistant.Harness;

/// <summary>
/// The harness's :plan (15 Dec 2026, scripts/test-slm.ps1): what the SLM made of some words, as lines. The
/// model's JSON as it came, the steps the code reads from it, and whether the app would run them.
/// </summary>
public static class PlanReport
{
    /// <summary>"ctrl+t", not "ctrl\u002Bt".</summary>
    private static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static IEnumerable<string> Lines(PlanCheck check, string app, bool showPrompt = false)
    {
        var who = check.Model.Length > 0 ? check.Model : "the model";
        yield return check.Verdict == PlanCheck.NoToolModel
            ? $"  not asked: {check.Problem}"
            : $"  {who}, {app} screen: {check.LatencyMs} ms" + (check.Route is null ? "" : $" (the words were routed to {check.Route})");
        if (showPrompt)
        {
            yield return "  prompt (the live part; the fixed part is the system prompt and the tools):";
            foreach (var line in check.UserPrompt.TrimEnd().Split('\n')) yield return "    | " + line;
        }
        if (check.Reply is { } reply)
        {
            if (reply.Calls.Count > 0)
            {
                yield return $"  model's JSON ({reply.Calls.Count} tool call{(reply.Calls.Count == 1 ? "" : "s")}):";
                foreach (var call in reply.Calls)
                {
                    yield return $"    {{\"name\": \"{call.Name}\", \"arguments\": {call.RawArguments}}}";
                    if (call.After is { } after) yield return $"      then, in the same arguments: {Clip(after.ReplaceLineEndings(" "), 300)}";
                }
            }
            var text = reply.Content.Trim();
            if (text.Length > 0) yield return $"  model's text: {Clip(text, 600)}";
            if (reply.Calls.Count == 0 && check.Calls.Count > 0)
                yield return $"  (the code read {check.Calls.Count} call{(check.Calls.Count == 1 ? "" : "s")} out of that text)";
            else if (check.Calls.Count > reply.Calls.Count)
                yield return $"  (the code read {check.Calls.Count - reply.Calls.Count} more call{(check.Calls.Count - reply.Calls.Count == 1 ? "" : "s")} out of the text after a call's arguments)";
            if (reply.Error is { } error) yield return $"  the server stopped with an error: {error}";
            if (reply.Retried) yield return "  the first answer was empty, so the app asked once more (this is the second answer)";
            yield return reply.Cut
                ? $"  the app stopped waiting: no next step came within slm.step_budget_ms of the last one (first step at {reply.FirstCallMs} ms)"
                : $"  the model ended its answer itself" + (reply.FirstCallMs is { } firstMs ? $" (first step at {firstMs} ms)" : "");
        }
        if (check.Steps.Count > 0)
        {
            yield return $"  steps the code reads ({check.Steps.Count}):";
            for (var k = 0; k < check.Steps.Count; k++) yield return $"    {k + 1}. {check.Steps[k].Tool} {check.Steps[k].Args.ToJsonString(Plain)}";
        }
        foreach (var left in check.LeftOut) yield return $"  left out (its words were never said): {left}";
        if (check.ReadBack is not null) yield return $"  read back: {check.ReadBack}";
        yield return "  verdict: " + Verdict(check);
        if (check.FirstStep is { } first)
        {
            yield return $"  step 1 goes to Block 10 as: {ContractEnum.ToWire(first.Action)} {first.Args.ToJsonString(Plain)}"
                + (first.Target is { } t ? $" on \"{t.Name}\" ({t.ControlType}, {t.App})" : "");
        }
    }

    public static string Verdict(PlanCheck check) => check.Verdict switch
    {
        PlanCheck.Plan => $"OK, a plan of {check.Steps.Count} step{(check.Steps.Count == 1 ? "" : "s")} the app would run",
        PlanCheck.Searches => $"OK, but {check.Problem}",
        PlanCheck.NotACommand => $"NOT A COMMAND: {check.Problem ?? "the model made no tool call"}",
        PlanCheck.Asks => $"ASKS the person: \"{check.Problem}\"",
        PlanCheck.Rejected => $"REJECTED: {check.Problem}",
        PlanCheck.NoAnswer => $"NO ANSWER: {check.Problem}",
        PlanCheck.NoToolModel => "NOT ASKED: start the model server (scripts\\ovms-gpu.ps1) with Qwen3-4B",
        _ => check.Verdict,
    };

    /// <summary>The end of a run: one line per sentence, then the counts.</summary>
    public static IEnumerable<string> Summary(IReadOnlyList<PlanCheck> checks)
    {
        if (checks.Count == 0) yield break;
        yield return "";
        yield return $"  SLM test: {checks.Count} sentence{(checks.Count == 1 ? "" : "s")}";
        foreach (var c in checks)
            yield return $"    {c.Verdict,-13} {(c.Steps.Count > 0 ? $"{c.Steps.Count} step{(c.Steps.Count == 1 ? " " : "s")}" : ""),-8} {c.LatencyMs,6} ms  {c.Heard}";
        var counts = checks.GroupBy(c => c.Verdict).Select(g => $"{g.Count()} {g.Key}");
        var asked = checks.Where(c => c.Verdict != PlanCheck.NoToolModel).ToList();
        yield return $"  {string.Join(", ", counts)}" + (asked.Count == 0 ? "" : $"; average {asked.Average(c => c.LatencyMs):0} ms");
    }

    private static string Clip(string text, int max)
    {
        var t = text.ReplaceLineEndings(" ");
        return t.Length <= max ? t : t[..(max - 1)] + "…";
    }
}
