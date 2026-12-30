using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
using Assistant.Act.Platform.Windows;
using Assistant.Act.Safety;
using Assistant.Contracts;
using Assistant.Understand;
using Assistant.Understand.Assist;
using Assistant.Voice;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Assistant.Bench;

/// <summary>
/// The desktop benches (Phase 0, 10 Dec 2026; goals and --repeat, 17 Dec 2026). Each case of the
/// bench file is set up (the bench's own Notepad, Calculator and File Explorer windows, volume,
/// brightness), its words go through the real pipeline as Assistant.Voice builds it (Part 2 with
/// block 6b's model and its vision on demand, Block 8, Blocks 9 + 10, the plan's step queue), each
/// Block 9 question is answered (yes unless the case says no), and the end state is read back from
/// Windows itself. Volume, brightness, dark mode and night light are put back afterwards, every
/// window the bench opened is closed (Notepad's scratch tab with Don't save), and no window that was
/// open before is touched. With --repeat n each case runs n times: how often the same words reach
/// the same end state by the same actions.
/// </summary>
public static class DesktopBench
{
    public static async Task<int> RunAsync(UnderstandData baseData, BenchOptions options, string file)
    {
        var mode = Path.GetFileNameWithoutExtension(file);
        var cases = BenchCase.Load(Path.Combine(options.Root, "data", file))
            .Where(c => options.Only is null || c.Category.Equals(options.Only, StringComparison.OrdinalIgnoreCase)).ToList();

        var clock = new SystemClock();
        var apps = AppIndex.Scan();
        var data = baseData.WithApps(apps.Spoken);
        var assist = LanguageAssist.Create(data.Config.Slm);
        if (assist is OpenAiCompatibleAssist remote) await remote.WaitForCheckAsync(TimeSpan.FromSeconds(15));
        using var windows = new WindowsPlatform();
        var screen = new LiveScreenModel(windows, clock);
        var capabilities = Act.Capabilities.WindowsCapabilities.Create(windows.Platform.Input);
        using var executor = new Executor(new SafetyGate(new SafetyOptions { RiskWords = data.Config.RiskWords }),
            HandlerSet.Create(windows.Platform with
            {
                CheckKeys = data.Config.Act.CheckKeys, Watch = data.Config.Act.CheckPicture ? windows.Platform.Watch : null,
            }, apps.Apps, capabilities), screen, clock);
        using var bus = new IntentBus(executor, clock);
        var pipeline = new UnderstandPipeline(data, clock, new Sequence(bus.NextId), assist: assist);
        pipeline.DefaultBrowser = Act.Platform.Windows.DefaultBrowser.Name;
        // The website in front, as the app knows it.
        pipeline.Site = _ => windows.Platform.Windows.Foreground() is var front && Understand.Dictation.Formatting.DictationMode.Browsers.Contains(windows.Platform.Windows.ProcessName(windows.Platform.Windows.ProcessIdOf(front)))
            ? Understand.Dictation.Formatting.DictationMode.HostOf(windows.Platform.Tree.PageAddress(front)) : null;
        var status = new Act.Capabilities.SystemStatus(capabilities);
        status.Refresh();
        pipeline.Escalation.SystemStatus = status.Line;
        pipeline.Escalation.Search = screen;
        // slm.plan_cache: in memory for the run (never the person's own cache file), so repeats show what it does.
        pipeline.Escalation.Plans = new PlanCache();
        // Vision as the app has it (Qwen3.5 on demand): the window with its numbers, and OCR.
        var (ocr, _) = await Perception.ScreenTextReaders.BestAsync(CancellationToken.None);
        var eyes = new BenchEyes(data, screen, windows, ocr, new Perception.MarkedCapture());
        pipeline.Escalation.Look = eyes.LookAsync;
        if (ocr is not null) pipeline.Escalation.ReadText = eyes.ReadTextAsync;
        var slmLog = new List<string>();
        pipeline.Escalation.Log += message =>
        {
            lock (slmLog) slmLog.Add(message);
            Console.WriteLine($"    (6b: {message})");
        };

        using var desk = new Desk(windows.Platform, Path.Combine(options.OutDir, Desk.ScratchName + ".txt"));
        var model = assist.IsAvailable ? $"{assist.Model}{(assist.SupportsTools ? "" : " (no tools)")}" : "none answering (grammar only)";
        Console.WriteLine($"{mode}{options.Title}: {cases.Count} cases x {options.Repeat}, model {model}, vision {pipeline.Escalation.VisionMode}, {apps.Count} apps indexed");

        var savedVolume = MasterVolume.Read();
        var savedBrightness = ScreenBrightness.ReadAwake();
        var savedDark = DarkMode.Read();

        Console.WriteLine($"  saved: volume {savedVolume.Level:0.00}{(savedVolume.Muted ? " muted" : "")}, brightness {savedBrightness?.ToString(CultureInfo.InvariantCulture) ?? "none"}");

        var rows = new List<Row>();
        var cleanupProblems = new List<string>();
        try
        {
            if (assist.IsAvailable && assist.SupportsTools)
            {
                // The first answer compiles the model on the GPU: not part of any case's time.
                var warm = screen.CaptureFocus();
                var planner = pipeline.Escalation.Planner;
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                    await assist.CallToolsAsync(new SlmToolRequest(planner.System, planner.User("hello there", warm, pipeline.State), planner.Tools(), 480, "hello there"), cts.Token);
                }
                catch (Exception e) when (e is OperationCanceledException or TimeoutException or HttpRequestException)
                {
                    Console.WriteLine($"  warm-up: {e.GetType().Name}");
                }
            }
            var runner = new Runner(pipeline, bus, screen, desk, clock, windows.Platform, data.Config.Act.WaitUntilStill);
            foreach (var c in cases)
            {
                for (var attempt = 1; attempt <= options.Repeat; attempt++)
                {
                    Console.WriteLine($"[{c.Category}] \"{c.Say}\" #{attempt}  expect {c.Check}");
                    lock (slmLog) slmLog.Clear();
                    Row row;
                    try
                    {
                        row = await runner.RunAsync(c);
                    }
                    catch (Exception e)
                    {
                        row = new Row(c, false, $"bench error: {e.GetType().Name}: {e.Message}", null, [], 0, Skipped: false);
                    }
                    lock (slmLog) row = row with { Slm = [.. slmLog], Attempt = attempt };
                    rows.Add(row);
                    Console.WriteLine($"  -> {(row.Skipped ? "SKIPPED" : row.Ok ? "ok" : "MISS")}: {row.Observed}{(row.Ms is { } ms ? $" ({ms} ms)" : "")}");
                    cleanupProblems.AddRange(await desk.CloseAllAsync());
                    if (row.Skipped) break;
                }
            }
        }
        finally
        {
            cleanupProblems.AddRange(await desk.CloseAllAsync());
            // A Notepad the pipeline closed keeps the scratch tab in Notepad's restored session: open it
            // once more and close that tab properly, so the person's next Notepad does not show it.
            if (!desk.OpenBefore("notepad"))
            {
                try
                {
                    await desk.OpenNotepadAsync();
                }
                catch (InvalidOperationException e)
                {
                    cleanupProblems.Add(e.Message);
                }
                cleanupProblems.AddRange(await desk.CloseAllAsync());
            }
            MasterVolume.Set(savedVolume.Level, savedVolume.Muted);
            if (savedBrightness is { } b) ScreenBrightness.Set(b);
            if (DarkMode.Read() != savedDark) DarkMode.Set(savedDark.Apps, savedDark.System);
            if (!await desk.RestoreNightLightAsync()) cleanupProblems.Add("night light was not put back");
            var nowVolume = MasterVolume.Read();
            Console.WriteLine($"  restored: volume {nowVolume.Level:0.00}{(nowVolume.Muted ? " muted" : "")}, brightness {ScreenBrightness.Read()?.ToString(CultureInfo.InvariantCulture) ?? "none"}, dark mode {DarkMode.Read()}");
            ScreenBrightness.Release();
            foreach (var w in desk.OtherNewWindows()) cleanupProblems.Add($"left open (not a bench app, not touched): {w.ProcessName} \"{w.Title}\"");
        }

