using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand;
using Assistant.Understand.Assist;
using Assistant.Understand.Config;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Assistant.Bench;

/// <summary>One row of data/planner-bench.yaml.</summary>
public sealed class PlannerCase
{
    public string Say { get; set; } = "";
    public string? App { get; set; }
    public bool Field { get; set; }
    public string Category { get; set; } = "other";
    public string Expect { get; set; } = "";
    /// <summary>Other wordings of the same request, with the same expected plans (17 Dec 2026).</summary>
    public List<string> Variants { get; set; } = [];
    /// <summary>A real app's saved screen (BenchScreens, 19 Dec 2026) instead of a harness one, by name.</summary>
    public string? On { get; set; }
    /// <summary>With On: the open windows, front first, "App - title", "(hidden)" after a minimised one.</summary>
    public List<string> Open { get; set; } = [];

    public FakeApp Screen => App?.ToLowerInvariant() switch
    {
        "word" => FakeApp.Word,
        "calculator" => FakeApp.Calculator,
        _ => FakeApp.Outlook,
    };

    public static IReadOnlyList<PlannerCase> Load(string path) =>
        new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).Build()
            .Deserialize<List<PlannerCase>>(File.ReadAllText(path)) ?? [];
}

/// <summary>
/// Phase 0 (17 Dec 2026): the planner alone. Each wording of each case is put to the model in
/// understand.yaml N times (--repeat, default 5) on a fresh harness screen and pipeline state, as
/// block 6b asks it (same system part, user part, tools and stream), and the answer goes through the
/// same reading (Read, KeepSaid, AimAtApps). Scores: accuracy (right answers of all answers),
/// pass^N (wordings right every time), consistency (wordings that got the same plan every time),
/// variant agreement (cases whose wordings all got the same most common plan), latency p50/p95.
/// </summary>
public static class PlannerBench
{
    public static async Task<int> RunAsync(UnderstandData data, BenchOptions options)
    {
        var cases = PlannerCase.Load(Path.Combine(options.Root, "data", options.Cases ?? "planner-bench.yaml"))
            .Where(c => options.Only is null || c.Category.Equals(options.Only, StringComparison.OrdinalIgnoreCase)).ToList();
        var assist = LanguageAssist.Create(data.Config.Slm);
        if (assist is OpenAiCompatibleAssist remote) await remote.WaitForCheckAsync(TimeSpan.FromSeconds(15));
        if (!assist.IsAvailable || !assist.SupportsTools)
        {
            Console.Error.WriteLine("No tool-calling model answers at slm.endpoint: start it with scripts\\ovms-gpu.ps1, then run again.");
            return 2;
        }
        var look = data.Config.Slm.Vision.Enabled && data.Config.Slm.Vision.Mode == VisionMode.OnDemand && assist.SupportsVision;
        var model = assist.Model;
        Console.WriteLine($"Planner bench{options.Title}: {cases.Count} cases x {options.Repeat}, model {model}{(look ? ", look offered" : "")}");

        await WarmAsync(data, assist);
        SlmRepairs.Reset();
        var runs = new List<Answer>();
        foreach (var c in cases)
        {
            foreach (var words in (string[])[c.Say, .. c.Variants])
            {
                for (var i = 0; i < options.Repeat; i++)
                {
                    var answer = await AskAsync(data, assist, c, words, look, options);
                    runs.Add(answer);
                    Console.WriteLine($"{(answer.Ok ? "ok  " : "MISS")} [{c.Category}] \"{words}\" #{i + 1} -> {answer.Plan} ({answer.Ms} ms){(answer.Filtered ? " [pre-filter: never asked in the app]" : "")}");
                }
            }
        }
        await WriteReportAsync(options, model, cases, runs);
        return 0;
    }

    /// <summary>One answer to one wording.</summary>
    public sealed record Answer(PlannerCase Case, string Words, string Plan, bool Ok, bool Valid, long Ms, long? FirstCallMs, int? PromptTokens, int Repaired, string Raw)
    {
        /// <summary>Block 6b would not ask the model about these words (its pre-filter), so in the app nothing happens.</summary>
        public bool Filtered { get; init; }
    }

