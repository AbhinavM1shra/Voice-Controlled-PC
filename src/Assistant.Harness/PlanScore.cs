using System.Text.Json;
using System.Text.Json.Nodes;
using Assistant.Understand;
using Assistant.Understand.Assist;
using Assistant.Understand.Text;

namespace Assistant.Harness;

/// <summary>
/// SLM test (scripts/test-slm.ps1 -Repeat): a request with the plan it should give, after "=>", and whether an answer
/// is that plan. The plan is compared after the code's own checks: the steps the app would run.
/// </summary>
/// <remarks>
/// <para>Steps are separated by ";", other right answers for one step by "|", other right plans by "||":</para>
/// <code>Go back and reload the page. => keys alt+left | click back; keys f5 | keys ctrl+r | click reload</code>
/// <para>
/// open APP (an app or a settings page; a part of its name is enough), keys CTRL+T (optionally xN), type TEXT,
/// go SITE (Ctrl+L, the address, Enter: "go youtube" is right for youtube.com or https://www.youtube.com; a search
/// is its words), click NAME, focus NAME, window ACTION, format STYLE [on|off], set PROPERTY [VALUE] ("-" or "+": any
/// change down or up), get PROPERTY, scroll up|down, select all, ask (the model asks the person), none (nothing is
/// run: not a command).
/// </para>
/// </remarks>
public static class PlanScore
{
    /// <summary>One step as it is compared and shown.</summary>
    public sealed record Step(string Verb, string Rest)
    {
        public override string ToString() => Rest.Length == 0 ? Verb : $"{Verb} {Rest}";
    }

    /// <summary>The plans that are right: each a list of steps, each step a list of right answers.</summary>
    public sealed record Expected(string Text, IReadOnlyList<IReadOnlyList<IReadOnlyList<Step>>> Plans)
    {
        public override string ToString() => Text;
    }

    /// <summary>"words => plan": the words to send, and the plan if one is given.</summary>
    public static (string Heard, Expected? Expected) Parse(string line)
    {
        var at = line.IndexOf("=>", StringComparison.Ordinal);
        if (at < 0) return (line.Trim(), null);
        var text = line[(at + 2)..].Trim();
        var plans = text.Split("||", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(plan => (IReadOnlyList<IReadOnlyList<Step>>)plan.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(step => (IReadOnlyList<Step>)step.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(ParseStep).ToList())
                .ToList())
            .ToList();
        if (plans.Count == 0) throw new FormatException($"Nothing after => in \"{line}\".");
        return (line[..at].Trim(), new Expected(text, plans));
    }

    private static Step ParseStep(string text)
    {
        var space = text.IndexOf(' ');
        var verb = (space < 0 ? text : text[..space]).ToLowerInvariant();
        var rest = space < 0 ? "" : text[(space + 1)..].Trim();
        if (verb is not ("open" or "keys" or "type" or "go" or "search" or "click" or "focus" or "window" or "format" or "set" or "get" or "scroll" or "select" or "ask" or "none"))
            throw new FormatException($"\"{verb}\" is not a step: open, keys, type, go, search, click, focus, window, format, set, get, scroll, select, ask or none.");
        return new Step(verb, verb == "keys" ? KeysText(rest) : rest);
    }

    /// <summary>The steps the app would run, as they are compared: Ctrl+L, an address and Enter are one "go" step.</summary>
    public static IReadOnlyList<Step> Steps(IReadOnlyList<PlannedStep> steps)
    {
        var result = new List<Step>();
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            if (i + 2 < steps.Count && step.Tool == SlmPlanner.PressKeys && KeysText(step.Text("keys")) == "ctrl+l"
                && steps[i + 1].Tool == SlmPlanner.TypeText && steps[i + 2].Tool == SlmPlanner.PressKeys && KeysText(steps[i + 2].Text("keys")) == "enter")
            {
                result.Add(new Step("go", steps[i + 1].Text("text") ?? ""));
                i += 2;
                continue;
            }
            result.Add(step.Tool switch
            {
                SlmPlanner.OpenApp or SlmPlanner.SwitchApp => new Step("open", step.Text("app") ?? ""),
                SlmPlanner.Open => new Step("open", step.Text("target") ?? ""),
                SlmPlanner.PressKeys => new Step("keys", KeysText(step.Text("keys")) + (SlmPlanner.Times(step) is int t and > 1 ? $" x{t}" : "")),
                SlmPlanner.TypeText => new Step("type", step.Text("text") ?? ""),
                SlmPlanner.SearchPage => new Step("search", step.Text("query") ?? ""), // 17 Dec 2026
                SlmPlanner.Click or SlmPlanner.UiInvoke or SlmPlanner.UiSelect or SlmPlanner.UiToggle => new Step("click", step.Text("name") ?? step.Text("target") ?? ""),
                SlmPlanner.FocusField => new Step("focus", step.Text("name") ?? ""),
                SlmPlanner.Window => new Step("window", step.Text("action")?.ToLowerInvariant() ?? ""),
                SlmPlanner.Format => new Step("format", step.Text("style") + (step.Text("scope") is "on" or "off" ? $" {step.Text("scope")}" : "")),
                SlmPlanner.SystemSet => new Step("set", $"{step.Text("property")} {(step.Args["value"] is { } v ? Plain(v) : Signed(step.Args["change"]))}"),
                SlmPlanner.SystemGet => new Step("get", step.Text("property") ?? ""),
                SlmPlanner.Scroll => new Step("scroll", step.Text("direction") ?? ""),
                SlmPlanner.SelectAll => new Step("select", "all"),
                SlmPlanner.AskUser => new Step("ask", step.Text("question") ?? ""),
                _ => new Step(step.Tool, SlmPlanner.Describe(step)),
            });
        }
        return result;
    }

