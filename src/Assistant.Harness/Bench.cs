using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand;
using Assistant.Understand.Assist;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Assistant.Harness;

/// <summary>One labelled utterance in data/bench.yaml or data/suite.yaml.</summary>
public sealed class BenchRow
{
    /// <summary>A short id for the report (suite.yaml); the bench leaves it empty.</summary>
    public string Id { get; set; } = "";
    /// <summary>What part of the system the row tests, for the report's per-group scores.</summary>
    public string Group { get; set; } = "";
    /// <summary>Why the expected result is right.</summary>
    public string Note { get; set; } = "";
    public string Say { get; set; } = "";
    /// <summary>command (no text field focused) or dictation (cursor in the text field).</summary>
    public string Mode { get; set; } = "command";
    public string App { get; set; } = "outlook";
    /// <summary>The screen's list_state: none | bullet | numbered.</summary>
    public string List { get; set; } = "none";
    public double Confidence { get; set; } = 0.95;
    /// <summary>Said first, on the same pipeline and screen, and not scored ("go to sleep", "spell that").</summary>
    public List<string> Before { get; set; } = [];
    /// <summary>
    /// command | dictation | clarify | none | not_a_command | clarify_or_not_a_command | plan |
    /// ignored (no intent at all, e.g. while asleep).
    /// </summary>
    public string Expect { get; set; } = "";
    public string? Action { get; set; }
    public string? Control { get; set; }
    /// <summary>When set, the command's args.amount.</summary>
    public int? Amount { get; set; }
    public int? Steps { get; set; }
    /// <summary>Args that must have these values (strings; numbers and booleans as written in JSON).</summary>
    public Dictionary<string, string> Args { get; set; } = [];
    /// <summary>When set, the mode.decision mode (command, dictation, spelling, sleep).</summary>
    public string? Decision { get; set; }
    /// <summary>When set, how many results the one utterance gives (the pause rule can give several).</summary>
    public int? Results { get; set; }
    /// <summary>When set, whether the SLM must (true) or must not (false) have been asked.</summary>
    public bool? Escalated { get; set; }
}

/// <param name="Problem">Null when the row matched; else what differed.</param>
/// <param name="Log">What block 6b logged for this row: what the model picked, or why it was rejected.</param>
public sealed record BenchResult(BenchRow Row, ModeDecision? Decision, Intent? Intent, int ResultCount, bool Escalated, bool Validated,
    long? LatencyMs, string? Problem, IReadOnlyList<string> Log)
{
    public bool Matched => Problem is null;
}

public sealed record BenchSummary(IReadOnlyList<BenchResult> Results)
{
    public int Total => Results.Count;
    public int Escalated => Results.Count(r => r.Escalated);
    public int Validated => Results.Count(r => r.Validated);
    public int Matched => Results.Count(r => r.Matched);

    public long? Percentile(double p)
    {
        var latencies = Results.Where(r => r.LatencyMs is not null).Select(r => r.LatencyMs!.Value).Order().ToList();
        if (latencies.Count == 0) return null;
        var index = (int)Math.Ceiling(p / 100 * latencies.Count) - 1;
        return latencies[Math.Clamp(index, 0, latencies.Count - 1)];
    }
}

/// <summary>Runs labelled utterances through Part 2 with block 6b and scores them (harness :bench, suite).</summary>
public static class Bench
{
    public static string DefaultFile => Path.Combine(UnderstandData.DefaultDirectory, "bench.yaml");

    public static string SuiteFile => Path.Combine(UnderstandData.DefaultDirectory, "suite.yaml");

    public static IReadOnlyList<BenchRow> Load(string path) =>
        new DeserializerBuilder().WithNamingConvention(UnderscoredNamingConvention.Instance).Build()
            .Deserialize<List<BenchRow>>(File.ReadAllText(path)) ?? [];

