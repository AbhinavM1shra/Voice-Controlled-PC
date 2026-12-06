using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Understand;
using Assistant.Understand.Assist;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Assistant.Harness;

/// <summary>One labelled utterance in data/bench.yaml.</summary>
public sealed class BenchRow
{
    public string Say { get; set; } = "";
    /// <summary>command (no text field focused) or dictation (cursor in the message body).</summary>
    public string Mode { get; set; } = "command";
    public string App { get; set; } = "outlook";
    public double Confidence { get; set; } = 0.95;
    /// <summary>command | plan | clarify | not_a_command | clarify_or_not_a_command | dictation | none.</summary>
    public string Expect { get; set; } = "";
    public string? Action { get; set; }
    public string? Control { get; set; }
    /// <summary>When set, the command's args.amount.</summary>
    public int? Amount { get; set; }
    public int? Steps { get; set; }
    /// <summary>When set, whether the SLM must (true) or must not (false) have been asked.</summary>
    public bool? Escalated { get; set; }
}

/// <param name="Log">What block 6b logged for this row: what the model picked, or why it was rejected.</param>
public sealed record BenchResult(BenchRow Row, Intent? Intent, bool Escalated, bool Validated, long? LatencyMs, bool Matched,
    IReadOnlyList<string> Log);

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

/// <summary>Runs labelled utterances through Part 2 with block 6b and scores them (harness :bench).</summary>
public static class Bench
{
    public static string DefaultFile => Path.Combine(UnderstandData.DefaultDirectory, "bench.yaml");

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
            var speech = new FakeSpeechSource(clock).Parse($"{row.Say} | {row.Confidence.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            var pipeline = new UnderstandPipeline(data, clock, assist: assist);
            pipeline.Escalation.Enabled = slmOn;
            var log = new List<string>();
            pipeline.Escalation.Log += log.Add;
            if (prewarm) await pipeline.Escalation.Prewarm(screen.Current, pipeline.State).ConfigureAwait(false);

            var all = await pipeline.ProcessAllAsync(speech, screen.Current).ConfigureAwait(false);
            var intent = all[^1].intent;
            var escalated = intent?.Args["source"]?.GetValue<string>() == "slm";
            var reason = intent?.Args["reason"]?.GetValue<string>();
            var validated = escalated && reason is not (SlmEscalation.ReasonInvalid or SlmEscalation.ReasonUnavailable);
            var latency = escalated ? intent!.Args["slm_latency_ms"]?.GetValue<long>() : null;
            var result = new BenchResult(row, intent, escalated, validated, latency, Matches(row, intent, escalated), log);
            results.Add(result);
            onResult?.Invoke(result);
        }
        return new BenchSummary(results);
    }

    public static bool Matches(BenchRow row, Intent? intent, bool escalated)
    {
        if (row.Escalated is bool must && must != escalated) return false;
        if (intent is null) return row.Expect is "none";
        var reason = intent.Args["reason"]?.GetValue<string>();
        var isPlan = reason == SlmEscalation.ReasonPlanNeedsV2;
        var silentNone = intent.Kind == IntentKind.None && !isPlan
            && reason is not (SlmEscalation.ReasonInvalid or SlmEscalation.ReasonUnavailable);
        return row.Expect switch
        {
            "command" => intent.Kind == IntentKind.Command
                && (row.Action is null || ContractEnum.ToWire(intent.Action) == row.Action)
                && (row.Control is null || string.Equals(intent.Target?.Name, row.Control, StringComparison.OrdinalIgnoreCase))
                && (row.Amount is null || intent.Args["amount"]?.GetValue<int>() == row.Amount),
            "plan" => isPlan && (row.Steps is null || intent.Args["steps"]?.AsArray().Count == row.Steps),
            "clarify" => intent.Kind == IntentKind.Clarify,
            "not_a_command" => silentNone,
            "clarify_or_not_a_command" => intent.Kind == IntentKind.Clarify || silentNone,
            "dictation" => intent.Kind == IntentKind.Dictation,
            "none" => intent.Kind == IntentKind.None,
            _ => false,
        };
    }

    /// <summary>One line per row: what came out; then, indented, what the model picked.</summary>
    public static string Describe(BenchResult r)
    {
        var i = r.Intent;
        var outcome = i is null ? "(no intent)"
            : $"{ContractEnum.ToWire(i.Kind)} {ContractEnum.ToWire(i.Action)}"
              + (i.Target is { } t ? $" \"{t.Name}\"" : "")
              + (i.Args["reason"]?.GetValue<string>() is { } reason ? $" [{reason}]" : "")
              + (i.Args["steps"] is System.Text.Json.Nodes.JsonArray steps ? $" {steps.Count} steps" : "");
        var slm = r.Escalated ? $"  slm {r.LatencyMs} ms" : "";
        var line = $"  {(r.Matched ? "ok  " : "MISS")} [{r.Row.Mode,-9}] {r.Row.Say,-40} -> {outcome}{slm}   (expect {r.Row.Expect}{(r.Row.Escalated is bool e ? $", escalated {e.ToString().ToLowerInvariant()}" : "")})";
        return string.Concat([line, .. r.Log.Select(l => $"\n         {l}")]);
    }

    public static IEnumerable<string> Report(BenchSummary s)
    {
        yield return $"  total {s.Total}, escalated {s.Escalated} ({(s.Total == 0 ? 0 : 100.0 * s.Escalated / s.Total):0}%), " +
                     $"passed validation {s.Validated} of {s.Escalated}, matched expected {s.Matched} of {s.Total}";
        yield return s.Percentile(50) is { } p50
            ? $"  slm latency p50 {p50} ms, p95 {s.Percentile(95)} ms"
            : "  slm latency: no calls";
    }
}
