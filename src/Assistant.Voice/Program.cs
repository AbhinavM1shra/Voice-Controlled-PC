using System.Diagnostics;
using System.Threading.Channels;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform.Windows;
using Assistant.Act.Safety;
using Assistant.Contracts;
using Assistant.Feedback;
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
                         clicking or typing stops it (default 10; 0: off)
      --no-early-decode  decode only after the end-of-speech pause (by default decoding starts during it)
      --speak            read the answers to questions aloud (also chat.speak: true in understand.yaml)

    Models: powershell -ExecutionPolicy Bypass -File scripts\get-models.ps1 -NoLive
    While it runs, type in this window and press Enter (the ':' is optional):
      slm [on|off]      Block 6b: is the model answering (asks it a test question); on/off: use it or not
      cache             Block 6b: how big the model's prompt cache is now (logs/cache has it over time)
      apps [name]       Block 12: the installed apps, or what one name opens
      report            feedback mode: words typed, coloured and corrected so far (also printed at quit)
      act on|off, screen, json on|off, hands-free on|off, help, quit
      history [clear]   the last dictations (say "type that again" or press Ctrl+Alt+V for the last one)
      vocabulary        your own words; also: add Raunak = rownak, remove, import and export (.hexwords files)
      chat [clear]      questions and answers kept for follow-ups; clear: forget them
      ocr [x2]          read the text of the app window behind this console with OCR (x2: enlarge first)
      vision            with --gesture: frames a second, ms per model and its device, CPU, the pointer
      vision <command>  with --gesture: a vision command typed as said (vision calibrate, vision dwell on)
      vision bench      with --gesture: each model's time on NPU, GPU and CPU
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

// Feedback round 3: WAV files as dictations, to compare hotwords without a live run.
if (options.ReplayAudio is { } replayAudio)
    return await FeedbackReplay.RunAudioAsync(replayAudio.Input, replayAudio.Output, new VoicePcOptions
    {
        ModelsDir = options.ModelsDir,
        FixedHotwords = apps.DisplayNames,
        HotwordRecheckBelow = Math.Max(data.Config.Thresholds.Confident, new SafetyOptions().RunAt),
    }, data, options.ExtraHotwords, Console.Out);
if (!options.NearMatch) data = data with { Config = data.Config with { Thresholds = data.Config.Thresholds with { NearPhraseAccept = 0 } } };
// Feedback experiment 1: dictation Block 7 would hold or drop as too unsure is typed, so the tester sees it (in red).
if (options.Feedback) data = FeedbackLog.TypingUnsure(data);
// 20 Dec 2026: the user's own words, learnt from corrections or added with "vocabulary".
var ownWords = new Assistant.Understand.Dictation.Formatting.UserVocabulary(Assistant.Understand.Dictation.Formatting.UserVocabulary.DefaultPath);
data = data with { Formatting = data.Formatting with { User = ownWords } };
if (ownWords.Problem is { } ownWordsProblem) Console.WriteLine($"  Vocabulary: {ownWordsProblem}");
var assist = LanguageAssist.Create(data.Config.Slm);
if (options.CheckSlm) return await CheckSlmAsync(assist, data.Config.Slm, options.StartSlm);
using var windows = new WindowsPlatform();
var screen = new LiveScreenModel(windows, clock);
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
using var executor = new Executor(new SafetyGate(safety),
    HandlerSet.Create(windows.Platform with { CheckKeys = data.Config.Act.CheckKeys, Insertion = insertion }, apps.Apps, capabilities), screen, clock,
    new ExecutorOptions { WindowOf = screen.WindowOf, InsertionTime = TimeSpan.FromSeconds(3) });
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
        TalkKey = options.TalkKey,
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
        RecheckSideBySide = data.Config.Speech.RecheckSideBySide,
        // Feedback experiment 1: in dictation, also decode without hotwords, to compare.
        DecodeWithoutHotwords = options.Feedback,
        // Feedback round 3: a long dictation is cut between sentences, not inside one (words were lost there).
        CutAtSentences = options.Feedback,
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
// Feedback experiment 1 (--feedback only): its own log of the words dictated and what the tester does to them.
var feedback = FeedbackLog.For(options, data.Config.Feedback, clock);
// ... and where each dictation landed in the document (UI Automation's text pattern), read every 300 ms.
using var documents = feedback is null ? null : new UiaDocumentText();
var tracker = documents is null ? null : new DocumentTracker(documents, data.Config.Feedback, clock);
// Vision lane (18 Dec 2026): its voice command phrases are read either way, only so that "camera on" said without
// --gesture gets "Gestures are off" instead of going to Part 2. Everything else exists only with --gesture.
var visionPhrases = LoadVisionPhrases(options.Gesture.On);
VoiceSession? visionSession = null;
var vision = options.Gesture.On ? StartVision() : null;
await using var visionLane = vision;
await using var session = new VoiceSession(options, data, pipeline, screen, bus, windows, speech, clock, Console.WriteLine, feed, ownConsole, feedback, tracker, ocr,
    visionPhrases, vision, new Assistant.Perception.MarkedCapture());
