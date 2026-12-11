using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand.Assist;
using Assistant.Understand.Tests.Support;
using Xunit.Abstractions;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Assistant.Understand.Tests;

/// <summary>
/// The planner against the real SLM in understand.yaml: the requests in data/planner-bench.yaml
/// (Phase 0, 10 Dec 2026: about 150, in categories), each with the plans that count as right.
/// Prints a table, the success rate per category, latency (median, p95), invalid calls and how
/// often each repair rule fired, and writes demo/output/planner-bench[-label].md and .jsonl
/// (git-ignored). BENCH_LABEL (e.g. "guided") names the run, so two runs can be compared;
/// BENCH_CATEGORY limits it to one category. With no model reachable it returns early and says
/// so. Model answers vary, so it asserts nothing about the rate.
/// </summary>
public class SlmPlannerLiveBench(ITestOutputHelper output)
{
    /// <summary>A request, the screen it is said on, and the plans that count as right ("a > b", alternatives with " | ").</summary>
    public sealed record Case(string Words, FakeApp App, bool Field, string Expected, string Category = "other");

    /// <summary>data/planner-bench.yaml as cases.</summary>
    public static IReadOnlyList<Case> Cases => LazyCases.Value;

    private static readonly Lazy<IReadOnlyList<Case>> LazyCases = new(() => Load(Path.Combine(Root(), "data", "planner-bench.yaml")));

    private sealed class Row
    {
        public string Say { get; set; } = "";
        public string? App { get; set; }
        public bool Field { get; set; }
        public string Category { get; set; } = "other";
        public string Expect { get; set; } = "";
    }

