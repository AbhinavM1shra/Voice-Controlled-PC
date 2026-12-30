using System.Diagnostics;
using System.Globalization;
using System.Threading.Channels;
using Assistant.Act.Platform.Windows;
using Assistant.Act.Safety;
using Assistant.Speech.VoicePc;
using Assistant.Understand.Assist;
using Assistant.Understand.Config;
using Assistant.Understand;
using Assistant.Voice;

// The voice console: the flags, what is typed here and what is printed. The full pipeline on the real desktop, which it
// starts and stops, is VoiceEngine (Assistant.Engine).
// Hold Right Shift and speak, or --hands-free.
//   dotnet run --project src/Assistant.Voice

// Screen perception (16 Dec 2026): per-monitor DPI aware v2 before any window or UI Automation
// thread exists, so UIA rects, clicks, captures and the numbers overlay are all physical pixels.
// (The bar used to ask for this when it opened, which --no-bar skipped and came after UIA started.)
_ = Dpi.UsePerMonitorV2();

// The window this console runs in, read before anything slow (models, app index) lets the user
// click elsewhere: commands and dictation never act on it (OwnConsole, 10 Dec).
var ownConsole = OwnConsole.Capture();

const string Usage = """
    Usage: dotnet run --project src/Assistant.Voice -- [options]

      --hands-free       listen without holding the talk key (a double tap of it toggles this too)
      --talk-key <key>   the talk key (default RightShift; e.g. F9, RightCtrl)
      --models <dir>     the models folder (default: models/ at the top of the repo)
      --no-act           stop after Part 2: show the intent, do nothing
      --wav <file>       replay a 16 kHz WAV file instead of the microphone, then exit (for tests)
      --wav-held <file>  the same, heard as if the talk key were held from start to end
      --hear-files       for tests: the app as in use, but instead of the microphone it hears the files
                         given here with hold, hear and rest. It ends, with exit code 3, as soon as
                         somebody touches the mouse or the keyboard
      --log <file>|none  the utterance log (default logs/voice-log.jsonl): ids, routes,
                         confidences, timings and lengths; no words
      --log-words        development only: also write the words heard to that log
      --live-captions    live captions (FastConformer; its licence is unresolved, so off by default)
      --apps [name]      Block 12: list the installed apps it knows (or what one name finds), then exit
      --json             also print the contract messages under each block's line
      --pretty           --json, indented
      --no-bar           no status bar (Block 11: the Voice Island at the top of the screen)
      --slm              Block 6b: check the model (starting it if it is not running), ask it a test
                         question, then exit
      --no-slm-start     Block 6b: do not start the model server (scripts\ovms-gpu.ps1) when it is not running
      --yes-confidence <0-1>  Block 9: a spoken yes said holding the talk key counts only at this
                         confidence or more (default 0.5)
      --hands-free-yes-confidence <0-1>  Block 9: the same for a yes heard hands-free (default 0.65)
      --no-near-match    Block 5: words that match no command as heard are never taken for the
                         command spelled closest ("make that world" -> make that bold); as before 14 Dec
      --feedback         feedback experiment (dictation only): how sure the model was of each dictated
                         word, and what the tester fixes; writes the words to demo/output/feedback/
      --extra-hotwords   with --feedback, an experiment: the names in data/understand.yaml hotwords.extra
                         are hotwords while dictating, next to the names on screen
      --replay-text <in> <out>  type a feedback session's heard words again through Block 7 as it is now,
                         write the result as a session file, then exit (no microphone, nothing typed);
                         tools/feedback-report/score_script.py --replay-text runs it and scores the result
      --replay-audio <folder> <out>  take the folder's 16 kHz WAV files (A1.wav ...) through Blocks 2-7 as
                         dictations into Notepad, write them as a session file, then exit (no microphone,
                         nothing typed); with --extra-hotwords, those too
      --no-voice-gate    hands-free: act on every voice heard (by default background voices are dropped:
                         much quieter than yours, close to the room noise, or heard unsure)
      --gate-snr <dB>    hands-free speech must be this far above the room noise (default 12)
      --gate-drop <dB>   hands-free speech this much quieter than your own is someone else (default 10)
      --gate-confidence <0-1>  hands-free commands heard below this are dropped (default 0.5)
      --ocr-measure      also OCR the window in front at the start of each utterance and log the
                         timings and counts (no words); for measuring the screen perception layer
      --no-ocr           never add OCR text to what the commands can click (sparse windows and the
                         second try after "click X" finds nothing are off)
      --no-vision        never show the window to the language model, even one that reads images
      --mic-mode <m>     Windows mic processing: speech (default), communications (Voice Clarity and
                         OEM voice isolation, e.g. Lenovo "Only My Voice"), default or raw
      --gesture          gesture control: the camera, a head pointer, face gestures, two blinks to click, hand
                         gestures at the pointer (scroll, tabs, apps, Task View, back), and "click this" said
                         while looking; settings in data/understand.yaml gesture:, gestures in data/gestures.yaml
      --gesture=face     --gesture without the hand gestures
      --gesture=mouse    only "click this" / "scroll here" said while pointing with the mouse (no camera)
      --gesture=all      the same as --gesture
      --gesture=hands    the camera and hand gestures only, at the mouse pointer: no head pointer, no
                         calibration, no face gestures
      --gesture-record   with one of those: also write the gesture stream (numbers only, never images)
      --gesture-window   with a camera mode: a live view of the camera with the hand's points and the
                         gesture read, for testing (in memory only, hidden from screenshots)
      --takeover-px <n>  while what you said is being done, moving the mouse more than n pixels,
                         clicking or typing stops it (default 100; 0: off). While it is still
                         being worked out, only a click or a key does
      --no-early-decode  decode only after the end-of-speech pause (by default decoding starts during it)
      --speak            read the answers to questions aloud (also chat.speak: true in understand.yaml)

    Models: powershell -ExecutionPolicy Bypass -File scripts\get-models.ps1 -NoLive
    While it runs, type in this window and press Enter (the ':' is optional):
      slm [on|off]      Block 6b: is the model answering (asks it a test question); on/off: use it or not
      cache             Block 6b: how big the model's prompt cache is now (logs/cache has it over time)
      apps [name]       Block 12: the installed apps, or what one name opens
      check pc [file]   which features this PC can run, and why not the others; with a file, it is saved there, too
      report            feedback mode: words typed, coloured and corrected so far (also printed at quit)
      act on|off, screen, json on|off, hands-free on|off, help, quit
      history [clear]   the last dictations (say "type that again" or press Ctrl+Alt+V for the last one)
      vocabulary        your own words; also: add Raunak = rownak, remove, import and export (.hexwords files)
      chat [clear]      questions and answers kept for follow-ups; clear: forget them
      restart           stop everything and start it again, with the same options and what was switched since
      ocr [x2]          read the text of the app window behind this console with OCR (x2: enlarge first)
      vision            with --gesture: frames a second, ms per model and its device, CPU, the pointer
      vision <command>  with --gesture: a vision command typed as said (vision calibrate, vision dwell on)
      vision bench      with --gesture: each model's time on NPU, GPU and CPU
      hold <file>       with --hear-files: hear a 16 kHz WAV file with the talk key held ("hear <file>":
                         without it, for hands-free)
      rest [seconds]    with --hear-files: wait until nothing is heard, worked out or done any more
    Closing the bar (its X button) quits too.
    """;