        await WriteReportAsync(options, mode, model, rows, cleanupProblems,
            $"Saved before the run: volume {savedVolume.Level:0.00}{(savedVolume.Muted ? " muted" : "")}, brightness {savedBrightness?.ToString(CultureInfo.InvariantCulture) ?? "none"}; put back after it.");
        return 0;
    }

    private static async Task WriteReportAsync(BenchOptions options, string mode, string model, IReadOnlyList<Row> rows, IReadOnlyList<string> cleanupProblems, string saved)
    {
        var report = new StringBuilder();
        var jsonl = new StringBuilder();
        report.AppendLine($"# {mode}{options.Title}, {DateTime.Now:yyyy-MM-dd HH:mm}, model {model}, repeat {options.Repeat}");
        if (options.Sets.Count > 0) report.AppendLine($"\nSettings changed for this run: {string.Join(", ", options.Sets)}");
        report.AppendLine();
        report.AppendLine("| ok | # | category | said | expected | observed | ms | actions |");
        report.AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (var r in rows)
        {
            report.AppendLine($"| {(r.Skipped ? "skipped" : r.Ok ? "yes" : "**no**")} | {r.Attempt} | {r.Case.Category} | {r.Case.Say} | {PlannerBench.Cell(r.Case.Check)} | {PlannerBench.Cell(r.Observed)} | {r.Ms?.ToString(CultureInfo.InvariantCulture) ?? "-"} | {PlannerBench.Cell(string.Join("; ", r.Actions))} |");
            jsonl.AppendLine(JsonSerializer.Serialize(new
            {
                label = options.Label, attempt = r.Attempt, category = r.Case.Category, said = r.Case.Say, expected = r.Case.Check, observed = r.Observed, ok = r.Ok, skipped = r.Skipped,
                ms = r.Ms, first_ms = r.FirstMs, actions = r.Actions, repairs = r.Repairs, slm = r.Slm, questions = r.Questions, reported = r.Reported, silent = !r.Ok && !r.Skipped && !r.Reported,
            }));
        }
        var run = rows.Where(r => !r.Skipped).ToList();
        var byCase = run.GroupBy(r => r.Case).ToList();
        var times = run.Where(r => r.Ok && r.Ms is not null).Select(r => r.Ms!.Value).Order().ToList();
        var firsts = run.Where(r => r.FirstMs is not null).Select(r => r.FirstMs!.Value).Order().ToList();
        var summary = $"{run.Count(r => r.Ok)} of {run.Count} runs right ({PlannerBench.Pct(run.Count(r => r.Ok), run.Count)})"
            + (options.Repeat > 1 ? $"; pass^{options.Repeat} {byCase.Count(g => g.All(r => r.Ok))} of {byCase.Count} cases"
                + $"; same end state every time {byCase.Count(g => g.Select(r => r.Ok).Distinct().Count() == 1)} of {byCase.Count}"
                + $"; same actions every time {byCase.Count(g => g.Select(r => Signature(r.Actions)).Distinct().Count() == 1)} of {byCase.Count}" : "")
            + (rows.Count(r => r.Skipped) is > 0 and var s ? $", {s} skipped" : "")
            + (times.Count > 0 ? $"; words to end state (right runs): median {PlannerBench.Percentile(times, 50)} ms, p95 {PlannerBench.Percentile(times, 95)} ms" : "")
            + (firsts.Count > 0 ? $"; words to first action: median {PlannerBench.Percentile(firsts, 50)} ms, p95 {PlannerBench.Percentile(firsts, 95)} ms" : "")
            + $"; repairs {run.Sum(r => r.Repairs)}"
            + $"; questions {run.Sum(r => r.Questions)} ({(double)run.Sum(r => r.Questions) / Math.Max(1, run.Count):0.00} per run)"
            + $"; silent failures {run.Count(r => !r.Ok && !r.Reported)}";
        report.AppendLine();
        report.AppendLine(summary);
        report.AppendLine();
        report.AppendLine("| category | right | of | % |");
        report.AppendLine("|---|---|---|---|");
        foreach (var g in run.GroupBy(r => r.Case.Category).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var right = g.Count(r => r.Ok);
            report.AppendLine($"| {g.Key} | {right} | {g.Count()} | {100.0 * right / g.Count():0} |");
        }
        report.AppendLine();
        report.AppendLine(saved);
        foreach (var p in cleanupProblems.Distinct()) report.AppendLine($"- cleanup: {p}");
        report.AppendLine("\nRepair rules that fired (SlmPlanner, SlmTools):\n");
        foreach (var (rule, count) in SlmRepairs.Snapshot().OrderByDescending(p => p.Value)) report.AppendLine($"- {rule}: {count}");
        var name = mode + options.FileSuffix;
        await File.WriteAllTextAsync(Path.Combine(options.OutDir, name + ".md"), report.ToString());
        await File.WriteAllTextAsync(Path.Combine(options.OutDir, name + ".jsonl"), jsonl.ToString());
        Console.WriteLine(summary);
        Console.WriteLine($"Wrote logs/bench/{name}.md and .jsonl");
    }

    /// <summary>The actions of a run without step numbers, for "same actions every time".</summary>
    private static string Signature(IEnumerable<string> actions) =>
        string.Join("; ", actions.Select(a => System.Text.RegularExpressions.Regex.Replace(a, @"\[\d+\]", "")));
}

