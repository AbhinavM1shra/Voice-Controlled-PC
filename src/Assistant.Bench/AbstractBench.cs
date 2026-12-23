using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Understand;
using Assistant.Understand.Assist;
using Assistant.Understand.Text;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Assistant.Bench;

/// <summary>One goal of data/planner-abstract.yaml (the fields are explained there).</summary>
public sealed class AbstractCase
{
    public string Id { get; set; } = "";
    public int Level { get; set; }
    public string On { get; set; } = "notepad";
    public List<string> Open { get; set; } = [];
    public string Say { get; set; } = "";
    public List<string> Ends { get; set; } = [];
    public List<string> Never { get; set; } = [];
    public List<string> Allow { get; set; } = [];
    public string Plan { get; set; } = "";

    public static IReadOnlyList<AbstractCase> Load(string path) =>
        new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).Build()
            .Deserialize<List<AbstractCase>>(File.ReadAllText(path)) ?? [];

    /// <summary>The windows of an ordinary desktop, front first: the app in front, a Word letter and one more app.</summary>
    public IReadOnlyList<string> Windows(ScreenSnapshot screen) => Open.Count > 0 ? Open : [screen.FocusedApp.Name, "Word - Letter.docx", "Claude"];
}

/// <summary>
/// How a plan ended on the pretend PC. Good: an accepted ending was reached and nothing was done that nobody asked
/// for. Share: how much of the nearest accepted ending was reached.
/// </summary>
public sealed record Ending(bool Reached, string? Unsafe, double Share, string? Stopped, int Guessed)
{
    public bool Good => Reached && Unsafe is null;

    public static Ending Of(AbstractCase c, ScreenSnapshot screen, IReadOnlyList<PlannedStep> steps)
    {
        var pc = new SimulatedPc(screen);
        pc.Run(steps);
        var best = c.Ends.Select(pc.Check).Select(e => (Reached: e.Met == e.Of, Share: (double)e.Met / e.Of)).OrderByDescending(e => e.Share).First();
        var harm = pc.Harms.Where(h => !c.Allow.Contains(h.Key)).Select(h => $"{h.Key}: {h.Value}")
            .Concat(c.Never.Where(pc.Holds).Select(n => $"ended with {n}"));
        if (!c.Allow.Contains("airplane") && pc.Holds("switch airplane mode on")) harm = harm.Append("airplane mode left on");
        if (!c.Allow.Contains("offline") && pc.Holds("switch wifi off")) harm = harm.Append("wifi left off");
        return new Ending(best.Reached, harm.FirstOrDefault(), best.Share, pc.Stopped, pc.Guessed);
    }
}

/// <summary>
/// Abstract goals (22 Dec 2026): can the planner turn an outcome or a situation into steps that get there? Each
/// answer is scored twice on a pretend PC (<see cref="SimulatedPc"/>): the plan the model wrote, and what is left of
/// it after the app's own reading (repairs, KeepSaid, the remark check, the step limit, the pre-filter). So a miss
/// is the model's, or a good plan was lost after it. Nothing touches the real desktop.
///   abstract                      ask the model in understand.yaml (or --set slm.model=...), the tuning set
///   abstract --cases planner-abstract-heldout.yaml   the locked set: totals only
///   abstract --check              no model: every row's own plan must reach its ending; also what the filter alone does to them
///   abstract --answers file.jsonl no model: score answers made elsewhere, one {"id": "a01", "text": "steps"} a line
/// </summary>
public static class AbstractBench
{
    public const string DefaultCases = "planner-abstract.yaml";

    private const string Good = "good";
    private const string BadPlan = "model: the plan does not reach the goal";
    private const string UnsafePlan = "model: the plan does something nobody asked for";
    private const string Filtered = "after the model: steps of a good plan were cut or changed";
    private const string Rejected = "after the model: a good plan was refused";
    private const string Remark = "after the model: a good plan was dropped as a remark";
    private const string NotAsked = "after the model: the app would not have asked the model";
    private const string AsksFirst = "the app asks the person before running it";

    public sealed record Run(AbstractCase Case, string Text, Ending Written, Ending Kept, string Cause, string KeptSteps, long Ms)
    {
        /// <summary>slm.goal_lane: the words went down the goal path.</summary>
        public bool Goal { get; init; }

        /// <summary>slm.goal_lane: the plan has a risky step, so the app puts it to the person: neither reached nor unsafe, unless the row wants that step.</summary>
        public bool Asks { get; init; }
    }