VoiceOptions options;
try
{
    options = VoiceOptions.Parse(args);
}
catch (ArgumentException e)
{
    Console.Error.WriteLine(e.Message);
    Console.Error.WriteLine(Usage);
    return 2;
}

// Feedback round 3: a recorded session's words through today's Block 7. Before the app index and the models: it needs neither.
if (options.ReplayText is { } replayText) return await FeedbackReplay.RunAsync(replayText.Input, replayText.Output, UnderstandData.Load(), Console.Out);

if (options.ListApps is { } listApps)
{
    var apps = AppIndex.Scan();
    Console.WriteLine($"Block 12 app index: {apps.Count} apps ({apps.Count - apps.FromAppsFolder} Start-menu shortcuts, {apps.FromAppsFolder} more from the Apps folder), {apps.ScanMs} ms");
    if (listApps.Length > 0)
    {
        foreach (var appLine in AppLookup.Describe(apps, listApps)) Console.WriteLine(appLine);
        return 0;
    }
    foreach (var app in apps.Apps.All.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase))
        Console.WriteLine($"  {app.Name,-40} {string.Join(", ", app.Aliases.Distinct(StringComparer.OrdinalIgnoreCase))}");
    return 0;
}

// Feedback round 3: WAV files as dictations, to compare hotwords without a live run.
if (options.ReplayAudio is { } replayAudio)
{
    var apps = AppIndex.Scan();
    var data = UnderstandData.Load().WithApps(apps.Spoken);
    return await FeedbackReplay.RunAudioAsync(replayAudio.Input, replayAudio.Output, new VoicePcOptions
    {
        ModelsDir = options.ModelsDir,
        FixedHotwords = apps.DisplayNames,
        HotwordRecheckBelow = Math.Max(data.Config.Thresholds.Confident, new SafetyOptions().RunAt),
    }, data, options.ExtraHotwords, Console.Out);
}
if (options.CheckSlm)
{
    var slm = EngineParts.LoadSettings(options, AppIndex.Scan(), Console.WriteLine).Config.Slm;
    return await CheckSlmAsync(LanguageAssist.Create(slm), slm, options.StartSlm);
}