/// <summary>One row of data/desktop-bench.yaml or data/goal-bench.yaml.</summary>
public sealed class BenchCase
{
    public string Category { get; set; } = "other";
    public string Say { get; set; } = "";
    public List<string> Setup { get; set; } = [];
    /// <summary>The end state: one check, or several joined with " &amp; " (all must hold).</summary>
    public string Check { get; set; } = "";
    /// <summary>The answer to Block 9's questions in this case, "yes" (default) or "no".</summary>
    public string Answer { get; set; } = "yes";

    public static IReadOnlyList<BenchCase> Load(string path) =>
        new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).Build()
            .Deserialize<List<BenchCase>>(File.ReadAllText(path)) ?? [];
}

public sealed record Row(BenchCase Case, bool Ok, string Observed, long? Ms, IReadOnlyList<string> Actions, int Repairs, bool Skipped)
{
    public IReadOnlyList<string> Slm { get; init; } = [];

    /// <summary>Which of the --repeat runs this is, from 1.</summary>
    public int Attempt { get; init; } = 1;

    /// <summary>Words to the first action handed to Block 10 (after Block 9's question), ms.</summary>
    public long? FirstMs { get; init; }

    /// <summary>Block 9 questions asked in this run.</summary>
    public int Questions { get; init; }

    /// <summary>A failure was said (a failed or refused step, a stopped plan, a "didn't understand", a no).</summary>
    public bool Reported { get; init; }
}

/// <summary>Sets a case up, says its words through the pipeline, answers Block 9, runs the plan's queue and checks the end state.</summary>
public sealed class Runner(UnderstandPipeline pipeline, IntentBus bus, LiveScreenModel screen, Desk desk, IClock clock, ActPlatform platform, bool waitUntilStill)
{
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(350);

    /// <summary>The wait before the next step, as the app has it: until the screen is still (act.wait_until_still, 23 Dec 2026), else 350 ms.</summary>
    private async Task SettleAsync(ActionResult? after)
    {
        if (!waitUntilStill || after is null || platform.Watch is not { } watch)
        {
            await Task.Delay(Settle);
            return;
        }
        var settled = await watch.SettleAsync(SettleRule.For(after, platform.Windows.ProcessName(platform.Windows.ProcessIdOf(platform.Windows.Foreground()))));
        Console.WriteLine($"    (settle after {ContractEnum.ToWire(after.Action)}: {settled.End.ToString().ToLowerInvariant()}, {settled.Ms} ms, {settled.Pictures} pictures)");
    }