visionSession = session;
ListenOnce? listenOnce = null;
if (vision is not null)
{
    // Vision lane: gestures and dwell clicks go through the session onto Block 8; speech holds face gestures back;
    // the smile opens the microphone for one utterance.
    vision.Publish = session.PublishVisionAsync;
    vision.PublishNow = session.PublishVisionNowAsync;
    vision.Answer = session.GestureAnswerAsync;
    speech.OnSpeechStarted += _ => vision.SpeechStarted();
    speech.OnSpeechEnded += _ => vision.SpeechEnded();
    vision.TalkKeyHeld = () => speech.Activation.TalkKeyHeld;
    // Step 9: Parakeet's decode times, so the lane steps down when the camera slows it; step-downs on the console.
    speech.OnDecoded += d => vision.Decoded(d.UtteranceId, d.DecodeMs);
    speech.OnAudio += a => vision.AudioDecoded(a.UtteranceId, a.Ms);
    vision.Note = session.Print;
    listenOnce = new ListenOnce(speech, TimeSpan.FromMilliseconds(vision.Config.Face.ListenWaitMs));
    vision.ListenOnce = listenOnce.Start;
}
using var listenOnceLease = listenOnce;
// Set when this console is to end: "quit" typed, the input closed, or the bar's close button.
var quit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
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
// Feedback experiment 1: the panel with the last dictations' words (topmost, never takes focus).
await using var panel = tracker is null || !options.Act ? null
    : await FeedbackPanel.StartAsync(new PanelOptions(tracker, data.Config.Feedback, session.FeedbackDeleteAsync));
// ... and the mark hotkey: dictated words selected in the app are marked wrong.
using var markHotkey = tracker is null || !options.Act ? null : MarkHotkey.Register(data.Config.Feedback.MarkHotkey, session.FeedbackMarkPressed);
// Vision lane: the camera hotkey (gesture.hotkey, Ctrl+Alt+X), with --gesture only.
using var cameraHotkey = vision is null ? null : MarkHotkey.Register(Hotkey.Parse(vision.Config.Hotkey), () => vision.HotkeyPressed());
// 20 Dec 2026: other apps' sound goes down while the user speaks. Never for a replayed file.
using var quietAudio = options.WavPath is not null || QuietAudioWhileSpeaking.IsOff(dictation) ? null
    : new QuietAudioWhileSpeaking(dictation, new WindowsQuietPlatform(), QuietAudioWhileSpeaking.DefaultJournal, why => session.Print($"  (other apps' sound: {why})"));
if (quietAudio is not null) speech.OnEvent += quietAudio.On;
foreach (var note in speech.Notes) Console.WriteLine($"  {note}");
Console.WriteLine($"  Never acted on: {session.GuardedConsole} (the window this console runs in, found at start-up)");
Console.WriteLine($"  Block 12 app index: {apps.Count} installed apps ({apps.Count - apps.FromAppsFolder} Start-menu shortcuts, " +
    $"{apps.FromAppsFolder} more from the Apps folder; {apps.ScanMs} ms), {apps.DisplayNames.Count} names as hotwords. Type apps <name> to look one up");
// Block 6b: say whether the model answers (a test question), start it if nothing answers, and say
// whenever that changes.
await using var slm = new SlmWatch(assist, session.Print);
using var slmServer = await StartSlmAsync();
slm.Changed += session.ModelChanged;
slm.Start(TimeSpan.FromSeconds(5));
// 22 Dec 2026: how big the model's prompt cache is over the session, next to the utterance log (numbers only). Declared
// after the server, so its last look at the close comes before the server stops.
using var cacheReader = options.LogPath is not null && options.WavPath is null && assist is OpenVinoAssist openVino
    && SlmServer.LocalPort(data.Config.Slm.OpenVinoEndpoint) is { } modelPort ? new CacheReader(modelPort, openVino.Usage) : null;
await using var cacheLog = cacheReader is null ? null
    : new CacheLog(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(options.LogPath!))!, "cache"), LogSession.Id, cacheReader.LookAsync);