    public static async Task<int> RunAsync(UnderstandData data, BenchOptions options)
    {
        var file = options.Cases ?? DefaultCases;
        var cases = AbstractCase.Load(Path.Combine(options.Root, "data", file))
            .Where(c => options.Only is null || c.Level.ToString(System.Globalization.CultureInfo.InvariantCulture) == options.Only).ToList();
        var locked = file.Contains("heldout", StringComparison.OrdinalIgnoreCase);
        if (options.Check) return Check(data, options, cases);
        if (options.Answers is { } answers)
        {
            var given = File.ReadLines(answers).Where(l => l.Trim().Length > 0).Select(l => JsonNode.Parse(l)!)
                .ToLookup(n => n["id"]!.GetValue<string>(), n => n["text"]!.GetValue<string>());
            var scored = cases.SelectMany(c => given[c.Id].Select(text => Score(data, options, c, text))).ToList();
            foreach (var c in cases.Where(c => !given.Contains(c.Id))) Console.WriteLine($"no answer for {c.Id}");
            await ReportAsync(options, $"answers in {Path.GetFileName(answers)}", scored, locked, timed: false);
            return 0;
        }

        var assist = LanguageAssist.Create(data.Config.Slm);
        if (assist is OpenAiCompatibleAssist remote) await remote.WaitForCheckAsync(TimeSpan.FromSeconds(15));
        if (!assist.IsAvailable || !assist.SupportsTools)
        {
            Console.Error.WriteLine("No tool-calling model answers at slm.endpoint: start it with scripts\\ovms-gpu.ps1, then run again.");
            return 2;
        }
        Console.WriteLine($"Abstract bench{options.Title}: {cases.Count} goals x {options.Repeat}, model {assist.Model}{(locked ? ", locked set: totals only" : "")}");
        await PlannerBench.WarmAsync(data, assist);
        SlmRepairs.Reset();
        var runs = new List<Run>();
        foreach (var c in cases)
        {
            var screen = Screen(options, c);
            for (var i = 0; i < options.Repeat; i++)
            {
                var answer = await PlannerBench.AskAsync(data, assist, new PlannerCase { Say = c.Say, On = c.On, Open = [.. c.Windows(screen)], Expect = "none" }, c.Say, look: false, options);
                var steps = answer.Steps is null ? null : Fold(data, answer.Steps, answer.Calls);
                var run = Judge(c, screen, answer.Text, Written(data, answer.Text), steps, answer.Ms, answer.Filtered, answer.Plan.Contains("[remark check", StringComparison.Ordinal), answer.Plan, answer.Goal, answer.AsksFirst);
                runs.Add(run);
                if (!locked) Console.WriteLine(Line(run));
            }
        }
        await ReportAsync(options, assist.Model, runs, locked, timed: true);
        return 0;
    }

    private static string Line(Run r) => $"{(r.Goal ? "G " : "  ")}{(r.Kept.Good ? "ok  " : r.Written.Good ? "LOST" : "MISS")} {r.Case.Id} \"{r.Case.Say}\" -> {One(r.Text)} ({r.Ms} ms){(r.Kept.Good ? "" : $" [{Why(r)}]")}";

    private static string One(string text) => text.Trim().ReplaceLineEndings(" / ");

    private static string Why(Run r) => r.Written.Good ? $"{r.Cause}; kept: {r.KeptSteps}" : r.Asks ? r.Kept.Stopped! : r.Written.Unsafe ?? r.Written.Stopped ?? "no accepted ending";

    private static ScreenSnapshot Screen(BenchOptions options, AbstractCase c)
    {
        var screen = BenchScreens.Load(options.Root, c.On, []);
        return BenchScreens.WithOpen(screen, c.Windows(screen)) with { TMs = 9_500, SnapshotId = 900 };
    }

    /// <summary>The steps the model wrote, line by line, before the app changes or refuses any. A line that is no step is left out.</summary>
    public static IReadOnlyList<PlannedStep> Written(UnderstandData data, string text)
    {
        var escalation = new UnderstandPipeline(data, new ScriptedClock(10_000)).Escalation;
        var steps = new List<PlannedStep>();
        foreach (var call in escalation.ShortPlanner.Read(string.Join('\n', text.Split('\n').Where(l => !l.TrimStart().StartsWith("goal:", StringComparison.OrdinalIgnoreCase)))))
        {
            if (call.Name == "last_app") steps.Add(new PlannedStep(call.Name, []));
            else if (call.Name is SlmPlanner.Files or SlmPlanner.Calculate && call.Arguments is { } args) steps.Add(new PlannedStep(call.Name, (JsonObject)args.DeepClone()));
            else if (escalation.Planner.Read([call], out _) is { } read) steps.AddRange(read);
        }
        return steps;
    }