    /// <summary>A goal can take several steps, each with its own model call: the end state may come late.</summary>
    private static readonly TimeSpan CheckWait = TimeSpan.FromSeconds(8);
    private Stopwatch? _case;
    private long? _first;
    private int _questions;
    private bool _answerNo;
    private int _utteranceId = 1;

    public async Task<Row> RunAsync(BenchCase c)
    {
        var checks = Check.ParseAll(c.Check);
        var only = checks[0];
        foreach (var app in new[] { "settings", "chrome" })
        {
            var needs = c.Setup.Contains(app) || checks.Any(k => k.App == app) || (app == "settings" && (checks.Any(k => k.Kind == "nightlight") || c.Category == "ui_set_value"));
            // "web" stays in the bench's own Chrome (see Refuse), so the person's may be open.
            if (needs && !(app == "chrome" && c.Category == "web") && desk.OpenBefore(app))
                return new Row(c, false, $"{app} was already open before the bench: not touched", null, [], 0, Skipped: true);
        }
        if (only.Kind is "failed" or "asks" or "unchanged" && c.Setup.FirstOrDefault(s => s is "notepad" or "calculator") is { } own && desk.OpenBefore(own))
            return new Row(c, false, $"{own} was already open before the bench: not touched", null, [], 0, Skipped: true);
        if (checks.FirstOrDefault(k => k.App is "notepad" or "calculator" && desk.OpenBefore(k.App)) is { } busy)
            return new Row(c, false, $"{busy.App} was already open before the bench: not touched", null, [], 0, Skipped: true);

        var (notepad, calculator) = await SetupAsync(c.Setup);
        pipeline.Escalation.ForgetAll();
        var before = await State.ReadAsync(desk, checks, notepad);
        var actions = new List<string>();
        var repairsBefore = SlmRepairs.Total;

        var watch = Stopwatch.StartNew();
        _case = watch;
        _first = null;
        _questions = 0;
        _answerNo = c.Answer.Equals("no", StringComparison.OrdinalIgnoreCase);
        try
        {
            await SayAsync(c.Say, actions);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // 19 Dec 2026 (goal bench: two deletes that worked were scored as bench errors, "the element is
            // no longer available"): the run goes on to its check; the error is kept with the actions.
            actions.Add($"(error while running: {e.GetType().Name}: {e.Message})");
        }
        var said = watch.ElapsedMilliseconds;

        string observed;
        long? ms = null;
        var ok = false;
        var reported = Reported(actions);
        if (only.Kind is "unchanged" or "failed" or "asks")
        {
            // "failed": nothing changed and the failure was said; "asks": nothing changed and Block 9 asked first.
            await Task.Delay(2500);
            var after = await State.ReadAsync(desk, checks, notepad);
            ok = after.SameAs(before, out observed);
            if (only.Kind == "unchanged" && Ran(actions))
            {
                // 17 Dec 2026: "that calculation took me ages yesterday" clicked Functions and still passed.
                ok = false;
                observed += ", but an action ran";
            }
            if (only.Kind == "failed")
            {
                ok &= reported;
                observed += reported ? ", failure said" : ", failure NOT said";
            }
            if (only.Kind == "asks")
            {
                ok &= _questions > 0;
                observed += $", {_questions} question{(_questions == 1 ? "" : "s")}";
            }
            if (ok) ms = said;
        }
        else
        {
            var deadline = watch.Elapsed + CheckWait;
            (ok, observed) = await EvaluateAllAsync(checks, before, notepad, calculator);
            while (!ok && watch.Elapsed < deadline)
            {
                await Task.Delay(150);
                (ok, observed) = await EvaluateAllAsync(checks, before, notepad, calculator);
            }
            if (ok) ms = watch.ElapsedMilliseconds;
        }
        return new Row(c, ok, observed, ms, actions, SlmRepairs.Total - repairsBefore, Skipped: false) { FirstMs = _first, Questions = _questions, Reported = reported };
    }

    private async Task<(bool Ok, string Observed)> EvaluateAllAsync(IReadOnlyList<Check> checks, State before, TopWindow? notepad, TopWindow? calculator)
    {
        var ok = true;
        var seen = new List<string>();
        foreach (var check in checks)
        {
            var (one, observed) = await check.EvaluateAsync(desk, before, notepad, calculator);
            ok &= one;
            seen.Add(observed);
        }
        return (ok, string.Join(" & ", seen));
    }

    private static readonly string[] NeverPressed = ["backup", "back up", "onedrive", "sign in", "sign-in", "sign out", "account", "buy", "purchase", "subscribe", "upgrade", "location"];

    /// <summary>An action ran (done, or already so): for "unchanged", nothing may run at all.</summary>
    private static bool Ran(IEnumerable<string> actions) => actions.Any(a => a.Contains(": done", StringComparison.Ordinal) || a.Contains(": already", StringComparison.Ordinal));

