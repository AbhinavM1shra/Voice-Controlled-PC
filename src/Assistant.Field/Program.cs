using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Assistant.Field;
using Assistant.Harness;
using Assistant.Speech.VoicePc;
using Assistant.Understand;
using Assistant.Understand.Assist;
using VoicePc.Recognition;
using VoicePc.Recognition.Models;
using VoicePc.Recognition.Sherpa;

// Field test of Blocks 4-7 from audio: every case of data/suite.yaml spoken by each English
// Windows voice installed here, heard by the partner's Block 4 and understood by Part 2 on the
// case's screen, then scored as the typed suite is. Tells apart what Block 4 misheard, what was
// heard right but not confidently, and what Part 2 misses even typed.
//   dotnet run --project src/Assistant.Field

const string Usage = """
    Usage: dotnet run --project src/Assistant.Field -- [options]

      --voices <text>    only the Windows voices whose name holds this (default: every English one)
      --rate <n>         speaking rate, -10 to 10 (default 0)
      --only <list>      only these cases: ids (A01) or group letters (A), comma separated
      --slm              let Block 6b run (default: grammar only, the suite's second column)
      --csv <path>       the results (default demo/output/field-results.csv)
      --clips <dir>      where the spoken clips are kept (default: %TEMP%\assistant-field)
      --fresh            speak the clips again
      --models <dir>     the models folder (default: external/voice-controlled-pc/models)
      --list             every case, not only the misses
      --no-hotwords      decode without Block 4's hotwords (to see what they change)
      --tokens           also print Block 4's tokens and their probabilities
      --no-recheck       one decode only (no Block 4 hotword recheck: Assistant.Voice does it)
      --confident <x>    try another thresholds.confident (data/understand.yaml: 0.60) without editing it
    """;

// Block 9 (SafetyGate): a command runs at 0.85 and above, and is asked about from 0.60.
const double BlockNineRunsAt = 0.85;

string? voiceFilter = null, only = null, modelsDir = null;
var rate = 0;
var slm = false;
var fresh = false;
var listAll = false;
var hotwordsOn = true;
var showTokens = false;
var recheckOn = true;
double? confident = null;
var csvPath = Path.Combine("demo", "output", "field-results.csv");
var clipsDir = Path.Combine(Path.GetTempPath(), "assistant-field");
try
{
    for (var i = 0; i < args.Length; i++)
    {
        string Value() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value.");
        switch (args[i])
        {
            case "--voices": voiceFilter = Value(); break;
            case "--rate": rate = int.Parse(Value(), CultureInfo.InvariantCulture); break;
            case "--only": only = Value(); break;
            case "--slm": slm = true; break;
            case "--csv": csvPath = Value(); break;
            case "--clips": clipsDir = Value(); break;
            case "--fresh": fresh = true; break;
            case "--models": modelsDir = Value(); break;
            case "--list": listAll = true; break;
            case "--no-hotwords": hotwordsOn = false; break;
            case "--tokens": showTokens = true; break;
            case "--no-recheck": recheckOn = false; break;
            case "--confident": confident = double.Parse(Value(), CultureInfo.InvariantCulture); break;
            default: throw new ArgumentException($"Unknown option {args[i]}.");
        }
    }
}
catch (Exception e) when (e is ArgumentException or FormatException)
{
    Console.Error.WriteLine(e.Message);
    Console.Error.WriteLine(Usage);
    return 2;
}

var data = UnderstandData.Load();
if (confident is { } bar) data = data with { Config = data.Config with { Thresholds = data.Config.Thresholds with { Confident = bar } } };
ILanguageAssist assist = slm ? LanguageAssist.Create(data.Config.Slm) : NullAssist.Instance;
var picks = only?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [];
var rows = Bench.Load(Bench.SuiteFile)
    .Where(r => picks.Length == 0 || picks.Any(p => r.Id.Equals(p, StringComparison.OrdinalIgnoreCase)
        || (p.Length == 1 && r.Id.StartsWith(p, StringComparison.OrdinalIgnoreCase))))
    .ToList();
// A case that sets its own confidence tests Part 2's thresholds: audio cannot give that number.
var spoken = rows.Where(r => Math.Abs(r.Confidence - 0.95) < 1e-9 && r.Say.Length > 0).ToList();
var voices = Tts.EnglishVoices().Where(v => voiceFilter is null || v.Contains(voiceFilter, StringComparison.OrdinalIgnoreCase)).ToList();
if (voices.Count == 0)
{
    Console.Error.WriteLine($"No English Windows voice{(voiceFilter is null ? "" : $" matching \"{voiceFilter}\"")} is installed.");
    return 1;
}

Console.WriteLine($"Field test: {spoken.Count} cases of data/suite.yaml x {voices.Count} voice(s), from audio; {(slm ? "with Block 6b" : "grammar only")}.");
var typed = await Bench.RunAsync(data, assist, spoken, slmOn: slm, prewarm: slm);
var typedMatched = typed.Results.ToDictionary(r => r.Row.Id, r => r.Matched);
Console.WriteLine($"  typed: matched expected {typed.Matched} of {typed.Total}");

