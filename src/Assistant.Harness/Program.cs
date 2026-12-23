using Assistant.Contracts;
using Assistant.Contracts.Examples;
using Assistant.Harness;
using Assistant.Understand;
using Assistant.Understand.Assist;

// Console harness: fake speech + fake screen -> Part 2 -> JSON on stdout.
// Type a line (see :help), or pipe a script in: Get-Content lines.txt | dotnet run --project src/Assistant.Harness

var clock = new SystemClock();
var data = UnderstandData.Load();
var screen = new FakeScreenModel(clock);
var speech = new FakeSpeechSource(clock, firstUtteranceId: 1);
// Block 6b: the SLM runtime from understand.yaml (slm:). Connects in the background; grammar only until then.
var assist = LanguageAssist.Create(data.Config.Slm);
var pipeline = new UnderstandPipeline(data, clock, assist: assist);
pipeline.Escalation.Log += message => Console.WriteLine($"  ({message})");
using var service = new UnderstandService(speech, screen, pipeline);

speech.OnPartial += p => Console.WriteLine($"  (speech.partial \"{p.Text}\" ignored: never act on partials)");
service.OnResult += Print;
// Stand-in for Parts 4 and 3: after a list command runs, the next snapshot reports the new list_state.
service.OnResult += (_, intent) =>
{
    if (intent?.Args["new_list_state"]?.GetValue<string>() is { } wire
        && ContractEnum.TryParse<ListState>(wire, out var list) && list != screen.Current.ListState)
    {
        screen.SetListState(list);
        Console.WriteLine($"  (screen: list_state is now {wire}, as Part 3 would report)");
    }
};

var interactive = !Console.IsInputRedirected;
Console.WriteLine("Part 2 harness. Type an utterance, or :help.");
Console.WriteLine($"Screen: {Describe(screen.Current)}");

while (true)
{
    if (interactive) Console.Write("> ");
    var line = Console.ReadLine();
    if (line is null) break;
    line = line.Trim().TrimStart('﻿'); // piped input can start with a byte-order mark
    if (line.Length == 0 || line.StartsWith('#')) continue;
    if (!interactive) Console.WriteLine($"> {line}");

    try
    {
        if (!line.StartsWith(':')) speech.Emit(line);
        else if (!Meta(line[1..].Trim())) break;
        else pipeline.Prewarm(screen.Current); // the screen may have changed: let 6b send the new menu ahead
    }
    catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException)
    {
        Console.WriteLine($"  ! {ex.Message}");
    }
}

bool Meta(string command)
{
    var words = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    switch (words.FirstOrDefault()?.ToLowerInvariant())
    {
        case "q" or "quit" or "exit":
            return false;
        case "app" when words.Length == 2 && Enum.TryParse<FakeApp>(words[1], ignoreCase: true, out var app):
            screen.Focus(app);
            Console.WriteLine($"  screen: {Describe(screen.Current)}");
            break;
        case "list" when words.Length == 2 && ContractEnum.TryParse<ListState>(words[1].ToLowerInvariant(), out var list):
            screen.SetListState(list);
            Console.WriteLine($"  screen: {Describe(screen.Current)}");
            break;
        case "field" when words.Length == 2 && words[1].ToLowerInvariant() is "on" or "off":
            screen.SetFieldFocused(words[1].Equals("on", StringComparison.OrdinalIgnoreCase));
            Console.WriteLine($"  screen: {Describe(screen.Current)}");
            break;
        case "screen":
            Console.WriteLine(ContractJson.Serialize(screen.Current, indented: true));
            break;
        case "state":
            Console.WriteLine($"  router mode: {pipeline.State.Mode}, listening as: {ContractEnum.ToWire(pipeline.State.ListeningMode(screen.Current))}"
                + $" ({(pipeline.State.ChosenMode is not null ? "chosen by voice" : pipeline.State.ModeFollowsFocus ? "from focus" : "the default")}),"
                + $" style overrides: {string.Join(", ", pipeline.State.StyleOverrides.Select(kv => $"{kv.Key}={kv.Value}"))}");
            break;
        case "slm" when words.Length == 2 && words[1].ToLowerInvariant() is "on" or "off":
            pipeline.Escalation.Enabled = words[1].Equals("on", StringComparison.OrdinalIgnoreCase);
            Console.WriteLine($"  slm escalation {(pipeline.Escalation.Enabled ? "on" : "off (grammar only)")}");
            break;
        case "slm" when words.Length == 2 && words[1].Equals("status", StringComparison.OrdinalIgnoreCase):
            if (assist is OpenAiCompatibleAssist remote) remote.WaitForCheckAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Console.WriteLine($"  slm: {(assist is IDescribeAssist d ? d.Describe() : assist.GetType().Name)}; escalation {(pipeline.Escalation.Enabled ? "on" : "off")}");
            break;
        case "bench":
            RunBench(words[1..]);
            break;
        case "suite":
            RunBench([Bench.SuiteFile, "--compare", "--csv", Path.Combine("logs", "suite-results.csv"), .. words[1..]]);
            break;
        case "example" when words.Length == 2:
            Replay(words[1].ToUpperInvariant());
            break;
        default:
            Console.WriteLine("""
                  <text> [| confidence] [| activation] [| profile]   speak (e.g. click send | 0.93)
                      word:0.86 sets one word's confidence (e.g. c:0.6 c:0.6 close:0.86 this:0.9 | 0.81 | stammer)
                      " / " is a pause and gives words timings (e.g. agenda for monday / start numbered list / milk | 0.95)
                  :app outlook|word          focus a fake app (resets list state)
                  :list none|bullet|numbered set the screen's list_state
                  :field off|on              focus the window (no text field: command mode) or the text field
                  :screen                    print the current screen.snapshot
                  :state                     print Part 2's own mode state
                  :example A..F              replay a worked example from examples.json and diff it
                  :slm on|off                block 6b: ask the SLM when a command fails (or grammar only)
                  :slm status                runtime, model, availability, endpoint
                  :bench [file] [--csv path] [--compare] [--no-prewarm]   score labelled utterances (default data/suite.yaml); --compare also runs grammar only;
                    --no-prewarm: Block 6b does not send the menu ahead, so the first question on each screen reads it
                  :suite [--csv path] [--no-prewarm]   the full test suite (data/suite.yaml), with --compare, saved to logs/suite-results.csv
                  :quit
                """);
            break;
    }
    return true;
}