    /// <summary>The run said something failed (a failed, refused or dropped step, a stopped plan, a kind none, a no).</summary>
    private static bool Reported(IEnumerable<string> actions) => actions.Any(a =>
        a.Contains(": failed", StringComparison.Ordinal) || a.Contains(": not_supported", StringComparison.Ordinal) || a.Contains(": blocked", StringComparison.Ordinal)
        || a.Contains(": dropped", StringComparison.Ordinal) || a.Contains(", no", StringComparison.Ordinal) || a.StartsWith("6b: Stopped", StringComparison.Ordinal)
        || a.StartsWith("none (", StringComparison.Ordinal) || a.Contains("not run (", StringComparison.Ordinal));

    private async Task<(TopWindow? Notepad, TopWindow? Calculator)> SetupAsync(IReadOnlyList<string> setup)
    {
        TopWindow? notepad = null, calculator = null, chrome = null, explorer = null;
        TopWindow Need(TopWindow? w, string app) => w ?? throw new InvalidOperationException($"setup: no {app} opened before this step");
        TopWindow Named(string app) => Need(app switch { "notepad" => notepad, "chrome" => chrome, "explorer" => explorer, _ => calculator }, app);
        desk.ResetSandbox();
        foreach (var step in setup)
        {
            var parts = step.Split(' ', 2, StringSplitOptions.TrimEntries);
            switch (parts[0])
            {
                case "notepad":
                    notepad = await desk.OpenNotepadAsync();
                    break;
                case "chrome":
                    chrome = await desk.OpenChromeAsync();
                    break;
                case "calculator":
                    calculator = await desk.OpenCalculatorAsync();
                    break;
                case "explorer": // goal bench: File Explorer on the bench's own sandbox folder
                    explorer = await desk.OpenExplorerAsync();
                    break;
                case "minimize":
                    desk.Minimize(Named(parts[1]));
                    await Task.Delay(500);
                    break;
                case "maximize":
                    desk.Maximize(Named(parts[1]));
                    await Task.Delay(500);
                    break;
                case "type": // unsaved scratch text in the bench's own Notepad
                    if (!await desk.TypeIntoScratchAsync(Need(notepad, "notepad"), parts[1]))
                        throw new InvalidOperationException("setup: could not type into the bench's scratch tab");
                    break;
                case "calcmode": // 19 Dec 2026: Calculator opens in Standard mode; "calcmode scientific" changes it
                    if (!await desk.SetCalculatorModeAsync(Need(calculator, "calculator"), parts[1]))
                        throw new InvalidOperationException($"setup: Calculator did not go to {parts[1]} mode");
                    break;
                case "statusbar": // 19 Dec 2026: Notepad remembers its status bar, so a case says where it starts
                    if (!await desk.SetStatusBarAsync(Need(notepad, "notepad"), parts[1] == "shown"))
                        throw new InvalidOperationException($"setup: Notepad's status bar was not {parts[1]}");
                    break;
                case "nightlight": // 19 Dec 2026: a case says where night light starts; put back after the run
                    if (!await desk.SetNightLightAsync(parts[1] == "on"))
                        throw new InvalidOperationException($"setup: night light was not {parts[1]}");
                    break;
                case "keys": // goal bench: characters typed into the bench's Calculator ("12+30=")
                    if (!await desk.TypeIntoAsync(Need(calculator, "calculator"), parts[1]))
                        throw new InvalidOperationException("setup: could not type into the bench's Calculator");
                    break;
                case "file": // goal bench: a file in the sandbox folder ("file notes.txt")
                    await File.WriteAllTextAsync(Path.Combine(desk.SandboxPath, parts[1]), "bench");
                    break;
                case "folder":
                    Directory.CreateDirectory(Path.Combine(desk.SandboxPath, parts[1]));
                    break;
                case "front":
                    if (!await desk.FrontAsync(Named(parts[1])))
                        throw new InvalidOperationException($"setup: {parts[1]} did not come to the front");
                    break;
                case "volume":
                    MasterVolume.Set(float.Parse(parts[1], CultureInfo.InvariantCulture) / 100f, MasterVolume.Read().Muted);
                    break;
                case "mute":
                    MasterVolume.Set(MasterVolume.Read().Level, true);
                    break;
                case "unmute":
                    MasterVolume.Set(MasterVolume.Read().Level, false);
                    break;
                case "darkmode":
                    DarkMode.Set(parts[1] == "on");
                    break;
                case "brightness":
                    ScreenBrightness.Set(int.Parse(parts[1], CultureInfo.InvariantCulture));
                    break;
                default:
                    throw new InvalidDataException($"setup step '{step}' is unknown");
            }
        }
        // The titles change (a tab, a maximised frame): the handles are what count.
        notepad = notepad is null ? null : desk.Windows().FirstOrDefault(w => w.Handle == notepad.Handle) ?? notepad;
        calculator = calculator is null ? null : desk.Windows().FirstOrDefault(w => w.Handle == calculator.Handle) ?? calculator;
        await Task.Delay(300);
        return (notepad, calculator);
    }

