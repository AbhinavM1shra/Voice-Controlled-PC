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
using Assistant.DesktopBench;
using Assistant.Understand;
using Assistant.Understand.Assist;
using Assistant.Voice;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

// Phase 0 (10 Dec 2026): the desktop end-state bench. Each case of data/desktop-bench.yaml is
// set up (bench-owned Notepad / Calculator windows, volume, brightness), its words go through the
// real pipeline (Part 2 with Block 6b's model from understand.yaml, Block 8, Blocks 9 + 10, the
// plan's step queue), every Block 9 question is answered yes, and the end state is read back from
// Windows itself. Volume and brightness are put back afterwards, every window the bench opened is
// closed (Notepad's scratch tab with Don't save), and no window that was open before is touched.
//   dotnet run --project src/Assistant.DesktopBench -c Release -- [--label baseline] [--only <category>]

var label = Arg("--label") ?? (Environment.GetEnvironmentVariable("BENCH_LABEL") is { Length: > 0 } l ? l : null);
var only = Arg("--only") ?? (Environment.GetEnvironmentVariable("BENCH_CATEGORY") is { Length: > 0 } c0 ? c0 : null);
var root = Root();
var cases = BenchCase.Load(Path.Combine(root, "data", "desktop-bench.yaml"))
    .Where(c => only is null || c.Category.Equals(only, StringComparison.OrdinalIgnoreCase)).ToList();

var clock = new SystemClock();
var apps = AppIndex.Scan();
var data = UnderstandData.Load().WithApps(apps.Spoken);
var assist = LanguageAssist.Create(data.Config.Slm);
if (assist is OpenAiCompatibleAssist remote) await remote.WaitForCheckAsync(TimeSpan.FromSeconds(15));
using var windows = new WindowsPlatform();
// Phase 3 (slm.context_v2): a detailed screen read (landmarks, states), ui_find's search and the state line.
var screen = new LiveScreenModel(windows, clock) { Detailed = data.Config.Slm.ContextV2 };
var capabilities = Assistant.Act.Capabilities.WindowsCapabilities.Create(windows.Platform.Input);
using var executor = new Executor(new SafetyGate(new SafetyOptions { RiskWords = data.Config.RiskWords, ConfirmRiskyOnly = data.Config.Safety.ConfirmRiskyOnly }),
    HandlerSet.Create(windows.Platform with { VerifyRetry = data.Config.Act.VerifyRetry }, apps.Apps, capabilities, nativeWindows: data.Config.Slm.NativeTools), screen, clock);
using var bus = new IntentBus(executor, clock);
var pipeline = new UnderstandPipeline(data, clock, new Sequence(bus.NextId), assist: assist);
if (data.Config.Slm.ContextV2)
{
    var status = new Assistant.Act.Capabilities.SystemStatus(capabilities);
    status.Refresh();
    pipeline.Escalation.SystemStatus = status.Line;
    pipeline.Escalation.Search = screen;
}
var slmLog = new List<string>();
pipeline.Escalation.Log += message =>
{
    lock (slmLog) slmLog.Add(message);
    Console.WriteLine($"    (6b: {message})");
};

var outDir = Path.Combine(root, "demo", "output");
Directory.CreateDirectory(outDir);
using var desk = new Desk(windows.Platform, Path.Combine(outDir, Desk.ScratchName + ".txt"));
var model = assist.IsAvailable ? $"{assist.Model}{(assist.SupportsTools ? "" : " (no tools)")}" : "none answering (grammar only)";
Console.WriteLine($"Desktop bench{(label is null ? "" : $" ({label})")}: {cases.Count} cases, model {model}, {apps.Count} apps indexed");