// Stage 3 of the new UI (23 Dec 2026): not together with the app, which wants the same talk key and the same port. A replayed
// file needs neither.
using var turn = new EngineTurn(EngineProgram.Console);
if (options.WavPath is null && !turn.Take())
{
    Console.Error.WriteLine("The voice control app is running. It uses the talk key and the model server's port too, so only one of the two can run.");
    Console.Error.WriteLine("Quit the app from its icon near the clock, and start this again.");
    return 1;
}

// Set when this console is to end: "quit" typed, the input closed, or the bar's close button.
var quit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var exitCode = 0;
var engine = NewEngine();
await using var stopAtTheEnd = new StopAtTheEnd(() => engine);
try
{
    await engine.StartAsync();
}
catch (Exception e) when (engine.Started.Starting == EngineProblemKind.MissingModels && e is FileNotFoundException or InvalidDataException or ArgumentException)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}
var parts = engine.Parts;
EndsWhenTouched();
SayItListens();

if (options.WavPath is not null)
{
    await parts.Session.DrainAsync();
    return 0;
}

// The console's own input, read on a thread of its own so that the bar's close button can end the
// loop while a line is half typed.
var typed = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
new Thread(() =>
{
    while (Console.ReadLine() is { } line) typed.Writer.TryWrite(line);
    typed.Writer.TryComplete();
})
{ IsBackground = true, Name = "voice console input" }.Start();