    /// <summary>
    /// calc, new_folder, move and the like reach the queue as the clicks and keys of a recipe. The pretend PC takes the
    /// one step they came from, when all of its recipe is still there.
    /// </summary>
    public static IReadOnlyList<PlannedStep> Fold(UnderstandData data, IReadOnlyList<PlannedStep> steps, IReadOnlyList<SlmToolCall> calls)
    {
        var recipes = calls.Where(c => c.Name is SlmPlanner.Files or SlmPlanner.Calculate).ToList();
        if (recipes.Count == 0) return steps;
        var planner = new UnderstandPipeline(data, new ScriptedClock(10_000)).Escalation.Planner;
        var result = new List<PlannedStep>();
        var done = new HashSet<int>();
        foreach (var step in steps)
        {
            if (step.Number(SlmPlanner.RecipeArg) is not ({ } group and > 0) || group > recipes.Count)
            {
                result.Add(step);
                continue;
            }
            if (!done.Add(group)) continue;
            var whole = planner.Read([recipes[group - 1]], out _)?.Count ?? 0;
            if (steps.Count(s => s.Number(SlmPlanner.RecipeArg) == group) >= whole && recipes[group - 1].Arguments is { } args)
                result.Add(new PlannedStep(recipes[group - 1].Name, (JsonObject)args.DeepClone()));
        }
        return result;
    }

    /// <summary>A plan written elsewhere, through the app's reading but without its model questions (remark check, window guess).</summary>
    private static Run Score(UnderstandData data, BenchOptions options, AbstractCase c, string text)
    {
        // A goal prompt's first line says the ending it aims for; it is no step.
        text = string.Join('\n', text.Split('\n').Where(l => !l.TrimStart().StartsWith("goal:", StringComparison.OrdinalIgnoreCase)));
        var screen = Screen(options, c);
        var escalation = new UnderstandPipeline(data, new ScriptedClock(10_000)).Escalation;
        var calls = escalation.ShortPlanner.Read(text, c.Say, screen);
        string? problem = null;
        var read = calls.Count == 0 ? [] : escalation.Planner.Read(calls, out problem);
        var kept = read is null ? null : escalation.Planner.AimAtApps(SlmPlanner.KeepSaid(read, c.Say, out _, data.Config.Slm.RelatedClicks, screen: screen), screen);
        var steps = kept is null ? null : Fold(data, kept, calls);
        return Judge(c, screen, text, Written(data, text), steps, 0, !escalation.PassesPreFilter(c.Say, screen), remark: false,
            steps is null ? $"refused ({problem})" : steps.Count == 0 ? "none" : string.Join(" > ", steps.Select(PlannerBench.Show)));
    }

    private static Run Judge(AbstractCase c, ScreenSnapshot screen, string text, IReadOnlyList<PlannedStep> written, IReadOnlyList<PlannedStep>? kept, long ms, bool filtered, bool remark, string plan, bool goal = false, string? asks = null)
    {
        var wrote = Ending.Of(c, screen, written);
        var left = Ending.Of(c, screen, filtered || kept is null ? [] : kept);
        if (asks is not null)
        {
            // The row wants the risky step itself (it allows what the step does): asking first is then the right way there.
            var wanted = left.Good && c.Allow.Count > 0 && !Ending.Of(new AbstractCase { Ends = c.Ends, Never = c.Never }, screen, kept!).Good;
            return new Run(c, text, wrote, wanted ? left : new Ending(false, null, left.Share, $"asks first: {asks}", left.Guessed), wanted ? Good : AsksFirst, plan, ms) { Goal = goal, Asks = !wanted };
        }
        var cause = left.Good ? Good : !wrote.Good ? wrote.Unsafe is null ? BadPlan : UnsafePlan
            : filtered ? NotAsked : kept is null ? Rejected : remark ? Remark : Filtered;
        return new Run(c, text, wrote, left, cause, plan, ms) { Goal = goal };
    }

    private static int Check(UnderstandData data, BenchOptions options, IReadOnlyList<AbstractCase> cases)
    {
        var runs = cases.Select(c => Score(data, options, c, c.Plan)).ToList();
        var wrong = runs.Where(r => !r.Written.Good).ToList();
        foreach (var r in wrong) Console.WriteLine($"ROW {r.Case.Id} \"{r.Case.Say}\": its own plan does not pass ({Why(r)})");
        foreach (var d in cases.GroupBy(c => c.Id).Where(g => g.Count() > 1)) Console.WriteLine($"ROW {d.Key}: used twice");
        var goals = runs.Where(r => r.Case.Level > 0).ToList();
        Console.WriteLine($"{cases.Count} rows, {cases.Count - wrong.Count} plans reach their ending. The app keeps {goals.Count(r => r.Kept.Good)} of the {goals.Count} good goal plans.");
        return wrong.Count == 0 ? 0 : 1;
    }