var savedVolume = MasterVolume.Read();
var savedBrightness = ScreenBrightness.ReadAwake(); // 11 Dec: not the level of a screen Windows has dimmed
var savedDark = DarkMode.Read();
var savedNight = NightLight.Read();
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
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await assist.CallToolsAsync(new SlmToolRequest(planner.System, planner.User("hello there", warm, pipeline.State), planner.Tools(), 480, "hello there"), cts.Token);
        }
        catch (Exception e) when (e is OperationCanceledException or HttpRequestException)
        {
            Console.WriteLine($"  warm-up: {e.GetType().Name}");
        }
    }
    var runner = new Runner(pipeline, bus, screen, desk, clock);
    foreach (var c in cases)
    {
        Console.WriteLine($"[{c.Category}] \"{c.Say}\"  expect {c.Check}");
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
        lock (slmLog) row = row with { Slm = [.. slmLog] };
        rows.Add(row);
        Console.WriteLine($"  -> {(row.Skipped ? "SKIPPED" : row.Ok ? "ok" : "MISS")}: {row.Observed}{(row.Ms is { } ms ? $" ({ms} ms)" : "")}");
        cleanupProblems.AddRange(await desk.CloseAllAsync());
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
    if (savedNight is not null && NightLight.IsOn() != (savedNight.Length > 18 && savedNight[18] == 0x15)) NightLight.Write(savedNight);
    Console.WriteLine($"  restored: night light {(NightLight.IsOn() is { } n ? n ? "on" : "off" : "?")} (saved {(savedNight is { Length: > 18 } sn ? sn[18] == 0x15 ? "on" : "off" : "?")})");
    Console.WriteLine($"  restored: dark mode apps {DarkMode.Read().Apps}, system {DarkMode.Read().System} (saved {savedDark.Apps}, {savedDark.System})");
    var nowVolume = MasterVolume.Read();
    Console.WriteLine($"  restored: volume {nowVolume.Level:0.00}{(nowVolume.Muted ? " muted" : "")}, brightness {ScreenBrightness.Read()?.ToString(CultureInfo.InvariantCulture) ?? "none"}");
    ScreenBrightness.Release();
    foreach (var w in desk.OtherNewWindows()) cleanupProblems.Add($"left open (not a bench app, not touched): {w.ProcessName} \"{w.Title}\"");
}

// ---- Report ------------------------------------------------------------------------------------
var report = new StringBuilder();
var jsonl = new StringBuilder();
report.AppendLine($"# Desktop bench{(label is null ? "" : $" ({label})")}, {DateTime.Now:yyyy-MM-dd HH:mm}, model {model}");
report.AppendLine();
report.AppendLine("| ok | category | said | expected | observed | ms | actions |");
report.AppendLine("|---|---|---|---|---|---|---|");
foreach (var r in rows)
{
    report.AppendLine($"| {(r.Skipped ? "skipped" : r.Ok ? "yes" : "**no**")} | {r.Case.Category} | {r.Case.Say} | {Cell(r.Case.Check)} | {Cell(r.Observed)} | {r.Ms?.ToString(CultureInfo.InvariantCulture) ?? "-"} | {Cell(string.Join("; ", r.Actions))} |");
    jsonl.AppendLine(JsonSerializer.Serialize(new
    {
        label, category = r.Case.Category, said = r.Case.Say, expected = r.Case.Check, observed = r.Observed, ok = r.Ok, skipped = r.Skipped,
        ms = r.Ms, first_ms = r.FirstMs, actions = r.Actions, repairs = r.Repairs, slm = r.Slm, questions = r.Questions, reported = r.Reported, silent = !r.Ok && !r.Skipped && !r.Reported,
    }));
}
var run = rows.Where(r => !r.Skipped).ToList();
var times = run.Where(r => r.Ok && r.Ms is not null).Select(r => r.Ms!.Value).Order().ToList();
var summary = $"{run.Count(r => r.Ok)} of {run.Count} right ({100.0 * run.Count(r => r.Ok) / Math.Max(1, run.Count):0}%)"
    + (rows.Count(r => r.Skipped) is > 0 and var s ? $", {s} skipped" : "")
    + (times.Count > 0 ? $"; words to end state (right cases): median {Percentile(times, 50)} ms, p95 {Percentile(times, 95)} ms" : "")
    + (run.Where(r => r.FirstMs is not null).Select(r => r.FirstMs!.Value).Order().ToList() is { Count: > 0 } firsts ? $"; words to first action: median {Percentile(firsts, 50)} ms, p95 {Percentile(firsts, 95)} ms" : "")
    + $"; repairs {run.Sum(r => r.Repairs)}"
    + $"; questions {run.Sum(r => r.Questions)} ({(double)run.Sum(r => r.Questions) / Math.Max(1, run.Count):0.00} per case)"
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
report.AppendLine($"Saved before the run: volume {savedVolume.Level:0.00}{(savedVolume.Muted ? " muted" : "")}, brightness {savedBrightness?.ToString(CultureInfo.InvariantCulture) ?? "none"}; put back after it.");
foreach (var p in cleanupProblems.Distinct()) report.AppendLine($"- cleanup: {p}");
var name = "desktop-bench" + (label is null ? "" : "-" + label);
await File.WriteAllTextAsync(Path.Combine(outDir, name + ".md"), report.ToString());
await File.WriteAllTextAsync(Path.Combine(outDir, name + ".jsonl"), jsonl.ToString());
Console.WriteLine(summary);
Console.WriteLine($"Wrote demo/output/{name}.md and .jsonl");
return 0;