cacheLog?.Start(CacheLog.Every);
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
if (cacheLog is not null) Console.WriteLine($"  Model cache log: {cacheLog.Folder} (sizes only, no words; one line per session in {CacheLog.SessionsFile}). Type cache to see it now");
Console.WriteLine($"  Block 11 bar: {(bar is not null ? "at the top of the screen" : "off")}");
if (feedback is not null)
{
    Console.WriteLine(feedback.Notice);
    Console.WriteLine(FeedbackLog.Changes);
    if (options.ExtraHotwords) Console.WriteLine($"  Feedback mode: extra hotwords while dictating ({data.Config.ExtraHotwords.Count}, data/understand.yaml hotwords.extra): {string.Join(", ", data.Config.ExtraHotwords)}.");
    if (options.Act) Console.WriteLine(FeedbackLog.HotkeyNotice(data.Config.Feedback.MarkHotkey, markHotkey is not null));
}
if (vision is not null)
{
    foreach (var line in vision.StartLines()) Console.WriteLine(line);
    if (cameraHotkey is null) Console.WriteLine($"  Vision: the hotkey {vision.Config.Hotkey} is taken by another program; say \"camera on\" / \"camera off\" instead.");
    vision.Watch(bus);
    vision.Start();
}
Console.WriteLine(data.Config.Thresholds.NearPhraseAccept > 0
    ? $"  Block 5 near-command match: on (at {data.Config.Thresholds.NearPhraseAccept:0.00}, always asks; --no-near-match turns it off)"
    : "  Block 5 near-command match: off");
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
            case "cache":
                if (cacheLog is null) session.Print("  (no model cache log: --log none, or no local model server)");
                else _ = Task.Run(async () => session.Print($"  {CacheLog.Describe(await cacheLog.SampleAsync())}"));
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
            case "report":
                session.FeedbackReportTyped();
                break;
            case "vision":
                if (vision is null) session.Print($"  {Assistant.Vision.VisionState.OffNotice}");
                else if (arg.Trim().Equals("bench", StringComparison.OrdinalIgnoreCase))
                {
                    session.Print("  (vision bench: every model on NPU, GPU and CPU; about half a minute)");
                    _ = vision.BenchAsync().ContinueWith(t =>
                    {
                        if (t.IsFaulted) session.Print($"  (vision bench failed: {t.Exception?.InnerException?.Message})");
                        else foreach (var benchLine in t.Result) session.Print(benchLine);
                    }, TaskScheduler.Default);
                }
                else if (!string.IsNullOrWhiteSpace(arg))
                {
                    // Typed as said: "vision calibrate", "vision dwell on" (no microphone needed).
                    if (visionPhrases?.Match(arg) is { } typedCommand) vision.Command(typedCommand, "typed");
                    else session.Print("  (vision: not a vision command; say or type camera on/off, gestures on/off, pointer on/off, recenter, calibrate, dwell on/off)");
                }
                else foreach (var visionLine in vision.StatusLines()) session.Print(visionLine);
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
// Vision lane: a pinch drag still holding the mouse button lets go while the session can still act.
if (vision is not null) await vision.ReleaseHeldButtonAsync();
return 0;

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

// Vision lane: the phrases of its voice commands (data/gestures.yaml). Without --gesture a file that does not load only
// costs the "Gestures are off" answer; with it, it stops the start.
static Assistant.Vision.VisionPhrases? LoadVisionPhrases(bool gesture)
{
    try
    {
        return Assistant.Vision.VisionPhrases.Load();
    }
    catch (Exception e) when (!gesture && e is IOException or InvalidDataException or UnauthorizedAccessException)
    {
        Console.WriteLine($"  (data/gestures.yaml did not load: {e.Message})");
        return null;
    }
}

// Vision lane (--gesture only): its settings, its log, and the lane. Its phrases never go to Block 6b.
Assistant.Vision.VisionLane StartVision()
{
    var config = Assistant.Vision.GestureConfig.Load();
    var log = new Assistant.Vision.VisionLog(Assistant.Vision.VisionLog.DefaultPath(RepoRoot(), LogSession.Id), LogSession.Id);
    pipeline.Escalation.ExcludedPhrases = visionPhrases!.Commands.Keys.Concat(Assistant.Vision.DeixisGrammar.Load().Phrases())
        .Select(Assistant.Understand.Text.TextNorm.Simplify).ToHashSet(StringComparer.Ordinal);
    return new Assistant.Vision.VisionLane(options.Gesture, config, log, clock,
        () => speech.Clock.Ms(global::VoicePc.MonoClock.Now) - clock.NowMs,
        (text, warning) => visionSession?.VisionSaid(text, warning), RepoRoot());
}

// The top of the repo: the folder logs/ is in (ActLog finds it by Assistant.slnx).
static string RepoRoot()
{
    var logs = Path.GetDirectoryName(ActLog.DefaultPath())!;
    return Path.GetDirectoryName(logs) ?? logs;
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
