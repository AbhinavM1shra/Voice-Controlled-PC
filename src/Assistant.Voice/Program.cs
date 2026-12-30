using System.Diagnostics;
using System.Threading.Channels;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform.Windows;
using Assistant.Act.Safety;
using Assistant.Contracts;
using Assistant.Speech.VoicePc;
using Assistant.Understand;
using Assistant.Understand.Assist;
using Assistant.Understand.Config;
using Assistant.Understand.Routing;
using Assistant.Voice;
using VoicePc.Bar;

// The full pipeline on the real desktop: the partner's Blocks 1-4 (microphone, VAD, Parakeet) ->
// Part 2 (Blocks 5, 6, 6b, 7) -> Block 9 -> Block 10.
// Hold Right Shift and speak, or --hands-free.
//   dotnet run --project src/Assistant.Voice

// Screen perception (16 Dec 2026): per-monitor DPI aware v2 before any window or UI Automation
// thread exists, so UIA rects, clicks, captures and the numbers overlay are all physical pixels.
// (The bar used to ask for this when it opened, which --no-bar skipped and came after UIA started.)
var perMonitorDpi = Dpi.UsePerMonitorV2() || Dpi.ProcessIsPerMonitorAware();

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
      --takeover-px <n>  while what you said is being done, moving the mouse more than n pixels,
                         clicking or typing stops it (default 100; 0: off). While it is still
                         being worked out, only a click or a key does
      --no-early-decode  decode only after the end-of-speech pause (by default decoding starts during it)
      --speak            read the answers to questions aloud (also chat.speak: true in understand.yaml)

    Models: powershell -ExecutionPolicy Bypass -File scripts\get-models.ps1 -NoLive
    While it runs, type in this window and press Enter (the ':' is optional):
      slm [on|off]      Block 6b: is the model answering (asks it a test question); on/off: use it or not
      apps [name]       Block 12: the installed apps, or what one name opens
      act on|off, screen, json on|off, hands-free on|off, help, quit
      history [clear]   the last dictations (say "type that again" or press Ctrl+Alt+V for the last one)
      vocabulary        your own words; also: add Raunak = rownak, remove, import and export (.hexwords files)
      chat [clear]      questions and answers kept for follow-ups; clear: forget them
      ocr [x2]          read the text of the app window behind this console with OCR (x2: enlarge first)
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