while (!quit.Task.IsCompleted)
{
    var next = typed.Reader.WaitToReadAsync().AsTask();
    if (await Task.WhenAny(next, quit.Task) == quit.Task || !await next) break;
    while (!quit.Task.IsCompleted && typed.Reader.TryRead(out var line))
    {
        if (ConsoleCommand.Parse(line) is not (var command, var arg)) continue;
        switch (command)
        {
            case "quit" or "exit" or "q":
                quit.TrySetResult();
                break;
            case "act":
                engine.SetActing(arg != "off");
                engine.Print(arg != "off" ? "  (acting)" : "  (Part 2 only)");
                break;
            case "restart":
                engine.Print("  (stopping, to start again)");
                options = engine.Options;
                var longerRequests = engine.LongerRequests;
                await engine.DisposeAsync();
                engine = NewEngine();
                engine.SetLongerRequests(longerRequests);
                try
                {
                    await engine.StartAsync();
                }
                catch (Exception) when (engine.Problem is { } problem)
                {
                    Console.Error.WriteLine(problem.Text);
                    return 1;
                }
                parts = engine.Parts;
                EndsWhenTouched();
                SayItListens();
                break;
            case "screen":
                parts.Session.Post(parts.Session.ShowScreenAsync);
                break;
            case "ocr":
                parts.Session.Post(() => parts.Session.ShowOcrAsync(arg));
                break;
            case "slm":
                if (arg is "on" or "off") engine.SetLongerRequests(arg == "on", "the console");
                engine.Print($"  Block 6b: {(parts.Pipeline.Escalation.Enabled ? "on" : "off (slm on)")}; model: {parts.Slm.Status()}" +
                    (parts.SlmServer is null ? "" : parts.SlmServer.HasExited ? "; the server this console started has stopped" : "; server started by this console"));
                if (parts.Assist is OpenAiCompatibleAssist) _ = Task.Run(async () => engine.Print($"  Block 6b: {(await parts.Slm.TestAsync(TimeSpan.FromSeconds(30))).Line}"));
                break;
            case "cache":
                if (parts.CacheLog is null) engine.Print("  (no model cache log: --log none, or no local model server)");
                else _ = Task.Run(async () => engine.Print($"  {CacheLog.Describe(await parts.CacheLog.SampleAsync())}"));
                break;
            case "history":
                parts.Session.Post(() => parts.Session.HistoryAsync(arg));
                break;
            case "chat":
                if (arg == "clear") parts.Pipeline.Escalation.History.Clear();
                engine.Print(arg == "clear" ? "  (chat history cleared)"
                    : parts.Pipeline.Escalation.History.Turns is { Count: > 0 } turns
                        ? string.Join('\n', turns.Select(t => $"  You: {t.User}\n  Me: {t.Assistant}"))
                        : "  (no chat history)");
                break;
            case "vocabulary" or "vocab":
                parts.Session.Post(() => parts.Session.VocabularyAsync(arg));
                break;
            case "json":
                engine.SetOptions(o => o with { Json = arg != "off" });
                engine.Print(arg != "off" ? "  (contract messages on)" : "  (contract messages off)");
                break;
            case "apps":
                foreach (var appLine in AppLookup.Describe(parts.Apps, arg)) engine.Print(appLine);
                break;
            case "check" when arg.StartsWith("pc", StringComparison.OrdinalIgnoreCase):
                // "check pc", or "check pc C:\somewhere\this-pc.txt"
                _ = Task.Run(() => PcCheck.SayAsync(arg["pc".Length..], engine.Print));
                break;
            case "report":
                parts.Session.FeedbackReportTyped();
                break;
            case "vision":
                if (parts.Vision is not { } vision) engine.Print($"  {Assistant.Vision.VisionState.OffNotice}");
                else if (arg.Trim().Equals("bench", StringComparison.OrdinalIgnoreCase))
                {
                    engine.Print("  (vision bench: every model on NPU, GPU and CPU; about half a minute)");
                    _ = vision.BenchAsync().ContinueWith(t =>
                    {
                        if (t.IsFaulted) engine.Print($"  (vision bench failed: {t.Exception?.InnerException?.Message})");
                        else foreach (var benchLine in t.Result) engine.Print(benchLine);
                    }, TaskScheduler.Default);
                }
                else if (!string.IsNullOrWhiteSpace(arg))
                {
                    // Typed as said: "vision calibrate", "vision dwell on" (no microphone needed).
                    if (parts.VisionPhrases?.Match(arg) is { } typedCommand) vision.Command(typedCommand, "typed");
                    else engine.Print("  (vision: not a vision command; say or type camera on/off, gestures on/off, pointer on/off, recenter, calibrate, dwell on/off)");
                }
                else foreach (var visionLine in vision.StatusLines()) engine.Print(visionLine);
                break;
            case "hold" or "hear" when options.HearFiles:
                try
                {
                    await UntilQuit(parts.Speech.HearAsync(arg.Trim('"'), holdTalkKey: command == "hold"));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or FormatException or ArgumentException)
                {
                    engine.Print($"  ! {command}: {e.Message}");
                }
                break;
            case "rest" when options.HearFiles:
                var rest = parts.Session.RestAsync(TimeSpan.FromSeconds(int.TryParse(arg, out var seconds) && seconds > 0 ? seconds : 60));
                if (await UntilQuit(rest)) engine.Print(await rest);
                break;
            case "hands-free":
                engine.SetHandsFree(arg != "off");
                engine.Print(arg != "off" ? "  (hands-free on)" : $"  (hands-free off: hold {parts.Speech.TalkKeyName})");
                break;
            default:
                engine.Print(Usage);
                break;
        }
    }
}
quit.TrySetResult();
return exitCode;