void RunBench(string[] options)
{
    // :bench [file] [--csv path] [--compare] [--no-prewarm]   (--compare: also run grammar only, same rows, side by side)
    string? path = null, csv = null;
    var compare = false;
    var prewarm = true;
    for (var i = 0; i < options.Length; i++)
    {
        if (options[i] == "--compare") compare = true;
        else if (options[i] == "--no-prewarm") prewarm = false;
        else if (options[i] == "--csv" && i + 1 < options.Length) csv = options[++i];
        else path = path is null ? options[i] : $"{path} {options[i]}";
    }
    path ??= Bench.SuiteFile;
    if (!File.Exists(path))
    {
        Console.WriteLine($"  ! No bench file {path}");
        return;
    }
    if (assist is OpenAiCompatibleAssist remote) remote.WaitForCheckAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
    Console.WriteLine($"  bench {path}");
    Console.WriteLine($"  slm: {(assist is IDescribeAssist d ? d.Describe() : assist.GetType().Name)}; escalation {(pipeline.Escalation.Enabled ? "on" : "off")}; prewarm {(prewarm ? "on" : "off")}");
    if (!assist.IsAvailable) Console.WriteLine("  (no SLM: rows that need it will MISS; the escalated: false rows still prove it is not called)");
    var rows = Bench.Load(path);
    var summary = Bench.RunAsync(data, assist, rows, pipeline.Escalation.Enabled,
        r => Console.WriteLine(Bench.Describe(r)), prewarm).GetAwaiter().GetResult();
    foreach (var line in Bench.Report(summary)) Console.WriteLine(line);

    BenchSummary? grammarOnly = null;
    if (compare)
    {
        grammarOnly = Bench.RunAsync(data, NullAssist.Instance, rows, slmOn: false, prewarm: false).GetAwaiter().GetResult();
        Console.WriteLine($"  grammar only (no SLM): matched expected {grammarOnly.Matched} of {grammarOnly.Total}");
        var fixedBySlm = summary.Results.Zip(grammarOnly.Results).Count(p => p.First.Matched && !p.Second.Matched);
        var brokenBySlm = summary.Results.Zip(grammarOnly.Results).Count(p => !p.First.Matched && p.Second.Matched);
        Console.WriteLine($"  the SLM fixed {fixedBySlm} rows and broke {brokenBySlm}");
    }
    if (csv is not null)
    {
        Bench.WriteCsv(csv, summary, grammarOnly, assist.Model);
        Console.WriteLine($"  wrote {Path.GetFullPath(csv)}");
    }
}

void Replay(string id)
{
    var example = ExampleFile.Load().SingleOrDefault(e => e.Id == id);
    if (example is null)
    {
        Console.WriteLine($"  ! No example {id}.");
        return;
    }
    Console.WriteLine($"  example {example}");
    if (example.Speech is null)
    {
        var ignored = service.Handle(example.NoSpeech!) is null;
        Console.WriteLine(ignored ? "  speech.no_speech: ignored, no intent (matches example)" : "  ! no_speech was not ignored");
        return;
    }

    // Replay with the example's own clock readings and intent id, so the output can match exactly.
    long[] readings = [.. new[] { example.ExpectedDecision, example.ExpectedIntent }.OfType<System.Text.Json.Nodes.JsonObject>().Select(n => n["t_ms"]!.GetValue<long>())];
    var replay = new UnderstandPipeline(data, new ScriptedClock(readings),
        new Sequence(example.ExpectedIntent?["intent_id"]?.GetValue<int>() ?? 1));
    var (decision, intent) = replay.Process(example.Speech, example.Snapshot!);
    Print(decision, intent);

    var diffs = JsonDiff.Compare(example.ExpectedDecision, decision)
        .Concat(intent is null ? [] : JsonDiff.Compare(example.ExpectedIntent, intent)).ToList();
    Console.WriteLine(diffs.Count == 0
        ? "  == matches examples.json exactly"
        : "  != differs from examples.json:\n     " + string.Join("\n     ", diffs));
}

static void Print(ModeDecision decision, Intent? intent)
{
    Console.WriteLine("-- mode.decision");
    Console.WriteLine(ContractJson.Serialize(decision, indented: true));
    Console.WriteLine(intent is null ? "-- intent: (none)" : "-- intent");
    if (intent is not null) Console.WriteLine(ContractJson.Serialize(intent, indented: true));
}

static string Describe(ScreenSnapshot s) =>
    $"{s.FocusedApp.Name} \"{s.FocusedApp.WindowTitle}\", field {(s.FocusedField is null ? "(none)" : $"\"{s.FocusedField.Name}\"")}, list_state {ContractEnum.ToWire(s.ListState)}, snapshot {s.SnapshotId}";