    /// <summary>The words as Part 1 would hand them over, then every intent and the plan's queue.</summary>
    private async Task SayAsync(string text, List<string> actions)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => new WordInfo(w, null, null, null)).ToList();
        var speech = new SpeechResult
        {
            TMs = clock.NowMs,
            UtteranceId = _utteranceId++,
            Text = text,
            Confidence = 0.95,
            Words = words,
            Activation = Activation.PushToTalk,
            EndReason = EndReason.KeyReleased,
            Profile = Profile.Default,
            AudioMs = 300 * words.Count,
            LatencyMs = 0,
            Model = "typed",
        };
        var snapshot = screen.Capture();
        Console.WriteLine($"    (screen: {snapshot.FocusedApp.Name} \"{snapshot.FocusedApp.WindowTitle}\", field {(snapshot.FocusedField is { } sf ? $"\"{sf.Name}\" {ContractEnum.ToWire(sf.Kind)}" : "none")})");
        var results = await pipeline.ProcessAllAsync(speech, snapshot);
        var windowChanged = false;
        ActionResult? last = null;
        foreach (var (decision, understood) in results)
        {
            if (understood is not { } intent)
            {
                actions.Add($"({ContractEnum.ToWire(decision.Mode)}: no intent)");
                continue;
            }
            if (intent.Kind == IntentKind.None)
            {
                actions.Add($"none ({intent.Args["reason"]?.ToString() ?? "?"})");
                continue;
            }
            if (windowChanged && intent.Kind == IntentKind.Command)
            {
                await SettleAsync(last);
                intent = pipeline.Rebind(intent, screen.Capture());
            }
            var result = await RunAsync(intent, actions);
            last = result ?? last;
            if (result is not null && UnderstandPipeline.ChangesWindow(result.Action) && result.Status is ActionStatus.Done or ActionStatus.Already)
                windowChanged = true;
        }
    }

    /// <summary>The screen; a window that is busy may not answer at once, and the app looks again then as well.</summary>
    private ScreenSnapshot Look()
    {
        for (var tries = 0; tries < 3; tries++)
        {
            try
            {
                return screen.Capture();
            }
            catch (ActException)
            {
                Thread.Sleep(700);
            }
        }
        return screen.Capture();
    }

    /// <summary>One intent through Block 8, the answer to Block 9's question, then the next step of its plan, if any.</summary>
    private async Task<ActionResult?> RunAsync(Intent intent, List<string> actions)
    {
        var what = ContractEnum.ToWire(intent.Action) + (intent.Args["slm_step"] is { } step ? $"[{step}]" : "");
        if (Refuse(intent) is { } why)
        {
            actions.Add($"{what}: not run ({why})");
            pipeline.Forget(intent.IntentId);
            pipeline.Escalation.ForgetAll();
            return null;
        }
        _first ??= _case?.ElapsedMilliseconds;
        var result = await bus.Publish(intent);
        if (result.Status == ActionStatus.NeedsConfirm)
        {
            _questions++;
            actions.Add($"{what}: asked, {(_answerNo ? "no" : "yes")}");
            result = (_answerNo ? await bus.Reject() : await bus.Confirm()) ?? result;
        }
        actions.Add($"{what}: {ContractEnum.ToWire(result.Status)}{(result.Error is { } e ? $" ({e})" : "")}{(result.Verified == false ? " (check failed)" : "")}");
        if (pipeline.Escalation.IsQueued(result.IntentId) && result.Status != ActionStatus.NeedsConfirm)
        {
            if (result.Status is ActionStatus.Done or ActionStatus.Already or ActionStatus.Failed) await SettleAsync(result);
            // As the app does it (23 Dec 2026): a last click that changed nothing gets a second look.
            var (seen, unchanged) = platform.Watch?.After(result) ?? (result, false);
            // As the app does it: looked at again until the next step can go on (30 Dec 2026).
            var waiting = Stopwatch.StartNew();
            var (shown, _) = await Voice.LateWindow.LookAsync(Look, now => pipeline.Escalation.StillToCome(seen, now), () => false, _ => { }, () => waiting.Elapsed, wait => Task.Delay(wait));
            var next = await pipeline.NextStepAsync(seen, shown, recapture: _ => Task.FromResult(Look()), unchanged: unchanged);
            if (next.Notice is { } notice) actions.Add($"6b: {notice}");
            else if (next.Say is { Key: SayKeys.PlanDone } done) actions.Add(done.Args["unchanged"] is null ? "6b: done" : "6b: done, the last click changed nothing");
            foreach (var nextIntent in next.Intents) await RunAsync(nextIntent, actions);
        }
        return result;
    }

    /// <summary>
    /// An action on the window in front runs only when that window is the bench's own, and in
    /// Notepad only on the scratch tab (a window action aside): never on a window that was open
    /// before, never on Notepad's restored tabs, never on this console.
    /// </summary>
    private string? Refuse(Intent intent)
    {
        // 17 Dec 2026 (goal bench: "Start backup" in File Explorer was clicked 8 times): controls that
        // reach the person's account are never pressed, whatever the plan.
        if (intent.Target?.Name is { } target && NeverPressed.Any(w => target.Contains(w, StringComparison.OrdinalIgnoreCase)))
            return $"\"{target}\" reaches the person's account: never pressed by the bench";
        if (intent.Action == IntentAction.Open && intent.Args[WebSearch.Arg] is not null && !desk.BenchWindows("chrome").Any(w => w.Handle == desk.Foreground()))
            return "a web page, and the bench's own Chrome is not in front";
        // system_get, system_set and open act on no window.
        if (intent.Action is IntentAction.OpenApp or IntentAction.SwitchApp or IntentAction.Stop or IntentAction.SystemGet or IntentAction.SystemSet or IntentAction.Open
            || InternalHandler.Actions.Contains(intent.Action))
            return null;
        var handle = desk.Foreground();
        var front = desk.Windows().FirstOrDefault(w => w.Handle == handle);
        if (front is null || !desk.IsBench(handle) || desk.AppOf(front) is not { } app)
            return $"would act on \"{front?.Title ?? "an unknown window"}\", not a bench window";
        if (app == "notepad" && intent.Action is not (IntentAction.CloseWindow or IntentAction.MinimizeWindow or IntentAction.MaximizeWindow or IntentAction.RestoreWindow)
            && !Desk.OnScratchTab(front))
            return "the Notepad tab in front is not the bench's scratch file";
        return null;
    }
}