    /// <summary>
    /// Each row runs on a fresh pipeline and screen, sharing <paramref name="assist"/>. With
    /// <paramref name="prewarm"/>, the screen's menu is sent to the SLM first, as when a snapshot
    /// arrives before the user speaks; the latencies are then those of a warm menu.
    /// </summary>
    public static async Task<BenchSummary> RunAsync(UnderstandData data, ILanguageAssist assist, IReadOnlyList<BenchRow> rows,
        bool slmOn = true, Action<BenchResult>? onResult = null, bool prewarm = true)
    {
        var results = new List<BenchResult>();
        foreach (var row in rows)
        {
            var clock = new SystemClock();
            var screen = new FakeScreenModel(clock, row.App.Equals("word", StringComparison.OrdinalIgnoreCase) ? FakeApp.Word : FakeApp.Outlook);
            screen.SetFieldFocused(!row.Mode.Equals("command", StringComparison.OrdinalIgnoreCase));
            if (ContractEnum.TryParse<ListState>(row.List, out var list) && list != ListState.None) screen.SetListState(list);
            var speechSource = new FakeSpeechSource(clock);
            var pipeline = new UnderstandPipeline(data, clock, assist: assist);
            pipeline.Escalation.Enabled = slmOn;

            foreach (var before in row.Before)
            {
                var earlier = await pipeline.ProcessAllAsync(speechSource.Parse(WithConfidence(before, row.Confidence)), screen.Current).ConfigureAwait(false);
                FollowListState(screen, earlier);
            }

            var log = new List<string>();
            pipeline.Escalation.Log += log.Add;
            if (prewarm) await pipeline.Escalation.Prewarm(screen.Current, pipeline.State).ConfigureAwait(false);
            var all = await pipeline.ProcessAllAsync(speechSource.Parse(WithConfidence(row.Say, row.Confidence)), screen.Current).ConfigureAwait(false);
            var (decision, intent) = all.Count == 0 ? (null, null) : all[^1];
            var escalated = intent?.Args["source"]?.GetValue<string>() == "slm";
            var reason = intent?.Args["reason"]?.GetValue<string>();
            var validated = escalated && reason is not (SlmEscalation.ReasonInvalid or SlmEscalation.ReasonUnavailable);
            var latency = escalated ? intent!.Args["slm_latency_ms"]?.GetValue<long>() : null;
            var result = new BenchResult(row, decision, intent, all.Count, escalated, validated, latency,
                Check(row, decision, intent, all.Count, escalated, checkEscalation: slmOn), log);
            results.Add(result);
            onResult?.Invoke(result);
        }
        return new BenchSummary(results);
    }

    private static string WithConfidence(string line, double confidence) =>
        line.Contains('|') ? line : $"{line} | {confidence.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>Stand-in for Parts 4 and 3: after a list command, the next snapshot reports the new list_state.</summary>
    private static void FollowListState(FakeScreenModel screen, IReadOnlyList<(ModeDecision decision, Intent? intent)> results)
    {
        foreach (var (_, intent) in results)
        {
            if (intent?.Args["new_list_state"]?.GetValue<string>() is { } wire && ContractEnum.TryParse<ListState>(wire, out var s))
                screen.SetListState(s);
        }
    }

    public static bool Matches(BenchRow row, Intent? intent, bool escalated) => Check(row, null, intent, 1, escalated) is null;