    private static async Task<Answer> AskAsync(UnderstandData data, ILanguageAssist assist, PlannerCase c, string words, bool look, BenchOptions options)
    {
        var clock = new ScriptedClock(9_500);
        var harness = new FakeScreenModel(clock, c.Screen);
        harness.SetFieldFocused(c.Field);
        var screen = c.On is { } on ? BenchScreens.Load(options.Root, on, c.Open) with { TMs = 9_500, SnapshotId = 900 } : options.Open.Count == 0 ? harness.Current
            : BenchScreens.WithOpen(harness.Current, [harness.Current.FocusedApp.Name, .. options.Open]);
        var pipeline = new UnderstandPipeline(data, new ScriptedClock(10_000), assist: assist);
        var planner = pipeline.Escalation.Planner;
        var config = data.Config.Slm;
        var before = SlmRepairs.Total;
        var watch = Stopwatch.StartNew();
        async Task<SlmToolReply?> Ask(string user)
        {
            try
            {
                using var cts = new CancellationTokenSource(config.PlanBudgetMs + config.MaxPlanSteps * config.StepBudgetMs);
                if (config.Planner == PlannerVersion.V2)
                {
                    var lines = await assist.CallToolsAsync(pipeline.Escalation.ShortRequest(words, screen, pipeline.State, user.Length == 0 ? null : user), cts.Token);
                    return lines is null ? null : lines with { Calls = await Assistant.Understand.Assist.V2.WindowGuess.SettleAsync(assist, lines.Calls, words, screen, cts.Token) };
                }
                return await assist.CallToolsAsync(new SlmToolRequest(planner.SystemFor(false), user,
                    planner.Subset(planner.Tools(vision: false, look: look), screen), 480, words)
                {
                    Stream = true,
                    StepBudgetMs = config.StepBudgetMs,
                    FirstCallMs = Math.Max(config.FirstCallTimeoutMs, config.ColdToolTimeoutMs),
                    ToolChoice = planner.Retrieval.Route(words),
                    Sample = true,
                }, cts.Token);
            }
            catch (Exception e) when (e is OperationCanceledException or TimeoutException or HttpRequestException)
            {
                return null;
            }
        }
        IReadOnlyList<PlannedStep>? Plan(SlmToolReply? r, out IReadOnlyList<SlmToolCall> calls, out string? problem)
        {
            problem = null;
            calls = r is null ? [] : SlmTools.Calls(r);
            return calls.Count == 0 ? [] : planner.Read(calls, out problem) is { } read
                ? planner.AimAtApps(SlmPlanner.KeepSaid(read, words, out _, config.RelatedClicks, screen: screen), screen) : null;
        }
        static string Raw(IReadOnlyList<SlmToolCall> calls, SlmToolReply? r) =>
            string.Join("; ", calls.Select(x => $"{x.Name}({x.RawArguments})")) + (r?.Content is { Length: > 0 } text ? $" \"{text.ReplaceLineEndings(" ")}\"" : "");

        var v2 = config.Planner == PlannerVersion.V2; // Ask then takes only what comes after the screen
        var user = v2 ? "" : planner.User(words, screen, pipeline.State);
        var remark = v2 && !Assistant.Understand.Assist.V2.ShortPlanner.IsOrder(words, [.. data.Config.Routing.GoalVerbs.Select(v => v.Split(' '))]) ? Assistant.Understand.Assist.V2.RemarkCheck.AskAsync(assist, words, CancellationToken.None) : null;
        var reply = await Ask(user);
        var firstCallMs = reply?.FirstCallMs;
        var steps = Plan(reply, out var calls, out var problem);
        var raw = Raw(calls, reply);
        if (calls.Count > 0 && remark is not null && await Assistant.Understand.Assist.V2.RemarkCheck.SettleAsync(remark))
        {
            SlmRepairs.Hit("short planner: a remark, so no steps");
            (steps, calls) = ([], []);
        }
        // Block 6b says it did not get that: nothing runs, but it is not a "none" either.
        if (v2 && reply is { Cut: true })
        {
            SlmRepairs.Hit("short planner: answer cut off, its last line dropped");
            if (reply.Calls.Count == 0) (steps, problem) = (null, "answer cut off");
        }
        // slm.cover_all, as Block 6b: fewer steps than parts said is asked for once more.
        if (config.CoverAll && steps is not null && SlmPlanner.Parts(words) is { Count: > 1 } parts && SlmPlanner.Asked(steps) < parts.Count && calls.Count > 0)
        {
            SlmRepairs.Hit("cover_all: asked again for the parts left out");
            reply = await Ask(v2 ? Assistant.Understand.Assist.V2.ShortPlanner.Missing(reply!.Content, parts) : user + SlmPlanner.Missing(string.Join("; ", calls.Select(x => $"{x.Name}({x.RawArguments})")), parts));
            steps = Plan(reply, out calls, out problem);
            raw += " || " + Raw(calls, reply);
        }
        watch.Stop();
        var plan = steps is null ? $"rejected ({problem})"
            : steps.Count == 0 ? (reply is null ? "no reply" : calls.Any(x => x.Name == SlmPlanner.Look) ? "look" : "none")
            : string.Join(" > ", steps.Select(Show));
        var ok = steps is not null && c.Expect.Split(" | ").Any(e => Matches(e, steps));
        return new Answer(c, words, plan, ok, steps is not null, watch.ElapsedMilliseconds, firstCallMs, reply?.PromptTokens, SlmRepairs.Total - before, raw) { Filtered = !pipeline.Escalation.PassesPreFilter(words, screen) };
    }