string? Arg(string flag)
{
    var i = Array.IndexOf(args, flag);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

static string Cell(string text) => text.Replace("|", "/", StringComparison.Ordinal).ReplaceLineEndings(" ");

static long Percentile(List<long> sorted, int p) =>
    sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(p / 100.0 * sorted.Count) - 1)];

static string Root()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Assistant.slnx"))) dir = dir.Parent;
    return dir?.FullName ?? Directory.GetCurrentDirectory();
}

namespace Assistant.DesktopBench
{
    /// <summary>One row of data/desktop-bench.yaml.</summary>
    public sealed class BenchCase
    {
        public string Category { get; set; } = "other";
        public string Say { get; set; } = "";
        public List<string> Setup { get; set; } = [];
        public string Check { get; set; } = "";
        /// <summary>Phase 4: the answer to Block 9's questions in this case, "yes" (default) or "no".</summary>
        public string Answer { get; set; } = "yes";

        public static IReadOnlyList<BenchCase> Load(string path) =>
            new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).Build()
                .Deserialize<List<BenchCase>>(File.ReadAllText(path)) ?? [];
    }

    public sealed record Row(BenchCase Case, bool Ok, string Observed, long? Ms, IReadOnlyList<string> Actions, int Repairs, bool Skipped)
    {
        public IReadOnlyList<string> Slm { get; init; } = [];

        /// <summary>Phase 3: words to the first action handed to Block 10 (after Block 9's question), ms.</summary>
        public long? FirstMs { get; init; }

        /// <summary>Phase 4: Block 9 questions asked in this case.</summary>
        public int Questions { get; init; }

        /// <summary>Phase 4: a failure was said (a failed or refused step, a stopped plan, a "didn't understand", a no).</summary>
        public bool Reported { get; init; }
    }

    /// <summary>Sets a case up, says its words through the pipeline, answers yes, runs the plan's queue and checks the end state.</summary>
    public sealed class Runner(UnderstandPipeline pipeline, IntentBus bus, LiveScreenModel screen, Desk desk, IClock clock)
    {
        private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(350);
        private static readonly TimeSpan CheckWait = TimeSpan.FromSeconds(5);
        private Stopwatch? _case;
        private long? _first;
        private int _questions;
        private bool _answerNo;
        private int _utteranceId = 1;

        public async Task<Row> RunAsync(BenchCase c)
        {
            var check = Check.Parse(c.Check);
            if (check.App == "settings" && desk.OpenBefore("settings"))
                return new Row(c, false, "Settings was already open before the bench: not touched", null, [], 0, Skipped: true);
            // Phase 3: Settings (night light, its slider) and Chrome cases only when the bench can open and close them itself.
            foreach (var app in new[] { "settings", "chrome" })
            {
                var needs = c.Setup.Contains(app) || (app == "settings" && (check.Kind == "nightlight" || c.Category == "ui_set_value"));
                if (needs && desk.OpenBefore(app))
                    return new Row(c, false, $"{app} was already open before the bench: not touched", null, [], 0, Skipped: true);
            }
            if (check.Kind is "failed" or "asks" && c.Setup.FirstOrDefault(s => s is "notepad" or "calculator") is { } own && desk.OpenBefore(own))
                return new Row(c, false, $"{own} was already open before the bench: not touched", null, [], 0, Skipped: true);
            if (check.App is "notepad" or "calculator" && desk.OpenBefore(check.App))
                return new Row(c, false, $"{check.App} was already open before the bench: not touched", null, [], 0, Skipped: true);

            var (notepad, calculator) = await SetupAsync(c.Setup);
            pipeline.Escalation.ForgetAll();
            var before = await State.ReadAsync(desk, check, notepad);
            var actions = new List<string>();
            var repairsBefore = SlmRepairs.Total;

            var watch = Stopwatch.StartNew();
            _case = watch;
            _first = null;
            _questions = 0;
            _answerNo = c.Answer.Equals("no", StringComparison.OrdinalIgnoreCase);
            await SayAsync(c.Say, actions);
            var said = watch.ElapsedMilliseconds;

            string observed;
            long? ms = null;
            var ok = false;
            var reported = Reported(actions);
            if (check.Kind is "unchanged" or "failed" or "asks")
            {
                // Phase 4: "failed": nothing changed and the failure was said; "asks": nothing changed and Block 9 asked first.
                await Task.Delay(2500);
                var after = await State.ReadAsync(desk, check, notepad);
                ok = after.SameAs(before, out observed);
                if (check.Kind == "failed")
                {
                    ok &= reported;
                    observed += reported ? ", failure said" : ", failure NOT said";
                }
                if (check.Kind == "asks")
                {
                    ok &= _questions > 0;
                    observed += $", {_questions} question{(_questions == 1 ? "" : "s")}";
                }
                if (ok) ms = said;
            }
            else
            {
                var deadline = watch.Elapsed + CheckWait;
                (ok, observed) = await check.EvaluateAsync(desk, before, notepad, calculator);
                while (!ok && watch.Elapsed < deadline)
                {
                    await Task.Delay(100);
                    (ok, observed) = await check.EvaluateAsync(desk, before, notepad, calculator);
                }
                if (ok) ms = watch.ElapsedMilliseconds;
            }
            return new Row(c, ok, observed, ms, actions, SlmRepairs.Total - repairsBefore, Skipped: false) { FirstMs = _first, Questions = _questions, Reported = reported };
        }

        /// <summary>Phase 4: the run said something failed (a failed, refused or dropped step, a stopped plan, a kind none, a no).</summary>
        private static bool Reported(IEnumerable<string> actions) => actions.Any(a =>
            a.Contains(": failed", StringComparison.Ordinal) || a.Contains(": not_supported", StringComparison.Ordinal) || a.Contains(": blocked", StringComparison.Ordinal)
            || a.Contains(": dropped", StringComparison.Ordinal) || a.Contains(", no", StringComparison.Ordinal) || a.StartsWith("6b: Stopped", StringComparison.Ordinal)
            || a.StartsWith("none (", StringComparison.Ordinal) || a.Contains("not run (", StringComparison.Ordinal));

        private async Task<(TopWindow? Notepad, TopWindow? Calculator)> SetupAsync(IReadOnlyList<string> setup)
        {
            TopWindow? notepad = null, calculator = null, chrome = null;
            TopWindow Need(TopWindow? w, string app) => w ?? throw new InvalidOperationException($"setup: no {app} opened before this step");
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
                    case "minimize":
                        desk.Minimize(Need(parts[1] switch { "notepad" => notepad, "chrome" => chrome, _ => calculator }, parts[1]));
                        await Task.Delay(500);
                        break;
                    case "maximize":
                        desk.Maximize(Need(parts[1] switch { "notepad" => notepad, "chrome" => chrome, _ => calculator }, parts[1]));
                        await Task.Delay(500);
                        break;
                    case "type": // Phase 4: unsaved scratch text in the bench's own Notepad
                        if (!await desk.TypeIntoScratchAsync(Need(notepad, "notepad"), parts[1]))
                            throw new InvalidOperationException("setup: could not type into the bench's scratch tab");
                        break;
                    case "front":
                        if (!await desk.FrontAsync(Need(parts[1] switch { "notepad" => notepad, "chrome" => chrome, _ => calculator }, parts[1])))
                            throw new InvalidOperationException($"setup: {parts[1]} did not come to the front");
                        break;
                    case "volume":
                        MasterVolume.Set(float.Parse(parts[1], CultureInfo.InvariantCulture) / 100f, MasterVolume.Read().Muted);
                        break;
                    case "mute":
                        MasterVolume.Set(MasterVolume.Read().Level, true);
                        break;
                    case "darkmode":
                        DarkMode.Set(parts[1] == "on");
                        break;
                    case "unmute":
                        MasterVolume.Set(MasterVolume.Read().Level, false);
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

        /// <summary>The words as Part 1 would hand them over (as Assistant.Live types them), then every intent and the plan's queue.</summary>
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
                    await Task.Delay(Settle);
                    intent = pipeline.Rebind(intent, screen.Capture());
                }
                var result = await RunAsync(intent, actions);
                if (result is not null && UnderstandPipeline.ChangesWindow(result.Action) && result.Status is ActionStatus.Done or ActionStatus.Already)
                    windowChanged = true;
            }
        }

        /// <summary>One intent through Block 8, a yes to Block 9's question, then the next step of its plan, if any.</summary>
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
                if (result.Status is ActionStatus.Done or ActionStatus.Already or ActionStatus.Failed) await Task.Delay(Settle);
                var next = await pipeline.NextStepAsync(result, screen.Capture());
                if (next.Notice is { } notice) actions.Add($"6b: {notice}");
                else if (next.Say is { Key: SayKeys.PlanDone }) actions.Add("6b: done");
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
            // Phase 2: system_get, system_set and open act on no window.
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
    public sealed record State(float Volume, bool Muted, int? Brightness, string Windows, string? NotepadText)
    {
        public static async Task<State> ReadAsync(Desk desk, Check check, TopWindow? notepad)
        {
            var (volume, muted) = MasterVolume.Read();
            var brightness = check.Kind is "brightness" or "unchanged" ? await Task.Run(ScreenBrightness.Read) : null;
            var text = notepad is not null && desk.Exists(notepad.Handle) ? desk.NotepadText(notepad.Handle) : null;
            return new State(volume, muted, brightness, desk.Fingerprint(), text);
        }

        public bool SameAs(State before, out string observed)
        {
            var changes = new List<string>();
            if (Math.Abs(Volume - before.Volume) > 0.005) changes.Add($"volume {before.Volume:0.00} -> {Volume:0.00}");
            if (Muted != before.Muted) changes.Add(Muted ? "muted" : "unmuted");
            if (Brightness != before.Brightness) changes.Add($"brightness {before.Brightness} -> {Brightness}");
            if (Windows != before.Windows) changes.Add("windows or the foreground changed");
            if (NotepadText != before.NotepadText) changes.Add("Notepad's text changed");
            observed = changes.Count == 0 ? "nothing changed" : string.Join(", ", changes);
            return changes.Count == 0;
        }
    }

    /// <summary>
    /// A case's check: "foreground notepad", "foreground settings bluetooth", "minimized notepad",
    /// "maximized calculator", "normal notepad", "closed notepad", "volume up|down|muted|=50",
    /// "brightness up|down|=30", "text notepad hello world", "unchanged".
    /// </summary>
    public sealed record Check(string Kind, string? App, string Arg)
    {
        public static Check Parse(string text)
        {
            var parts = text.Trim().Split(' ', 3, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return parts[0] switch
            {
                "unchanged" or "failed" or "asks" => new(parts[0], null, ""),
                "volume" or "brightness" or "darkmode" or "nightlight" => new(parts[0], null, parts[1]),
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
                    var on = NightLight.IsOn();
                    return (on == (Arg == "on"), $"night light {(on is null ? "?" : on.Value ? "on" : "off")}");
                }
                case "foreground":
                {
                    var front = desk.ForegroundIs(App!, out var w);
                    var seen = $"front: {w?.ProcessName ?? "?"} \"{w?.Title ?? ""}\"";
                    if (front && Arg.Length > 0)
                    {
                        // "!words": the words must not be on it (Phase 3: a status bar hidden).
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
                    var target = App == "notepad" ? notepad : calculator;
                    var gone = target is null ? desk.BenchWindows(App!).Count == 0 : !desk.Exists(target.Handle);
                    return (gone, gone ? $"{App} closed" : $"{App} still open");
                }
                case "text":
                {
                    if (notepad is null || !desk.Exists(notepad.Handle)) return (false, "no bench Notepad");
                    var text = desk.NotepadText(notepad.Handle) ?? "";
                    // New words only: the scratch tab must not have held them before the case.
                    var ok = Plain(text).Contains(Plain(Arg), StringComparison.Ordinal) && !Plain(before.NotepadText ?? "").Contains(Plain(Arg), StringComparison.Ordinal);
                    var shown = text.Length > 60 ? text[..60] + "…" : text;
                    return (ok, $"Notepad text \"{shown.ReplaceLineEndings(" ")}\"");
                }
                default:
                    return (false, $"unknown check {Kind}");
            }
        }

        private static string Plain(string s) => string.Join(' ', new string([.. s.ToLowerInvariant().Select(ch => char.IsLetterOrDigit(ch) ? ch : ' ')])
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