    /// <summary>Null when the result is what the row expects; else what differed.</summary>
    /// <param name="checkEscalation">False for a grammar-only run: whether the SLM was asked says nothing there.</param>
    public static string? Check(BenchRow row, ModeDecision? decision, Intent? intent, int resultCount, bool escalated, bool checkEscalation = true)
    {
        var problems = new List<string>();
        if (checkEscalation && row.Escalated is bool must && must != escalated)
            problems.Add(must ? "the SLM was not asked" : "the SLM was asked");
        if (row.Decision is { } mode && (decision is null || ContractEnum.ToWire(decision.Mode) != mode))
            problems.Add($"mode {(decision is null ? "(none)" : ContractEnum.ToWire(decision.Mode))}, not {mode}");
        if (row.Results is { } count && count != resultCount) problems.Add($"{resultCount} results, not {count}");

        if (intent is null)
        {
            if (row.Expect is not ("ignored" or "none")) problems.Add($"no intent, expected {row.Expect}");
            return Join(problems);
        }
        var reason = intent.Args["reason"]?.GetValue<string>();
        var isPlan = reason == SlmEscalation.ReasonPlanNeedsV2;
        var silentNone = intent.Kind == IntentKind.None && !isPlan
            && reason is not (SlmEscalation.ReasonInvalid or SlmEscalation.ReasonUnavailable);
        var kindOk = row.Expect switch
        {
            "command" => intent.Kind == IntentKind.Command,
            "plan" => isPlan,
            "clarify" => intent.Kind == IntentKind.Clarify,
            "not_a_command" => silentNone,
            "clarify_or_not_a_command" => intent.Kind == IntentKind.Clarify || silentNone,
            "dictation" => intent.Kind == IntentKind.Dictation,
            "none" => intent.Kind == IntentKind.None,
            _ => false,
        };
        if (!kindOk) problems.Add($"got {Outcome(intent)}, expected {row.Expect}");
        else
        {
            if (row.Action is { } action && ContractEnum.ToWire(intent.Action) != action)
                problems.Add($"action {ContractEnum.ToWire(intent.Action)}, not {action}");
            if (row.Control is { } control && !string.Equals(intent.Target?.Name, control, StringComparison.OrdinalIgnoreCase))
                problems.Add($"target {intent.Target?.Name ?? "(none)"}, not {control}");
            if (row.Amount is { } amount && intent.Args["amount"]?.ToJsonString() != amount.ToString(CultureInfo.InvariantCulture))
                problems.Add($"amount {intent.Args["amount"]?.ToJsonString() ?? "(none)"}, not {amount}");
            if (row.Steps is { } steps && intent.Args["steps"]?.AsArray().Count != steps)
                problems.Add($"steps {intent.Args["steps"]?.AsArray().Count ?? 0}, not {steps}");
            foreach (var (key, want) in row.Args)
            {
                var got = Text(intent.Args[key]);
                var same = key == "app" ? string.Equals(got, want, StringComparison.OrdinalIgnoreCase) : got == want; // app names: any case
                if (!same) problems.Add($"{key} \"{got ?? "(none)"}\", not \"{want}\"");
            }
        }
        return Join(problems);
    }

    private static string? Join(List<string> problems) => problems.Count == 0 ? null : string.Join("; ", problems);

    private static string? Text(JsonNode? node) =>
        node is null ? null : node.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : node.ToJsonString();