var clock = new SystemClock();
// Block 12's app index (the partner's Start-menu scan): "open spotify" for any installed app.
var apps = AppIndex.Scan();
if (options.ListApps is { } listApps)
{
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
var data = UnderstandData.Load().WithApps(apps.Spoken);
// 20 Dec 2026: the user's own words, learnt from corrections or added with "vocabulary".
var ownWords = new Assistant.Understand.Dictation.Formatting.UserVocabulary(Assistant.Understand.Dictation.Formatting.UserVocabulary.DefaultPath);
data = data with { Formatting = data.Formatting with { User = ownWords } };
if (ownWords.Problem is { } ownWordsProblem) Console.WriteLine($"  Vocabulary: {ownWordsProblem}");
var assist = LanguageAssist.Create(data.Config.Slm);
if (options.CheckSlm) return await CheckSlmAsync(assist, data.Config.Slm, options.StartSlm);
using var windows = new WindowsPlatform();
var screen = new LiveScreenModel(windows, clock) { KeepSameNamed = data.Config.Act.SameNamed };
var capabilities = Assistant.Act.Capabilities.WindowsCapabilities.Create(windows.Platform.Input);
var safety = new SafetyOptions { RiskWords = data.Config.RiskWords };
// Phase 1 (17 Dec 2026, act.check_keys, off by default): press_keys reads the screen before and after.
// 20 Dec 2026 (understand.yaml dictation): long text is pasted, never at the desktop, and into the window spoken at.
var dictation = data.Config.Dictation;
var insertion = new Assistant.Act.Platform.TextInsertion(new Win32Clipboard())
{
    Paste = dictation.Paste,
    PasteOverChars = dictation.PasteOverChars,
    PasteAlwaysIn = dictation.PasteAlwaysIn,
    PasteNeverIn = dictation.PasteNeverIn,
    CheckTarget = dictation.CheckTarget,
    ReturnToApp = dictation.ReturnToApp,
};
VoiceSession? hearing = null; // set below: a question does not run out while its answer is being said
using var executor = new Executor(new SafetyGate(safety),
    HandlerSet.Create(windows.Platform with
    {
        CheckKeys = data.Config.Act.CheckKeys, Insertion = insertion,
        // 23 Dec 2026: the click goes to the control that was seen; a small picture says whether it did anything.
        SameNamed = data.Config.Act.SameNamed, Watch = data.Config.Act.CheckPicture ? windows.Platform.Watch : null,
    }, apps.Apps, capabilities), screen, clock,
    new ExecutorOptions { WindowOf = screen.WindowOf, InsertionTime = TimeSpan.FromSeconds(3), Answering = () => hearing?.IsHearing == true });
// Block 8: the session publishes on the bus, which alone hands intents to Blocks 9 + 10; Part 2's ids come from it.
using var bus = new IntentBus(executor, clock);
// Wordings said yes to ("start a new numbered list"), on this PC only: %LOCALAPPDATA%\VoiceAccess\personal_phrases.tsv.
var pipeline = new UnderstandPipeline(data, clock, new Sequence(bus.NextId), assist: assist, phrases: new PersonalPhrases(PersonalPhrases.DefaultPath))
{
    History = new Assistant.Understand.Dictation.DictationHistory(data.Config.Dictation.History,
        data.Config.Dictation.HistoryOnDisk ? Assistant.Understand.Dictation.DictationHistory.DefaultPath : null, data.Config.Dictation.HistoryDays),
};
// Block 6b also sees the volume and brightness, and can look for a control that is off screen.
var status = new Assistant.Act.Capabilities.SystemStatus(capabilities);
status.Refresh();
pipeline.Escalation.SystemStatus = status.Line;
pipeline.Escalation.Search = screen;
// Phase 1 (17 Dec 2026, slm.plan_cache, off by default): plans that ran to the end, on this PC only.
if (data.Config.Slm.PlanCache) pipeline.Escalation.Plans = new PlanCache(PlanCache.DefaultPath);

// Screen perception (16 Dec 2026): the OCR engine, NPU TextRecognizer when Windows serves it to this app, else Windows OCR.
var (ocr, ocrNotes) = await Assistant.Perception.ScreenTextReaders.BestAsync(CancellationToken.None);

Console.WriteLine("Loading Blocks 1-4 (VAD and Parakeet; a few seconds)...");
VoicePcSpeechSource speech;
try
{
    speech = VoicePcSpeechSource.Create(new VoicePcOptions
    {
        ModelsDir = options.ModelsDir,
        HandsFree = options.HandsFree,
        WavPath = options.WavPath,
        WavHoldsKey = options.WavHoldsKey,
        HearFiles = options.HearFiles,
        TalkKey = options.TalkKey,
        // 28 Dec 2026: a pause to think no longer cuts a command in two while the talk key is held, and seldom does hands-free.
        HeldCommandPause = TimeSpan.FromMilliseconds(data.Config.HeldCommandPauseMs),
        HandsFreeCommandPause = TimeSpan.FromMilliseconds(data.Config.HandsFreeCommandPauseMs),
        UnfinishedCommandPause = TimeSpan.FromMilliseconds(data.Config.UnfinishedCommandPauseMs),
        IsWholeCommand = (text, talkKeyHeld) => VoiceSession.IsWholeCommand(text, data.Commands, talkKeyHeld),
        IsUnfinishedCommand = text => VoiceSession.IsUnfinishedCommand(text, data.Commands),
        LiveCaptions = options.LiveCaptions,
        EarlyDecode = options.EarlyDecode,
        DecodeWhileSpeaking = data.Config.Dictation.DecodeWhileSpeaking,
        ReleasePad = TimeSpan.FromMilliseconds(data.Config.Dictation.ReleasePadMs),
        ConfirmDiscardAfter = data.Config.Dictation.ConfirmCancel ? TimeSpan.FromSeconds(data.Config.Dictation.ConfirmCancelAfterS) : null,
        ConfirmDiscardWithin = TimeSpan.FromSeconds(data.Config.Dictation.ConfirmCancelWithinS),
        TypeLastKey = data.Config.Dictation.TypeLastKey,
        FixedHotwords = apps.DisplayNames,
        // Block 4: below what Block 9 runs without asking (and so below Part 2's bar too), decode again without hotwords.
        HotwordRecheckBelow = Math.Max(data.Config.Thresholds.Confident, safety.RunAt),
        // Block 3: drop hands-free speech that is most likely someone else's (push-to-talk is never gated).
        VoiceGate = new global::VoicePc.Recognition.VoiceGateOptions
        {
            Enabled = options.VoiceGate,
            MinSnrDb = options.GateSnrDb ?? new global::VoicePc.Recognition.VoiceGateOptions().MinSnrDb,
            MaxDropBelowUserDb = options.GateDropDb ?? new global::VoicePc.Recognition.VoiceGateOptions().MaxDropBelowUserDb,
            MinCommandConfidence = options.GateConfidence ?? new global::VoicePc.Recognition.VoiceGateOptions().MinCommandConfidence,
        },
        MicMode = options.MicMode switch
        {
            "communications" => global::VoicePc.Platform.Windows.Audio.CaptureCategory.Communications,
            "default" => global::VoicePc.Platform.Windows.Audio.CaptureCategory.Default,
            "raw" => global::VoicePc.Platform.Windows.Audio.CaptureCategory.Raw,
            _ => global::VoicePc.Platform.Windows.Audio.CaptureCategory.Speech,
        },
    }, clock);
}
catch (Exception e) when (e is FileNotFoundException or InvalidDataException or ArgumentException)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}