    /// <summary>Whether the answer is one of the right plans.</summary>
    public static bool IsRight(PlanCheck check, Expected expected)
    {
        var steps = Steps(check.Steps);
        foreach (var plan in expected.Plans)
        {
            if (plan is [[{ Verb: "none" }]])
            {
                if (check.Verdict is PlanCheck.NotACommand or PlanCheck.Rejected) return true;
                continue;
            }
            if (plan is [[{ Verb: "ask" }]])
            {
                if (check.Verdict == PlanCheck.Asks) return true;
                continue;
            }
            if (check.Verdict is not (PlanCheck.Plan or PlanCheck.Searches) || plan.Count != steps.Count) continue;
            if (plan.Select((answers, i) => answers.Any(a => Matches(a, steps[i]))).All(m => m)) return true;
        }
        return false;
    }

    /// <summary>The answer in one line: the steps the app would run, or why there are none.</summary>
    public static string Answer(PlanCheck check) => check.Verdict switch
    {
        PlanCheck.Plan or PlanCheck.Searches => string.Join("; ", Steps(check.Steps)),
        PlanCheck.NotACommand => $"nothing: {check.Problem ?? "no tool call"}",
        PlanCheck.Asks => $"asks: {check.Problem}",
        PlanCheck.Rejected => $"nothing: rejected ({check.Problem})",
        PlanCheck.NoAnswer => $"no answer ({check.Problem})",
        _ => check.Verdict,
    };

    private static bool Matches(Step want, Step got)
    {
        if (want.Verb != got.Verb) return false;
        var w = TextNorm.Simplify(want.Rest);
        var g = TextNorm.Simplify(got.Rest);
        switch (want.Verb)
        {
            case "open" or "click" or "focus":
                return w.Length > 0 && g.Length >= 3 && (g.Contains(w, StringComparison.Ordinal) || w.Contains(g, StringComparison.Ordinal));
            case "keys":
                return want.Rest == got.Rest;
            case "type" when SlmPlanner.IsWebAddress(want.Rest) && SlmPlanner.IsWebAddress(got.Rest):
                return SlmPlanner.SiteNames(got.Rest).Intersect(SlmPlanner.SiteNames(want.Rest), StringComparer.Ordinal).Any();
            case "go":
                if (!SlmPlanner.IsWebAddress(got.Rest)) return w == g;
                var wanted = SlmPlanner.IsWebAddress(want.Rest) ? SlmPlanner.SiteNames(want.Rest) : [w.Replace(" ", "", StringComparison.Ordinal)];
                return SlmPlanner.SiteNames(got.Rest).Intersect(wanted, StringComparer.Ordinal).Any();
            case "format":
            {
                var wp = want.Rest.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var gp = got.Rest.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                return wp.Length > 0 && gp.Length > 0 && wp[0] == gp[0] && (wp.Length == 1 || (gp.Length > 1 && wp[1] == gp[1]));
            }
            case "set":
            {
                var wp = want.Rest.ToLowerInvariant().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                var gp = got.Rest.ToLowerInvariant().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                if (wp.Length == 0 || gp.Length == 0 || wp[0] != gp[0]) return false;
                if (wp.Length == 1) return true;
                var value = gp.Length > 1 ? OnOff(gp[1]) : "";
                // A change in words counts as the app reads it (Assistant.Act's Capabilities.Change): "down", "a bit less".
                var words = value.Split(' ');
                return wp[1] switch
                {
                    "-" => value.StartsWith('-') || words.Any(x => x is "down" or "less" or "lower" or "decrease" or "quieter" or "softer" or "dimmer" or "darker" or "minus" or "reduce"),
                    "+" => value.StartsWith('+') || words.Any(x => x is "up" or "more" or "higher" or "increase" or "louder" or "brighter" or "plus" or "raise"),
                    var v => OnOff(v) == value,
                };
            }
            case "ask" or "none":
                return true;
            default:
                return w == g;
        }
    }