/// <summary>What a case can be checked against, read before and after its words.</summary>
public sealed record State(float Volume, bool Muted, int? Brightness, string Windows, string? NotepadText, string Sandbox)
{
    public static async Task<State> ReadAsync(Desk desk, IReadOnlyList<Check> checks, TopWindow? notepad)
    {
        var (volume, muted) = MasterVolume.Read();
        var brightness = checks.Any(c => c.Kind is "brightness" or "unchanged" or "failed" or "asks") ? await Task.Run(ScreenBrightness.Read) : null;
        var text = notepad is not null && desk.Exists(notepad.Handle) ? desk.NotepadText(notepad.Handle) : null;
        var sandbox = Directory.Exists(desk.SandboxPath)
            ? string.Join(",", Directory.GetFileSystemEntries(desk.SandboxPath, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(desk.SandboxPath, p)).Order(StringComparer.Ordinal))
            : "";
        return new State(volume, muted, brightness, desk.Fingerprint(), text, sandbox);
    }

    public bool SameAs(State before, out string observed)
    {
        var changes = new List<string>();
        if (Math.Abs(Volume - before.Volume) > 0.005) changes.Add($"volume {before.Volume:0.00} -> {Volume:0.00}");
        if (Muted != before.Muted) changes.Add(Muted ? "muted" : "unmuted");
        if (Brightness != before.Brightness) changes.Add($"brightness {before.Brightness} -> {Brightness}");
        if (Windows != before.Windows) changes.Add("windows or the foreground changed");
        if (NotepadText != before.NotepadText) changes.Add("Notepad's text changed");
        if (Sandbox != before.Sandbox) changes.Add("the sandbox folder changed");
        observed = changes.Count == 0 ? "nothing changed" : string.Join(", ", changes);
        return changes.Count == 0;
    }
}

