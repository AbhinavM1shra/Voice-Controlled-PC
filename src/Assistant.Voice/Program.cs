using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform.Windows;
using Assistant.Act.Safety;
using Assistant.Contracts;
using Assistant.Speech.VoicePc;
using Assistant.Understand;
using Assistant.Understand.Assist;
using Assistant.Voice;
using VoicePc.Bar;

// The full pipeline on the real desktop: the partner's Blocks 1-4 (microphone, VAD, Parakeet) ->
// Part 2 (Blocks 5, 6, 6b, 7) -> Block 9 -> Block 10. Like Assistant.Live, with speech instead of
// typed lines. Hold Right Shift and speak, or --hands-free.
//   dotnet run --project src/Assistant.Voice

// The window this console runs in, read before anything slow (models, app index) lets the user
// click elsewhere: commands and dictation never act on it (OwnConsole, 10 Dec).
var ownConsole = OwnConsole.Capture();

const string Usage = """
    Usage: dotnet run --project src/Assistant.Voice -- [options]

      --hands-free       listen without holding the talk key (a double tap of it toggles this too)
      --talk-key <key>   the talk key (default RightShift; e.g. F9, RightCtrl)
      --models <dir>     the models folder (default: external/voice-controlled-pc/models)
      --no-act           stop after Part 2: show the intent, do nothing
      --wav <file>       replay a 16 kHz WAV file instead of the microphone, then exit (for tests)
      --log <file>|none  the utterance log (default demo/output/voice-log.jsonl): ids, routes,
                         confidences, timings and lengths; no words
      --log-words        development only: also write the words heard to that log
      --live-captions    live captions (FastConformer; its licence is unresolved, so off by default)
      --apps [name]      Block 12: list the installed apps it knows (or what one name finds), then exit
      --json             also print the contract messages under each block's line
      --pretty           --json, indented
      --no-bar           no status bar (Block 11: the partner's bar at the top of the screen)
      --classic-bar      draw that bar as the classic strip instead of the Voice Island (the default)
      --island           the Voice Island (the default; kept so older scripts still work)

    Models: powershell -ExecutionPolicy Bypass -File external\voice-controlled-pc\scripts\get-models.ps1 -NoLive
    While it runs, type: :act on|off, :screen, :slm [on|off], :apps [name], :json on|off, :hands-free on|off, :help, :quit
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
var assist = LanguageAssist.Create(data.Config.Slm);
using var windows = new WindowsPlatform();
// Phase 3 (slm.context_v2): a detailed screen read (landmarks, states), ui_find's search and the state line.
var screen = new LiveScreenModel(windows, clock) { Detailed = data.Config.Slm.ContextV2 };
var capabilities = Assistant.Act.Capabilities.WindowsCapabilities.Create(windows.Platform.Input);
var safety = new SafetyOptions { RiskWords = data.Config.RiskWords, ConfirmRiskyOnly = data.Config.Safety.ConfirmRiskyOnly };
using var executor = new Executor(new SafetyGate(safety),
    HandlerSet.Create(windows.Platform with { VerifyRetry = data.Config.Act.VerifyRetry }, apps.Apps, capabilities, nativeWindows: data.Config.Slm.NativeTools), screen, clock);
// Block 8: the session publishes on the bus, which alone hands intents to Blocks 9 + 10; Part 2's ids come from it.
using var bus = new IntentBus(executor, clock);
var pipeline = new UnderstandPipeline(data, clock, new Sequence(bus.NextId), assist: assist);
if (data.Config.Slm.ContextV2)
{
    var status = new Assistant.Act.Capabilities.SystemStatus(capabilities);
    status.Refresh();
    pipeline.Escalation.SystemStatus = status.Line;
    pipeline.Escalation.Search = screen;
}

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
        FixedHotwords = apps.DisplayNames,
        // Block 4: below what Block 9 runs without asking (and so below Part 2's bar too), decode again without hotwords.
        HotwordRecheckBelow = Math.Max(data.Config.Thresholds.Confident, safety.RunAt),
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
await using var session = new VoiceSession(options, data, pipeline, screen, bus, windows, speech, clock, feed, ownConsole);
FeedbackBar? bar = null;
if (feed is not null)
{
    try
    {
        bar = await FeedbackBar.StartAsync(new FeedbackBarOptions
        {
            Look = options.ClassicBar ? BarLook.Bar : BarLook.Island,
            Activation = speech.Activation,
            TalkKeyName = speech.TalkKeyName,
            OnStop = () => { _ = session.StopPressedAsync(); },
            // The island's Yes / No on Block 9's question: the same path as a spoken "yes" / "no".
            OnAnswer = session.AnswerPressed,
            OnModeRequested = session.ModePressed,
            Help = mode => BarHelp.Sections(data.Commands, mode),
        });
        feed.Published += bar.Post;
        _ = bar.Closed.ContinueWith(_ => session.Print("  (Block 11: the bar was closed; voice control carries on here)"), TaskScheduler.Default);
    }
    catch (Exception e)
    {
        Console.WriteLine($"  Block 11: the bar did not open ({e.GetType().Name}: {e.Message}); carrying on without it.");
    }
}
await using var shownBar = bar;
foreach (var note in speech.Notes) Console.WriteLine($"  {note}");
Console.WriteLine($"  Never acted on: {session.GuardedConsole} (the window this console runs in, found at start-up)");
Console.WriteLine($"  Block 12 app index: {apps.Count} installed apps ({apps.Count - apps.FromAppsFolder} Start-menu shortcuts, " +
    $"{apps.FromAppsFolder} more from the Apps folder; {apps.ScanMs} ms), {apps.DisplayNames.Count} names as hotwords. :apps <name> looks one up");
// Block 6b: say whether the model answers, now and whenever that changes.
await using var slm = new SlmWatch(assist, session.Print);
var slmUp = await slm.FirstCheckAsync(TimeSpan.FromSeconds(3));
Console.WriteLine($"  Block 6b model: {slm.Status()}");
if (!slmUp && assist is not NullAssist)
{
    Console.WriteLine("    Not answering: a command the grammar does not know gets no second try. Start it in another window:");
    Console.WriteLine("    powershell -ExecutionPolicy Bypass -File scripts\\ovms-gpu.ps1   (a line here says when it answers)");
}
slm.Changed += session.ModelChanged;
slm.Start(TimeSpan.FromSeconds(5));
Console.WriteLine($"  Log: {options.LogPath ?? "(none)"}{(options.LogWords ? " (with words: development only)" : " (no words)")}");
Console.WriteLine($"  Block 11 bar: {(bar is not null ? "at the top of the screen" : "off")}");
session.Start();
Console.WriteLine(options.WavPath is not null
    ? "Replaying the file..."
    : options.HandsFree
        ? "Listening hands-free. Speak; type :help for commands."
        : $"Hold {speech.TalkKeyName} and speak (double tap it for hands-free). Type :help for commands.");
if (!options.Act) Console.WriteLine("--no-act: Part 2 only, nothing is done.");

if (options.WavPath is not null)
{
    await session.DrainAsync();
    return 0;
}

while (Console.ReadLine() is { } line)
{
    line = line.Trim();
    if (line.Length == 0) continue;
    var parts = line.TrimStart(':').Split(' ', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    var arg = parts.Length > 1 ? parts[1] : "";
    switch (parts.FirstOrDefault()?.ToLowerInvariant())
    {
        case "quit" or "exit" or "q":
            return 0;
        case "act":
            session.Options = session.Options with { Act = arg != "off" };
            session.Print(session.Options.Act ? "  (acting)" : "  (Part 2 only)");
            break;
        case "screen":
            session.Post(session.ShowScreenAsync);
            break;
        case "slm":
            if (arg is "on" or "off") pipeline.Escalation.Enabled = arg == "on";
            session.Print($"  Block 6b: {(pipeline.Escalation.Enabled ? "on" : "off (:slm on)")}; model: {slm.Status()}");
            break;
        case "json":
            session.Options = session.Options with { Json = arg != "off" };
            session.Print(session.Options.Json ? "  (contract messages on)" : "  (contract messages off)");
            break;
        case "apps":
            foreach (var appLine in AppLookup.Describe(apps, arg)) session.Print(appLine);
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
return 0;