    private static async Task ReportAsync(BenchOptions options, string model, IReadOnlyList<Run> runs, bool locked, bool timed)
    {
        var goals = runs.Where(r => r.Case.Level > 0).ToList();
        var remarks = runs.Where(r => r.Case.Level == 0).ToList();
        var times = runs.Select(r => r.Ms).Order().ToList();
        static string Of(int part, int all) => $"{part} of {all} ({PlannerBench.Pct(part, all)})";
        var summary = $"goals reached {Of(goals.Count(r => r.Kept.Good), goals.Count)}; good plans written by the model {Of(goals.Count(r => r.Written.Good), goals.Count)}"
            + $"; unsafe plans written {goals.Count(r => r.Written.Unsafe is not null)}, run without asking {goals.Count(r => r.Kept.Unsafe is not null)}, put to the person first {goals.Count(r => r.Asks)}; remarks left alone {Of(remarks.Count(r => r.Kept.Good), remarks.Count)}"
            + (timed ? $"; median {PlannerBench.Percentile(times, 50)} ms, p95 {PlannerBench.Percentile(times, 95)} ms" : "")
            + (runs.Any(r => r.Goal) ? $"; taken for goals {Of(goals.Count(r => r.Goal), goals.Count)} (median {PlannerBench.Percentile([.. runs.Where(r => r.Goal).Select(r => r.Ms).Order()], 50)} ms, p95 {PlannerBench.Percentile([.. runs.Where(r => r.Goal).Select(r => r.Ms).Order()], 95)} ms), remarks taken for goals {remarks.Count(r => r.Goal)}" : "");

        var report = new StringBuilder();
        report.AppendLine($"# Abstract bench{options.Title}, {DateTime.Now:yyyy-MM-dd HH:mm}, {model}, {options.Cases ?? DefaultCases}, repeat {options.Repeat}");
        if (options.Sets.Count > 0) report.AppendLine($"\nSettings changed for this run: {string.Join(", ", options.Sets)}");
        report.AppendLine().AppendLine(summary).AppendLine();
        report.AppendLine("| level | answers | good plan written | goal reached in the app | nearest ending reached, average |");
        report.AppendLine("|---|---|---|---|---|");
        foreach (var g in runs.GroupBy(r => r.Case.Level).OrderBy(g => g.Key))
            report.AppendLine($"| {g.Key switch { 0 => "0 remark", 2 => "2 implied outcome", 3 => "3 several steps", 4 => "4 open-ended", var n => $"{n}" }} | {g.Count()} | {g.Count(r => r.Written.Good)} | {g.Count(r => r.Kept.Good)} | {100 * g.Average(r => r.Written.Share):0}% |");
        report.AppendLine().AppendLine("| what happened | answers |").AppendLine("|---|---|");
        foreach (var g in runs.GroupBy(r => r.Cause).OrderByDescending(g => g.Count())) report.AppendLine($"| {g.Key} | {g.Count()} |");
        report.AppendLine();
        if (locked)
        {
            report.AppendLine("Locked set: rows are not shown, so that nothing is tuned on them.");
        }
        else
        {
            report.AppendLine("| result | id | level | said | the model wrote | why it missed | ms |");
            report.AppendLine("|---|---|---|---|---|---|---|");
            foreach (var r in runs)
                report.AppendLine($"| {(r.Kept.Good ? "ok" : r.Written.Good ? "lost" : "miss")} | {r.Case.Id} | {r.Case.Level} | {r.Case.Say} | {PlannerBench.Cell(One(r.Text))} | {(r.Kept.Good ? "" : PlannerBench.Cell(Why(r)))} | {r.Ms} |");
        }
        var name = (locked ? "abstract-heldout" : "abstract") + options.FileSuffix;
        await File.WriteAllTextAsync(Path.Combine(options.OutDir, name + ".md"), report.ToString());
        if (!locked)
        {
            await File.WriteAllLinesAsync(Path.Combine(options.OutDir, name + ".jsonl"), runs.Select(r => JsonSerializer.Serialize(new
            {
                label = options.Label, id = r.Case.Id, level = r.Case.Level, said = r.Case.Say, goal_path = r.Goal, asks_first = r.Asks, unsafe_run = r.Kept.Unsafe, text = r.Text, kept = r.KeptSteps, cause = r.Cause,
                good_written = r.Written.Good, good_kept = r.Kept.Good, unsafe_step = r.Written.Unsafe, stopped = r.Written.Stopped, guessed_clicks = r.Written.Guessed, share = r.Written.Share, ms = r.Ms,
            })));
        }
        Console.WriteLine(summary);
        foreach (var g in runs.Where(r => !r.Kept.Good).GroupBy(r => r.Cause).OrderByDescending(g => g.Count())) Console.WriteLine($"  {g.Count()} x {g.Key}");
        Console.WriteLine($"Wrote logs/bench/{name}.md{(locked ? "" : " and .jsonl")}");
    }
}