var models = ModelsFolder.Resolve(modelsDir);
var parakeet = ModelFiles.Locate(ModelCatalog.ParakeetTdtV2Int8, models);
if (parakeet is null)
{
    Console.Error.WriteLine($"{ModelCatalog.ParakeetTdtV2Int8.Name} not found in {models}. Run external\\voice-controlled-pc\\scripts\\get-models.ps1 -NoLive.");
    return 1;
}
parakeet.EnsurePresent();
using var sherpa = new SherpaOfflineRecognizer(new SherpaOfflineOptions { Model = parakeet, NumThreads = 4, EnableHotwords = true });
// The decode Assistant.Voice does: Block 4's recheck below what Block 9 runs without asking.
ISegmentRecognizer recognizer = recheckOn ? new HotwordRecheck(sherpa, Math.Max(data.Config.Thresholds.Confident, BlockNineRunsAt)) : sherpa;
var runner = new FieldRunner(data, recognizer, assist, slm, hotwordsOn);

var results = new List<FieldResult>();
foreach (var voice in voices)
{
    var folder = Path.Combine(clipsDir, Slug(voice), $"rate{rate}");
    string ClipOf(string text)
    {
        var path = Path.Combine(folder, $"{Slug(text)}-{Hash(text)}.wav");
        if (fresh || !File.Exists(path)) Tts.Speak(voice, text, path, rate);
        return path;
    }

    var mine = new List<FieldResult>();
    foreach (var row in spoken)
    {
        var result = await runner.RunAsync(voice, row, ClipOf, typedMatched[row.Id]);
        mine.Add(result);
        if (listAll || (!result.Matched && result.Cause != Causes.AlsoTyped))
        {
            Console.WriteLine(Line(result));
            if (showTokens) Console.WriteLine($"         tokens: {result.Heard.Tokens}");
        }
    }
    results.AddRange(mine);
    var lost = Causes.All.Where(c => c != Causes.AlsoTyped).Select(c => $"{c} {mine.Count(r => r.Cause == c)}");
    var asks = mine.Count(r => r.Matched && r.Intent is { Kind: Assistant.Contracts.IntentKind.Command } i && i.Confidence < BlockNineRunsAt);
    Console.WriteLine($"  {Short(voice)}: matched expected {mine.Count(r => r.Matched)} of {mine.Count}; " +
                      $"of which Block 9 asks first {asks}; " +
                      $"lost to speech {mine.Count(r => !r.Matched && r.TypedMatched)} ({string.Join(", ", lost)}); " +
                      $"Part 2 misses typed too: {mine.Count(r => r.Cause == Causes.AlsoTyped)}");
}

Console.WriteLine();
Console.WriteLine($"  {"group",-44} {"typed",7} {string.Join(" ", voices.Select(v => $"{Short(v),10}"))}");
foreach (var group in spoken.GroupBy(r => r.Group))
{
    var ids = group.Select(r => r.Id).ToHashSet();
    var perVoice = voices.Select(v => $"{$"{results.Count(r => r.Voice == v && ids.Contains(r.Row.Id) && r.Matched)}/{ids.Count}",10}");
    Console.WriteLine($"  {group.Key,-44} {$"{group.Count(r => typedMatched[r.Id])}/{ids.Count}",7} {string.Join(" ", perVoice)}");
}
var skipped = rows.Count - spoken.Count;
if (skipped > 0) Console.WriteLine($"  {skipped} cases set their own confidence (Part 2's thresholds): typed only, in the suite.");

Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(csvPath))!);
File.WriteAllText(csvPath, Csv(results), new UTF8Encoding(false));
Console.WriteLine($"  Results: {csvPath} (synthetic voices only: no microphone audio, no user's words)");
return 0;

static string Line(FieldResult r) =>
    $"  {(r.Matched ? "ok  " : "MISS")} {r.Row.Id,-4} {Short(r.Voice),-6} [{r.Row.Mode,-9}] \"{r.Row.Say}\" heard \"{r.Heard.Text}\" " +
    $"{r.Heard.Confidence.ToString("0.00", CultureInfo.InvariantCulture)} ({WordConfs(r.Heard)}) -> {Bench.Outcome(r.Intent)}" +
    (r.Intent is { Kind: Assistant.Contracts.IntentKind.Command } i && i.Confidence < BlockNineRunsAt ? " (Block 9 asks first)" : "") +
    (r.Matched ? "" : $"   [{r.Cause}] expect {Bench.Expected(r.Row)}");

static string WordConfs(Heard heard) =>
    string.Join(" ", heard.Words.Select(w => w.Conf is { } c ? c.ToString("0.00", CultureInfo.InvariantCulture) : "?"));

static string Short(string voice) => voice.Replace("Microsoft ", "", StringComparison.Ordinal).Split(' ')[0];

static string Slug(string text)
{
    var slug = new string(text.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
    return slug.Length <= 40 ? slug : slug[..40];
}

static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..8].ToLowerInvariant();

static string Csv(IEnumerable<FieldResult> results)
{
    var sb = new StringBuilder("voice,id,group,said,heard,confidence,word_conf,expected,got,matched,typed_matched,cause,problem\n");
    foreach (var r in results)
    {
        string[] cells =
        [
            Short(r.Voice), r.Row.Id, r.Row.Group, r.Row.Say, r.Heard.Text, r.Heard.Confidence.ToString("0.000", CultureInfo.InvariantCulture),
            WordConfs(r.Heard), Bench.Expected(r.Row), Bench.Outcome(r.Intent), r.Matched ? "1" : "0", r.TypedMatched ? "1" : "0", r.Cause, r.Problem ?? "",
        ];
        sb.AppendJoin(',', cells.Select(Quote)).Append('\n');
    }
    return sb.ToString();
}

static string Quote(string value) =>
    value.IndexOfAny([',', '"', '\n']) < 0 ? value : $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
