using System.Globalization;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform.Windows;
using Assistant.Act.Safety;
using Assistant.Contracts;
using Assistant.Feedback;
using Assistant.Speech.VoicePc;
using Assistant.Understand.Files;
using Assistant.Understand;
using Assistant.Understand.Assist;
using Assistant.Understand.Config;
using Assistant.Understand.Routing;
using VoicePc.Bar;
using VoicePc.Speech;

namespace Assistant.Voice;

/// <summary>
/// Everything a <see cref="VoiceEngine"/> runs, wired together: the partner's Blocks 1-4 (microphone, VAD, Parakeet) ->
/// Part 2 (Blocks 5, 6, 6b, 7) -> Block 9 -> Block 10, the bar and the model server. Until 23 Dec 2026 this was the voice
/// console's Program.cs. The order matters, and the comments say where; each part is put on the <see cref="StopList"/> as
/// soon as it is there.
/// </summary>
internal sealed class EngineParts
{
    public required AppIndex Apps { get; init; }
    public required CommandCatalog Commands { get; init; }
    public required ILanguageAssist Assist { get; init; }
    public required UnderstandPipeline Pipeline { get; init; }
    public required VoicePcSpeechSource Speech { get; init; }
    public required VoiceSession Session { get; init; }
    public required SlmWatch Slm { get; init; }
    public required Assistant.Act.Platform.IWindowManager Windows { get; init; }
    /// <summary>The model server, when this engine started it.</summary>
    public required SlmServer? SlmServer { get; init; }
    /// <summary>The model server that starts when longer requests are turned on; null when there is nothing to start later.</summary>
    public required LateModelServer? LateModelServer { get; init; }
    /// <summary>Whether longer requests work now, and why not.</summary>
    public required LongerWatch Longer { get; init; }
    /// <summary>Null: no utterance log, or no local model server.</summary>
    public required CacheLog? CacheLog { get; init; }
    public required Assistant.Vision.VisionPhrases? VisionPhrases { get; init; }
    /// <summary>Null without --gesture.</summary>
    public required Assistant.Vision.VisionLane? Vision { get; init; }

    /// <summary>The settings in data/, with the installed apps, the user's own words, and what the options change in them.</summary>
    public static UnderstandData LoadSettings(VoiceOptions options, AppIndex apps, Action<string> print, UserFiles? files = null)
    {
        var data = UnderstandData.Load().WithApps([.. apps.Spoken, .. AppTable.FolderNames.SelectMany(f => new[] { f, $"the {f}", $"my {f}" })]);
        if (!options.NearMatch) data = data with { Config = data.Config with { Thresholds = data.Config.Thresholds with { NearPhraseAccept = 0 } } };
        if (options.Dictation is { } choices) data = choices.In(data);
        if (options.Features is { } features) data = features.In(data);
        // Feedback experiment 1: dictation Block 7 would hold or drop as too unsure is typed, so the tester sees it (in red).
        if (options.Feedback) data = FeedbackLog.TypingUnsure(data);
        // 20 Dec 2026: the user's own words, learnt from corrections or added with "vocabulary".
        files ??= new UserFiles(UserFile.DefaultFolder);
        var ownWords = files.Words;
        data = data with { Formatting = data.Formatting with { User = ownWords }, Config = data.Config with { AppAliases = apps.WithOtherNames(files.Apps.With(data.Config.AppAliases)) } };
        if (ownWords.Problem is { } ownWordsProblem) print($"  Vocabulary: {ownWordsProblem}");
        return data;
    }