// Block 11: the partner's status bar, in this process on its own UI thread (never for a replayed
// file). BarFeed turns our path into his events; his buttons come back as Block 8 intents.
var feed = options.Bar && options.WavPath is null ? new BarFeed(speech.Clock) : null;
await using var session = new VoiceSession(options, data, pipeline, screen, bus, windows, speech, clock, feed, ownConsole, ocr,
    new Assistant.Perception.MarkedCapture());
hearing = session;
// Set when this console is to end: "quit" typed, the input closed, or the bar's close button.
var quit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var exitCode = 0;
session.HandsOffEnded += what =>
{
    session.Print($"  (somebody is at the computer, {what}: the test ends)");
    exitCode = 3;
    quit.TrySetResult();
};
FeedbackBar? bar = null;
if (feed is not null)
{
    try
    {
        bar = await FeedbackBar.StartAsync(new FeedbackBarOptions
        {
            Activation = speech.Activation,
            TalkKeyName = speech.TalkKeyName,
            OnStop = () => { _ = session.StopPressedAsync(); },
            // The island's Yes / No on Block 9's question: the same path as a spoken "yes" / "no".
            OnAnswer = session.AnswerPressed,
            OnModeRequested = session.ModePressed,
            Help = mode => BarHelp.Sections(data.Commands, mode),
        });
        feed.Published += bar.Post;
        // His close button is "Close voice control", and his own app ends with it: so does this one
        // (the microphone, the talk key and a model server this console started all stop).
        _ = bar.Closed.ContinueWith(_ =>
        {
            if (quit.TrySetResult()) session.Print("  (Block 11: the bar was closed: voice control stops)");
        }, TaskScheduler.Default);
    }
    catch (Exception e)
    {
        Console.WriteLine($"  Block 11: the bar did not open ({e.GetType().Name}: {e.Message}); carrying on without it.");
    }
}
await using var shownBar = bar;
// 20 Dec 2026: other apps' sound goes down while the user speaks. Never for a replayed file.
using var quietAudio = options.WavPath is not null || QuietAudioWhileSpeaking.IsOff(dictation) ? null
    : new QuietAudioWhileSpeaking(dictation, new WindowsQuietPlatform(), QuietAudioWhileSpeaking.DefaultJournal, why => session.Print($"  (other apps' sound: {why})"));