    private static string OnOff(string value) => value switch { "true" => "on", "false" => "off", _ => value };

    /// <summary>"Ctrl + T", "control+t": "ctrl+t"; the text as it is when it is not keys.</summary>
    private static string KeysText(string? keys)
    {
        if (keys is null) return "";
        var parts = keys.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // "volume_down x5": the times stay as they are.
        var times = parts.Length > 1 && parts[^1].StartsWith('x') && parts[^1][1..].All(char.IsDigit) ? " " + parts[^1] : "";
        var only = times.Length > 0 ? string.Join(' ', parts[..^1]) : keys;
        return SlmPlanner.Keys(only) is { } parsed ? string.Join("+", parsed) + times : keys.Trim().ToLowerInvariant();
    }

    private static string Plain(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : node?.ToJsonString() ?? "";

    /// <summary>A change, with its sign: "+10", "-10".</summary>
    private static string Signed(JsonNode? change)
    {
        var text = Plain(change).Trim();
        return double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) && n > 0 && !text.StartsWith('+') ? "+" + text : text;
    }

    // ---- Repeated tries --------------------------------------------------------------------------

    /// <summary>A request to try: the words, its right plan if given, and the screen it is said on.</summary>
    public sealed record Item(string Heard, Expected? Expected, FakeApp App);

    /// <summary>One try's answer.</summary>
    public sealed record Try(Item Item, int Round, PlanCheck Check, bool? Right);

    /// <summary>One try in one line.</summary>
    public static string Line(Try t) =>
        $"  {(t.Right is null ? "-    " : t.Right.Value ? "RIGHT" : "WRONG")} {t.Check.LatencyMs,6} ms  {t.Item.Heard}  ->  {Answer(t.Check)}"
        + (t.Right == false ? $"   (right: {t.Item.Expected})" : "");

    /// <summary>Per request, how often it was right; the wrong answers that came most; the totals.</summary>
    public static IEnumerable<string> Summary(IReadOnlyList<Try> tries, string model)
    {
        if (tries.Count == 0) yield break;
        var rounds = tries.Max(t => t.Round);
        yield return "";
        yield return $"  Results on {model}, {rounds} round{(rounds == 1 ? "" : "s")} (right / tries, average time):";
        foreach (var group in tries.GroupBy(t => t.Item))
        {
            var list = group.ToList();
            var ms = list.Average(t => t.Check.LatencyMs);
            var score = group.Key.Expected is null ? "  -  " : $"{list.Count(t => t.Right == true),2}/{list.Count,-2}";
            yield return $"    {score}  {ms,6:0} ms  {group.Key.Heard}" + (group.Key.App == FakeApp.Chrome ? "" : $"  (on {group.Key.App})");
            var wrong = list.Where(t => t.Right != true).GroupBy(t => Answer(t.Check)).OrderByDescending(g => g.Count()).Take(3).ToList();
            if (group.Key.Expected is not null && wrong.Count > 0)
                yield return "                    wrong: " + string.Join("  |  ", wrong.Select(g => $"{Clip(g.Key, 90)} x{g.Count()}"));
        }
        var scored = tries.Where(t => t.Right is not null).ToList();
        var right = scored.Count(t => t.Right == true);
        yield return scored.Count == 0
            ? $"  {tries.Count} tries, average {tries.Average(t => t.Check.LatencyMs):0} ms (nothing to score: add \"=> plan\" to a line)"
            : $"  Right: {right}/{scored.Count} ({100.0 * right / scored.Count:0}%); always right: {scored.GroupBy(t => t.Item).Count(g => g.All(t => t.Right == true))} of {scored.Select(t => t.Item).Distinct().Count()} requests; average {tries.Average(t => t.Check.LatencyMs):0} ms";
        // 16 Dec 2026: how often the repairs for a garbled answer were needed, and how often the answer was then right.
        string Used(string what, Func<Try, bool> used)
        {
            var list = tries.Where(used).ToList();
            return $"{what} {list.Count}" + (list.Count == 0 || list.All(t => t.Right is null) ? "" : $" (then right {list.Count(t => t.Right == true)})");
        }
        yield return "  " + string.Join("; ",
            Used("Asked again after an empty answer:", t => t.Check.Reply?.Retried == true),
            Used("steps read from the text after a call's arguments:", t => t.Check.Reply is { Calls.Count: > 0 } r && t.Check.Calls.Count > r.Calls.Count),
            Used("server errors:", t => t.Check.Reply?.Error is not null),
            Used("empty answers left:", t => t.Check.Verdict == PlanCheck.NotACommand && t.Check.Reply is { } r && r.Calls.Count == 0 && string.IsNullOrWhiteSpace(r.Content)));
    }

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";
}