    /// <summary>Starts everything; when this returns, it listens.</summary>
    /// <param name="started">Gets each part as it starts. The caller stops them, also when this throws.</param>
    public static async Task<EngineParts> StartAsync(VoiceEngine engine, VoiceOptions options, OwnConsole.Snapshot? ownConsole, StopList started, CancellationToken stop)
    {
        Action<string> print = engine.Print;
        LogSession.Begin();
        // Screen perception (16 Dec 2026): per-monitor DPI aware v2 before any window or UI Automation
        // thread exists, so UIA rects, clicks, captures and the numbers overlay are all physical pixels.
        // The host asks for it first thing (its manifest, or this same call); here it is only checked.
        var perMonitorDpi = Dpi.UsePerMonitorV2() || Dpi.ProcessIsPerMonitorAware();
        var clock = new SystemClock();
        // Block 12's app index (the partner's Start-menu scan): "open spotify" for any installed app.
        var apps = AppIndex.Scan();
        var program = engine.Host.Window is { } own ? new Assistant.Act.Platform.HostProgram(own.Name, own.Show, own.Read is null ? null : window => own.Read(window) is { } read ? Seen(read) : null) { Quit = own.Quit } : null;
        if (program is not null) apps = apps.With(program);
        stop.ThrowIfCancellationRequested();
        started.Starting = EngineProblemKind.BrokenSettings;
        var files = engine.Host.Files ?? new UserFiles(UserFile.DefaultFolder);
        // Stopped last, so what was learnt until then is in its file when the program ends.
        started.Add("user files", () => new ValueTask(files.Saved));
        var data = LoadSettings(options, apps, print, files);
        // Only for a server of our own: without one, whatever is at that port is what was asked for.
        if (options.StartSlm && options.WavPath is null) data = await ModelPort.FreeAsync(data, print).WaitAsync(stop).ConfigureAwait(false);
        var assist = LanguageAssist.Create(data.Config.Slm);
        started.Add("model client", assist as IDisposable);
        started.Starting = EngineProblemKind.Other;
        var windows = started.Add("windows", new WindowsPlatform(host: program, onlyIn: options.OnlyIn));
        var fence = windows.Fence;
        if (fence is not null) fence.Broke += engine.OnFence;
        if (engine.Host.Overlay is { } overlay)
            windows.Overlay.Look = () => overlay() is { } look ? new NumbersLook(System.Drawing.Color.FromArgb(unchecked((int)look.Line)), System.Drawing.Color.FromArgb(unchecked((int)look.OnLine)), look.NumberFont) : null;
        var screen = new LiveScreenModel(windows, clock);
        var capabilities = fence is null ? Assistant.Act.Capabilities.WindowsCapabilities.Create(windows.Platform.Input) : Assistant.Act.Platform.Fence.Capabilities;
        var safety = new SafetyOptions { RiskWords = data.Config.RiskWords };
        // Phase 1 (17 Dec 2026, act.check_keys, off by default): press_keys reads the screen before and after.
        // 20 Dec 2026 (understand.yaml dictation): long text is pasted, never at the desktop, and into the window spoken at.
        var dictation = data.Config.Dictation;
        var insertion = new Assistant.Act.Platform.TextInsertion(fence?.Around(new Win32Clipboard()) ?? new Win32Clipboard())
        {
            Paste = dictation.Paste,
            PasteOverChars = dictation.PasteOverChars,
            PasteAlwaysIn = dictation.PasteAlwaysIn,
            PasteNeverIn = dictation.PasteNeverIn,
            CheckTarget = dictation.CheckTarget,
            ReturnToApp = dictation.ReturnToApp,
        };
        VoiceSession? hearing = null; // set below
        var executor = started.Add("actions", new Executor(new SafetyGate(safety),
            HandlerSet.Create(windows.Platform with
            {
                CheckKeys = data.Config.Act.CheckKeys, Insertion = insertion,
                // 23 Dec 2026: a small picture says whether a click did anything.
                Watch = data.Config.Act.CheckPicture ? windows.Platform.Watch : null,
            }, apps.Apps, capabilities), screen, clock,
            new ExecutorOptions { WindowOf = screen.WindowOf, InsertionTime = TimeSpan.FromSeconds(3), SlowAppTime = TimeSpan.FromSeconds(8),
                // 28 Dec 2026: a question does not run out while its answer is being said.
                Answering = () => Volatile.Read(ref hearing)?.IsHearing == true }));
        // Block 8: the session publishes on the bus, which alone hands intents to Blocks 9 + 10; Part 2's ids come from it.
        var bus = started.Add("intent bus", new IntentBus(executor, clock));
        // Wordings said yes to ("start a new numbered list"), on this PC only: %LOCALAPPDATA%\VoiceAccess\personal_phrases.tsv.
        var pipeline = new UnderstandPipeline(data, clock, new Sequence(bus.NextId), assist: assist, phrases: files.Phrases)
        {
            History = files.HistoryFor(data.Config.Dictation),
        };
        // Block 6b also sees the volume and brightness, and can look for a control that is off screen.
        var status = new Assistant.Act.Capabilities.SystemStatus(capabilities);
        status.Refresh();
        pipeline.Escalation.SystemStatus = status.Line;
        pipeline.DefaultBrowser = Assistant.Act.Platform.Windows.DefaultBrowser.Name;
        Assistant.Understand.Assist.WebSteps.DefaultBrowser = Assistant.Act.Platform.Windows.DefaultBrowser.Name;
        pipeline.Escalation.Search = screen;
        // Phase 1 (17 Dec 2026, slm.plan_cache, off by default): plans that ran to the end, on this PC only.
        if (data.Config.Slm.PlanCache) pipeline.Escalation.Plans = new PlanCache(files.In(PlanCache.FileName));

        // Screen perception (16 Dec 2026): the OCR engine, NPU TextRecognizer when Windows serves it to this app, else Windows OCR.
        var (ocr, ocrNotes) = await Assistant.Perception.ScreenTextReaders.BestAsync(stop).ConfigureAwait(false);

        print("Loading Blocks 1-4 (VAD and Parakeet; a few seconds)...");
        started.Starting = EngineProblemKind.MissingModels;
        var speech = started.Add("speech", VoicePcSpeechSource.Create(new VoicePcOptions
        {
            ModelsDir = options.Models?.Speech ?? options.ModelsDir,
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
            MicrophoneId = options.MicrophoneId,
            Played = options.Played,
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
            Model = options.SpeechModel ?? data.Config.Speech.Model ?? new VoicePcOptions().Model,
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
        }, clock));
        started.Starting = EngineProblemKind.Other;
        stop.ThrowIfCancellationRequested();
        speech.OnEvent += e =>
        {
            if (e is CaptureStatusChanged microphone) engine.OnMicrophone(MicrophoneProblem(microphone.Status));
        };
        // Hands-free as the user has it: also after a double tap of the talk key, but not while a smile opens the microphone for
        // one utterance. This can be the keyboard hook's thread, so the news goes on elsewhere.
        ListenOnce? listenOnce = null;
        var handsFree = options.HandsFree;
        speech.Activation.Changed += () =>
        {
            var on = speech.Activation.HandsFree;
            if (on == handsFree || listenOnce is { IsOpen: true }) return;
            handsFree = on;
            // What it is by then: two quick changes may change places on the way.
            ThreadPool.QueueUserWorkItem(_ => engine.OnHandsFree(Volatile.Read(ref handsFree)));
        };

        // Block 11: the partner's status bar, in this process on its own UI thread (never for a replayed
        // file). BarFeed turns our path into his events; his buttons come back as Block 8 intents.
        var feed = options.Bar && options.WavPath is null ? new BarFeed(speech.Clock) { OurName = windows.Platform.Host?.Name, NoDictation = data.Config.Dictation.IsOff, FollowsFocus = BarFeed.SaysItFollows(options, data) } : null;
        // Feedback experiment 1 (--feedback only): its own log of the words dictated and what the tester does to them.
        var feedback = FeedbackLog.For(options, data.Config.Feedback, clock);
        // ... and where each dictation landed in the document (UI Automation's text pattern), read every 300 ms.
        var documents = started.Add("document text", feedback is null ? null : new UiaDocumentText());
        var tracker = documents is null ? null : new DocumentTracker(documents, data.Config.Feedback, clock);
        // Vision lane (18 Dec 2026): its voice command phrases are read either way, only so that "camera on" said without
        // --gesture gets "Gestures are off" instead of going to Part 2. Everything else exists only with --gesture.
        started.Starting = EngineProblemKind.BrokenSettings;
        var visionPhrases = LoadVisionPhrases(options.Gesture.On, print);
        VoiceSession? visionSession = null;
        var vision = started.Add("gestures", options.Gesture.On ? StartVision() : null);
        started.Starting = EngineProblemKind.Other;
        var session = started.Add("session", new VoiceSession(options, data, pipeline, screen, bus, windows, speech, clock, print, feed, ownConsole, feedback, tracker, ocr,
            visionPhrases, vision, new Assistant.Perception.MarkedCapture()) {
                Pairs = files.Corrections,
                // Only for a program that shows it: the console has its own window full of words.
                Activity = engine.Host.Files is null ? null : new ActivityFeed(files.Activity),
                Dictated = engine.Host.Dictated,
            });
        Volatile.Write(ref hearing, session);
        engine.Host.Dictated?.Connect(session);
        visionSession = session;
        session.ModeChanged += engine.OnMode;
        if (vision is not null)
        {
            // Vision lane: gestures and dwell clicks go through the session onto Block 8; speech holds face gestures back;
            // the smile opens the microphone for one utterance.
            vision.Publish = session.PublishVisionAsync;
            vision.PublishNow = session.PublishVisionNowAsync;
            vision.ShownChanged += engine.OnCameraShown;
            var cameraWasOn = false;
            vision.LookChanged += look =>
            {
                if (look.CameraOn == cameraWasOn) return;
                cameraWasOn = look.CameraOn;
                engine.OnCameraOn();
            };
            vision.Answer = session.GestureAnswerAsync;
            speech.OnSpeechStarted += _ => vision.SpeechStarted();
            speech.OnSpeechEnded += _ => vision.SpeechEnded();
            vision.TalkKeyHeld = () => speech.Activation.TalkKeyHeld;
            // Step 9: Parakeet's decode times, so the lane steps down when the camera slows it; step-downs on the console.
            speech.OnDecoded += d => vision.Decoded(d.UtteranceId, d.DecodeMs);
            speech.OnAudio += a => vision.AudioDecoded(a.UtteranceId, a.Ms);
            vision.Note = print;
            listenOnce = new ListenOnce(speech, TimeSpan.FromMilliseconds(vision.Config.Face.ListenWaitMs));
            vision.ListenOnce = listenOnce.Start;
            // For its log: why nothing happened can only be told with these.
            vision.Around = () => new Assistant.Vision.LaneSurroundings(engine.Paused, speech.Activation.HandsFree, engine.PracticeFromTheStart is not null);
            if (feed is not null)
            {
                listenOnce.Changed += open => feed.Fact(now => new Bar.ListensOnce(now, open));
                vision.News += news => feed.Fact(now => news.Kind switch
                {
                    Assistant.Vision.LaneNewsKind.Gesture => new Bar.GestureDid(now, news.Gesture, news.Action),
                    Assistant.Vision.LaneNewsKind.GestureIsOff => new Bar.SmallNote(now, Bar.SmallNoteKind.GestureIsOff, news.Gesture),
                    Assistant.Vision.LaneNewsKind.GestureHeld => new Bar.SmallNote(now, Bar.SmallNoteKind.GestureHeld, news.Gesture) { HeldBy = news.HeldBy is { } why ? ContractEnum.ToWire(why) : "" },
                    Assistant.Vision.LaneNewsKind.PointerStuck => new Bar.SmallNote(now, Bar.SmallNoteKind.PointerStuck),
                    Assistant.Vision.LaneNewsKind.ThumbTooEarly => new Bar.ThumbNotTaken(now, TooEarly: true),
                    _ => new Bar.CameraWentOff(now, news.Minutes, news.Why),
                });
            }
            // Not through the feed: the camera closes after that has ended, and "Camera on" has to be true until then.
            if (engine.Host.Bar is { } light) vision.LookChanged += look => light.Post(new Bar.CameraIs(global::VoicePc.MonoClock.Now, look.CameraOn, look.Gestures, look.Points, look.TwoPeople, look.Click, look.Thumbs));
            if (engine.Host.Overlay is { } drawn) vision.Colors = () => engine.Host.Bar is not { HasFailed: true } && drawn() is { } look ? new Assistant.Vision.LaneColors(look.Line, look.Halo, look.OnLine) : null;
        }
        started.Add("listen once", listenOnce);
        // His close button is "Close Cue". What that ends is the host's to say.
        Func<global::VoicePc.RecognitionMode, IReadOnlyList<global::VoicePc.Feedback.HelpSection>> help = mode => BarHelp.Sections(data.Commands, mode, !data.Config.Dictation.IsOff, options.Dictation?.StartsInTextBoxes, camera: vision is not null && options.Gesture.Camera, points: vision is not null && options.Gesture.Head);
        // The program's own bar, when it has one (stage 6 of the new UI).
        var bar = started.Add<IBarKeeper?>("bar", feed is null ? null : engine.Host.Bar is { } hostBar ? new HostBarKeeper(feed, engine, hostBar, new HostBarButtons
        {
            TalkKey = engine.TalkKeyName,
            FollowsFocus = feed.FollowsFocus,
            HandsFree = () => speech.Activation.ToggleHandsFree(),
            Mode = session.ModePressed,
            Stop = () => { _ = session.StopPressedAsync(); },
            Undo = session.UndoPressed,
            Answer = session.AnswerPressed,
            TypeIt = session.TypeItPressed,
            AskAgain = session.AskAgainPressed,
            CameraOff = () => vision?.Command(Assistant.Vision.VisionCommand.CameraOff, "the bar"),
            Help = help,
            PlaysSound = length => PauseFor(speech.Activation, length),
        }) : new BarKeeper(feed, engine, async mode => new BarWindow(await FeedbackBar.StartAsync(new FeedbackBarOptions
        {
            Activation = speech.Activation,
            Earcons = engine.Sounds,
            // "Right Shift" in the app, "RightShift" in the console as always.
            TalkKeyName = engine.Host.Window is null ? speech.TalkKeyName : engine.TalkKeyName,
            StartMode = mode?.Mode ?? global::VoicePc.RecognitionMode.Command,
            FollowsFocus = feed.FollowsFocus && mode is not { Policy: global::VoicePc.Routing.ModePolicy.Manual },
            OnStop = () => { _ = session.StopPressedAsync(); },
            // The island's Yes / No on Block 9's question: the same path as a spoken "yes" / "no".
            OnAnswer = session.AnswerPressed,
            OnModeRequested = session.ModePressed,
            Help = help,
        }).ConfigureAwait(false))));
        if (bar is not null) await engine.UseBarAsync(bar).ConfigureAwait(false);
        // Feedback experiment 1: the panel with the last dictations' words (topmost, never takes focus).
        started.Add("feedback panel", tracker is null || !options.Act ? null
            : await FeedbackPanel.StartAsync(new PanelOptions(tracker, data.Config.Feedback, session.FeedbackDeleteAsync)).ConfigureAwait(false));
        // ... and the mark hotkey: dictated words selected in the app are marked wrong.
        var markHotkey = started.Add("mark hotkey", tracker is null || !options.Act ? null : MarkHotkey.Register(data.Config.Feedback.MarkHotkey, session.FeedbackMarkPressed));
        // Vision lane: the camera hotkey (gesture.hotkey, Ctrl+Alt+X), with --gesture only.
        var cameraHotkey = started.Add("camera hotkey", vision is null ? null : MarkHotkey.Register(Hotkey.Parse(vision.Config.Hotkey), () => vision.HotkeyPressed()));
        // 20 Dec 2026: other apps' sound goes down while the user speaks. Never for a replayed file.
        var quietAudio = started.Add("other apps' sound", options.WavPath is not null || fence is not null || QuietAudioWhileSpeaking.IsOff(dictation) ? null
            : new QuietAudioWhileSpeaking(dictation, new WindowsQuietPlatform(), files.In(QuietAudioWhileSpeaking.JournalName), why => print($"  (other apps' sound: {why})")));
        if (quietAudio is not null) speech.OnEvent += quietAudio.On;
        foreach (var note in speech.Notes) print($"  {note}");
        if (ownConsole is not null) print($"  Never acted on: {session.GuardedConsole} (the window this console runs in, found at start-up)");
        print($"  Block 12 app index: {apps.Count} installed apps ({apps.Count - apps.FromAppsFolder} Start-menu shortcuts, " +
            $"{apps.FromAppsFolder} more from the Apps folder; {apps.ScanMs} ms), {apps.DisplayNames.Count} names as hotwords. Type apps <name> to look one up");
        stop.ThrowIfCancellationRequested();
        // Block 6b: say whether the model answers (a test question), start it if nothing answers, and say
        // whenever that changes.
        var slm = started.Add("model watch", new SlmWatch(assist, print));
        LateModelServer? late = null;
        var longer = new LongerWatch(engine.LongerRequests, now =>
        {
            feed?.Fact(t => new Bar.LongerRequestsAre(t, now));
            if (now == Bar.LongerRequests.Work) session.LongerRequestsWork();
        });
        session.Longer = () => longer.Now;
        var slmServer = started.Add("model server", await StartSlmAsync().ConfigureAwait(false));
        longer.Answers(slm.IsUp);
        slm.Changed += longer.Answers;
        slm.Changed += session.ModelChanged;
        slm.Start(TimeSpan.FromSeconds(5));
        // 22 Dec 2026: how big the model's prompt cache is over the session, next to the utterance log (numbers only). Started
        // after the server, so its last look at the close comes before the server stops.
        var cacheReader = started.Add("cache reader", options.LogPath is not null && options.WavPath is null && assist is OpenVinoAssist openVino
            && SlmServer.LocalPort(data.Config.Slm.OpenVinoEndpoint) is { } modelPort ? new CacheReader(modelPort, openVino.Usage) : null);
        var cacheLog = started.Add("cache log", cacheReader is null ? null
            : new CacheLog(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(options.LogPath!))!, "cache"), LogSession.Id, cacheReader.LookAsync));
        cacheLog?.Start(CacheLog.Every);
        print($"  Screen: {(perMonitorDpi ? "per-monitor DPI aware" : "NOT per-monitor DPI aware: numbers and clicks may be off on scaled screens")}; numbers overlay ready (say \"show numbers\")");
        foreach (var note in ocrNotes) print($"  OCR: {note}");
        // Two models (17 Dec 2026): "Planner: qwen3-4b; Vision: qwen3.5-4b on demand".
        static string Short(string? id) => id is null ? "?" : id.Split('/')[^1].Replace("-int4-ov", "", StringComparison.OrdinalIgnoreCase).ToLowerInvariant();
        var planner = (assist as OpenAiCompatibleAssist)?.ToolModelId;
        var seeing = assist.VisionModel;
        var visionMode = data.Config.Slm.Vision.Mode == VisionMode.Always ? "always" : "on demand";
        print($"  Planner: {(planner is null ? "not served yet" : Short(planner))}; " + (options.NoVision || !data.Config.Slm.Vision.Enabled || data.Config.Slm.Vision.Mode == VisionMode.Off
            ? "Vision: off (block 6b plans from text)"
            : seeing is not null ? $"Vision: {Short(seeing)} {visionMode}"
            : $"Vision: {visionMode}, but {data.Config.Slm.Vision.Model} is not served yet (6b plans from text)"));
        if (options.OcrMeasure) print("  --ocr-measure: each utterance also OCRs the window in front; timings go to the log as \"ocr\" lines");
        print($"  Log: {options.LogPath ?? "(none)"}{(options.LogWords ? " (with words: development only)" : " (no words)")}");
        if (cacheLog is not null) print($"  Model cache log: {cacheLog.Folder} (sizes only, no words; one line per session in {CacheLog.SessionsFile}). Type cache to see it now");
        print($"  Block 11 bar: {(bar is { IsShown: true } ? "at the top of the screen" : "off")}");
        if (feedback is not null)
        {
            print(feedback.Notice);
            print(FeedbackLog.Changes);
            if (options.ExtraHotwords) print($"  Feedback mode: extra hotwords while dictating ({data.Config.ExtraHotwords.Count}, data/understand.yaml hotwords.extra): {string.Join(", ", data.Config.ExtraHotwords)}.");
            if (options.Act) print(FeedbackLog.HotkeyNotice(data.Config.Feedback.MarkHotkey, markHotkey is not null));
        }
        if (vision is not null)
        {
            foreach (var line in vision.StartLines()) print(line);
            if (cameraHotkey is null) print($"  Vision: the hotkey {vision.Config.Hotkey} is taken by another program; say \"camera on\" / \"camera off\" instead.");
            vision.Watch(bus);
            // Before the camera opens: the first run would begin to measure by itself.
            vision.Guided = engine.Guides;
            vision.Start();
        }
        print(data.Config.Thresholds.NearPhraseAccept > 0
            ? string.Create(CultureInfo.InvariantCulture, $"  Block 5 near-command match: on (at {data.Config.Thresholds.NearPhraseAccept:0.00}, always asks; --no-near-match turns it off)")
            : "  Block 5 near-command match: off");
        stop.ThrowIfCancellationRequested();
        session.Practice = engine.PracticeFromTheStart;
        session.Start();
        if (options.WavPath is null)
        {
            // The speech goes on until the engine stops. When it ends before that, nothing is heard any more.
            _ = speech.Finished.ContinueWith(_ =>
            {
                // It may have said why itself.
                if (!engine.IsStopping && engine.Problem?.Kind != EngineProblemKind.Stopped) engine.OnMicrophone(new EngineProblem(EngineProblemKind.Stopped, "It no longer listens."));
            }, TaskScheduler.Default);
        }
        // Vision lane: started last, so stopped first: a pinch drag still holding the mouse button lets go while the session can still act.
        if (vision is not null) started.Add("held mouse button", async () => await vision.ReleaseHeldButtonAsync().ConfigureAwait(false));
        return new EngineParts
        {
            Apps = apps,
            Commands = data.Commands,
            Assist = assist,
            Pipeline = pipeline,
            Speech = speech,
            Session = session,
            Slm = slm,
            Windows = windows.Platform.Windows,
            SlmServer = slmServer,
            LateModelServer = late,
            Longer = longer,
            CacheLog = cacheLog,
            VisionPhrases = visionPhrases,
            Vision = vision,
        };

        // Block 6b at start-up: a test question if the model answers; else the server started here (it
        // stops with this engine), unless --no-slm-start, a replayed file, or nothing local to start.
        async Task<SlmServer?> StartSlmAsync()
        {
            if (await slm.FirstCheckAsync(TimeSpan.FromSeconds(3)).WaitAsync(stop).ConfigureAwait(false))
            {
                print($"  Block 6b model: {slm.Status()}");
                print($"    {(await slm.TestAsync(TimeSpan.FromSeconds(10)).WaitAsync(stop).ConfigureAwait(false)).Line}");
                return null;
            }
            if (assist is NullAssist)
            {
                print($"  Block 6b model: {slm.Status()}");
                return null;
            }
            var why = !options.StartSlm ? "--no-slm-start" : options.WavPath is not null ? "a replayed file" : null;
            if (why is null && options.ModelServerWhenWanted && !engine.LongerRequests)
            {
                why = "longer requests are off";
                late = started.Add("late model server", new LateModelServer(() => Announced(SlmServer.TryStart(assist, data.Config.Slm, out _, models: options.Models?.Language, cache: options.Models?.LanguageCache))));
            }
            var server = why is null ? SlmServer.TryStart(assist, data.Config.Slm, out why, models: options.Models?.Language, cache: options.Models?.LanguageCache) : null;
            if (Announced(server) is not null) return server;
            print($"  Block 6b model: {slm.Status()}");
            print($"    Not answering, and not started ({why}): a command the grammar does not know gets no second try.");
            print("    Start it in another window: powershell -ExecutionPolicy Bypass -File scripts\\ovms-gpu.ps1 (a line here says when it answers)");
            return null;

            SlmServer? Announced(SlmServer? server)
            {
                if (server is null) return null;
                longer.Loads(true);
                print($"  Block 6b model: not running, so this console starts it ({SlmServer.ScriptName}: OpenVINO Model Server,");
                print("    its default model on the GPU; about 10 s, and it stops when this console does). Commands the grammar");
                print("    knows work meanwhile; a line here says when the model answers.");
                _ = server.Ended.ContinueWith(t =>
                {
                    longer.Loads(false);
                    if (!engine.IsStopping) print($"  (Block 6b: the model server stopped: {t.Result}; grammar only. {SlmServer.ScriptName} runs it by hand)");
                }, TaskScheduler.Default);
                return server;
            }
        }

        // Vision lane (--gesture only): its settings, its log, and the lane. Its phrases never go to Block 6b.
        Assistant.Vision.VisionLane StartVision()
        {
            var config = Assistant.Vision.GestureConfig.Load();
            if (options.Models is { Camera: { } camera, CameraCache: var cache }) config = config with { Models = config.Models with { Folder = camera, CacheFolder = cache } };
            // The app keeps it next to its other logs, and needs none for the mouse alone.
            var log = new Assistant.Vision.VisionLog(options.Gestures is null ? Assistant.Vision.VisionLog.DefaultPath(RepoRoot(), LogSession.Id)
                : options.Gesture.Camera && options.LogPath is { } voiceLog ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(voiceLog))!, "vision", LogSession.Id + ".jsonl") : "", LogSession.Id) { WithoutNames = options.Gestures is not null };
            pipeline.Escalation.ExcludedPhrases = visionPhrases!.Commands.Keys.Concat(Assistant.Vision.DeixisGrammar.Load().Phrases())
                .Select(Assistant.Understand.Text.TextNorm.Simplify).ToHashSet(StringComparer.Ordinal);
            return new Assistant.Vision.VisionLane(options.Gesture, config, log, clock,
                () => speech.Clock.Ms(global::VoicePc.MonoClock.Now) - clock.NowMs,
                (text, warning) => visionSession?.VisionSaid(text, warning), RepoRoot(), program, files.In(Assistant.Vision.ProfileStore.FileName));
        }
    }

    // Vision lane: the phrases of its voice commands (data/gestures.yaml). Without --gesture a file that does not load only
    // costs the "Gestures are off" answer; with it, it stops the start.
    private static Assistant.Vision.VisionPhrases? LoadVisionPhrases(bool gesture, Action<string> print)
    {
        try
        {
            return Assistant.Vision.VisionPhrases.Load();
        }
        catch (Exception e) when (!gesture && e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            print($"  (data/gestures.yaml did not load: {e.Message})");
            return null;
        }
    }

    /// <summary>Nothing is heard while a sound of ours plays, and for a moment after it. False: the user is holding the talk key, so it is not the time.</summary>
    private static bool PauseFor(global::VoicePc.Activation.ActivationController activation, TimeSpan length)
    {
        if (activation.TalkKeyHeld) return false;
        activation.BeginPlayback();
        _ = Task.Delay(length + TimeSpan.FromMilliseconds(120)).ContinueWith(_ => activation.EndPlayback(), TaskScheduler.Default);
        return true;
    }

    /// <summary>No sound from the microphone, in his words; null when it gives sound, starts or stops.</summary>
    internal static EngineProblem? MicrophoneProblem(CaptureStatus status) => status switch
    {
        { State: MicrophoneState.NoDevice or MicrophoneState.AccessDenied or MicrophoneState.Reconnecting } => new EngineProblem(EngineProblemKind.NoMicrophone, status.Detail ?? "The microphone gives no sound."),
        // His bar says "Cue stopped" for the same: his part has ended with an error, and does not start again by itself.
        { State: MicrophoneState.Stopped, Detail: { Length: > 0 } why and not "End of file" } => new EngineProblem(EngineProblemKind.Stopped, $"It no longer listens. {why}"),
        _ => null,
    };

    /// <summary>
    /// Listens to how loud the microphone is, for up to <paramref name="longest"/>. Meanwhile nothing that is said is taken for a
    /// command or a dictation, and nothing is recorded: his "mute", for when the assistant itself speaks.
    /// </summary>
    public async Task<MicrophoneTest> TestMicrophoneAsync(TimeSpan longest, CancellationToken stop)
    {
        var test = new LevelTest();
        var heard = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Hear(SpeechEvent e)
        {
            if (e is not InputLevel level) return;
            test.Take(level); // only ever on his one thread
            if (test.HearsYou) heard.TrySetResult();
        }
        Speech.Activation.BeginPlayback();
        Speech.OnEvent += Hear;
        try
        {
            await Task.WhenAny(heard.Task, Task.Delay(longest, stop)).ConfigureAwait(false);
            return test.Result;
        }
        finally
        {
            Speech.OnEvent -= Hear;
            Speech.Activation.EndPlayback();
        }
    }

    /// <summary>
    /// After the PC was asleep: what no longer answers, in words for a person. Each part is really used: a sound level comes from
    /// the microphone, a tap of the talk key arrives, the model answers a question, and the camera gives new pictures.
    /// </summary>
    public async Task<IReadOnlyList<string>> CheckAsync(VoiceOptions options, bool longerRequests, CancellationToken stop)
    {
        var heard = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Hear(SpeechEvent e)
        {
            if (e is InputLevel) heard.TrySetResult();
        }
        Speech.OnEvent += Hear;
        try
        {
            var microphone = Within(heard.Task, 10);
            var talkKey = TalkKeyCheck.ArrivesAsync(Speech.Activation, options.TalkKey);
            // Only when it has answered before: otherwise it may not be on this PC, or still be starting.
            var model = longerRequests && Slm.HasAnswered ? AnswersAsync() : Task.FromResult(true);
            var camera = Vision is { State.CameraOn: true, Engine: { } pictures } ? MovesOnAsync(() => pictures.Frames, 10) : Task.FromResult(true);
            return
            [
                .. await microphone.ConfigureAwait(false) ? [] : (string[])["the microphone"],
                .. await talkKey.ConfigureAwait(false) ? [] : (string[])["the talk key"],
                .. await model.ConfigureAwait(false) ? [] : (string[])["the language model"],
                .. await camera.ConfigureAwait(false) ? [] : (string[])["the camera"],
            ];
        }
        finally
        {
            Speech.OnEvent -= Hear;
        }

        async Task<bool> AnswersAsync() => SlmServer is not { HasExited: true } && (await Slm.TestAsync(TimeSpan.FromSeconds(20)).WaitAsync(stop).ConfigureAwait(false)).Answered;

        async Task<bool> Within(Task what, int seconds) => await Task.WhenAny(what, Task.Delay(TimeSpan.FromSeconds(seconds), stop)).ConfigureAwait(false) == what;

        async Task<bool> MovesOnAsync(Func<long> count, int seconds)
        {
            var before = count();
            for (var i = 0; i < seconds * 10; i++)
            {
                await Task.Delay(100, stop).ConfigureAwait(false);
                if (count() != before) return true;
            }
            return false;
        }
    }

    // The same control in the words of the parts that act.
    internal static Assistant.Act.Platform.HostControl Seen(WindowControl c) => new(c.Name, c.ControlType, c.AutomationId, [c.Rect.X, c.Rect.Y, c.Rect.Width, c.Rect.Height],
        [.. Enum.GetValues<ControlPattern>().Where(p => Enum.TryParse<WindowPatterns>(p.ToString(), out var pattern) && c.Patterns.HasFlag(pattern))],
        c.IsEnabled, c.IsOffscreen, c.IsPassword, [.. c.Children.Select(Seen)])
    {
        Toggled = c.Toggled,
        Expanded = c.Expanded,
        Selected = c.Selected,
        Range = c.Range,
        Value = c.Value,
    };

    // The top of the repo: the folder logs/ is in (ActLog finds it by Assistant.slnx).
    private static string RepoRoot()
    {
        var logs = Path.GetDirectoryName(ActLog.DefaultPath())!;
        return Path.GetDirectoryName(logs) ?? logs;
    }
}