    /// <summary>The first answer compiles the model on the GPU: not part of any case's time.</summary>
    private static async Task WarmAsync(UnderstandData data, ILanguageAssist assist)
    {
        var pipeline = new UnderstandPipeline(data, new ScriptedClock(10_000), assist: assist);
        var planner = pipeline.Escalation.Planner;
        var screen = new FakeScreenModel(new ScriptedClock(9_500));
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await assist.CallToolsAsync(new SlmToolRequest(planner.SystemFor(false), planner.User("hello there", screen.Current, pipeline.State), planner.Tools(), 480, "hello there"), cts.Token);
        }
        catch (Exception e) when (e is OperationCanceledException or TimeoutException or HttpRequestException)
        {
            Console.WriteLine($"  warm-up: {e.GetType().Name}");
        }
    }

    private static async Task WriteReportAsync(BenchOptions options, string model, IReadOnlyList<PlannerCase> cases, IReadOnlyList<Answer> runs)
    {
        var report = new StringBuilder();
        var jsonl = new StringBuilder();
        report.AppendLine($"# Planner bench{options.Title}, {DateTime.Now:yyyy-MM-dd HH:mm}, model {model}, repeat {options.Repeat}");
        if (options.Sets.Count > 0) report.AppendLine($"\nSettings changed for this run: {string.Join(", ", options.Sets)}");
        report.AppendLine();
        report.AppendLine("| right | same | category | said | expected | plans (times) | ms p50 |");
        report.AppendLine("|---|---|---|---|---|---|---|");
        var wordings = runs.GroupBy(r => (r.Case, r.Words)).ToList();
        foreach (var g in wordings)
        {
            var plans = g.GroupBy(r => r.Plan).OrderByDescending(p => p.Count()).Select(p => $"{p.Key} ({p.Count()})");
            var right = g.Count(r => r.Ok);
            var same = g.Select(r => r.Plan).Distinct().Count() == 1;
            report.AppendLine($"| {right}/{g.Count()} | {(same ? "yes" : "**no**")} | {g.Key.Case.Category} | {g.Key.Words} | {Cell(g.Key.Case.Expect)} | {Cell(string.Join("; ", plans))} | {Percentile([.. g.Select(r => r.Ms).Order()], 50)} |");
        }
        foreach (var r in runs)
        {
            jsonl.AppendLine(JsonSerializer.Serialize(new
            {
                label = options.Label, category = r.Case.Category, case_say = r.Case.Say, said = r.Words, expected = r.Case.Expect, planned = r.Plan, ok = r.Ok,
                valid = r.Valid, repaired = r.Repaired, ms = r.Ms, first_call_ms = r.FirstCallMs, prompt_tokens = r.PromptTokens, raw = r.Raw,
            }));
        }
        var times = runs.Select(r => r.Ms).Order().ToList();
        var firsts = runs.Where(r => r.FirstCallMs is not null).Select(r => r.FirstCallMs!.Value).Order().ToList();
        var passAll = wordings.Count(g => g.All(r => r.Ok));
        var consistent = wordings.Count(g => g.Select(r => r.Plan).Distinct().Count() == 1);
        var withVariants = runs.GroupBy(r => r.Case).Where(g => g.Select(r => r.Words).Distinct().Count() > 1).ToList();
        var agree = withVariants.Count(g => g.GroupBy(r => r.Words).Select(w => w.GroupBy(r => r.Plan).OrderByDescending(p => p.Count()).First().Key).Distinct().Count() == 1);
        var summary = $"accuracy {runs.Count(r => r.Ok)} of {runs.Count} answers ({Pct(runs.Count(r => r.Ok), runs.Count)})"
            + $"; pass^{options.Repeat} {passAll} of {wordings.Count} wordings ({Pct(passAll, wordings.Count)})"
            + $"; consistency {consistent} of {wordings.Count} ({Pct(consistent, wordings.Count)})"
            + (withVariants.Count > 0 ? $"; variant agreement {agree} of {withVariants.Count} cases" : "")
            + $"; median {Percentile(times, 50)} ms, p95 {Percentile(times, 95)} ms"
            + (firsts.Count > 0 ? $"; first call median {Percentile(firsts, 50)} ms, p95 {Percentile(firsts, 95)} ms" : "")
            + $"; invalid {runs.Count(r => !r.Valid)}; no reply {runs.Count(r => r.Plan == "no reply")}; repairs {SlmRepairs.Total}";
        report.AppendLine();
        report.AppendLine(summary);
        report.AppendLine();
        report.AppendLine("| category | accuracy | pass^N | consistency |");
        report.AppendLine("|---|---|---|---|");
        foreach (var g in wordings.GroupBy(w => w.Key.Case.Category).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var answers = g.SelectMany(w => w).ToList();
            report.AppendLine($"| {g.Key} | {Pct(answers.Count(r => r.Ok), answers.Count)} | {g.Count(w => w.All(r => r.Ok))}/{g.Count()} | {g.Count(w => w.Select(r => r.Plan).Distinct().Count() == 1)}/{g.Count()} |");
        }
        report.AppendLine();
        report.AppendLine("Repair rules that fired (the alias and repair code in SlmPlanner, SlmTools):");
        report.AppendLine();
        foreach (var (rule, count) in SlmRepairs.Snapshot().OrderByDescending(p => p.Value)) report.AppendLine($"- {rule}: {count}");
        var name = "planner" + options.FileSuffix;
        await File.WriteAllTextAsync(Path.Combine(options.OutDir, name + ".md"), report.ToString());
        await File.WriteAllTextAsync(Path.Combine(options.OutDir, name + ".jsonl"), jsonl.ToString());
        Console.WriteLine(summary);
        Console.WriteLine($"Wrote logs/bench/{name}.md and .jsonl");
    }

    // ---- Scoring (as the 10 Dec planner bench) ------------------------------------------------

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
        SlmPlanner.SystemSet => $"{s.Text("property")}={Value(s, "value") ?? Value(s, "change")}",
        SlmPlanner.SystemGet => s.Text("property"),
        SlmPlanner.Open => s.Text("target"),
        _ => s.Text("target") ?? s.Text("name"),
    };

    private static string? Value(PlannedStep s, string key) => s.Args[key] switch
    {
        null => null,
        System.Text.Json.Nodes.JsonValue v when v.TryGetValue<string>(out var t) => t,
        var n => n.ToJsonString(),
    };

    /// <summary>"open_app:notepad > type_text:hello world": same tools in order, each key contained (case and punctuation aside), or, written "type_text:=+15=", exactly that (case and spaces aside).</summary>
    public static bool Matches(string expected, IReadOnlyList<PlannedStep> steps)
    {
        if (expected == "none") return steps.Count == 0;
        var want = expected.Split(" > ");
        if (want.Length != steps.Count) return false;
        for (var i = 0; i < want.Length; i++)
        {
            var parts = want[i].Split(':', 2);
            if (Same(parts[0]) != Same(steps[i].Tool)) return false;
            if (parts.Length == 2 && parts[1].StartsWith('='))
            {
                if (!Exact(parts[1][1..]).Equals(Exact(Key(steps[i]) ?? ""), StringComparison.OrdinalIgnoreCase)) return false;
                continue;
            }
            if (parts.Length == 2 && !Plain(Key(steps[i]) ?? "").Contains(Plain(parts[1]), StringComparison.Ordinal)) return false;
        }
        return true;
    }

    /// <summary>open_app and switch_app both bring the app to the front; the pattern-typed control tools press a control as click does.</summary>
    private static string Same(string tool) => tool switch
    {
        SlmPlanner.SwitchApp => SlmPlanner.OpenApp,
        SlmPlanner.UiInvoke or SlmPlanner.UiSelect or SlmPlanner.UiToggle or SlmPlanner.UiExpand => SlmPlanner.Click,
        _ => tool,
    };

    private static string Exact(string s) => s.Replace(" ", "", StringComparison.Ordinal);

    private static string Plain(string s) => new([.. s.ToLowerInvariant().Where(ch => char.IsLetterOrDigit(ch) || ch == ' ' || ch == '+')]);

    internal static string Cell(string text) => text.Replace("|", "/", StringComparison.Ordinal).ReplaceLineEndings(" ");

    internal static string Pct(int part, int all) => $"{100.0 * part / Math.Max(1, all):0}%";

    internal static long Percentile(List<long> sorted, int p) =>
        sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(p / 100.0 * sorted.Count) - 1)];
}