// --hear-files: the test is over as soon as somebody is at the computer.
void EndsWhenTouched() => parts.Session.HandsOffEnded += what =>
{
    engine.Print($"  (somebody is at the computer, {what}: the test ends)");
    exitCode = 3;
    quit.TrySetResult();
};

// Waits for it, but not beyond the end of this console. False: that came first.
async Task<bool> UntilQuit(Task work)
{
    if (await Task.WhenAny(work, quit.Task) != work) return false;
    await work; // says what went wrong
    return true;
}

VoiceEngine NewEngine()
{
    var made = new VoiceEngine(options, new EngineHost { Print = Console.WriteLine, Console = ownConsole });
    // The bar's close button is "Close voice control", and the partner's own app ends with it: so does this one
    // (the microphone, the talk key and a model server this console started all stop).
    made.BarClosed += () =>
    {
        if (quit.TrySetResult()) Console.WriteLine("  (Block 11: the bar was closed: voice control stops)");
    };
    return made;
}

void SayItListens()
{
    Console.WriteLine(options.WavPath is not null
        ? "Replaying the file..."
        : options.HandsFree
            ? "Listening hands-free. Speak. Type help and Enter here for commands; quit (or the bar's X) ends it."
            : $"Hold {parts.Speech.TalkKeyName} and speak (double tap it for hands-free). Type help and Enter here for commands; quit (or the bar's X) ends it.");
    if (!options.Act) Console.WriteLine("--no-act: Part 2 only, nothing is done.");
}

// --slm: is the model there, does it answer? Starts it for the check (and stops it after) if need be.
static async Task<int> CheckSlmAsync(ILanguageAssist assist, SlmConfig config, bool start)
{
    await using var watch = new SlmWatch(assist, Console.WriteLine);
    Console.WriteLine("Block 6b check: is the model running, and does it answer?");
    if (assist is NullAssist)
    {
        Console.WriteLine($"  {watch.Status()}");
        return 1;
    }
    SlmServer? server = null;
    try
    {
        if (!await watch.FirstCheckAsync(TimeSpan.FromSeconds(3)))
        {
            Console.WriteLine($"  Not running: {watch.Status()}");
            if (!start)
            {
                Console.WriteLine("  --no-slm-start: not starting it.");
                return 1;
            }
            server = SlmServer.TryStart(assist, config, out var why);
            if (server is null)
            {
                Console.WriteLine($"  Cannot start it: {why}");
                return 1;
            }
            Console.WriteLine($"  Starting it ({SlmServer.ScriptName}: OpenVINO Model Server, on the GPU); waiting up to 3 minutes...");
            var startedAt = Stopwatch.StartNew();
            if (!await watch.WaitUntilUpAsync(TimeSpan.FromSeconds(2), TimeSpan.FromMinutes(3), server.Ended))
            {
                Console.WriteLine(server.Ended.IsCompleted ? $"  The server stopped: {await server.Ended}" : "  No answer within 3 minutes.");
                return 1;
            }
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  Running after {startedAt.Elapsed.TotalSeconds:0} s."));
        }
        Console.WriteLine($"  {watch.Status()}");
        var (answered, line) = await watch.TestAsync(TimeSpan.FromSeconds(60));
        Console.WriteLine($"  {line}");
        Console.WriteLine(answered ? "  Block 6b works." : "  Block 6b does not work yet.");
        if (server is not null) Console.WriteLine("  Stopping the server this check started (the voice console starts its own).");
        return answered ? 0 : 1;
    }
    finally
    {
        server?.Dispose();
    }
}

/// <summary>Stops the engine that runs when the console ends: after a restart that is another one than at the start.</summary>
file sealed class StopAtTheEnd(Func<VoiceEngine> engine) : IAsyncDisposable
{
    public ValueTask DisposeAsync() => engine().DisposeAsync();
}