    /// <summary>What came out, in a few words: kind, action, target, and the args that matter.</summary>
    public static string Outcome(Intent? i)
    {
        if (i is null) return "(no intent)";
        var sb = new StringBuilder($"{ContractEnum.ToWire(i.Kind)} {ContractEnum.ToWire(i.Action)}");
        if (i.Target is { } t) sb.Append($" \"{t.Name}\"");
        foreach (var key in new[] { "text", "direction", "amount", "app", "mode", "list_type", "enabled", "question" })
            if (Text(i.Args[key]) is { } v) sb.Append($" {key}={(i.Args[key]!.GetValueKind() == JsonValueKind.String ? $"\"{v}\"" : v)}");
        if (i.Args["reason"]?.GetValue<string>() is { } reason) sb.Append($" [{reason}]");
        if (i.Args["steps"] is JsonArray steps) sb.Append($" {steps.Count} steps");
        return sb.ToString();
    }

    /// <summary>What the row expects, in the same words as <see cref="Outcome"/>.</summary>
    public static string Expected(BenchRow r)
    {
        var sb = new StringBuilder(r.Expect);
        if (r.Action is not null) sb.Append($" {r.Action}");
        if (r.Control is not null) sb.Append($" \"{r.Control}\"");
        if (r.Amount is not null) sb.Append($" amount={r.Amount}");
        foreach (var (k, v) in r.Args) sb.Append($" {k}=\"{v}\"");
        if (r.Steps is not null) sb.Append($" {r.Steps} steps");
        if (r.Decision is not null) sb.Append($" (mode {r.Decision})");
        if (r.Results is not null) sb.Append($" ({r.Results} results)");
        if (r.Escalated is bool e) sb.Append(e ? " [SLM asked]" : " [SLM not asked]");
        return sb.ToString();
    }

    /// <summary>One line per row: what came out; then, indented, what the model picked.</summary>
    public static string Describe(BenchResult r)
    {
        var slm = r.Escalated ? $"  slm {r.LatencyMs} ms" : "";
        var before = r.Row.Before.Count == 0 ? "" : $"(after {string.Join(", ", r.Row.Before)}) ";
        var line = $"  {(r.Matched ? "ok  " : "MISS")} [{r.Row.Mode,-9}] {before + r.Row.Say,-40} -> {Outcome(r.Intent)}{slm}   (expect {Expected(r.Row)})";
        if (r.Problem is not null) line += $"\n         why: {r.Problem}";
        return string.Concat([line, .. r.Log.Select(l => $"\n         {l}")]);
    }

    public static IEnumerable<string> Report(BenchSummary s)
    {
        yield return $"  total {s.Total}, escalated {s.Escalated} ({(s.Total == 0 ? 0 : 100.0 * s.Escalated / s.Total):0}%), " +
                     $"passed validation {s.Validated} of {s.Escalated}, matched expected {s.Matched} of {s.Total}";
        yield return s.Percentile(50) is { } p50
            ? $"  slm latency p50 {p50} ms, p95 {s.Percentile(95)} ms"
            : "  slm latency: no calls";
        if (s.Results.Any(r => r.Row.Group.Length > 0))
        {
            foreach (var g in s.Results.GroupBy(r => r.Row.Group))
                yield return $"    {g.Key,-34} {g.Count(r => r.Matched),3} of {g.Count(),3}";
        }
    }

    /// <summary>
    /// One CSV row per case, with the grammar-only result beside the SLM result when
    /// <paramref name="grammarOnly"/> is given (same rows, same order).
    /// </summary>
    public static void WriteCsv(string path, BenchSummary withSlm, BenchSummary? grammarOnly, string model)
    {
        string[] header = ["id", "group", "mode", "app", "list", "before", "say", "confidence", "expected", "got", "ok", "why",
            "slm_asked", "slm_answer", "slm_ms", "grammar_only_got", "grammar_only_ok", "model", "note"];
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(',', header));
        for (var i = 0; i < withSlm.Results.Count; i++)
        {
            var r = withSlm.Results[i];
            var g = grammarOnly?.Results[i];
            string[] cells =
            [
                r.Row.Id, r.Row.Group, r.Row.Mode, r.Row.App, r.Row.List, string.Join(" ; ", r.Row.Before), r.Row.Say,
                r.Row.Confidence.ToString(CultureInfo.InvariantCulture), Expected(r.Row), Outcome(r.Intent), r.Matched ? "yes" : "no",
                r.Problem ?? "", r.Escalated ? "yes" : "no", string.Join(" ", r.Log.Select(l => l.StartsWith("slm: ", StringComparison.Ordinal) ? l[5..] : l)),
                r.LatencyMs?.ToString(CultureInfo.InvariantCulture) ?? "", g is null ? "" : Outcome(g.Intent), g is null ? "" : g.Matched ? "yes" : "no",
                r.Escalated ? model : "", r.Row.Note,
            ];
            sb.AppendLine(string.Join(',', cells.Select(Csv)));
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
    }

    private static string Csv(string s) =>
        s.IndexOfAny([',', '"', '\n', '\r']) < 0 ? s : $"\"{s.Replace("\"", "\"\"")}\"";
}