if (quietAudio is not null) speech.OnEvent += quietAudio.On;
foreach (var note in speech.Notes) Console.WriteLine($"  {note}");
Console.WriteLine($"  Runs in: {session.GuardedConsole}. That window is never closed, and nothing is typed into its terminal");
Console.WriteLine($"  Block 12 app index: {apps.Count} installed apps ({apps.Count - apps.FromAppsFolder} Start-menu shortcuts, " +
    $"{apps.FromAppsFolder} more from the Apps folder; {apps.ScanMs} ms), {apps.DisplayNames.Count} names as hotwords. Type apps <name> to look one up");
// Block 6b: say whether the model answers (a test question), start it if nothing answers, and say
// whenever that changes.
await using var slm = new SlmWatch(assist, session.Print);
using var slmServer = await StartSlmAsync();
slm.Changed += session.ModelChanged;
slm.Start(TimeSpan.FromSeconds(5));
Console.WriteLine($"  Screen: {(perMonitorDpi ? "per-monitor DPI aware" : "NOT per-monitor DPI aware: numbers and clicks may be off on scaled screens")}; numbers overlay ready (say \"show numbers\")");
foreach (var note in ocrNotes) Console.WriteLine($"  OCR: {note}");
// Two models (17 Dec 2026): "Planner: qwen3-4b; Vision: qwen3.5-4b on demand".
static string Short(string? id) => id is null ? "?" : id.Split('/')[^1].Replace("-int4-ov", "", StringComparison.OrdinalIgnoreCase).ToLowerInvariant();
var planner = (assist as OpenAiCompatibleAssist)?.ToolModelId;
var seeing = ((ILanguageAssist)assist).VisionModel;
var visionMode = data.Config.Slm.Vision.Mode == VisionMode.Always ? "always" : "on demand";
Console.WriteLine($"  Planner: {(planner is null ? "not served yet" : Short(planner))}; " + (options.NoVision || !data.Config.Slm.Vision.Enabled || data.Config.Slm.Vision.Mode == VisionMode.Off
    ? "Vision: off (block 6b plans from text)"
    : seeing is not null ? $"Vision: {Short(seeing)} {visionMode}"
    : $"Vision: {visionMode}, but {data.Config.Slm.Vision.Model} is not served yet (6b plans from text)"));
if (options.OcrMeasure) Console.WriteLine("  --ocr-measure: each utterance also OCRs the window in front; timings go to the log as \"ocr\" lines");
Console.WriteLine($"  Log: {options.LogPath ?? "(none)"}{(options.LogWords ? " (with words: development only)" : " (no words)")}");
Console.WriteLine($"  Block 11 bar: {(bar is not null ? "at the top of the screen" : "off")}");
session.Start();
Console.WriteLine(options.WavPath is not null
    ? "Replaying the file..."
    : options.HandsFree
        ? "Listening hands-free. Speak. Type help and Enter here for commands; quit (or the bar's X) ends it."
        : $"Hold {speech.TalkKeyName} and speak (double tap it for hands-free). Type help and Enter here for commands; quit (or the bar's X) ends it.");
if (!options.Act) Console.WriteLine("--no-act: Part 2 only, nothing is done.");