/// <summary>
/// A case's check: "foreground notepad", "foreground settings bluetooth", "minimized notepad",
/// "maximized calculator", "normal notepad", "closed notepad", "volume up|down|muted|=50",
/// "brightness up|down|=30", "darkmode on|off", "nightlight on|off", "text notepad hello world",
/// "notext notepad hello", "empty notepad", "calc 42", "calcmode scientific", "file notes.txt",
/// "folder reports", "nofile notes.txt", "unchanged", "failed", "asks". Several joined with " &amp; ".
/// </summary>
public sealed record Check(string Kind, string? App, string Arg)
{
    public static IReadOnlyList<Check> ParseAll(string text)
    {
        var checks = text.Split(" & ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Parse).ToList();
        if (checks.Count == 0) throw new InvalidDataException("a case has no check");
        if (checks.Count > 1 && checks.Any(c => c.Kind is "unchanged" or "failed" or "asks"))
            throw new InvalidDataException($"'{text}': unchanged, failed and asks stand alone");
        return checks;
    }

    public static Check Parse(string text)
    {
        var parts = text.Trim().Split(' ', 3, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts[0] switch
        {
            "unchanged" or "failed" or "asks" => new(parts[0], null, ""),
            "volume" or "brightness" or "darkmode" or "nightlight" => new(parts[0], null, parts[1]),
            "calc" or "calcmode" => new(parts[0], "calculator", parts[1]),
            "file" or "folder" or "nofile" => new(parts[0], "explorer", string.Join(' ', parts[1..]).Trim('"')),
            "empty" => new(parts[0], parts[1], ""),
            _ => new(parts[0], parts[1], parts.Length > 2 ? parts[2] : ""),
        };
    }

    public async Task<(bool Ok, string Observed)> EvaluateAsync(Desk desk, State before, TopWindow? notepad, TopWindow? calculator)
    {
        switch (Kind)
        {
            case "volume":
            {
                var (level, muted) = MasterVolume.Read();
                var seen = $"volume {before.Volume:0.00} -> {level:0.00}{(muted ? ", muted" : "")}";
                return (Arg switch
                {
                    "up" => level > before.Volume + 0.005 && !muted,
                    "down" => level < before.Volume - 0.005,
                    "muted" => muted,
                    "unmuted" => !muted && before.Muted,
                    _ when Arg.StartsWith('=') => Math.Abs(level * 100 - double.Parse(Arg[1..], CultureInfo.InvariantCulture)) <= 2 && !muted,
                    _ => false,
                }, seen);
            }
            case "brightness":
            {
                var now = await Task.Run(ScreenBrightness.Read);
                var seen = $"brightness {before.Brightness?.ToString(CultureInfo.InvariantCulture) ?? "?"} -> {now?.ToString(CultureInfo.InvariantCulture) ?? "?"}";
                return (now is { } n && before.Brightness is { } b && Arg switch
                {
                    "up" => n > b,
                    "down" => n < b,
                    _ when Arg.StartsWith('=') => Math.Abs(n - int.Parse(Arg[1..], CultureInfo.InvariantCulture)) <= 2,
                    _ => false,
                }, seen);
            }
            case "darkmode":
            {
                var on = DarkMode.IsOn();
                return (on == (Arg == "on"), $"dark mode {(on is null ? "?" : on.Value ? "on" : "off")}");
            }
            case "nightlight":
            {
                var on = await desk.NightLightAsync();
                return (on == (Arg == "on"), $"night light {(on is null ? "?" : on.Value ? "on" : "off")}");
            }
            case "foreground":
            {
                var front = desk.ForegroundIs(App!, out var w);
                var seen = $"front: {w?.ProcessName ?? "?"} \"{w?.Title ?? ""}\"";
                if (front && Arg.Length > 0)
                {
                    // "!words": the words must not be on it (a status bar hidden).
                    var not = Arg.StartsWith('!');
                    var words = not ? Arg[1..] : Arg;
                    var shows = desk.ShowsText(w!.Handle, words);
                    return (shows != not && desk.IsBench(w.Handle), seen + (shows ? $", shows \"{words}\"" : $", no \"{words}\" on it"));
                }
                return (front && desk.IsBench(w!.Handle), seen);
            }
            case "minimized" or "maximized" or "normal":
            {
                var windows = desk.BenchWindows(App!);
                if (windows.Count == 0) return (false, $"no {App} window");
                var states = windows.Select(x => desk.IsMinimized(x.Handle) ? "minimized" : desk.IsMaximized(x.Handle) ? "maximized" : "normal").ToList();
                var seen = $"{App}: {string.Join(", ", states)}";
                var ok = states.Contains(Kind);
                if (Kind == "normal") ok = ok && desk.ForegroundIs(App!, out _);
                return (ok, seen + (Kind == "normal" ? $", in front: {desk.ForegroundIs(App!, out _)}" : ""));
            }
            case "closed":
            {
                var target = App == "notepad" ? notepad : App == "calculator" ? calculator : null;
                var gone = target is null ? desk.BenchWindows(App!).Count == 0 : !desk.Exists(target.Handle);
                return (gone, gone ? $"{App} closed" : $"{App} still open");
            }
            case "text" or "notext" or "empty":
            {
                if (notepad is null || !desk.Exists(notepad.Handle)) return (false, "no bench Notepad");
                var text = desk.NotepadText(notepad.Handle) ?? "";
                var shown = text.Length > 60 ? text[..60] + "…" : text;
                var seen = $"Notepad text \"{shown.ReplaceLineEndings(" ")}\"";
                return Kind switch
                {
                    // New words only: the scratch tab must not have held them before the case.
                    "text" => (Plain(text).Contains(Plain(Arg), StringComparison.Ordinal) && !Plain(before.NotepadText ?? "").Contains(Plain(Arg), StringComparison.Ordinal), seen),
                    "notext" => (!Plain(text).Contains(Plain(Arg), StringComparison.Ordinal) && text != (before.NotepadText ?? ""), seen),
                    _ => (text.Trim().Length == 0, seen),
                };
            }
            case "calc":
            {
                var window = calculator ?? desk.BenchWindows("calculator").FirstOrDefault();
                if (window is null || !desk.Exists(window.Handle)) return (false, "no bench Calculator");
                var value = desk.CalculatorValue(window.Handle);
                var want = decimal.Parse(Arg, CultureInfo.InvariantCulture);
                return (value == want, $"Calculator shows {value?.ToString(CultureInfo.InvariantCulture) ?? "?"}");
            }
            case "calcmode":
            {
                var window = calculator ?? desk.BenchWindows("calculator").FirstOrDefault();
                if (window is null || !desk.Exists(window.Handle)) return (false, "no bench Calculator");
                var mode = desk.CalculatorMode(window.Handle);
                return (mode?.Contains(Arg, StringComparison.OrdinalIgnoreCase) == true, $"Calculator mode {mode ?? "?"}");
            }
            case "file" or "folder" or "nofile":
            {
                var path = Path.Combine(desk.SandboxPath, Arg);
                var there = Kind == "folder" ? Directory.Exists(path) : File.Exists(path);
                if (Kind == "nofile") there = !File.Exists(path) && !Directory.Exists(path);
                var all = Directory.Exists(desk.SandboxPath) ? Directory.GetFileSystemEntries(desk.SandboxPath).Select(Path.GetFileName) : [];
                return (there, $"sandbox: {string.Join(", ", all)}");
            }
            default:
                return (false, $"unknown check {Kind}");
        }
    }

    private static string Plain(string s) => string.Join(' ', new string([.. s.ToLowerInvariant().Select(ch => char.IsLetterOrDigit(ch) ? ch : ' ')])
        .Split(' ', StringSplitOptions.RemoveEmptyEntries));
}