    public static IReadOnlyList<Case> Load(string path)
    {
        var rows = new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).Build()
            .Deserialize<List<Row>>(File.ReadAllText(path)) ?? [];
        return [.. rows.Select(r => new Case(r.Say, r.App?.ToLowerInvariant() == "word" ? FakeApp.Word : FakeApp.Outlook, r.Field, r.Expect, r.Category))];
    }

    [Fact]
    public async Task Natural_requests_become_the_right_plans_when_an_slm_is_reachable()
    {
        var assist = LanguageAssist.Create(Run.Data.Config.Slm);
        if (assist is OpenAiCompatibleAssist remote) await remote.WaitForCheckAsync(TimeSpan.FromSeconds(15));
        if (!assist.IsAvailable || !assist.SupportsTools)
        {
            output.WriteLine("SKIPPED: no tool-calling SLM reachable.");
            return;
        }
        var label = Environment.GetEnvironmentVariable("BENCH_LABEL") is { Length: > 0 } l ? l : null;
        var only = Environment.GetEnvironmentVariable("BENCH_CATEGORY") is { Length: > 0 } c0 ? c0 : null;
        var cases = Cases.Where(c => only is null || c.Category.Equals(only, StringComparison.OrdinalIgnoreCase)).ToList();
        var run = new Run(assist: assist);
        var planner = run.Pipeline.Escalation.Planner;
        SlmRepairs.Reset();
        var report = new StringBuilder();
        var jsonl = new StringBuilder();
        report.AppendLine($"# Planner bench{(label is null ? "" : $" ({label})")}, {DateTime.Now:yyyy-MM-dd HH:mm}, model {assist.Model}");
        report.AppendLine();
        report.AppendLine("| ok | category | said | expected | planned | ms |");
        report.AppendLine("|---|---|---|---|---|---|");
        var right = 0;
        var invalid = 0;
        var noReply = 0;
        var cut = 0;
        var firsts = new List<long>();
        var times = new List<long>();
        var tokens = new List<int>();
        var perCategory = new SortedDictionary<string, (int Right, int All)>(StringComparer.Ordinal);
        foreach (var c in cases)
        {
            var screen = new FakeScreenModel(new ScriptedClock(9_500), c.App);
            screen.SetFieldFocused(c.Field);
            var before = SlmRepairs.Total;
            var watch = Stopwatch.StartNew();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            // Phase 4 (slm.route_settings): the tool named, as the pipeline does.
            var routed = Run.Data.Config.Slm.RouteSettings ? planner.Retrieval.Route(c.Words) : null;
            // Phase 3 (context v2): streamed with a per-step budget, as the pipeline asks; the first complete call is timed.
            var reply = await assist.CallToolsAsync(new SlmToolRequest(planner.System, planner.User(c.Words, screen.Current, run.Pipeline.State),
                planner.Tools(), 480, c.Words) { Stream = planner.ContextV2 && !NoStream, StepBudgetMs = planner.ContextV2 && !NoStream ? Run.Data.Config.Slm.StepBudgetMs : 0, ToolChoice = routed }, cts.Token);
            if (reply?.FirstCallMs is long fc) firsts.Add(fc);
            if (reply?.Cut == true) cut++;
            watch.Stop();
            times.Add(watch.ElapsedMilliseconds);
            if (reply?.PromptTokens is int pt) tokens.Add(pt);
            if (reply is null) noReply++;
            var calls = reply is null ? [] : SlmTools.Calls(reply);
            string? problem = null;
            var steps = calls.Count == 0 ? [] : planner.Read(calls, out problem) is { } read ? planner.AimAtApps(SlmPlanner.KeepSaid(read, c.Words, out _), screen.Current) : null;
            if (steps is null) invalid++;
            var repaired = SlmRepairs.Total - before;
            var got = steps is null ? $"rejected ({problem}): {string.Join("; ", calls.Select(x => $"{x.Name}({x.RawArguments})"))}"
                : steps.Count == 0 ? (reply is null ? "no reply" : $"none (said \"{reply.Content.ReplaceLineEndings(" ")[..Math.Min(80, reply.Content.Length)]}\")") : string.Join(" > ", steps.Select(Show));
            var ok = steps is not null && c.Expected.Split(" | ").Any(e => Matches(e, steps));
            if (ok) right++;
            var (r, a) = perCategory.GetValueOrDefault(c.Category);
            perCategory[c.Category] = (r + (ok ? 1 : 0), a + 1);
            report.AppendLine($"| {(ok ? "yes" : "**no**")} | {c.Category} | {c.Words} | {c.Expected} | {Cell(got)}{(repaired > 0 ? $" (repaired {repaired}x)" : "")} | {watch.ElapsedMilliseconds} |");
            jsonl.AppendLine(JsonSerializer.Serialize(new
            {
                label, category = c.Category, said = c.Words, expected = c.Expected, planned = got, ok, routed,
                valid = steps is not null, repaired, ms = watch.ElapsedMilliseconds, prompt_tokens = reply?.PromptTokens, first_call_ms = reply?.FirstCallMs,
            }));
            output.WriteLine($"{(ok ? "ok  " : "MISS")} [{c.Category}] \"{c.Words}\" -> {got} ({watch.ElapsedMilliseconds} ms)"
                + (ok ? "" : $"  raw: {string.Join("; ", calls.Select(x => $"{x.Name}({x.RawArguments})"))} {reply?.Content.ReplaceLineEndings(" ")}"));
        }
        times.Sort();
        tokens.Sort();
        var summary = $"{right} of {cases.Count} right ({100.0 * right / Math.Max(1, cases.Count):0}%); median {Percentile(times, 50)} ms, p95 {Percentile(times, 95)} ms, slowest {times[^1]} ms"
            + (tokens.Count > 0 ? $"; prompt {tokens[0]}-{tokens[^1]} tokens (median {tokens[tokens.Count / 2]})" : "")
            + (firsts.Count > 0 ? $"; first call median {Percentile(Sorted(firsts), 50)} ms, p95 {Percentile(Sorted(firsts), 95)} ms; cut by the step budget {cut}" : "")
            + $"; invalid plans {invalid}; no reply {noReply}; repairs {SlmRepairs.Total}";
        report.AppendLine();
        report.AppendLine(summary);
        report.AppendLine();
        report.AppendLine("| category | right | of | % |");
        report.AppendLine("|---|---|---|---|");
        foreach (var (category, (r, a)) in perCategory)
        {
            report.AppendLine($"| {category} | {r} | {a} | {100.0 * r / a:0} |");
            output.WriteLine($"  {category,-16} {r,3} of {a,3} ({100.0 * r / a:0}%)");
        }
        report.AppendLine();
        report.AppendLine("Repair rules that fired (the alias and repair code in SlmPlanner, SlmTools):");
        report.AppendLine();
        foreach (var (rule, count) in SlmRepairs.Snapshot().OrderByDescending(p => p.Value))
        {
            report.AppendLine($"- {rule}: {count}");
        }
        output.WriteLine(summary);
        var dir = Path.Combine(Root(), "demo", "output");
        Directory.CreateDirectory(dir);
        var name = "planner-bench" + (label is null ? "" : "-" + label);
        await File.WriteAllTextAsync(Path.Combine(dir, name + ".md"), report.ToString());
        await File.WriteAllTextAsync(Path.Combine(dir, name + ".jsonl"), jsonl.ToString());
    }

    private static long Percentile(List<long> sorted, int p) =>
        sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(p / 100.0 * sorted.Count) - 1)];

    private static string Cell(string text) => text.Replace("|", "/", StringComparison.Ordinal);

    private static string Show(PlannedStep s) => s.Tool + (Key(s) is { } k ? $":{k}" : "");

    private static string? Key(PlannedStep s) => s.Tool switch
    {
        SlmPlanner.OpenApp or SlmPlanner.SwitchApp => s.Text("app"),
        SlmPlanner.Window => s.Text("action"),
        SlmPlanner.Click or SlmPlanner.FocusField => s.Text("name"),
        SlmPlanner.TypeText => s.Text("text"),
        SlmPlanner.PressKeys => string.Join('+', SlmPlanner.Keys(s.Text("keys")) ?? []),
        SlmPlanner.Scroll => s.Text("direction"),
        SlmPlanner.Format => s.Text("style"),
        SlmPlanner.AskUser => null,
        // The Phase 2-3 tools of the design doc, so the bench can score them once they exist.
        "system_set" => $"{s.Text("property")}={Value(s, "value") ?? Value(s, "change")}",
        "system_get" => s.Text("property"),
        "open" => s.Text("target"),
        _ => s.Text("target") ?? s.Text("name"),
    };

    private static string? Value(PlannedStep s, string key) => s.Args[key] switch
    {
        null => null,
        System.Text.Json.Nodes.JsonValue v when v.TryGetValue<string>(out var t) => t,
        var n => n.ToJsonString(),
    };

    /// <summary>"open_app:notepad > type_text:hello world": same tools in order, each key contained (case and punctuation aside).</summary>
    public static bool Matches(string expected, IReadOnlyList<PlannedStep> steps)
    {
        if (expected == "none") return steps.Count == 0;
        var want = expected.Split(" > ");
        if (want.Length != steps.Count) return false;
        for (var i = 0; i < want.Length; i++)
        {
            var parts = want[i].Split(':', 2);
            if (Same(parts[0]) != Same(steps[i].Tool)) return false;
            if (parts.Length == 2 && !Plain(Key(steps[i]) ?? "").Contains(Plain(parts[1]), StringComparison.Ordinal)) return false;
        }
        return true;
    }

    /// <summary>open_app and switch_app both bring the app to the front.</summary>
    /// <summary>Phase 3: the pattern-typed control tools (ui_invoke, ui_select, ui_toggle, ui_expand) press a control as click does.</summary>
    private static string Same(string tool) => tool switch
    {
        SlmPlanner.SwitchApp => SlmPlanner.OpenApp,
        SlmPlanner.UiInvoke or SlmPlanner.UiSelect or SlmPlanner.UiToggle or SlmPlanner.UiExpand => SlmPlanner.Click,
        _ => tool,
    };

    private static List<long> Sorted(List<long> list) => [.. list.Order()];

    /// <summary>BENCH_NO_STREAM=1: context v2 without streaming, to tell the two costs apart.</summary>
    private static bool NoStream => Environment.GetEnvironmentVariable("BENCH_NO_STREAM") == "1";

    private static string Plain(string s) => new([.. s.ToLowerInvariant().Where(ch => char.IsLetterOrDigit(ch) || ch == ' ' || ch == '+')]);

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Assistant.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? Directory.GetCurrentDirectory();
    }
}