if (options.WavPath is not null)
{
    await session.DrainAsync();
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
                session.Options = session.Options with { Act = arg != "off" };
                session.Print(session.Options.Act ? "  (acting)" : "  (Part 2 only)");
                break;
            case "screen":
                session.Post(session.ShowScreenAsync);
                break;
            case "ocr":
                session.Post(() => session.ShowOcrAsync(arg));
                break;
            case "slm":
                if (arg is "on" or "off") pipeline.Escalation.Enabled = arg == "on";
                session.Print($"  Block 6b: {(pipeline.Escalation.Enabled ? "on" : "off (slm on)")}; model: {slm.Status()}" +
                    (slmServer is null ? "" : slmServer.HasExited ? "; the server this console started has stopped" : "; server started by this console"));
                if (assist is OpenAiCompatibleAssist) _ = Task.Run(async () => session.Print($"  Block 6b: {(await slm.TestAsync(TimeSpan.FromSeconds(30))).Line}"));
                break;
            case "history":
                session.Post(() => session.HistoryAsync(arg));
                break;
            case "chat":
                if (arg == "clear") pipeline.Escalation.History.Clear();
                session.Print(arg == "clear" ? "  (chat history cleared)"
                    : pipeline.Escalation.History.Turns is { Count: > 0 } turns
                        ? string.Join('\n', turns.Select(t => $"  You: {t.User}\n  Me: {t.Assistant}"))
                        : "  (no chat history)");
                break;
            case "vocabulary" or "vocab":
                session.Post(() => session.VocabularyAsync(arg));
                break;
            case "json":
                session.Options = session.Options with { Json = arg != "off" };
                session.Print(session.Options.Json ? "  (contract messages on)" : "  (contract messages off)");
                break;
            case "apps":
                foreach (var appLine in AppLookup.Describe(apps, arg)) session.Print(appLine);
                break;
            case "hold" or "hear" when options.HearFiles:
                try
                {
                    await UntilQuit(speech.HearAsync(arg.Trim('"'), holdTalkKey: command == "hold"));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or FormatException or ArgumentException)
                {
                    session.Print($"  ! {command}: {e.Message}");
                }
                break;
            case "rest" when options.HearFiles:
                var rest = session.RestAsync(TimeSpan.FromSeconds(int.TryParse(arg, out var seconds) && seconds > 0 ? seconds : 60));
                if (await UntilQuit(rest)) session.Print(await rest);
                break;
            case "hands-free":
                speech.SetHandsFree(arg != "off");
                session.Print(arg != "off" ? "  (hands-free on)" : $"  (hands-free off: hold {speech.TalkKeyName})");
                break;
            default:
                session.Print(Usage);
                break;
        }
    }
}
quit.TrySetResult();
return exitCode;

// Waits for it, but not beyond the end of this console. False: that came first.
async Task<bool> UntilQuit(Task work)
{
    if (await Task.WhenAny(work, quit.Task) != work) return false;
    await work; // says what went wrong
    return true;
}

// Block 6b at start-up: a test question if the model answers; else the server started here (it
// stops with this console), unless --no-slm-start, a replayed file, or nothing local to start.
async Task<SlmServer?> StartSlmAsync()
{
    if (await slm.FirstCheckAsync(TimeSpan.FromSeconds(3)))
    {
        Console.WriteLine($"  Block 6b model: {slm.Status()}");
        Console.WriteLine($"    {(await slm.TestAsync(TimeSpan.FromSeconds(10))).Line}");
        return null;
    }
    if (assist is NullAssist)
    {
        Console.WriteLine($"  Block 6b model: {slm.Status()}");
        return null;
    }
    var why = !options.StartSlm ? "--no-slm-start" : options.WavPath is not null ? "a replayed file" : null;
    var server = why is null ? SlmServer.TryStart(assist, data.Config.Slm, out why) : null;
    if (server is not null)
    {
        Console.WriteLine($"  Block 6b model: not running, so this console starts it ({SlmServer.ScriptName}: OpenVINO Model Server,");
        Console.WriteLine("    its default model on the GPU; about 10 s, and it stops when this console does). Commands the grammar");
        Console.WriteLine("    knows work meanwhile; a line here says when the model answers.");
        _ = server.Ended.ContinueWith(t =>
        {
            if (!quit.Task.IsCompleted) session.Print($"  (Block 6b: the model server stopped: {t.Result}; grammar only. {SlmServer.ScriptName} runs it by hand)");
        }, TaskScheduler.Default);
        return server;
    }
    Console.WriteLine($"  Block 6b model: {slm.Status()}");
    Console.WriteLine($"    Not answering, and not started ({why}): a command the grammar does not know gets no second try.");
    Console.WriteLine("    Start it in another window: powershell -ExecutionPolicy Bypass -File scripts\\ovms-gpu.ps1 (a line here says when it answers)");
    return null;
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
            Console.WriteLine($"  Running after {startedAt.Elapsed.TotalSeconds:0} s.");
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
