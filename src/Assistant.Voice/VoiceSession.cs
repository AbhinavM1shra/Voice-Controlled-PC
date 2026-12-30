using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
using Assistant.Act.Platform.Windows;
using Assistant.Act.Safety;
using Assistant.Contracts;
using Assistant.Speech.VoicePc;
using Assistant.Understand;
using Assistant.Understand.Assist;
using Assistant.Understand.Commands;
using Assistant.Understand.Config;
using Assistant.Understand.Dictation;
using Assistant.Understand.Dictation.Formatting;
using Assistant.Understand.Text;
using VoicePc.Platform.Windows.Focus;
using VoicePc.Platform.Windows.Input;
using VoicePc.Routing;
using VoicePc.Speech;

namespace Assistant.Voice;

/// <summary>
/// The full pipeline, live: the partner's Blocks 1-4 hear an utterance; when speech starts the
/// screen is read (the Part 3 stand-in) so the snapshot is ready when the transcript arrives, and
/// block 6b's menu is sent ahead; Part 2 makes the mode.decision and intent; Block 9 gates it and
/// Block 10 acts. Focus changes keep Part 2's listening mode, and so Block 2's end-of-speech pause,
/// current before anyone speaks. One utterance at a time, in order; the one exception is "stop" or
/// "cancel" said alone while an action runs or Part 2 is still working out the last utterance, which
/// goes to Block 8 at once to cancel it. Anything heard before a stop (or before the user took the
/// mouse or keyboard back, <see cref="TakeoverWatch"/>) and not yet sent is dropped. Block 11: with a
/// <see cref="BarFeed"/>, the partner's status bar shows all of it, and its stop and mode buttons
/// come back here as intents (source pointer) on Block 8.
/// </summary>
public sealed class VoiceSession : IAsyncDisposable
{
    private const int MaxHotwordControls = 100;

    private readonly UnderstandPipeline _pipeline;
    private readonly BarFeed? _bar;
    private readonly UnderstandData _data;
    private readonly LiveScreenModel _screen;
    private readonly IntentBus _bus;
    private readonly WindowsPlatform _windows;
    private readonly VoicePcSpeechSource _speech;
    private readonly IClock _clock;
    private readonly VoiceLog _log;
    private readonly string? _promptLog;
    private readonly ModeSync _mode;
    private readonly OwnConsole _console;
    /// <summary>Screen perception (16 Dec 2026): OCR of a window; null when no engine is available.</summary>
    private readonly IScreenTextReader? _ocr;
    private readonly IScreenImager? _imager;
    // Vision, Week 2: the last image sent to 6b for each utterance (sizes only go to the log).
    private readonly ConcurrentDictionary<int, SlmImage> _looked = new();
    // Vision aim: the aim requests made for each utterance (counts and time only go to the log).
    private readonly ConcurrentDictionary<int, (int Aims, long Ms, int Failed)> _aimed = new();
    private readonly ConcurrentDictionary<int, (int Anchors, int Ambiguous, long Ms)> _anchored = new();
    // Vision fast click: single clicks that skipped the planner, per utterance (a count only goes to the log).
    private readonly ConcurrentDictionary<int, int> _fastClicks = new();
    /// <summary>Vision on demand: how each utterance's 6b planning used the image, for the log.</summary>
    private readonly ConcurrentDictionary<int, SlmEscalation.VisionDecision> _visionDecided = new();

    /// <summary>Talk and act, step 7: answers read aloud (chat.speak or --speak); null when off.</summary>
    private readonly SpokenAnswers? _spoken;
    private readonly Channel<Func<Task>> _work = Channel.CreateUnbounded<Func<Task>>(new UnboundedChannelOptions { SingleReader = true });
    private readonly ConcurrentDictionary<int, ScreenRead> _reads = new();
    private readonly ConcurrentDictionary<int, UtteranceTimes> _times = new();
    /// <summary>Block 6b's reason for not asking the model, by intent id, until the intent is printed.</summary>
    private readonly ConcurrentDictionary<int, string> _notAsked = new();
    private readonly Lock _printGate = new();
    private FocusWatcher? _focus;
    private Task? _worker;
    private ScreenSnapshot? _lastFull;
    private int? _askedIntentId;
    private bool _askedForGood; // that question is about something a wrong yes could not take back
    private int _lastUtteranceId;
    private int _lastSnapshotId;
    private int _acting; // > 0 while the worker waits for Block 10 to finish an action
    /// <summary>Busy while the worker reads the screen and Part 2 (maybe block 6b) works out an utterance or a plan's next step.</summary>
    private readonly BusyCount _understanding = new();
    /// <summary>
    /// The stops (spoken, the bar's button, or the user taking over) and the pauses. Each utterance and
    /// each plan step remembers the generation from when it was heard; if it has gone up since, its
    /// intents are not sent: a slow answer (block 6b, OCR) can never act after a stop.
    /// </summary>
    private readonly PlanHold _hold;
    /// <summary>The user taking the mouse or keyboard back while an utterance is handled; null when --takeover-px 0.</summary>
    private readonly TakeoverWatch? _takeover;
    /// <summary>--hear-files: the same for the whole test, also between commands (<see cref="HandsOffEnded"/>); else null.</summary>
    private readonly TakeoverWatch? _handsOff;
    private LowLevelMouseHook? _mouseHook;
    private readonly ConcurrentDictionary<int, Task<ActionResult>> _stoppedAtOnce = new();
    /// <summary>The utterances whose "pause" was taken when it was heard; true: a plan was running, false: words were still being worked out.</summary>
    private readonly ConcurrentDictionary<int, bool> _pausedAtOnce = new();
    /// <summary>1 while the stop of a takeover is on its way: it stops the step that runs, not the plan.</summary>
    private int _takeoverStop;
    /// <summary>act.pause_plans: a pause left out what was said after the plan's words; the bar says so once the plan is held.</summary>
    private volatile bool _restNotDone;
    // Block 6b field data (Phase 0, 10 Dec 2026), names only: the repair rules that fired since the
    // last log line, each plan step sent (until its result), and each utterance's plan tool names.
    private readonly ConcurrentQueue<string> _repairs = new();
    private readonly Action<string> _onRepair;
    private readonly ConcurrentDictionary<int, Intent> _planSteps = new();
    private readonly ConcurrentDictionary<int, IReadOnlyList<string>> _planTools = new();

    private sealed record ScreenRead(Task<ScreenSnapshot> Snapshot, long StartedMs)
    {
        public long DoneMs { get; set; }
    }

    public VoiceSession(VoiceOptions options, UnderstandData data, UnderstandPipeline pipeline, LiveScreenModel screen, IntentBus bus,
        WindowsPlatform windows, VoicePcSpeechSource speech, IClock clock, BarFeed? bar = null, OwnConsole.Snapshot? console = null,
        IScreenTextReader? ocr = null, IScreenImager? imager = null)
    {
        _bar = bar;
        _ocr = ocr;
        _imager = imager;
        Options = options;
        // A move of the mouse takes over an action, or a plan that is under way; not words still being worked out.
        _takeover = options.TakeoverPixels > 0 && options.WavPath is null
            ? new TakeoverWatch(options.TakeoverPixels, () => Volatile.Read(ref _acting) > 0 || pipeline.Escalation.AnyQueued) : null;
        _handsOff = options.HearFiles ? new TakeoverWatch(HandsOffPixels) : null;
        _data = data;
        _pipeline = pipeline;
        _screen = screen;
        _bus = bus;
        _windows = windows;
        _speech = speech;
        _clock = clock;
        _hold = new PlanHold(pipeline.Escalation, clock);
        _log = new VoiceLog(options.LogPath, options.LogWords);
        // The planner's live prompt, with words and screen text: only with --log-words (development).
        _promptLog = options.LogWords && options.LogPath is { } logPath
            ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(logPath))!, "slm-prompts.txt")
            : null;
        _console = OwnConsole.Resolve(console ?? OwnConsole.Capture(), windows.Platform.Windows.TopLevelWindows(),
            windows.Platform.Windows.ProcessName);
        _mode = new ModeSync(pipeline.State, mode =>
        {
            speech.SetMode(mode);
            bar?.ModeChanged(mode, pipeline.State.ChosenMode is not null);
        });
        pipeline.Escalation.Log += message =>
        {
            Print($"  (6b: {message})");
            // 21 Dec 2026: with --log-words the planner's answers (in these lines) go beside its prompts, to see why a
            // sentence became a command, an answer or nothing.
            if (_promptLog is not null)
            {
                try
                {
                    File.AppendAllText(_promptLog, $"---- {DateTimeOffset.Now:HH:mm:ss} {message}\n");
                }
                catch (IOException) { } // the log is a development aid
            }
        };
        _onRepair = _repairs.Enqueue;
        SlmRepairs.Fired += _onRepair;
        bus.IntentPublished += intent =>
        {
            if (intent.Args[SlmEscalation.PlanIdArg] is null) return;
            _planSteps[intent.IntentId] = intent;
            if (pipeline.Escalation.PlanTools(intent.IntentId) is { } tools) _planTools.TryAdd(intent.UtteranceId, tools);
        };
        pipeline.Escalation.Prompted += (heard, user, tokens) =>
        {
            Print($"  (6b: prompt {(tokens is int t ? $"{t} tokens" : "size unknown")}, live part {user.Length} chars)");
            if (_promptLog is not null)
            {
                try
                {
                    File.AppendAllText(_promptLog, $"==== {DateTimeOffset.Now:HH:mm:ss} \"{heard}\" ({(tokens is int n ? $"{n} tokens" : "tokens unknown")})\n{user}\n");
                }
                catch (IOException) { } // the log is a development aid
            }
        };
        pipeline.Escalation.NotAsked += (intent, why) => _notAsked[intent.IntentId] = why;
        pipeline.Escalation.Asked += (utteranceId, question) =>
        {
            Print($"  Block 6b asks: {question}");
            bar?.Notice(utteranceId, question);
        };
        // Vision, Week 2: 6b sees the window in front, numbered as "show numbers" numbers it.
        if (imager is not null && !options.NoVision) pipeline.Escalation.Look = LookAsync;
        // Vision on demand (17 Dec 2026): the OCR words alone, with no picture, for clicks on text.
        if (!options.NoVision) pipeline.Escalation.ReadText = ReadTextAsync;
        pipeline.Escalation.VisionDecided += (utteranceId, decision) => _visionDecided[utteranceId] = decision;
        // OCR text pointing: Block 5 checks pointed-at words against the last OCR read.
        pipeline.ScreenText = TextOnScreen;
        pipeline.Escalation.Said += (utteranceId, answer) =>
        {
            Print($"  Block 6b says: {answer}");
            bar?.Notice(utteranceId, answer);
        };
        // Talk and act (21 Dec 2026): the planner's answer to a question, held long enough to read, and its
        // notes while it writes ("Writing...") or when a written text could not be typed.
        if ((options.Speak || data.Config.Chat.Speak) && options.WavPath is null) _spoken = new SpokenAnswers();
        pipeline.Escalation.Answered += (utteranceId, answer) =>
        {
            Print($"  Answer: {answer}");
            bar?.Notice(utteranceId, answer, hold: AnswerHold(answer));
            if (_spoken is { } voice) _ = voice.SpeakAsync(answer);
        };
        pipeline.Escalation.ChatNotice += (utteranceId, note) =>
        {
            Print($"  ({note})");
            bar?.Notice(utteranceId, note);
        };
        pipeline.Escalation.Looked += (utteranceId, image) =>
        {
            _looked[utteranceId] = image;
            Print($"  (6b sees the window: {image.Width}x{image.Height}, {image.Marks.Count} numbers, {image.Jpeg.Length / 1024} KB, {image.CaptureMs} ms)");
        };
        pipeline.Escalation.Aimed += (utteranceId, aims, ms, failed) =>
        {
            _aimed.AddOrUpdate(utteranceId, (aims, ms, failed), (_, was) => (was.Aims + aims, was.Ms + ms, was.Failed + failed));
            Print($"  (6b aimed {aims} click{(aims == 1 ? "" : "s")} in {ms} ms{(failed > 0 ? $", {failed} failed" : "")})");
        };
        pipeline.Escalation.FastClicked += utteranceId => _fastClicks.AddOrUpdate(utteranceId, 1, (_, n) => n + 1);
        pipeline.Escalation.TextAnchored += (utteranceId, anchors, ambiguous, ms) =>
        {
            _anchored.AddOrUpdate(utteranceId, (anchors, ambiguous, ms), (_, was) => (was.Anchors + anchors, was.Ambiguous + ambiguous, was.Ms + ms));
            Print($"  (6b placed {anchors} point{(anchors == 1 ? "" : "s")} from OCR text{(ambiguous > 0 ? $", {ambiguous} ambiguous" : "")}, {ms} ms)");
        };
    }

    /// <summary>
    /// Vision, Week 2: the snapshot's window as a JPEG with each control's number drawn on it (the
    /// numbers are the control ids, as the numbers overlay shows them). The window is the one the
    /// snapshot was read from, else the window in front when it is the same app.
    /// </summary>
    private async Task<SlmImage?> LookAsync(ScreenSnapshot snapshot, CancellationToken cancel)
    {
        if (_imager is null) return null;
        var window = _screen.WindowOf(snapshot.SnapshotId);
        if (window == 0)
        {
            var windows = _windows.Platform.Windows;
            var front = windows.Foreground();
            var process = Path.GetFileNameWithoutExtension(snapshot.FocusedApp.Process);
            if (front == 0 || !string.Equals(windows.ProcessName(windows.ProcessIdOf(front)), process, StringComparison.OrdinalIgnoreCase)) return null;
            window = front;
        }
        var vision = _data.Config.Slm.Vision;
        var marks = ImageMarks.Pick(snapshot, vision.MaxMarks);
        // OCR text pointing (17 Dec 2026): the same window read with OCR alongside the capture, so
        // block 6b can place "the word Accuracy" by where OCR saw it.
        var watch = Stopwatch.StartNew();
        var reading = OcrForLook(window, snapshot);
        var image = await _imager.CaptureAsync(window, marks, vision.MaxImageWidth, vision.JpegQuality, cancel).ConfigureAwait(false);
        var (text, textMs) = await TextForLook(reading, window, watch).ConfigureAwait(false);
        return new SlmImage(image.Jpeg, image.Width, image.Height, image.Area, image.Scale, snapshot.SnapshotId)
        {
            Marks = image.Marks,
            CaptureMs = image.CaptureMs + image.EncodeMs,
            PointScale = vision.PointScale,
            Text = text,
            TextMs = textMs,
        };
    }

    /// <summary>
    /// Vision on demand (17 Dec 2026): the snapshot's window read with OCR (the last read when it is
    /// fresh, as <see cref="LookAsync"/> takes it) and no picture: an <see cref="SlmImage"/> with no
    /// JPEG, the OCR area as its area at scale 1. Null when OCR is off or found no words in time.
    /// </summary>
    private async Task<SlmImage?> ReadTextAsync(ScreenSnapshot snapshot, CancellationToken cancel)
    {
        var window = _screen.WindowOf(snapshot.SnapshotId);
        if (window == 0)
        {
            var windows = _windows.Platform.Windows;
            var front = windows.Foreground();
            var process = Path.GetFileNameWithoutExtension(snapshot.FocusedApp.Process);
            if (front == 0 || !string.Equals(windows.ProcessName(windows.ProcessIdOf(front)), process, StringComparison.OrdinalIgnoreCase)) return null;
            window = front;
        }
        var watch = Stopwatch.StartNew();
        if (OcrForLook(window, snapshot) is not { } reading) return null;
        var (text, textMs) = await TextForLook(reading, window, watch).WaitAsync(cancel).ConfigureAwait(false);
        var area = reading.Cached?.Area ?? (reading.Reading is { IsCompletedSuccessfully: true } done ? done.Result.Area : null);
        if (text.Count == 0 || area is not { Count: 4 }) return null;
        return new SlmImage([], area[2], area[3], area, 1, snapshot.SnapshotId)
        {
            PointScale = _data.Config.Slm.Vision.PointScale,
            Text = text,
            TextMs = textMs,
        };
    }

    /// <summary>
    /// OCR for <see cref="LookAsync"/>: the last read when it is of the same window and controls
    /// within perception.cache_ms (Cached), else a new read limited to perception.timeout_ms, as
    /// <see cref="OcrFuseAsync"/> does. Null when OCR is off. A new read is kept as the last read.
    /// </summary>
    private (ScreenTextRead? Cached, Task<ScreenTextRead>? Reading)? OcrForLook(nint window, ScreenSnapshot snapshot)
    {
        if (!OcrOn) return null;
        var perception = _data.Config.Perception;
        var key = OcrTrigger.ScreenKey(window, snapshot);
        lock (_ocrGate)
        {
            if (_lastOcr is { } last && last.Key == key && _clock.NowMs - last.AtMs <= perception.CacheMs) return (last.Read, null);
        }
        var limit = new CancellationTokenSource(perception.TimeoutMs);
        var reading = Task.Run(async () =>
        {
            try
            {
                var read = await _ocr!.ReadAsync(window, 1, limit.Token).ConfigureAwait(false);
                Remember(key, read);
                return read;
            }
            finally
            {
                limit.Dispose();
            }
        });
        return (null, reading);
    }

    /// <summary>
    /// The OCR words for the image, in screen pixels (WinRtOcrReader gives physical screen rects,
    /// not image ones), and the read's time. Empty when OCR is off, failed, read another window, or
    /// is not done in time: perception.timeout_ms, and never past slm.vision.capture_timeout_ms less
    /// a margin, so a slow read cannot cost the image itself (the read goes on and is cached).
    /// </summary>
    private async Task<(IReadOnlyList<SlmTextLine> Text, long Ms)> TextForLook((ScreenTextRead? Cached, Task<ScreenTextRead>? Reading)? ocr, nint window, Stopwatch watch)
    {
        if (ocr is not { } o) return ([], 0);
        ScreenTextRead? read = o.Cached;
        if (read is null && o.Reading is { } reading)
        {
            var budget = Math.Min(_data.Config.Perception.TimeoutMs, _data.Config.Slm.Vision.CaptureTimeoutMs - 40) - watch.ElapsedMilliseconds;
            try
            {
                read = budget > 0 ? await reading.WaitAsync(TimeSpan.FromMilliseconds(budget)).ConfigureAwait(false) : null;
            }
            catch (Exception)
            {
                read = null; // OCR is an aid here: any failure leaves the image without words
            }
            if (read is null)
            {
                _ = reading.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                Print($"  (OCR for the image: not ready in time, {watch.ElapsedMilliseconds} ms; 6b points without it)");
                return ([], 0);
            }
        }
        if (read is null || (read.Window != 0 && read.Window != window)) return ([], 0);
        var lines = read.Lines
            .Select(l => new SlmTextLine(l.Text, l.Rect, [.. l.Words.Select(w => new SlmTextWord(w.Text, w.Rect))]))
            .ToList();
        return (lines, o.Cached is null ? watch.ElapsedMilliseconds : 0);
    }

    public VoiceOptions Options { get; set; }

    public Mode? ListeningMode => _mode.Current;

    /// <summary>The window this app runs in: its console, or the program whose terminal it is (OwnConsole, 10 Dec). See <see cref="WhyNotOnConsole(Intent, bool, Func{bool})"/>.</summary>
    public string GuardedConsole => _console.Description;

    /// <summary>The guarded console's description when the window in front is it, else null.</summary>
    private string? OnOwnConsole()
    {
        var front = _windows.Platform.Windows.Foreground();
        return _console.Owns(front, front == 0 ? 0 : _windows.Platform.Windows.ProcessIdOf(front)) ? _console.Description : null;
    }

    public void Start()
    {
        _speech.OnSpeechStarted += s =>
        {
            Times(s.UtteranceId).SpeechStartMs = s.TMs;
            StartScreenRead(s.UtteranceId);
            ReadSite();
        };
        _speech.OnSpeechEnded += e =>
        {
            var times = Times(e.UtteranceId);
            times.SpeechEndMs = e.SpeechEndMs;
            times.ClosedMs = e.ClosedMs;
            if (e.Cancelled)
            {
                _reads.TryRemove(e.UtteranceId, out _);
                _times.TryRemove(e.UtteranceId, out _);
                Print($"#{e.UtteranceId} (cancelled)");
                SayNotHeard(NotHeard.Discarded, e.UtteranceId, Contracts.Activation.PushToTalk, UtteranceTimes.Between(times.SpeechStartMs, times.SpeechEndMs));
            }
        };
        _speech.OnDecoded += d =>
        {
            var times = Times(d.UtteranceId);
            times.DecodeMs = d.DecodeMs;
            times.Hotwords = d.Hotwords;
            times.Ignored = d.Ignored;
            times.SpeechDbfs = d.SpeechDbfs;
            times.NoiseDbfs = d.NoiseDbfs;
        };
        _speech.OnEvent += e =>
        {
            // 28 Dec 2026: the key was held and nothing in it was speech. The bar says it itself when the microphone sent nothing at all.
            if (e is ListeningEnded { Trigger: ActivationTrigger.PushToTalk, Utterances: 0, Silent: false } hold
                && hold.Reason != SegmentEndReason.Cancelled && hold.Duration >= NotHeard.ShortestHold)
            {
                Print($"  (nothing in that press sounded like speech: {hold.Duration.TotalMilliseconds:0} ms, {hold.SpeechFrames} of {hold.Frames} frames, peak {hold.PeakDbfs:0} dBFS)");
                SayNotHeard(NotHeard.NoSpeech, null, Contracts.Activation.PushToTalk, (long)hold.Duration.TotalMilliseconds,
                    $"speech frames {hold.SpeechFrames} of {hold.Frames}, peak {hold.PeakDbfs.ToString("0", System.Globalization.CultureInfo.InvariantCulture)} dBFS");
            }
        };
        _speech.OnEvent += e =>
        {
            if (e is UtteranceStarted started) _hearing[started.UtteranceId] = true;
            else if (e is TranscriptFinal or RecognitionError or UtteranceEnded { Segment.EndReason: SegmentEndReason.Cancelled })
                _hearing.TryRemove(e switch { TranscriptFinal f => f.Segment.Id, RecognitionError r => r.UtteranceId, UtteranceEnded u => u.Segment.Id, _ => 0 }, out _);
        };
        _speech.OnFinal += speech =>
        {
            // Step 7 (21 Dec 2026): while an answer is read aloud the microphone hears the assistant itself.
            // "stop" ends the reading; anything else heard then is not acted on.
            if (_spoken is { IsSpeaking: true } voice)
            {
                if (IsStopWords(speech.Text, _data.Commands)) voice.Stop();
                _reads.TryRemove(speech.UtteranceId, out _);
                _times.TryRemove(speech.UtteranceId, out _);
                Print($"#{speech.UtteranceId} (heard while an answer was read aloud: not acted on)");
                SayNotHeard(NotHeard.WhileSpeaking, speech.UtteranceId, speech.Activation, speech.AudioMs);
                return;
            }
            // 28 Dec 2026: "Should I think more?" answered with yes held up everything said after it for over two minutes.
            // Any new words, "stop" too, end the thinking, so they never wait for it.
            if (_pipeline.Escalation.StopThinking(speech.UtteranceId)) Print("  (stopped thinking it over: something new was said)");
            // "stop" while an action runs (review issue 6): straight to Block 8 like the bar's stop
            // button, not behind the action on the worker. Everything else still waits its turn.
            // Also while Part 2 is still working out the last utterance (block 6b can take seconds),
            // so a stop said then stops it before its intents are sent.
            var busy = Volatile.Read(ref _acting) > 0 || _understanding.IsBusy;
            if (StopsAtOnce(speech, acting: busy, asking: _bus.Pending is not null, _data.Commands))
                _stoppedAtOnce[speech.UtteranceId] = StopAtOnceAsync(speech);
            else if (PausesAtOnce(speech, planning: _data.Config.Act.PausePlans && (_pipeline.Escalation.AnyQueued || _understanding.IsBusy), asking: _bus.Pending is not null, Options))
            {
                var planRuns = _pipeline.Escalation.AnyQueued;
                _pausedAtOnce[speech.UtteranceId] = planRuns;
                _hold.Ask();
                if (planRuns) _bar?.Notice(speech.UtteranceId, BarFeed.Pausing);
            }
            var heardIn = _hold.Generation;
            Post(() => HeardAsync(speech, heardIn));
        };
        _speech.OnNoSpeech += none => Post(() =>
        {
            _reads.TryRemove(none.UtteranceId, out _);
            _times.TryRemove(none.UtteranceId, out var times);
            Print($"#{none.UtteranceId} ({(times?.Ignored is { } why ? $"not acted on, {why}" : "sound but no words")}, {none.AudioMs} ms: speech.no_speech)");
            SayNotHeard(times?.Ignored is null ? NotHeard.NoWords : NotHeard.Ignored, none.UtteranceId, none.Activation, none.AudioMs, times?.Ignored, times);
            return Task.CompletedTask;
        });
        _speech.OnPartial += partial => Print($"  ... {partial.Text}");
        _speech.OnNotice += notice => Print($"  ({notice})");
        // 20 Dec 2026. Both come on the keyboard hook's thread, so the work goes elsewhere at once.
        _speech.OnDiscardAsked += () => ThreadPool.QueueUserWorkItem(_ =>
            _bar?.Notice(Volatile.Read(ref _lastUtteranceId), PressAgainToDiscard, warning: true, TimeSpan.FromSeconds(_data.Config.Dictation.ConfirmCancelWithinS)));
        _speech.OnTypeLast += () => ThreadPool.QueueUserWorkItem(_ => TypeLastPressed());
        _speech.OnUserKey += () => Volatile.Write(ref _lastUserKey, Environment.TickCount64);
        if (_data.Config.Dictation.LearnCorrections && Options.WavPath is null)
        {
            _corrections = new CorrectionWatch(() => UiaWatchedField.Focused(_windows.Platform.Tree), Learn);
            _speech.OnUserKey += _corrections.OnKey;
            _speech.OnSpeechStarted += _ => _corrections.Finish();
        }
        if (_data.Formatting.Modes.Any(m => m.Sites.Count > 0)) _pipeline.Site = SiteOf;
        _bus.ResultPublished += result =>
        {
            // Each plan step's outcome as its own log line (Phase 0, 10 Dec 2026). Step 1's line
            // leaves the repairs to the utterance's own line, written after it.
            if (result.Status != ActionStatus.NeedsConfirm && _planSteps.TryRemove(result.IntentId, out var planned))
            {
                var first = planned.Args[SlmEscalation.PlanStepArg] is JsonValue v && v.TryGetValue<int>(out var n) && n == 1;
                _log.Write(VoiceLog.StepEntry(planned, result, first ? [] : DrainRepairs()));
            }
            // "stop" ends every queued 6b plan: no later step is sent.
            // The stop of a takeover ends only the step that runs; TookOverAsync has seen to the plan (act.pause_plans).
            if (result.Action == IntentAction.Stop && Interlocked.Exchange(ref _takeoverStop, 0) == 0)
            {
                _hold.Stop();
                _pipeline.Escalation.StopPlanning(); // the model's request itself, so the worker goes on at once
                _restNotDone = false;
                var paused = _pipeline.Escalation.DropPaused();
                if (_pipeline.Escalation.ForgetAll() > 0 || paused) Print("  (Block 6b: stop: the rest of the plan is dropped)");
            }
            // Block 6b's planner queue: each step's result sends the next step, bound to a fresh screen.
            if (_pipeline.Escalation.IsQueued(result.IntentId))
            {
                var stepOf = _hold.Generation;
                if (result.Status != ActionStatus.NeedsConfirm) Post(() => NextStepAsync(result, stepOf));
            }
            if (result.IntentId == _askedIntentId && result.Status == ActionStatus.Dropped && result.Say is null)
            {
                _askedIntentId = null;
                Print("  (Block 9: no yes or no within 10 s: dropped)");
                // The parts that waited for the answer go now, not at the next words: a plan among them would still count as running.
                Post(() =>
                {
                    if (_held?.AskedIntentId == result.IntentId) DropHeld("the question had no answer");
                    return Task.CompletedTask;
                });
            }
        };

        if (_bar is not null)
        {
            _speech.OnEvent += _bar.Speech; // his Blocks 1-4: mic, levels, captions, transcripts
            _bar.Watch(_bus);               // Block 8: each intent and its action.result
        }

        Post(FocusMovedAsync); // the mode before the first word
        _worker = Task.Run(WorkAsync);
        StartTakeoverWatch();
        _speech.Start();
        _focus = new FocusWatcher();
        _focus.Changed += _ => Post(FocusMovedAsync);
        _focus.Failed += message => Print($"  ({message}: the listening mode will not follow focus)");
        _focus.Start();
    }

    /// <summary>Runs on the session's worker, after anything queued before it.</summary>
    public void Post(Func<Task> work) => _work.Writer.TryWrite(work);

    /// <summary>28 Dec 2026: something was said and no words came of it: a line in the log, and one on the bar when it was meant for the app.</summary>
    private void SayNotHeard(string why, int? utteranceId, Contracts.Activation activation, long? audioMs, string? detail = null, UtteranceTimes? times = null)
    {
        _log.Write(VoiceLog.NotHeardEntry(why, utteranceId, activation, audioMs, detail, times));
        if (NotHeard.Line(why, activation, _speech.TalkKeyName, detail) is { } line)
            _bar?.Notice(utteranceId ?? Volatile.Read(ref _lastUtteranceId), line, hold: NotHeard.Hold);
    }

    // ---- Stops and takeover ------------------------------------------------------------------

    /// <summary>True when a stop came after <paramref name="generation"/> was read.</summary>
    private bool StoppedSince(int generation) => _hold.StoppedSince(generation);

    /// <summary>The physical keyboard (through the talk-key hook) and a mouse hook feed the takeover watch, and in a test the other one.</summary>
    private void StartTakeoverWatch()
    {
        TakeoverWatch[] watches = [.. new[] { _takeover, _handsOff }.OfType<TakeoverWatch>()];
        if (watches.Length == 0) return;
        if (_takeover is not null)
        {
            _takeover.TookOver += why => _ = Task.Run(() => TookOverAsync(why));
            _speech.OnUserKey += () => _takeover.OnKey(injected: false);
        }
        if (_handsOff is not null)
        {
            _handsOff.Arm(); // never disposed: until the test ends
            _handsOff.TookOver += why => _ = Task.Run(() => EndHandsOffAsync(why));
            _speech.OnAnyKey += () => _handsOff.OnKey(injected: false);
        }
        try
        {
            _mouseHook = new LowLevelMouseHook(e =>
            {
                foreach (var watch in watches)
                {
                    if (!watch.Armed) continue;
                    if (e.Kind == MouseHookKind.Move) watch.OnMouseMove(e.Dx, e.Dy, e.Injected);
                    else if (e.Kind == MouseHookKind.Wheel) watch.OnMouseWheel(e.Injected);
                    else watch.OnMouseButton(e.Injected);
                }
            });
            if (_takeover is not null)
                Print($"  Takeover: while what you said is being done, moving the mouse more than {_takeover.TolerancePixels} px, clicking or typing stops it (--takeover-px).");
        }
        catch (Exception e)
        {
            Print($"  (no mouse hook, {e.Message}: only the keyboard stops an action you take over)");
        }
    }

    /// <summary>--hear-files: a mouse that nobody touches may drift this far before it counts as somebody's.</summary>
    private const int HandsOffPixels = 25;

    /// <summary>
    /// --hear-files (28 Dec 2026): somebody used the mouse or the keyboard, so they want the computer back, and the test is over.
    /// Nothing is done any more by the time this comes, once, with what they did.
    /// </summary>
    public event Action<string>? HandsOffEnded;

    private async Task EndHandsOffAsync(string what)
    {
        Options = Options with { Act = false }; // nothing that was heard or planned before is done
        try
        {
            _hold.Stop();
            _pipeline.Escalation.StopPlanning();
            if (Volatile.Read(ref _acting) > 0) await StopPressedAsync().ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Print($"  ! end of the test: {e.GetType().Name}: {e.Message}");
        }
        HandsOffEnded?.Invoke(what);
    }

    /// <summary>
    /// The user moved the mouse, clicked or typed while an utterance was being handled: stop what
    /// runs (as the stop button does) and let nothing more of it run.
    /// </summary>
    private async Task TookOverAsync(string why)
    {
        try
        {
            // act.pause_plans (23 Dec 2026): a plan is kept for "continue"; so is one still being worked out, once it is there.
            var canPause = _data.Config.Act.PausePlans && _bus.Pending is null;
            var planRuns = canPause && _pipeline.Escalation.AnyQueued;
            var pausing = planRuns || canPause && _understanding.IsBusy;
            _log.Write(VoiceLog.TakeoverEntry(Volatile.Read(ref _lastUtteranceId), why, Volatile.Read(ref _acting) > 0 ? "acting" : "thinking", pausing));
            _hold.TakeOver(hold: pausing);
            Print("");
            Print($"  (you took control: {why}; stopped{(planRuns ? ", and the plan is paused" : ", and nothing more of what you said runs")})");
            _bar?.Warn(Volatile.Read(ref _lastUtteranceId), planRuns ? BarFeed.PausedByYou : BarFeed.StoppedByYou(why));
            var dropped = !pausing && _pipeline.Escalation.ForgetAll() > 0;
            if (Volatile.Read(ref _acting) > 0 || dropped)
            {
                var stop = Pressed(IntentAction.Stop, [], Volatile.Read(ref _lastUtteranceId), Volatile.Read(ref _lastSnapshotId), _clock.NowMs);
                Volatile.Write(ref _takeoverStop, 1); // not a spoken stop: a plan that is paused stays paused
                try
                {
                    Report(await _bus.Publish(stop).ConfigureAwait(false));
                }
                finally
                {
                    Volatile.Write(ref _takeoverStop, 0);
                }
            }
        }
        catch (Exception e)
        {
            Print($"  ! takeover: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>Waits for the replayed file's last utterance to be handled (WAV replay only).</summary>
    public async Task DrainAsync()
    {
        await _speech.Finished.ConfigureAwait(false);
        await WorkerIdleAsync().ConfigureAwait(false);
    }

    /// <summary>Completes once the worker has done everything that waits now.</summary>
    private Task WorkerIdleAsync()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() => { done.TrySetResult(); return Task.CompletedTask; });
        return done.Task;
    }

    /// <summary>The utterances begun and not yet handed to the worker.</summary>
    private readonly ConcurrentDictionary<long, bool> _hearing = new();

    /// <summary>Somebody is speaking, or their last words are not on the worker yet.</summary>
    public bool IsHearing => !_hearing.IsEmpty;

    /// <summary>--hear-files: how long nothing may go on before the app counts as at rest: longer than the tail after the talk key's release and the start of a decode.</summary>
    private static readonly TimeSpan RestFor = TimeSpan.FromMilliseconds(600);

    /// <summary>
    /// --hear-files: waits until nothing has been going on for <see cref="RestFor"/>. The line for the console says how long
    /// that took and whether a question waits for an answer, or what the app is still busy with.
    /// </summary>
    public async Task<string> RestAsync(TimeSpan limit)
    {
        var watch = Stopwatch.StartNew();
        TimeSpan? restingSince = null;
        while (limit - watch.Elapsed is var left && left > TimeSpan.Zero)
        {
            var idle = WorkerIdleAsync();
            if (await Task.WhenAny(idle, Task.Delay(left)).ConfigureAwait(false) != idle) break;
            restingSince = BusyWith() is null ? restingSince ?? watch.Elapsed : null;
            if (restingSince is { } since && watch.Elapsed - since >= RestFor)
                return $"  (at rest after {since.TotalMilliseconds:0} ms{(_bus.Pending is not null ? "; a question waits for yes or no" : "")})";
            await Task.Delay(50).ConfigureAwait(false);
        }
        return $"  (still busy after {limit.TotalSeconds:0} s: {BusyWith() ?? "something waits its turn"})";
    }

    /// <summary>What goes on right now, or null. A plan whose step asks waits for the user, so it is not busy.</summary>
    private string? BusyWith() =>
        !_hearing.IsEmpty ? "hearing"
        : Volatile.Read(ref _acting) > 0 ? "acting"
        : _understanding.IsBusy ? "working out what was said"
        : _pipeline.Escalation.AnyQueued && _bus.Pending is null ? "a plan is under way"
        : null;

    private async Task WorkAsync()
    {
        await foreach (var work in _work.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                await work().ConfigureAwait(false);
            }
            catch (Exception e)
            {
                // 17 Dec 2026: an exception here used to end the utterance with nothing done, nothing
                // on the bar and no log line: the "sometimes nothing happens" with no trace.
                _hold.Clear();
                Print($"  ! {e.GetType().Name}: {e.Message}");
                _log.Write(VoiceLog.ErrorEntry(Volatile.Read(ref _lastUtteranceId), e));
                _bar?.Warn(Volatile.Read(ref _lastUtteranceId), "Something went wrong, so nothing more was done. Say it again.");
            }
        }
    }

    // ---- Screen and mode -------------------------------------------------------------------

    /// <summary>At the start of speech: read the window in front now, so the snapshot is ready when the transcript arrives.</summary>
    private void StartScreenRead(int utteranceId)
    {
        var done = new TaskCompletionSource<ScreenSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var read = new ScreenRead(done.Task, _clock.NowMs);
        _reads[utteranceId] = read;
        if (Options.OcrMeasure) StartOcrMeasure(utteranceId);
        _ = Task.Run(async () =>
        {
            try
            {
                var snapshot = CaptureSafely();
                RefreshTextRead(snapshot);
                // Week 2: a window UI Automation says little about (few named controls, or unnamed
                // buttons) is read with OCR too, while the user is still speaking.
                if (AutoOcrWhy(snapshot) is { } why && await OcrFuseAsync(snapshot, why, Times(utteranceId)).ConfigureAwait(false) is { } fused)
                {
                    snapshot = fused;
                }
                read.DoneMs = _clock.NowMs;
                done.TrySetResult(snapshot);
                Post(() =>
                {
                    Prepare(snapshot);
                    return Task.CompletedTask;
                });
            }
            catch (Exception e)
            {
                done.TrySetException(e);
            }
        });
    }

    /// <summary>Week 2: why to OCR this snapshot at the start of speech (<see cref="OcrTrigger"/>), or null.</summary>
    private string? AutoOcrWhy(ScreenSnapshot snapshot)
    {
        if (!OcrOn || _mode.Current == Mode.Dictation || OnOwnConsole() is not null) return null;
        var p = _data.Config.Perception;
        return OcrTrigger.Why(snapshot, _screen.UnnamedCount(snapshot.SnapshotId), p.AlwaysFor, p.SparseBelow, p.UnnamedAtLeast);
    }

    /// <summary>OCR may add targets: a reader, not --no-ocr, perception.enabled.</summary>
    private bool OcrOn => _ocr is not null && !Options.NoOcr && _data.Config.Perception.Enabled;

    /// <summary>Week 4: the last OCR read, for a snapshot of the same window showing the same controls soon after.</summary>
    private (string Key, long AtMs, ScreenTextRead Read)? _lastOcr;
    private readonly Lock _ocrGate = new();

    /// <summary>
    /// OCR text pointing (17 Dec 2026): the last OCR read of any window, whatever its controls, so
    /// Block 5 can check that "click the second results" names words on screen. Memory only.
    /// </summary>
    private ScreenTextRead? _lastText;
    private long _lastTextAtMs;
    private int _textReading; // 1 while a read for text pointing runs

    /// <summary>How old the last read may be for Block 5's check (the words in a document rarely move far).</summary>
    private const long TextReadMaxAgeMs = 60_000;

    /// <summary>A new read is started at the start of speech when the last read of that window is older than this.</summary>
    private const long TextReadRefreshMs = 8_000;

    /// <summary>Keeps <paramref name="read"/> as the last read (for the cache and for Block 5's check).</summary>
    private void Remember(string key, ScreenTextRead read)
    {
        lock (_ocrGate)
        {
            _lastOcr = (key, _clock.NowMs, read);
            _lastText = read;
            _lastTextAtMs = _clock.NowMs;
        }
    }

    /// <summary>
    /// The words of the last OCR read when it is of the window <paramref name="snapshot"/> shows and
    /// recent, in screen pixels; null otherwise. For <see cref="UnderstandPipeline.ScreenText"/>.
    /// </summary>
    private IReadOnlyList<SlmTextLine>? TextOnScreen(ScreenSnapshot snapshot)
    {
        var window = _screen.WindowOf(snapshot.SnapshotId);
        ScreenTextRead? read;
        lock (_ocrGate)
        {
            read = _lastText;
            if (read is null || _clock.NowMs - _lastTextAtMs > TextReadMaxAgeMs) return null;
        }
        if (window == 0 || read.Window != window) return null;
        return [.. read.Lines.Select(l => new SlmTextLine(l.Text, l.Rect, [.. l.Words.Select(w => new SlmTextWord(w.Text, w.Rect))]))];
    }

    /// <summary>
    /// OCR text pointing: while a text field (not a password) has focus, the window is read with OCR
    /// in the background at the start of speech, at most every few seconds, so that Block 5 can
    /// tell "click the second results" (a command) from text that happens to start with "click".
    /// Nothing waits for it; a read that is not done in time leaves Block 5 without it.
    /// </summary>
    private void RefreshTextRead(ScreenSnapshot snapshot)
    {
        if (!OcrOn || snapshot.FocusedField is not { IsPassword: false } || OnOwnConsole() is not null) return;
        var window = _screen.WindowOf(snapshot.SnapshotId);
        if (window == 0) return;
        lock (_ocrGate)
        {
            if (_lastText is { } last && last.Window == window && _clock.NowMs - _lastTextAtMs < TextReadRefreshMs) return;
        }
        if (Interlocked.Exchange(ref _textReading, 1) == 1) return;
        var key = OcrTrigger.ScreenKey(window, snapshot);
        _ = Task.Run(async () =>
        {
            try
            {
                using var limit = new CancellationTokenSource(_data.Config.Perception.TimeoutMs);
                Remember(key, await _ocr!.ReadAsync(window, 1, limit.Token).ConfigureAwait(false));
            }
            catch (Exception)
            {
                // an aid only: Block 5 then judges from the words alone
            }
            finally
            {
                Interlocked.Exchange(ref _textReading, 0);
            }
        });
    }

    /// <summary>
    /// Week 2: OCR the snapshot's window and fold the text into the snapshot (LiveScreenModel.Fuse:
    /// same id, so Block 10 and the numbers see it too). Null when OCR is off, failed, or the screen
    /// moved on. Words stay in memory; the log gets counts.
    /// </summary>
    private async Task<ScreenSnapshot?> OcrFuseAsync(ScreenSnapshot snapshot, string trigger, UtteranceTimes times)
    {
        if (!OcrOn) return null;
        var window = _screen.WindowOf(snapshot.SnapshotId);
        if (window == 0) return null;
        var perception = _data.Config.Perception;
        var watch = Stopwatch.StartNew();
        var key = OcrTrigger.ScreenKey(window, snapshot);
        try
        {
            ScreenTextRead? read = null;
            var cached = false;
            lock (_ocrGate)
            {
                if (_lastOcr is { } last && last.Key == key && _clock.NowMs - last.AtMs <= perception.CacheMs)
                {
                    read = last.Read;
                    cached = true;
                }
            }
            if (read is null)
            {
                // Week 4: a slow read is dropped, so a command never waits long on OCR.
                using var limit = new CancellationTokenSource(perception.TimeoutMs);
                var reading = _ocr!.ReadAsync(window, 1, limit.Token);
                read = await reading.WaitAsync(TimeSpan.FromMilliseconds(perception.TimeoutMs)).ConfigureAwait(false);
                Remember(key, read);
            }
            if (_screen.Fuse(snapshot.SnapshotId, read) is not { } fused) return null;
            var use = new OcrUse(cached ? trigger + "_cached" : trigger, read.Lines.Count, fused.Fused.Named, fused.Fused.Added, fused.Fused.Covered,
                cached ? 0 : read.CaptureMs, cached ? 0 : read.OcrMs, watch.ElapsedMilliseconds);
            times.Ocr = use;
            Print($"  (OCR, {use.Trigger}: {use.Lines} lines; named {use.Named} unnamed controls, added {use.Added} text targets, {use.Covered} words already known; {use.TotalMs} ms)");
            return fused.Snapshot;
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException)
        {
            times.Ocr = new OcrUse(trigger + "_timeout", 0, 0, 0, 0, 0, 0, watch.ElapsedMilliseconds);
            Print($"  (OCR, {trigger}: slower than {perception.TimeoutMs} ms, went on without it)");
            return null;
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.ExternalException or ArgumentException)
        {
            Print($"  (OCR, {trigger}: could not read the window: {e.Message})");
            return null;
        }
    }

    /// <summary>
    /// Block 12's full read for one utterance. An element that vanishes mid-read (a page loading, a
    /// menu closing) fails the read: read once more, and if that fails too, the focused app and
    /// field alone, so the words still reach Part 2 instead of being dropped.
    /// </summary>
    private ScreenSnapshot CaptureSafely()
    {
        try
        {
            return _screen.Capture();
        }
        catch (ActException)
        {
            // the screen changed while it was read: once more
        }
        try
        {
            return _screen.Capture();
        }
        catch (ActException e)
        {
            Print($"  (Block 12: the screen kept changing while it was read ({e.Message}); the focused app and field only)");
            return _screen.CaptureFocus();
        }
    }

    /// <summary>Focus moved: the focused app and field only (fast), so the mode follows before the next word.</summary>
    private Task FocusMovedAsync()
    {
        var snapshot = _screen.CaptureFocus();
        if (_lastFull is { } full && full.FocusedApp.Process != snapshot.FocusedApp.Process)
        {
            _lastFull = null;
            // 16 Dec 2026: numbers belong to the app they were drawn on; another app in front takes them down.
            if (_windows.Platform.Overlay is { IsShown: true } overlay)
            {
                overlay.Hide();
                Print("  (numbers hidden: another app is in front)");
            }
        }
        Prepare(snapshot);
        return Task.CompletedTask;
    }

    /// <summary>Every snapshot: the mode to Block 2, the hotwords to Block 4, and block 6b's menu sent ahead in command mode.</summary>
    private void Prepare(ScreenSnapshot snapshot)
    {
        Volatile.Write(ref _lastSnapshotId, snapshot.SnapshotId);
        if (snapshot.Controls.Count > 1) _lastFull = snapshot;
        if (_mode.Update(snapshot))
        {
            Print($"  (listening mode: {ContractEnum.ToWire(_mode.Current!.Value)}, {snapshot.FocusedApp.Name}{(snapshot.FocusedField is { } f ? $" \"{f.Name}\"" : "")})");
        }
        var mode = _mode.Current ?? Mode.Command;
        var names = (_lastFull?.Controls ?? []).Skip(1).Select(c => c.Name).Where(n => n.Length is > 0 and <= 40).Distinct().Take(MaxHotwordControls);
        // 12 Dec 2026: while dictating, the user's vocabulary (formatting.yaml) is biased towards too.
        var phrases = CommandPhrases.Hotwords(_data.Commands, mode);
        _speech.SetScreenHotwords(names, mode == Mode.Dictation ? phrases.Concat(_data.Formatting.Hotwords) : phrases);
        if (mode == Mode.Command && snapshot.Controls.Count > 1) _pipeline.Prewarm(snapshot);
    }

    private async Task<(ScreenSnapshot Snapshot, long ReadMs, long WaitMs)> SnapshotFor(int utteranceId)
    {
        if (_reads.TryRemove(utteranceId, out var read))
        {
            var waitFrom = _clock.NowMs;
            var snapshot = await read.Snapshot.ConfigureAwait(false);
            return (snapshot, read.DoneMs - read.StartedMs, _clock.NowMs - waitFrom);
        }
        var watch = Stopwatch.StartNew();
        var now = CaptureSafely(); // no start of speech was seen: read it now
        Prepare(now);
        return (now, watch.ElapsedMilliseconds, watch.ElapsedMilliseconds);
    }

    // ---- One utterance ---------------------------------------------------------------------

    /// <param name="heardIn">The stop generation when the words were heard: after a later stop none of their intents run.</param>
    private async Task HeardAsync(SpeechResult speech, int heardIn)
    {
        var times = Times(speech.UtteranceId);
        _times.TryRemove(speech.UtteranceId, out _);
        times.TranscriptMs = speech.TMs;
        Volatile.Write(ref _lastUtteranceId, speech.UtteranceId);
        Print("");
        Print($"#{speech.UtteranceId} heard \"{speech.Text}\" confidence {speech.Confidence:0.00} " +
              $"(words {string.Join(" ", speech.Words.Select(w => w.Conf is { } c ? c.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) : "?"))}) " +
              $"· {ContractEnum.ToWire(speech.Activation)}, {ContractEnum.ToWire(speech.EndReason)}, audio {speech.AudioMs} ms · mode {(_mode.Current is { } m ? ContractEnum.ToWire(m) : "?")}");
        if (Options.Json)
        {
            Print("-- speech.final");
            Print(ContractJson.Serialize(speech, Options.Pretty));
        }

        if (_stoppedAtOnce.TryRemove(speech.UtteranceId, out var stopping))
        {
            _reads.TryRemove(speech.UtteranceId, out _);
            var stopped = await stopping.ConfigureAwait(false);
            times.ActionDoneMs = _clock.NowMs;
            Print("  (handled when it was heard: it stopped the action that was running)");
            _log.Write(VoiceLog.Entry(speech, [], [stopped], times, Options.LogWords));
            return;
        }

        // act.pause_plans (23 Dec 2026): "pause" while a plan's step asks: the step is not done, and it asks again after "continue".
        if (_data.Config.Act.PausePlans && _bus.Pending is { } waiting && IsPauseWords(speech.Text)
            && Options.TakesYes(speech.Activation, speech.Confidence) && await _hold.QuestionAsync(waiting).ConfigureAwait(false))
        {
            _pausedAtOnce.TryRemove(speech.UtteranceId, out _);
            if (await _bus.Reject().ConfigureAwait(false) is { } unasked) Report(unasked);
            _askedIntentId = null;
            DropHeld("the plan was paused");
            _hold.Clear();
            SayPaused(speech.UtteranceId, PauseBy.Said);
            PauseLogged("pause");
            return;
        }

        if (_bus.Pending is { } question && YesOrNo(speech.Text, speech.Activation == Contracts.Activation.PushToTalk, question) is { } yes)
        {
            _reads.TryRemove(speech.UtteranceId, out _);
            var answer = yes ? "yes" : "no";
            var answered = new List<ActionResult>();
            // Block 9, 2026-12-10: "close window" in Claude, the user said no, and Claude closed: a
            // yes was heard, from anyone, at any confidence ("Yeah." from the room came at 0.07-0.72).
            // A yes now has to be clear; a no stops at any confidence, since it only cancels.
            // 15 Dec 2026 (soft speech): how clear depends on how it was heard. Holding the talk key
            // shows it is the user (0.50); hands-free, room talk can answer too (0.65).
            var yesBar = YesNeeds(speech, _askedForGood, Options);
            if (yes && speech.Confidence < yesBar - 1e-9)
            {
                answer = "yes_unclear";
                Print($"  Block 9: a yes at confidence {speech.Confidence:0.00}, below {yesBar:0.00}: not taken. Say \"yes\" or \"no\" again.");
                _bar?.Warn(speech.UtteranceId, "Was that a yes? Say \"yes\" or \"no\" again.");
            }
            else if (await AnswerAsync(yes).ConfigureAwait(false) is { } given)
            {
                answered.Add(given);
            }
            times.ActionDoneMs = _clock.NowMs;
            var entry = VoiceLog.Entry(speech, [], answered, times, Options.LogWords);
            entry["answer"] = answer; // the answers were not logged at all before
            _log.Write(entry);
            return;
        }

        // 20 Dec 2026: "... stop dictation" ends hands-free listening; what came before it is handled as usual.
        if (speech.Activation == Contracts.Activation.HandsFree && StopPhrase.Strip(speech, _data.Config.Dictation.StopPhrases) is { } before)
        {
            _speech.SetHandsFree(false);
            Print($"  (\"stop dictation\": hands-free off; hold {_speech.TalkKeyName} to talk)");
            _bar?.Notice(speech.UtteranceId, "Hands-free is off.");
            if (before.Words.Count == 0)
            {
                _reads.TryRemove(speech.UtteranceId, out _);
                times.ActionDoneMs = _clock.NowMs;
                _log.Write(VoiceLog.Entry(speech, [], [], times, Options.LogWords));
                return;
            }
            speech = before;
        }

        // act.pause_plans (23 Dec 2026): "pause" taken when it was heard, unless there turned out to be no plan; "continue" for a paused one.
        if (_pausedAtOnce.TryRemove(speech.UtteranceId, out var planRan))
        {
            var runs = _pipeline.Escalation.AnyQueued;
            if (planRan || runs || _pipeline.Escalation.Paused is not null)
            {
                if (runs) _hold.Ask(); // words said before "pause" may have come in between
                Print("  (handled when it was heard: the plan is held before its next step)");
                PauseLogged("pause");
                return;
            }
            _hold.Clear();
        }
        if (_bus.Pending is null && _pipeline.State.Mode != RouterMode.Sleep && PausedPlanNow() is { } paused && IsContinueWords(speech.Text) && Options.TakesYes(speech.Activation, speech.Confidence))
        {
            Print($"  (going on with the paused plan at step {paused.Step} of {paused.Of})");
            _bar?.Notice(speech.UtteranceId, BarFeed.GoingOn(paused.Step, paused.Of));
            await GoOnWithPlanAsync(heardIn).ConfigureAwait(false);
            PauseLogged("continue");
            return;
        }

        void PauseLogged(string what)
        {
            _reads.TryRemove(speech.UtteranceId, out _);
            times.ActionDoneMs = _clock.NowMs;
            var entry = VoiceLog.Entry(speech, [], [], times, Options.LogWords);
            entry["plan"] = what;
            _log.Write(entry);
        }

        if (_held is not null && _bus.Pending is null) DropHeld("the question was not answered");
        NothingToPause(); // one left over from before holds nothing of what was said now
        _restNotDone = false;
        // From here until its last part has run, the user taking the mouse or keyboard stops it.
        using var watching = _takeover?.Arm();
        using var understanding = _understanding.Enter(); // a "stop" said meanwhile goes straight to Block 8
        var (snapshot, readMs, waitMs) = await SnapshotFor(speech.UtteranceId).ConfigureAwait(false);
        var behind = await WindowBehindConsoleAsync(speech, snapshot).ConfigureAwait(false);
        snapshot = behind ?? snapshot;
        // Week 2: "click Programmer" and nothing on screen is called that: read the window with OCR
        // and try once more, before Block 6b is asked to guess.
        if (snapshot.Controls.Count > 0 && snapshot.Controls.All(c => c.Source is null) && OcrOn && _data.Config.Perception.SecondChance
            && OnOwnConsole() is null && _pipeline.MissesControl(speech, snapshot)
            && await OcrFuseAsync(snapshot, OcrTrigger.SecondChance, times).ConfigureAwait(false) is { } retried)
        {
            snapshot = retried;
            Prepare(snapshot); // OCR's names become hotwords, after UI Automation's
        }
        times.ScreenReadMs = readMs;
        times.ScreenWaitMs = waitMs;
        times.Controls = snapshot.Controls.Count;
        var field = snapshot.FocusedField is { } f ? $"field \"{f.Name}\" ({ContractEnum.ToWire(f.Kind)}{(f.IsPassword ? ", password" : "")})" : "no text field";
        Print($"  screen: {snapshot.FocusedApp.Name} \"{snapshot.FocusedApp.WindowTitle}\", {field}, {snapshot.Controls.Count} controls, " +
              $"snapshot {snapshot.SnapshotId}, read in {readMs} ms from the start of speech{(waitMs > 0 ? $", the transcript waited {waitMs} ms for it" : ", ready before the transcript")}");

        var results = await _pipeline.ProcessAllAsync(speech, snapshot).ConfigureAwait(false);
        understanding.Dispose();
        times.IntentMs = _clock.NowMs;
        _bar?.Routed(speech, results);
        var actions = new List<ActionResult>();
        var refused = new List<string>();
        var windowChanged = false;
        int? heldFrom = null;            // Week 4: an earlier part of this utterance is waiting for a yes
        var held = new List<Intent>();
        var notRun = new List<string>(); // parts not sent: a stop (or the user taking over) came after the words
        var planPaused = false;          // act.pause_plans: a plan of this utterance is held, or will be after the step it is at
        var planSent = 0;                // ... the intent of its first step
        var notAskedWhy = new List<string>(); // 21 Dec 2026: why the model was not asked, for the log (no words)
        foreach (var (decision, understood) in results)
        {
            var intent = understood;
            string? notAsked = null;
            if (intent is not null) _notAsked.TryRemove(intent.IntentId, out notAsked);
            if (notAsked is not null) notAskedWhy.Add(notAsked);
            foreach (var line in BlockLines.Part2(decision, intent, notAsked)) Print(line);
            if (Options.Json)
            {
                Print("-- mode.decision");
                Print(ContractJson.Serialize(decision, Options.Pretty));
                Print("-- intent");
                Print(intent is null ? "(none)" : ContractJson.Serialize(intent, Options.Pretty));
            }
            if (intent is null) continue;
            if (!Options.Act)
            {
                _pipeline.Forget(intent.IntentId);
                continue;
            }
            // "pause" holds a plan of this utterance: what was said after it does not run past it.
            planPaused |= _hold.Asked == PauseBy.Said && _pipeline.Escalation.HasMore(planSent);
            if (planPaused)
            {
                _pipeline.Forget(intent.IntentId);
                _restNotDone = true;
                notRun.Add(ContractEnum.ToWire(intent.Action));
                refused.Add($"{ContractEnum.ToWire(intent.Action)}: the plan before it was paused");
                continue;
            }
            if (heldFrom is not null)
            {
                // 16 Dec 2026 (log: "new tab" ran while the "delete" before it waited for a yes): the
                // parts after a question wait for the answer, in order; a no drops them.
                held.Add(intent);
                continue;
            }
            if (windowChanged && intent.Kind == IntentKind.Command)
            {
                // "switch to notepad and close it": close is read again on the window now in front
                // (third field run, 10 Dec: it asked to close Chrome, the window the words were heard on).
                await SettleAsync(actions.LastOrDefault(), heardIn).ConfigureAwait(false);
                var fresh = CaptureSafely();
                Prepare(fresh);
                var rebound = _pipeline.Rebind(intent, fresh);
                Print($"  (next command read again on {fresh.FocusedApp.Name} \"{fresh.FocusedApp.WindowTitle}\", snapshot {fresh.SnapshotId}" +
                      $"{(rebound.Target?.Name != intent.Target?.Name ? $": target \"{rebound.Target?.Name}\"" : "")})");
                intent = rebound;
            }
            var stopped = StoppedSince(heardIn); // read first: a takeover asks for its pause and stops in one go
            if (await HoldUnsentAsync(intent, heardIn).ConfigureAwait(false))
            {
                planPaused = true;
                notRun.Add(ContractEnum.ToWire(intent.Action));
                refused.Add($"{ContractEnum.ToWire(intent.Action)}: paused before it ran");
                continue;
            }
            if (stopped || _hold.EndedSince(heardIn))
            {
                _pipeline.Forget(intent.IntentId); // or a plan never begun would count as running
                // Idea from Opensky (16 Dec 2026): what was worked out after a stop must not act.
                notRun.Add(ContractEnum.ToWire(intent.Action));
                refused.Add($"{ContractEnum.ToWire(intent.Action)}: stopped before it ran");
                continue;
            }
            if (behind is not null && PressesEnter(intent)) intent.Args[CommandEngine.AskFirstArg] = true; // it may send something the user had not looked at
            if (OnOwnConsole() is { } where && WhyNotOnConsole(intent) is { } onConsole)
            {
                _pipeline.Forget(intent.IntentId);
                // Logged too (practice-run gap 2, 10 Dec): an action never run used to leave no trace.
                refused.Add($"{ContractEnum.ToWire(intent.Action)}: would act on this console ({where})");
                Print($"  ! {ContractEnum.ToWire(intent.Action)} would act on this console. {onConsole}");
                _bar?.Warn(speech.UtteranceId, onConsole);
                continue;
            }
            NewPlanStarts(intent);
            if (_pipeline.Escalation.HasMore(intent.IntentId)) planSent = intent.IntentId;
            Interlocked.Increment(ref _acting);
            ActionResult result;
            try
            {
                result = await _bus.Publish(intent).ConfigureAwait(false); // Block 8: the only way to Block 9
            }
            finally
            {
                Interlocked.Decrement(ref _acting);
            }
            actions.Add(result);
            if (UnderstandPipeline.ChangesWindow(result.Action) && result.Status is ActionStatus.Done or ActionStatus.Already) windowChanged = true;
            Report(result);
            SayIfNothingChanged(result);
            if (snapshot.FocusedField?.IsPassword != true && LostWords(intent, result, _data.Config.Dictation.TypeLastKey) is { } lost)
            {
                Print($"  ({lost})");
                _bar?.Warn(speech.UtteranceId, lost);
            }
            else if (actions.Count == 1 && TypedNowhere(intent, result, snapshot) is { } nowhere) // not after a click of the same breath, which moves the cursor
            {
                Print($"  ({nowhere})");
                _bar?.Warn(speech.UtteranceId, nowhere);
            }
            if (WhyNothing(intent, notAsked) is { } nothing)
            {
                Print($"  ({nothing})");
                _bar?.Warn(speech.UtteranceId, nothing);
            }
            // 16 Dec 2026 (as Voice Access does): a number said takes the numbers down; "show numbers" brings them back.
            // Week 2: numbers drawn for a "which one?" go once anything else is done.
            if (_windows.Platform.Overlay is { IsShown: true } shown && result.Status == ActionStatus.Done
                && ((result.Action == IntentAction.ClickNumber && result.StateAfter != "zoomed") || (shown.Subset is not null && result.Action is not (IntentAction.AskUser or IntentAction.ShowNumbers))))
            {
                shown.Hide();
            }
            if (intent.Kind == IntentKind.Clarify && result.Status == ActionStatus.Done) ShowChoices(intent, snapshot);
            if (result.Status == ActionStatus.NeedsConfirm && result.Say?.Key != SayKeys.ConfirmPlanStep) heldFrom = result.IntentId;
        }
        if (planPaused && _restNotDone && _hold.Asked == PauseBy.Nobody && _pipeline.Escalation.Paused is not null)
        {
            _restNotDone = false; // held already, by the lines above
            _bar?.Notice(speech.UtteranceId, BarFeed.PausedRestNotDone, hold: TimeSpan.FromSeconds(8));
        }
        NothingToPause();
        await AfterDictationAsync(speech, snapshot, results, actions, heardIn).ConfigureAwait(false);
        if (notRun.Count > 0) Print($"  (not run, stopped after these words were heard: {string.Join(", ", notRun)})");
        if (heldFrom is { } askedId && held.Count > 0)
        {
            _held = (askedId, held, heardIn);
            Print($"  ({held.Count} more part{(held.Count == 1 ? "" : "s")} of what you said wait{(held.Count == 1 ? "s" : "")} for your answer)");
        }
        times.ActionDoneMs = _clock.NowMs;
        if (_mode.Update(snapshot)) Print($"  (listening mode: {ContractEnum.ToWire(_mode.Current!.Value)})");

        Print($"  timings: speech {VoiceLog.Ms(UtteranceTimes.Between(times.SpeechStartMs, times.SpeechEndMs))}; " +
              $"end of speech -> transcript {VoiceLog.Ms(UtteranceTimes.Between(times.SpeechEndMs, times.TranscriptMs))} (decode {VoiceLog.Ms(times.DecodeMs)}) " +
              $"-> intent {VoiceLog.Ms(UtteranceTimes.Between(times.TranscriptMs, times.IntentMs))} " +
              $"-> action done {VoiceLog.Ms(UtteranceTimes.Between(times.IntentMs, times.ActionDoneMs))}");
        _planTools.TryRemove(speech.UtteranceId, out var planTools);
        _looked.TryRemove(speech.UtteranceId, out var seen);
        _visionDecided.TryRemove(speech.UtteranceId, out var decided);
        _log.Write(VoiceLog.Entry(speech, results, actions, times, Options.LogWords, refused, VoiceLog.Slm(planTools, DrainRepairs(), seen is not null || decided is not null
            ? VoiceLog.Vision(seen, _aimed.TryRemove(speech.UtteranceId, out var aim) ? aim : null,
                _fastClicks.TryRemove(speech.UtteranceId, out var fast) ? fast : 0,
                _anchored.TryRemove(speech.UtteranceId, out var anchored) ? anchored : null, decided)
            : null, SlmModel(results), notAskedWhy)));
    }

    /// <summary>
    /// 17 Dec 2026: when block 6b was asked and gave nothing to run, why, in words for the bar. The bar
    /// used to say only "Heard ... Say 'type that' to type it", so a model that timed out or a plan
    /// that could not be used looked like the words had not been understood, or like nothing at all.
    /// </summary>
    /// <param name="notAsked">Why the model was not asked (<see cref="SlmEscalation.WhyNotEscalate"/>), or null when it was.</param>
    public static string? WhyNothing(Intent intent, string? notAsked = null)
    {
        if (intent.Kind != IntentKind.None || intent.Args["reason"] is not JsonValue r || !r.TryGetValue<string>(out var reason)) return null;
        string? Said(string arg) => intent.Args[arg] is JsonValue v && v.TryGetValue<string>(out var said) && said.Length > 0 ? BarFeed.Shorten(said) : null;
        var heard = Said("heard") is { } words ? $"Heard “{words}”, but" : "That was heard, but";
        var kind = intent.Args[SlmEscalation.RejectedKindArg] is JsonValue k && k.TryGetValue<string>(out var kk) ? kk : null;
        // "Think more" (21 Dec 2026): the offer to think it over goes after the reason.
        var offer = intent.Args[SlmEscalation.ThinkOfferedArg] is not null ? $" {SlmEscalation.ThinkOfferLine}" : "";
        return reason switch
        {
            SlmEscalation.ReasonUnavailable when kind == SlmEscalation.RejectedKind.Error => "Something went wrong working that out, so nothing was done. Say it again.",
            SlmEscalation.ReasonUnavailable => "The language model did not answer in time, so nothing was done. Say it again.",
            SlmEscalation.ReasonInvalid when kind == SlmEscalation.RejectedKind.NotOnScreen => "Couldn't find that on the screen, so nothing was done.",
            SlmEscalation.ReasonInvalid when kind == SlmEscalation.RejectedKind.CutOff => "Didn't get that, so nothing was done. Try saying it another way.",
            SlmEscalation.ReasonInvalid => "Couldn't work out the steps for that, so nothing was done. Try saying it another way.",
            // 28 Dec 2026: every other way to end with nothing done, which all read "Heard ... Say 'type that' to type it" or nothing at all.
            SlmEscalation.ReasonNotConfident => $"{heard} wasn't sure enough what to do. Try saying it another way.",
            SlmEscalation.ReasonOtherApp => $"{heard} it seems to be about another app. Switch to that app first.",
            SlmEscalation.ReasonNothingToDo when Said(SlmEscalation.WhyArg) is { } because => $"{because}, so nothing was done.",
            CommandEngine.ReasonNoSuchNumber when intent.Args["number"] is JsonValue n && n.TryGetValue<int>(out var number) =>
                intent.Args[CommandEngine.NumbersShownArg] is JsonValue s && s.TryGetValue<bool>(out var shown) && !shown
                    ? $"No numbers are showing, and nothing here is called {number}. Say “show numbers” first."
                    : $"There is no number {number} on the screen.",
            _ when notAsked?.StartsWith(SlmEscalation.NotAskedUnsure, StringComparison.Ordinal) == true => $"{heard} not clearly enough to act on it. Say it again.",
            "not_confident" => $"{heard} not clearly enough to act on it. Say it again.",
            "no_control_match" when Said("control_query") is { } query => $"Couldn't find “{query}” on the screen, so nothing was done.",
            "not_valid_in_state" => $"{heard} that only works {(intent.Args[CommandEngine.NeedsListArg] is JsonValue l && l.TryGetValue<bool>(out var list) && list ? "inside" : "outside")} a list.",
            _ when notAsked == SlmEscalation.NotAskedNoModel => $"{heard} the language model isn't running, so only exact commands work. It may still be starting.",
            _ => null,
        } is { } why ? why + offer : null;
    }

    /// <summary>Talk and act (21 Dec 2026): an answer stays on the bar 4 s plus a third of a second a word, at most 20 s.</summary>
    public static TimeSpan AnswerHold(string answer) =>
        TimeSpan.FromSeconds(Math.Min(20, 4 + answer.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length / 3.0));

    /// <summary>Two models (17 Dec 2026): the model block 6b used for this utterance (its intent's args.model), or null when 6b was not asked.</summary>
    private static string? SlmModel(IReadOnlyList<(ModeDecision decision, Intent? intent)> results) =>
        results.Select(r => r.intent).FirstOrDefault(i => i?.Args["source"]?.GetValue<string>() == "slm")?.Args["model"]?.GetValue<string>();

    /// <summary>The repair rules that fired since the last log line took them.</summary>
    private List<string> DrainRepairs()
    {
        var drained = new List<string>();
        while (_repairs.TryDequeue(out var rule)) drained.Add(rule);
        return drained;
    }

    /// <summary>Block 6b's model started or stopped answering: say so on the bar too (third field run, 10 Dec: it stopped, and only the console said so).</summary>
    public void ModelChanged(bool up) =>
        _bar?.Notice(Volatile.Read(ref _lastUtteranceId), up
            ? "The language model is answering again: longer commands work."
            : "The language model stopped answering: only exact commands work until it is back.", warning: !up);

    /// <summary>How long a new window gets to draw its controls before block 6b reads it for the next round, with act.wait_until_still off.</summary>
    private static readonly TimeSpan SettleBeforeNextRound = TimeSpan.FromMilliseconds(350);

    /// <summary>
    /// 23 Dec 2026 (act.wait_until_still): waits until the screen is at rest after a step, by what the step was
    /// (<see cref="SettleRule"/>), instead of the same 350 ms after a typed word and after an app that opens. A stop ends it.
    /// </summary>
    private async Task SettleAsync(ActionResult? after, int stepOf)
    {
        if (!_data.Config.Act.WaitUntilStill || after is null || _windows.Platform.Watch is not { } watch)
        {
            await Task.Delay(SettleBeforeNextRound).ConfigureAwait(false);
            return;
        }
        var front = _windows.Platform.Windows.Foreground();
        var process = front == 0 ? "" : _windows.Platform.Windows.ProcessName(_windows.Platform.Windows.ProcessIdOf(front));
        var settled = await watch.SettleAsync(SettleRule.For(after, process), () => StoppedSince(stepOf)).ConfigureAwait(false);
        Print($"  (screen {settled.End switch { SettleEnd.Still => "still", SettleEnd.Moving => "still moving, not waited for any longer", SettleEnd.NoPicture => "could not be watched", _ => "wait stopped" }} after {settled.Ms} ms)");
        _log.Write(VoiceLog.SettleEntry(after, settled));
    }

    /// <summary>How long a click asked for by itself has to change something before the bar says that it did not.</summary>
    private static readonly TimeSpan LateChange = TimeSpan.FromMilliseconds(1500);

    /// <summary>
    /// 23 Dec 2026 (act.check_picture): "click send" that ran and changed nothing says so on the bar, instead of only a
    /// tick. Watched a little longer in the background, for a page that comes late; a plan's click is looked at with its next step.
    /// </summary>
    private void SayIfNothingChanged(ActionResult result)
    {
        if (result.Status != ActionStatus.Done || result.Verified != false || result.Action is not (IntentAction.Invoke or IntentAction.ClickNumber)
            || !_data.Config.Act.CheckPicture || _windows.Platform.Watch is not { } watch || _pipeline.Escalation.IsQueued(result.IntentId)) return;
        var name = result.Target?.Name ?? (result.Say?.Args["name"] is JsonValue v && v.TryGetValue<string>(out var said) ? said : null);
        _ = Task.Run(async () =>
        {
            if (!await watch.StaysUnchangedAsync(result.IntentId, LateChange).ConfigureAwait(false)) return;
            var line = BarFeed.ClickChangedNothing(name);
            Print($"  ({line})");
            _bar?.Notice(result.UtteranceId, line);
        });
    }

    /// <summary>
    /// Block 6b's next round of a multi-step request: read the window now in front, ask the model
    /// for what is left of the words, and send each step through Block 8 like any other intent
    /// (Block 9 asks about the new steps, since the user has not heard them yet).
    /// </summary>
    /// <summary>
    /// A step of a queued 6b plan has a result: read the screen as it is now (after a short settle
    /// when the step ran, so a new window has drawn its controls), then send the next step, a
    /// repair, or say where the plan stopped.
    /// </summary>
    /// <param name="stepOf">The stop generation when the step's result came: after a later stop nothing more is sent.</param>
    private async Task NextStepAsync(ActionResult result, int stepOf)
    {
        using var watching = _takeover?.Arm();
        if (await HoldAfterAsync(result, stepOf).ConfigureAwait(false)) return;
        if (result.Status is ActionStatus.Done or ActionStatus.Already or ActionStatus.Failed) await SettleAsync(result, stepOf).ConfigureAwait(false);
        var shown = await LookUntilShownAsync(result, stepOf).ConfigureAwait(false);
        var stopped = StoppedSince(stepOf); // read first: a takeover asks for its pause and stops in one go
        if (await HoldAfterAsync(result, stepOf).ConfigureAwait(false)) return; // said, or the user took over, while the screen came to rest
        if (stopped || _hold.EndedSince(stepOf))
        {
            _pipeline.Escalation.ForgetAll();
            NothingToPause();
            Print("  (Block 6b: stopped, so the next step is not asked for)");
            return;
        }
        PlanNext next;
        try
        {
            // act.check_picture (23 Dec 2026): no picture was taken before the click when it is off, so neither changes then.
            var (seen, unchanged) = _windows.Platform.Watch?.After(result) ?? (result, false);
            var snapshot = shown ?? CaptureSafely();
            Prepare(snapshot);
            using var thinking = _understanding.Enter();
            next = await _pipeline.NextStepAsync(seen, snapshot, unchanged).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            // 17 Dec 2026: the rest of a plan used to vanish without a word when this threw.
            _pipeline.Escalation.ForgetAll();
            NothingToPause();
            Print($"  ! Block 6b, next step: {e.GetType().Name}: {e.Message}");
            _log.Write(VoiceLog.ErrorEntry(result.UtteranceId, e));
            _bar?.Notice(result.UtteranceId, "Stopped: something went wrong before the next step.", warning: true);
            return;
        }
        await SendNextAsync(next, result.UtteranceId, "next step", stepOf).ConfigureAwait(false);
    }

    /// <summary>The screen once the next step can go on (<see cref="LateWindow"/>), or null when nothing was looked for.</summary>
    private async Task<ScreenSnapshot?> LookUntilShownAsync(ActionResult result, int stepOf)
    {
        if (result.Status is not (ActionStatus.Done or ActionStatus.Already) || StoppedSince(stepOf)) return null;
        try
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var (screen, looks) = await LateWindow.LookAsync(CaptureSafely, seen => _pipeline.Escalation.StillToCome(result, seen), () => StoppedSince(stepOf),
                seen => _bar?.Notice(result.UtteranceId, BarFeed.StillOpening(seen.FocusedApp.Name)), () => watch.Elapsed, wait => Task.Delay(wait)).ConfigureAwait(false);
            if (looks > 1) Print($"  (looked at the screen {looks} times in {watch.ElapsedMilliseconds} ms for what the next step needs)");
            return screen;
        }
        catch (Exception e)
        {
            Print($"  ! looking for the next step: {e.GetType().Name}: {e.Message}");
            return null; // the step is tried all the same
        }
    }

    /// <summary>What a plan does next: its line for the bar, then its steps.</summary>
    private async Task SendNextAsync(PlanNext next, int utteranceId, string what, int stepOf)
    {
        if (next.Notice is { } notice)
        {
            Print($"  Block 6b: {notice}");
            _bar?.Notice(utteranceId, notice, warning: true);
        }
        else if (next.Say is { Key: SayKeys.PlanDone } done && BarFeed.Notice(done) is { } said)
        {
            Print($"  Block 6b: {said}"); // Phase 4
            if (said == BarFeed.LastClickChangedNothing) _bar?.Notice(utteranceId, said);
        }
        await SendStepsAsync(next.Intents, what, stepOf).ConfigureAwait(false);
        NothingToPause();
    }

    // ---- "pause" and "continue" for a running plan (act.pause_plans, 23 Dec 2026) --------------

    /// <summary>How long a paused plan waits for "continue": later than this the screen it was made for is long gone.</summary>
    private static readonly TimeSpan PausedFor = TimeSpan.FromMinutes(10);

    /// <summary>A pause was asked for: the plan is held after this step's result instead of going on. False: it goes on.</summary>
    private async Task<bool> HoldAfterAsync(ActionResult result, int generation) =>
        SayPaused(result.UtteranceId, await _hold.AfterAsync(result, generation).ConfigureAwait(false));

    /// <summary>A pause was asked for: this step of a plan is held instead of sent. False: send it.</summary>
    private async Task<bool> HoldUnsentAsync(Intent intent, int generation) =>
        SayPaused(intent.UtteranceId, await _hold.BeforeAsync(intent, generation).ConfigureAwait(false));

    /// <summary>
    /// A new request with more than one step takes the paused plan's place; a single command leaves it for "continue".
    /// Asked before every step: of a plan that starts early the second step is the first that tells.
    /// </summary>
    private void NewPlanStarts(Intent intent)
    {
        if (_pipeline.Escalation.IsLong(intent.IntentId) && _pipeline.Escalation.DropPaused()) Print("  (the paused plan is dropped: this is a new one)");
    }

    /// <summary>True: the plan was held, and the bar says so.</summary>
    private bool SayPaused(int utteranceId, PauseBy by)
    {
        if (by == PauseBy.Nobody) return false;
        var at = _pipeline.Escalation.Paused;
        Print($"  (Block 6b: paused{(at is null ? "" : $" before step {at.Step} of {at.Of}")}; \"continue\" goes on with it)");
        _bar?.Notice(utteranceId, _restNotDone ? BarFeed.PausedRestNotDone : by == PauseBy.TakenOver ? BarFeed.PausedByYou : BarFeed.Paused, hold: TimeSpan.FromSeconds(8));
        _restNotDone = false;
        return true;
    }

    /// <summary>A pause that found no plan to hold is over, so it does not hold a later one.</summary>
    private void NothingToPause() => _hold.ClearIfIdle(asking: _bus.Pending is not null);

    /// <summary>The paused plan, unless it has waited too long: then it is dropped.</summary>
    private PausedPlan? PausedPlanNow()
    {
        if (_pipeline.Escalation.Paused is not { } paused) return null;
        if (_clock.NowMs - paused.AtMs <= PausedFor.TotalMilliseconds) return paused;
        _pipeline.Escalation.DropPaused();
        Print($"  (the plan paused more than {PausedFor.TotalMinutes:0} minutes ago is dropped)");
        return null;
    }

    /// <summary>"continue": the screen as it is now, then the paused plan's next step on it.</summary>
    private async Task GoOnWithPlanAsync(int heardIn)
    {
        using var watching = _takeover?.Arm();
        _hold.Clear();
        var utteranceId = _pipeline.Escalation.Paused?.UtteranceId ?? Volatile.Read(ref _lastUtteranceId);
        PlanNext next;
        using (_understanding.Enter())
        {
            var snapshot = CaptureSafely();
            Prepare(snapshot);
            next = await _pipeline.ResumePlanAsync(snapshot).ConfigureAwait(false);
        }
        await SendNextAsync(next, utteranceId, "going on", heardIn).ConfigureAwait(false);
    }

    /// <summary>
    /// "pause" (or "hold on", "wait") said alone while a plan runs or is worked out, and no question waits: taken at once,
    /// not behind the step that runs. As sure as a yes has to be, since nothing is lost by it.
    /// </summary>
    public static bool PausesAtOnce(SpeechResult speech, bool planning, bool asking, VoiceOptions options) =>
        planning && !asking && IsPauseWords(speech.Text) && options.TakesYes(speech.Activation, speech.Confidence);

    /// <summary>Words that pause a running plan, said alone. With no plan they mean what they always did ("pause" is the music's).</summary>
    public static bool IsPauseWords(string text) => TextNorm.Simplify(text) is "pause" or "pause that" or "pause it" or "hold on" or "wait" or "wait a minute" or "wait a second";

    /// <summary>Words that go on with a paused plan, said alone. With none paused they mean what they always did.</summary>
    public static bool IsContinueWords(string text) => TextNorm.Simplify(text) is "continue" or "carry on" or "keep going" or "go on" or "resume";

    /// <summary>Sends a plan's next intents through Block 8, one at a time, never onto this console.</summary>
    private async Task SendStepsAsync(IReadOnlyList<Intent> intents, string what, int stepOf)
    {
        foreach (var intent in intents)
        {
            var stopped = StoppedSince(stepOf); // read first: a takeover asks for its pause and stops in one go
            if (await HoldUnsentAsync(intent, stepOf).ConfigureAwait(false)) return;
            if (stopped || _hold.EndedSince(stepOf))
            {
                _pipeline.Escalation.ForgetAll();
                Print($"  (Block 6b: stopped, so the {what} is not sent: {ContractEnum.ToWire(intent.Action)})");
                return;
            }
            Print($"  Block 6b  {what}: {ContractEnum.ToWire(intent.Action)}{(intent.Target is { } t ? $" \"{t.Name}\"" : "")}, confidence {intent.Confidence:0.00}");
            if (Options.Json)
            {
                Print("-- intent");
                Print(ContractJson.Serialize(intent, Options.Pretty));
            }
            if (!Options.Act) continue;
            if (OnOwnConsole() is { } where && WhyNotOnConsole(intent) is { } onConsole)
            {
                Print($"  ! {ContractEnum.ToWire(intent.Action)} would act on this console ({where}). {onConsole}");
                _bar?.Warn(intent.UtteranceId, onConsole);
                _pipeline.Forget(intent.IntentId);
                continue;
            }
            NewPlanStarts(intent);
            Interlocked.Increment(ref _acting);
            ActionResult result;
            try
            {
                result = await _bus.Publish(intent).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Decrement(ref _acting);
            }
            Report(result);
        }
    }

    /// <summary>
    /// "yes" / "no" (and close forms) while Block 9 waits for an answer; null for anything else.
    /// A word said twice counts once ("yeah yeah", "no no": both timed out before, 2026-12-10).
    /// "wait" and "hold on" are a no: they only cancel.
    /// 28 Dec 2026: "go ahead", "yes do it", "never mind" and the like answered nothing, so the question was dropped.
    /// </summary>
    /// <param name="talkKeyHeld">Then also words people say to each other all day: "okay", "sure", "that's right".</param>
    /// <param name="asked">What the question is about: "yes, close it" answers "Close the window?".</param>
    public static bool? YesOrNo(string text, bool talkKeyHeld = false, Intent? asked = null)
    {
        if (PlainAnswer(text) is { } plain) return plain;
        var words = TextNorm.Simplify(text).Replace("thank you", "thanks", StringComparison.Ordinal)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !BesideAnAnswer.Contains(w)).ToList();
        if (words.Count == 0) return null; // "thanks"
        var first = words[0];
        var rest = words.Skip(1).ToList();
        var said = string.Join(' ', words);
        var then = string.Join(' ', rest);
        if (NoWords.Contains(first)) return rest.Count == 0 || SaysNo(then) ? false : null;
        if (YesWords.Contains(first)) return rest.Count == 0 || then == "do" || YesPhrases.Contains(then) || HeldYesPhrases.Contains(then) || RepeatsQuestion(rest, asked) ? true : null;
        if (YesPhrases.Contains(said) || TextNorm.Simplify(text) == "please do") return true;
        if (SaysNo(said)) return false;
        if (!talkKeyHeld) return null;
        if (HeldYesPhrases.Contains(said)) return true;
        // "okay do it", "sure, close it", "okay no".
        return first is "ok" or "okay" or "sure" or "alright" && rest.Count > 0 ? RepeatsQuestion(rest, asked) ? true : YesOrNo(then, talkKeyHeld, asked) : null;

        static bool SaysNo(string words) => NoPhrases.Contains(words) || words.StartsWith("dont ", StringComparison.Ordinal) || words.StartsWith("do not ", StringComparison.Ordinal);
    }

    private static readonly HashSet<string> BesideAnAnswer = new(StringComparer.Ordinal) { "um", "uh", "uhm", "erm", "er", "hm", "hmm", "oh", "well", "please", "thanks" };

    private static readonly HashSet<string> YesWords = new(StringComparer.Ordinal) { "yes", "yeah", "yep", "yup" };

    private static readonly HashSet<string> NoWords = new(StringComparer.Ordinal) { "no", "nope", "nah" };

    private static readonly HashSet<string> YesPhrases = new(StringComparer.Ordinal)
    {
        "confirm", "confirmed", "do it", "do that", "do so", "go ahead", "go for it", "go ahead and do it", "proceed",
    };

    /// <summary>Said with the talk key held, or after a "yes".</summary>
    private static readonly HashSet<string> HeldYesPhrases = new(StringComparer.Ordinal)
    {
        "ok", "okay", "alright", "all right", "sure", "of course", "right", "correct", "exactly", "absolutely", "definitely", "thats right", "thats correct",
        "thats fine", "thats it", "sounds good", "im sure", "i am sure", "go on", "continue",
    };

    private static readonly HashSet<string> NoPhrases = new(StringComparer.Ordinal)
    {
        "cancel", "cancel that", "cancel it", "dont", "do not", "wait", "hold on", "wait a minute", "wait a second", "never mind", "nevermind",
        "leave it", "leave it alone", "forget it", "forget that", "skip it", "skip that", "not now", "not that", "not that one", "no need", "its fine",
    };

    /// <summary>After "yes": the question's own command once more ("yes, close it"), and not another one ("yes, save it").</summary>
    private static bool RepeatsQuestion(IReadOnlyList<string> words, Intent? asked)
    {
        if (asked is null || words.Count == 0) return false;
        var name = TextNorm.Parts($"{asked.Target?.Name} {asked.Target?.App} {asked.Args["app"]} {asked.Args[OpenWindow.Arg]}");
        var keys = asked.Args["keys"] is JsonArray chord ? chord.Select(k => k?.ToString()).ToList() : [];
        var verb = words[0];
        var fits = asked.Action switch
        {
            IntentAction.CloseWindow => verb is "close" or "shut" or "exit" or "quit",
            IntentAction.OpenApp or IntentAction.SwitchApp or IntentAction.Open => verb is "open" or "launch" or "start" or "switch",
            IntentAction.TypeText => verb is "type" or "write" or "insert",
            IntentAction.PressKeys => verb is "press" or "hit" || verb == "delete" && keys.Contains("delete") || verb == "send" && keys.Contains("enter") || verb == "close" && keys.Contains("f4"),
            IntentAction.Invoke or IntentAction.ClickNumber or IntentAction.Toggle => verb is "click" or "press" or "tap" or "select" || name.Contains(verb),
            _ => false,
        };
        return fits && words.Skip(1).All(w => w is "it" or "that" or "this" or "the" or "to" or "window" or "app" or "button" || name.Contains(w));
    }

    /// <summary>
    /// How sure a spoken yes must be (Block 9). 28 Dec 2026: "no" can be heard as "Yeah." (3 of 6 test voices, at 0.06,
    /// 0.25 and 0.62; a real "yeah" at 0.87 or more). Where a wrong yes cannot be taken back ("Close the window?",
    /// "Send?"), "yeah" and its like must be sure; "yes" passes as before.
    /// </summary>
    public static double YesNeeds(SpeechResult speech, bool cannotBeUndone, VoiceOptions options)
    {
        var bar = options.YesConfidenceFor(speech.Activation);
        return cannotBeUndone && !TextNorm.Parts(speech.Text).Contains("yes") ? Math.Max(bar, UnclearYesConfidence) : bar;
    }

    /// <summary>What "yeah", "okay" or "go ahead" need where a wrong yes cannot be taken back.</summary>
    public const double UnclearYesConfidence = 0.75;

    /// <summary>The shortest answers, after which nothing follows (<see cref="IsWholeCommand"/>).</summary>
    private static bool? PlainAnswer(string text)
    {
        var words = TextNorm.Parts(text);
        var once = words.Where((w, i) => i == 0 || w != words[i - 1]);
        return string.Join(' ', once) switch
        {
            "yes" or "yeah" or "yep" or "yes please" or "confirm" or "do it" => true,
            "no" or "nope" or "nah" or "no thanks" or "cancel" or "cancel that" or "no cancel" or "don t" or "dont"
                or "no dont" or "dont do it" or "do not" or "wait" or "no wait"
                or "hold on" or "wait a minute" or "wait a second" => false,
            _ => null,
        };
    }

    /// <summary>Hands the answer to Block 8; the result it gave, or null when nothing was waiting.</summary>
    private async Task<ActionResult?> AnswerAsync(bool yes)
    {
        if (!yes)
        {
            var rejected = await _bus.Reject().ConfigureAwait(false);
            if (rejected is not null) Report(rejected);
            _askedIntentId = null;
            DropHeld("you said no");
            return rejected;
        }
        var asked = _bus.Pending; // a near miss's yes teaches its wording (15 Dec 2026)
        Interlocked.Increment(ref _acting);
        ActionResult? confirmed;
        try
        {
            confirmed = await _bus.Confirm().ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref _acting);
        }
        if (confirmed is not null)
        {
            _askedIntentId = null;
            if (asked is not null && confirmed.IntentId == asked.IntentId && confirmed.Status is ActionStatus.Done or ActionStatus.Already
                && _pipeline.Learn(asked))
            {
                Print($"  (learned: \"{asked.Args[UnderstandPipeline.LearnPhraseArg]}\" now runs without asking)");
            }
            Report(confirmed);
            await RunHeldAsync(confirmed).ConfigureAwait(false);
            return confirmed;
        }
        Print("  (nothing is waiting for a yes any more)");
        DropHeld("the question had expired");
        return null;
    }

    /// <summary>Week 4: the parts of an utterance after one that asked first, waiting for the answer.</summary>
    private (int AskedIntentId, List<Intent> Intents, int Generation)? _held;

    private void DropHeld(string why)
    {
        if (_held is not { } held) return;
        _held = null;
        ForgetHeld(held.Intents);
        Print($"  (not run, {why}: {string.Join(", ", held.Intents.Select(i => ContractEnum.ToWire(i.Action)))})");
    }

    /// <summary>Parts that never run: a plan among them would still count as running.</summary>
    private void ForgetHeld(IEnumerable<Intent> intents)
    {
        foreach (var intent in intents) _pipeline.Forget(intent.IntentId);
    }

    /// <summary>After a yes that ran: the held parts, in order. One that asks first holds the rest again.</summary>
    private async Task RunHeldAsync(ActionResult confirmed)
    {
        if (_held is not { } held || held.AskedIntentId != confirmed.IntentId) return;
        _held = null;
        if (confirmed.Status is not (ActionStatus.Done or ActionStatus.Already))
        {
            ForgetHeld(held.Intents);
            Print($"  (not run, the step before did not work: {string.Join(", ", held.Intents.Select(i => ContractEnum.ToWire(i.Action)))})");
            return;
        }
        for (var i = 0; i < held.Intents.Count; i++)
        {
            var intent = held.Intents[i];
            var stopped = StoppedSince(held.Generation); // read first: a takeover asks for its pause and stops in one go
            if (await HoldUnsentAsync(intent, held.Generation).ConfigureAwait(false))
            {
                ForgetHeld(held.Intents.Skip(i + 1));
                if (i + 1 < held.Intents.Count) _bar?.Notice(intent.UtteranceId, BarFeed.PausedRestNotDone, hold: TimeSpan.FromSeconds(8));
                return;
            }
            // 17 Dec 2026 (review): a stop or a takeover since the words were heard drops what waited.
            if (stopped || _hold.EndedSince(held.Generation))
            {
                ForgetHeld(held.Intents.Skip(i));
                Print($"  (not run, stopped since: {string.Join(", ", held.Intents.Skip(i).Select(h => ContractEnum.ToWire(h.Action)))})");
                return;
            }
            // ... and each part is read again on the screen now: the yes, and the step it answered, came after the words.
            if (intent.Kind == IntentKind.Command)
            {
                var fresh = CaptureSafely();
                Prepare(fresh);
                intent = _pipeline.Rebind(intent, fresh);
            }
            if (OnOwnConsole() is not null && WhyNotOnConsole(intent) is { } onConsole)
            {
                Print($"  ! {ContractEnum.ToWire(intent.Action)} would act on this console. {onConsole}");
                _bar?.Warn(intent.UtteranceId, onConsole);
                _pipeline.Forget(intent.IntentId);
                continue;
            }
            NewPlanStarts(intent);
            Interlocked.Increment(ref _acting);
            ActionResult result;
            try
            {
                result = await _bus.Publish(intent).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Decrement(ref _acting);
            }
            Report(result);
            if (result.Status == ActionStatus.NeedsConfirm && i + 1 < held.Intents.Count)
            {
                _held = (result.IntentId, held.Intents.Skip(i + 1).ToList(), held.Generation);
                Print($"  ({held.Intents.Count - i - 1} more wait for your answer)");
                return;
            }
        }
    }

    // ---- Block 11's buttons ------------------------------------------------------------------

    /// <summary>
    /// The island's Yes or No on Block 9's question: on the session's worker, in order with speech,
    /// exactly as a spoken "yes" or "no" (so a yes rechecks the app the question was asked on). Any thread.
    /// </summary>
    public void AnswerPressed(bool yes) => Post(async () =>
    {
        Print("");
        Print($"  (Block 11: the bar's {(yes ? "Yes" : "No")} button)");
        if (_bus.Pending is null)
        {
            Print("  (nothing is waiting for an answer any more)");
            return;
        }
        await AnswerAsync(yes).ConfigureAwait(false);
    });

    // ---- After a dictation (20 Dec 2026) -----------------------------------------------------------

    private CorrectionWatch? _corrections;
    private readonly CorrectionPairs _pairs = new(CorrectionPairs.DefaultPath);
    private long _lastUserKey;

    /// <summary>How long a key can still keep Enter from being pressed (dictation.press_enter_in).</summary>
    private static readonly TimeSpan EnterDelay = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// The utterance ended with dictated words that arrived: the field is watched for corrections, and
    /// in the apps of dictation.press_enter_in Enter is pressed unless the user touches a key first.
    /// Enter only for push-to-talk: hands-free speech ends at every pause.
    /// </summary>
    private async Task AfterDictationAsync(SpeechResult speech, ScreenSnapshot snapshot,
        IReadOnlyList<(ModeDecision decision, Intent? intent)> results, List<ActionResult> actions, int heardIn)
    {
        if (results.Count == 0 || results[^1].intent is not { Kind: IntentKind.Dictation, Action: IntentAction.TypeText } last) return;
        if (actions.Count == 0 || actions[^1] is not { Status: ActionStatus.Done } done || done.IntentId != last.IntentId) return;
        if (snapshot.FocusedField is { IsPassword: true }) return;
        var process = Path.GetFileNameWithoutExtension(snapshot.FocusedApp.Process);
        if (_data.Config.Dictation.PressEnterIn.Contains(process) && speech.Activation == Contracts.Activation.PushToTalk)
        {
            var typedAt = Environment.TickCount64;
            var window = _windows.Platform.Windows.Foreground();
            await Task.Delay(EnterDelay).ConfigureAwait(false);
            if (Volatile.Read(ref _lastUserKey) >= typedAt || StoppedSince(heardIn) || _windows.Platform.Windows.Foreground() != window)
            {
                Print("  (Enter not pressed: a key was pressed, or another window came in front)");
                return;
            }
            var enter = Pressed(IntentAction.PressKeys, new JsonObject { ["keys"] = new JsonArray("enter") }, speech.UtteranceId, snapshot.SnapshotId, _clock.NowMs)
                with { Source = IntentSource.Speech };
            var result = await _bus.Publish(enter).ConfigureAwait(false);
            actions.Add(result);
            Report(result);
            return; // sent: there is nothing left to correct
        }
        if (snapshot.FocusedField?.Kind is not FieldKind.Terminal && last.Args["text"]?.GetValue<string>() is { } text) _ = _corrections?.Typed(text);
    }

    /// <summary>The user changed dictated words: a fix made twice becomes vocabulary. Never logs the words.</summary>
    private void Learn(string before, string inserted, string after)
    {
        var found = Corrections.Find(before, inserted, after);
        if (found.Count == 0) return;
        foreach (var fix in _pairs.Record(found))
        {
            if (!_data.Formatting.User.Add(fix.Term, [fix.Heard], learned: true)) continue;
            Print($"  (learnt a word from your corrections: \"vocabulary\" lists them)");
            _bar?.Notice(Volatile.Read(ref _lastUtteranceId), $"Learnt “{fix.Term}”.");
        }
    }

    private Task<string?> _site = Task.FromResult<string?>(null);

    /// <summary>At the start of speech in a browser: the page's host, for formatting.yaml modes. In the background.</summary>
    private void ReadSite()
    {
        if (_pipeline.Site is null) return;
        var window = _windows.Platform.Windows.Foreground();
        _site = Task.Run(() =>
        {
            try
            {
                return DictationMode.Browsers.Contains(_windows.Platform.Windows.ProcessName(_windows.Platform.Windows.ProcessIdOf(window)))
                    ? DictationMode.HostOf(_windows.Platform.Tree.PageAddress(window)) : null;
            }
            catch (Exception)
            {
                return null; // the window went, or the browser does not answer: the app's own mode
            }
        });
    }

    /// <summary>The last site read; waits a moment for one still being read.</summary>
    private string? SiteOf(ScreenSnapshot screen) => _site.Wait(TimeSpan.FromMilliseconds(150)) ? _site.Result : null;

    /// <summary>vocabulary; vocabulary add Raunak = rownak, ronak; remove Raunak; import file; export file.</summary>
    public Task VocabularyAsync(string arg)
    {
        var user = _data.Formatting.User;
        var parts = arg.Split(' ', 2, StringSplitOptions.TrimEntries);
        var rest = parts.Length > 1 ? parts[1].Trim('"') : "";
        try
        {
            switch (parts[0].ToLowerInvariant())
            {
                case "add" when rest.Split('=', 2, StringSplitOptions.TrimEntries) is var add && add[0].Length is > 0 and <= UserVocabulary.MaxTermChars:
                    var spellings = add.Length > 1 ? add[1].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) : [];
                    Print(user.Add(add[0], spellings) ? $"  Vocabulary: {add[0]} added." : $"  Vocabulary: {add[0]} was there already.");
                    break;
                case "remove" when rest.Length > 0:
                    Print(user.Remove(rest) ? $"  Vocabulary: {rest} removed." : $"  Vocabulary: no {rest} among your own words.");
                    break;
                case "import" when rest.Length > 0:
                    if (new FileInfo(rest).Length > HexWords.MaxBytes) throw new InvalidDataException("The file is larger than 8 MB.");
                    var read = HexWords.Read(File.ReadAllBytes(rest));
                    var added = read.Terms.Count(t => user.Add(t.Term, t.SoundsLike));
                    Print($"  Vocabulary: {added} of {read.Terms.Count} words were new{(read.Skipped.Count > 0 ? $"; {read.Skipped.Count} entries skipped:" : ".")}");
                    foreach (var why in read.Skipped.Take(10)) Print($"    {why}");
                    break;
                case "export" when rest.Length > 0:
                    using (var file = new StreamWriter(new FileStream(rest, FileMode.CreateNew))) file.Write(HexWords.Write(user.Terms)); // never over another file
                    Print($"  Vocabulary: {user.Terms.Count} words written to {Path.GetFullPath(rest)}.");
                    break;
                case "":
                    Print($"  Your own words ({user.Terms.Count}; {_data.Formatting.Vocabulary.Count} more in data\\formatting.yaml):");
                    foreach (var t in user.Terms) Print($"    {t.Term}{(t.SoundsLike.Count > 0 ? $" (heard as {string.Join(", ", t.SoundsLike)})" : "")}{(t.Learned ? ", learnt" : "")}");
                    if (user.Problem is { } problem) Print($"    {problem}");
                    break;
                default:
                    Print("  vocabulary | vocabulary add Raunak = rownak, ronak | remove <word> | import <file.hexwords> | export <file.hexwords>");
                    break;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
        {
            Print($"  Vocabulary: {e.Message}");
        }
        return Task.CompletedTask;
    }

    /// <summary>A key during a long press of the talk key (dictation.confirm_cancel).</summary>
    public const string PressAgainToDiscard = "Press again to discard what you said.";

    /// <summary>The type-last shortcut (dictation.type_last_key): the last dictation into the window in front.</summary>
    public void TypeLastPressed() => Post(async () =>
    {
        var id = Volatile.Read(ref _lastUtteranceId);
        Print("");
        Print("  (the shortcut: type the last dictation again)");
        var snapshot = _screen.CaptureFocus();
        var pressed = new SpeechResult
        {
            TMs = _clock.NowMs, UtteranceId = Math.Max(1, id), Text = "", Confidence = 1, Words = [], Activation = Contracts.Activation.PushToTalk,
            EndReason = EndReason.KeyReleased, Profile = Profile.Default, AudioMs = 0, LatencyMs = 0, Model = "",
        };
        if (!Options.Act) return;
        if (_pipeline.TypeAgain(pressed, snapshot, IntentSource.Key) is not { } intent)
        {
            _bar?.Notice(id, "Nothing dictated yet.");
            return;
        }
        if (OnOwnConsole() is not null && WhyNotOnConsole(intent) is { } onConsole)
        {
            _bar?.Notice(id, onConsole);
            return;
        }
        Report(await _bus.Publish(intent).ConfigureAwait(false));
    });

    /// <summary>history: the last dictations; history clear: forgets them.</summary>
    public Task HistoryAsync(string arg)
    {
        if (arg == "clear")
        {
            _pipeline.History.Clear();
            Print("  History: cleared.");
            return Task.CompletedTask;
        }
        var entries = _pipeline.History.Entries;
        Print(entries.Count == 0 ? "  History: nothing dictated yet." : $"  History ({entries.Count}, newest first; \"history clear\" forgets them):");
        for (var i = 0; i < entries.Count; i++) Print($"    {i + 1}. {entries[i].At.ToLocalTime():HH:mm} {entries[i].App}: {entries[i].Text.Replace("\n", " / ")}");
        return Task.CompletedTask;
    }

    /// <summary>What to tell the user when dictated words did not arrive; null when they did, or when the bar already says where they are.</summary>
    public static string? LostWords(Intent intent, ActionResult result, string shortcut) =>
        intent is { Kind: IntentKind.Dictation, Action: IntentAction.TypeText } && result.Status is ActionStatus.Blocked or ActionStatus.Failed
            && result.Say?.Key != SayKeys.TypedToClipboard
            ? $"Not typed. Say \"type that again\"{(shortcut.Length > 0 ? $" or press {VoicePc.Activation.Input.KeyShortcut.Parse(shortcut).Name}" : "")} where you want it."
            : null;

    /// <summary>
    /// 28 Dec 2026: the words were typed while no text box had the cursor. In most windows they went nowhere, and the bar said they
    /// had been typed. Or a box had it and does not show them. Null when the window shows the words, and in a console, where
    /// Windows names no box.
    /// </summary>
    public static string? TypedNowhere(Intent intent, ActionResult result, ScreenSnapshot screen) =>
        intent is not { Kind: IntentKind.Dictation, Action: IntentAction.TypeText } || result is not { Status: ActionStatus.Done, Verified: not true } || NewTab.InTerminal(screen) ? null
            : screen.FocusedField is null ? "Typed, but no text box seems to have the cursor. If nothing appeared, click the box and say “type that again”."
            : result.Verified == false ? "Typed, but the box does not show it. If it is not there, say “type that again”."
            : null;

    /// <summary>
    /// The bar's stop button: a stop intent straight onto Block 8, which hands it to Block 10 at
    /// once, so it does not wait behind the utterance being handled. Any thread.
    /// </summary>
    public async Task StopPressedAsync()
    {
        var stop = Pressed(IntentAction.Stop, [], Volatile.Read(ref _lastUtteranceId), Volatile.Read(ref _lastSnapshotId), _clock.NowMs);
        Print("");
        Print("  (Block 11: the bar's stop button)");
        Report(await _bus.Publish(stop).ConfigureAwait(false));
    }

    /// <summary>
    /// "stop" or "cancel" heard while Block 10 runs an action (long typing): a stop intent at once,
    /// the same path as the bar's stop button, so the action's cancel token fires now. Part 2 never
    /// sees these words (it is busy on the worker); the utterance is logged when its turn comes.
    /// </summary>
    private async Task<ActionResult> StopAtOnceAsync(SpeechResult speech)
    {
        var stop = StopIntent(speech, Volatile.Read(ref _lastSnapshotId), _clock.NowMs);
        Print("");
        Print($"#{speech.UtteranceId} heard \"{speech.Text}\" while an action runs: stop now");
        var result = await _bus.Publish(stop).ConfigureAwait(false);
        Report(result);
        return result;
    }

    /// <summary>
    /// The least confidence for "stop" to skip the queue, with the talk key held: what Block 9 runs an exact phrase
    /// at. It was 0.85 for every "stop" until 28 Dec 2026, so one heard at 0.7 waited behind the very action it was
    /// meant to stop. A stop heard wrongly only cancels something; one that is missed cannot be taken back.
    /// </summary>
    public const double StopAtOnceConfidence = 0.30;

    /// <summary>The same for a "stop" heard hands-free, where somebody else in the room may have said it.</summary>
    public const double HandsFreeStopAtOnceConfidence = 0.60;

    /// <summary>Whether these words skip the queue: "stop" or "cancel" alone, heard surely enough, while an action runs and no question waits.</summary>
    public static bool StopsAtOnce(SpeechResult speech, bool acting, bool asking, CommandCatalog commands) =>
        acting && !asking && IsStopWords(speech.Text, commands)
        && speech.Confidence >= (speech.Activation == Contracts.Activation.PushToTalk ? StopAtOnceConfidence : HandsFreeStopAtOnceConfidence);

    /// <summary>The stop intent for words that skip the queue: like the bar's button, but spoken (source speech, the words' confidence, an exact phrase to Block 9).</summary>
    public static Intent StopIntent(SpeechResult speech, int snapshotId, long nowMs) =>
        Pressed(IntentAction.Stop, new JsonObject { [CommandEngine.ExactPhraseArg] = true }, speech.UtteranceId, snapshotId, nowMs)
            with { Source = IntentSource.Speech, Confidence = speech.Confidence };

    /// <summary>The stop command's own phrases ("stop", "cancel") said alone; nothing longer.</summary>
    public static bool IsStopWords(string text, CommandCatalog commands)
    {
        var said = TextNorm.Simplify(text);
        return said.Length > 0 && commands.Commands
            .Where(c => c.Action == IntentAction.Stop)
            .SelectMany(c => c.Patterns)
            .Any(p => TextNorm.Simplify(p.Text) == said);
    }

    /// <summary>
    /// 28 Dec 2026: words that are never the first half of a longer command: "stop", an answer to a question, and
    /// "pause" / "continue". They end after the ordinary pause, not pauses.held_command_pause_ms. Hands-free, where only
    /// silence can end a command, every command phrase without a name or number in it does ("scroll down", "new tab"),
    /// so that those stay as quick as they were.
    /// </summary>
    public static bool IsWholeCommand(string text, CommandCatalog commands, bool talkKeyHeld) =>
        IsStopWords(text, commands) || PlainAnswer(text) is not null || IsPauseWords(text) || IsContinueWords(text)
        || !talkKeyHeld && IsFixedPhrase(text, commands);

    /// <summary>
    /// 28 Dec 2026: words that something must follow: "open a new tab and", "switch to", "open notepad and type". A pause
    /// there is for thinking, so it may last pauses.unfinished_command_pause_ms.
    /// </summary>
    public static bool IsUnfinishedCommand(string text, CommandCatalog commands)
    {
        var words = TextNorm.Parts(text);
        if (words.Count == 0) return false;
        if (UnfinishedWords.EndsOn(words)) return true;
        // The last command of a chain, when it is only the words before a name: "click", "press".
        var last = words.Skip(1 + words.ToList().FindLastIndex(w => w is "and" or "then")).ToList();
        var said = string.Join(' ', last);
        var patterns = commands.Commands.Where(c => c.Action != IntentAction.None).SelectMany(c => c.Patterns).ToList();
        return patterns.Any(p => p.Slot is not null && string.Join(' ', p.Prefix) == said) && !patterns.Any(p => p.Slot is null && TextNorm.Simplify(p.Text) == said);
    }

    /// <summary>One of the command phrases that name nothing, word for word; not "click", after which a name may still come.</summary>
    private static bool IsFixedPhrase(string text, CommandCatalog commands)
    {
        var said = TextNorm.Simplify(text);
        var patterns = commands.Commands.SelectMany(c => c.Patterns).ToList();
        return said.Length > 0 && patterns.Any(p => p.Slot is null && TextNorm.Simplify(p.Text) == said)
            && !patterns.Any(p => p.Slot is SlotKind.Control or SlotKind.App && string.Join(' ', p.Prefix) == said);
    }

    /// <summary>
    /// The bar's mode buttons. On the session's worker, in order with speech: Part 2's state follows
    /// (as if "command mode" had been said), the listening mode moves, then the set_mode intent goes
    /// through Block 8 like the spoken one.
    /// </summary>
    public void ModePressed(ControlAction action)
    {
        if (ModeArg(action) is not { } mode) return;
        Post(async () =>
        {
            var snapshot = _screen.CaptureFocus();
            var intent = Pressed(IntentAction.SetMode, new JsonObject { ["mode"] = mode }, Volatile.Read(ref _lastUtteranceId), snapshot.SnapshotId, _clock.NowMs);
            Print("");
            Print($"  (Block 11: the bar asked for {mode} mode)");
            _pipeline.Accept(intent, snapshot);
            Prepare(snapshot);
            Report(await _bus.Publish(intent).ConfigureAwait(false));
        });
    }

    /// <summary>set_mode's args.mode for a mode button of the bar; null for anything else.</summary>
    public static string? ModeArg(ControlAction action) => action switch
    {
        ControlAction.CommandMode => "command",
        ControlAction.DictationMode => "dictation",
        ControlAction.AutoMode => "default",
        ControlAction.Wake => "listening",
        _ => null,
    };

    /// <summary>
    /// A button's intent: source pointer, confidence 1, no target. It has no utterance of its own; the
    /// contract wants utterance_id and snapshot_id of at least 1, so it carries the last utterance
    /// heard and the latest snapshot. intent_id 0: Block 8 gives it the next one.
    /// </summary>
    public static Intent Pressed(IntentAction action, JsonObject args, int lastUtteranceId, int snapshotId, long nowMs) => new()
    {
        TMs = nowMs,
        IntentId = 0,
        UtteranceId = Math.Max(1, lastUtteranceId),
        SnapshotId = Math.Max(1, snapshotId),
        Source = IntentSource.Pointer,
        Kind = IntentKind.Command,
        Action = action,
        Target = null,
        Args = args,
        Confidence = 1,
        TStartMs = nowMs,
        TEndMs = nowMs,
    };

    /// <summary>Everything but opening or switching apps, stop and the internal actions acts on the window in front.</summary>
    /// <remarks>
    /// 28 Dec 2026: not the sound, the brightness or a settings page, nor the keys that Windows takes for itself (Win+D, Alt+Tab):
    /// "volume up" was refused while this console was in front.
    /// </remarks>
    public static bool ActsOnForeground(IntentAction action, JsonObject args) => action switch
    {
        IntentAction.Open => args[WebSearch.Arg] is not null && args["app"] is null, // a tab of the browser in front; with an app it opens that browser first
        IntentAction.PressKeys => !Keys(args).Contains("win") && !(Keys(args).Contains("alt") && Keys(args).Contains("tab")),
        IntentAction.OpenApp or IntentAction.SwitchApp or IntentAction.Stop or IntentAction.SystemGet or IntentAction.SystemSet => false,
        _ => !InternalHandler.Actions.Contains(action),
    };

    private static IReadOnlyList<string> Keys(JsonObject args) => args["keys"] is JsonArray keys ? [.. keys.Select(k => k?.ToString() ?? "")] : [];

    private static bool PressesEnter(Intent intent) => intent.Action == IntentAction.PressKeys && Keys(intent.Args).Contains("enter");

    /// <summary>
    /// Why the window this app runs in, which is in front, does not get <paramref name="intent"/>, for the bar; null when it may.
    /// 28 Dec 2026: every command was refused there. Since 13 Dec that hit 18, all with the app started inside VS Code: "minimize"
    /// six times, typing six times, "show numbers" twice. What must not happen is that the window closes, which ends this app, or
    /// that words and keys go into the terminal it runs in. All else is as in any window, unless there is nothing but a console.
    /// </summary>
    /// <param name="onlyAConsole"><see cref="OwnConsole.IsOnlyAConsole"/>.</param>
    /// <param name="cursorInTerminal">Asked only when it matters, as it reads the screen.</param>
    public static string? WhyNotOnConsole(Intent intent, bool onlyAConsole, Func<bool> cursorInTerminal) => intent.Action switch
    {
        _ when !ActsOnForeground(intent.Action, intent.Args) => null,
        IntentAction.MinimizeWindow or IntentAction.MaximizeWindow or IntentAction.RestoreWindow => null,
        IntentAction.CloseWindow => ClosesThisAppLine,
        IntentAction.PressKeys when Keys(intent.Args).Contains("alt") && Keys(intent.Args).Contains("f4") => ClosesThisAppLine,
        _ when onlyAConsole => "Not run: it would act on the voice console. Switch to the app first.",
        IntentAction.Invoke or IntentAction.Toggle or IntentAction.Expand or IntentAction.Collapse or IntentAction.Focus or IntentAction.ClickNumber
            or IntentAction.ShowNumbers or IntentAction.Scroll or IntentAction.ScrollTo or IntentAction.GoBack => null,
        _ => cursorInTerminal() ? "Not done: the cursor is in the terminal that runs voice control. Click where you want it first." : null,
    };

    private const string ClosesThisAppLine = "Not closed: voice control runs in that window. Say “minimize this window” to put it away.";

    private string? WhyNotOnConsole(Intent intent) => WhyNotOnConsole(intent, _console.IsOnlyAConsole, () =>
    {
        try
        {
            return OwnConsole.CursorInTerminal(_screen.CaptureFocus().FocusedField);
        }
        catch (ActException)
        {
            return true; // no telling
        }
    });

    /// <summary>Whether <see cref="WindowBehindConsoleAsync"/> is for this: what is said about the console window itself is not.</summary>
    private static bool ActsInsideWindow(IntentAction action, JsonObject args) =>
        ActsOnForeground(action, args) && action is not (IntentAction.CloseWindow or IntentAction.MinimizeWindow or IntentAction.MaximizeWindow or IntentAction.RestoreWindow);

    private void Report(ActionResult result)
    {
        Print(BlockLines.Block9And10(result));
        if (Options.Json)
        {
            Print("-- action.result");
            Print(ContractJson.Serialize(result, Options.Pretty));
        }
        Print($"  Block 11 would say: {(result.Say is { } s ? $"{s.Key} {s.Args.ToJsonString()}" : "(nothing)")}");
        if (result.Status == ActionStatus.NeedsConfirm && result.Say?.Key == SayKeys.ConfirmPlanStep)
        {
            Print("  Block 9: a later step of the plan; it waits for the answer to the plan's question.");
        }
        else if (result.Status == ActionStatus.NeedsConfirm)
        {
            _askedIntentId = result.IntentId;
            _askedForGood = result.Say?.Args["reason"]?.ToString() is GateReasons.CloseWindow or GateReasons.RiskyControl or GateReasons.RiskyKeys;
            Print("  Block 9 asks first: say yes or no within 10 s.");
        }
    }

    // ---- Screen perception: OCR (plan Week 1, 16 Dec 2026) -------------------------------------

    /// <summary>
    /// :ocr [x2]: reads the text of the app window behind this console (the console itself is in front
    /// while typing) and prints what was found, with timings; one "ocr" log line, counts only.
    /// </summary>
    public async Task ShowOcrAsync(string arg)
    {
        if (_ocr is null)
        {
            Print("  OCR: no engine is available (see the OCR lines at start-up).");
            return;
        }
        var window = AppWindowBehindConsole();
        if (window is null)
        {
            Print("  OCR: no app window to read (everything else is minimised).");
            return;
        }
        var scale = arg.Trim().Equals("x2", StringComparison.OrdinalIgnoreCase) ? 2.0 : 1.0;
        try
        {
            var read = await _ocr.ReadAsync(window.Handle, scale, CancellationToken.None).ConfigureAwait(false);
            Print($"  OCR ({read.Engine}{(scale > 1 ? ", enlarged x2" : "")}): {window.ProcessName} \"{window.Title}\", {read.Area[2]}x{read.Area[3]} px: " +
                  $"{read.Lines.Count} lines, {read.WordCount} words; capture {read.CaptureMs} ms, OCR {read.OcrMs} ms");
            foreach (var line in read.Lines.Take(30))
            {
                var conf = line.Words.Any(w => w.Confidence is not null) ? $" (lowest word {line.Words.Min(w => w.Confidence ?? 1):0.00})" : "";
                Print($"    [{string.Join(", ", line.Rect)}] {line.Text}{conf}");
            }
            if (read.Lines.Count > 30) Print($"    ... {read.Lines.Count - 30} more lines");
            _log.Write(VoiceLog.OcrEntry(read, window.ProcessName, null));
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.ExternalException or ArgumentException)
        {
            Print($"  OCR: could not read {window.ProcessName} ({e.Message}).");
        }
    }

    /// <summary>
    /// Week 2, "which one?": the numbers of the controls the question names, and only those, so
    /// "Send, or Send?" can be answered with a bare "4". A new read keeps to them.
    /// </summary>
    private void ShowChoices(Intent clarify, ScreenSnapshot snapshot)
    {
        if (_windows.Platform.Overlay is not { } overlay) return;
        var ids = (clarify.Args["options"] as JsonArray ?? [])
            .Select(o => o is JsonObject obj && obj["control_id"] is JsonValue v && v.TryGetValue<string>(out var id) ? id : null)
            .Where(id => id is not null).ToHashSet(StringComparer.Ordinal);
        var current = _screen.Current.SnapshotId == snapshot.SnapshotId ? _screen.Current : snapshot;
        var numbers = ShowNumbersHandler.Numbered([.. current.Controls.Where(c => ids.Contains(c.Id))]);
        if (numbers.Count < 2) return;
        overlay.Show(numbers, numbers.Select(n => n.Number).ToHashSet());
        Print($"  (numbers on the choices: {string.Join(", ", numbers.Select(n => n.Number))}; say the number)");
    }

    /// <summary>--ocr-measure: OCR the window in front alongside the UIA read, and log it as its own line when done.</summary>
    private void StartOcrMeasure(int utteranceId)
    {
        if (_ocr is null) return;
        var front = _windows.Platform.Windows.Foreground();
        if (front == 0 || OnOwnConsole() is not null) return;
        var app = _windows.Platform.Windows.ProcessName(_windows.Platform.Windows.ProcessIdOf(front));
        _ = Task.Run(async () =>
        {
            try
            {
                var read = await _ocr.ReadAsync(front, 1, CancellationToken.None).ConfigureAwait(false);
                var controls = _reads.TryGetValue(utteranceId, out var uia) && uia.Snapshot.IsCompletedSuccessfully ? uia.Snapshot.Result.Controls.Count : (int?)null;
                _log.Write(VoiceLog.OcrEntry(read, app, utteranceId, controls));
                Print($"  (OCR alongside: {read.Lines.Count} lines, {read.WordCount} words; capture {read.CaptureMs} ms, OCR {read.OcrMs} ms)");
            }
            catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.ExternalException or ArgumentException)
            {
                Print($"  (OCR alongside failed: {e.Message})");
            }
        });
    }

    /// <summary>
    /// 28 Dec 2026: right after the start, the console this app runs in is in front, and as nothing may act on it, the first things said
    /// were refused. With the talk key held they are for the window behind it, which comes to the front for them. The screen then;
    /// null when the words are for no window, when there is none, or when Windows does not let it come.
    /// </summary>
    private async Task<ScreenSnapshot?> WindowBehindConsoleAsync(SpeechResult speech, ScreenSnapshot snapshot)
    {
        if (!Options.Act || speech.Activation != Contracts.Activation.PushToTalk || !_console.IsOnlyAConsole || OnOwnConsole() is null
            || !_pipeline.IsForTheWindow(speech, snapshot, ActsInsideWindow) || AppWindowBehindConsole() is not { } window) return null;
        var windows = _windows.Platform.Windows;
        windows.BringToFront(window.Handle);
        var watch = Stopwatch.StartNew();
        while (windows.Foreground() != window.Handle)
        {
            if (watch.Elapsed > ComesToFrontIn)
            {
                Print($"  ({window.ProcessName}, behind this console, did not come to the front)");
                return null;
            }
            await Task.Delay(20).ConfigureAwait(false);
        }
        await Task.Delay(100).ConfigureAwait(false); // its own field gets the cursor back
        Print($"  (this console was in front, so {window.ProcessName} behind it comes to the front)");
        var fresh = CaptureSafely();
        Prepare(fresh);
        return fresh;
    }

    private static readonly TimeSpan ComesToFrontIn = TimeSpan.FromMilliseconds(800);

    /// <summary>The first app window in z-order that is not this console, this process (bar, overlay), the desktop or minimised.</summary>
    private TopWindow? AppWindowBehindConsole()
    {
        var windows = _windows.Platform.Windows;
        foreach (var w in windows.TopLevelWindows())
        {
            if (w.ProcessId == Environment.ProcessId || _console.Owns(w.Handle, w.ProcessId)) continue;
            if (w.ClassName is "Progman" or "Shell_TrayWnd" or "WorkerW" || windows.IsMinimized(w.Handle)) continue;
            return w;
        }
        return null;
    }

    /// <summary>:screen: what Part 2 would see now.</summary>
    public Task ShowScreenAsync()
    {
        var snapshot = _screen.Capture();
        Prepare(snapshot);
        Print($"  screen: {snapshot.FocusedApp.Name} \"{snapshot.FocusedApp.WindowTitle}\", {(snapshot.FocusedField is { } f ? $"field \"{f.Name}\"" : "no text field")}, {snapshot.Controls.Count} controls");
        foreach (var c in snapshot.Controls.Take(40))
        {
            Print($"  {c.Id,-5} {c.ControlType,-12} {c.Name}  [{string.Join(", ", c.Patterns.Select(ContractEnum.ToWire))}]");
        }
        return Task.CompletedTask;
    }

    private UtteranceTimes Times(int utteranceId) => _times.GetOrAdd(utteranceId, _ => new UtteranceTimes());

    public void Print(string line)
    {
        lock (_printGate) Console.WriteLine(line);
    }

    public async ValueTask DisposeAsync()
    {
        _spoken?.Dispose();
        _focus?.Dispose();
        _mouseHook?.Dispose();
        _corrections?.Dispose();
        SlmRepairs.Fired -= _onRepair;
        await _speech.DisposeAsync().ConfigureAwait(false);
        _work.Writer.TryComplete();
        if (_worker is not null) await _worker.ConfigureAwait(false);
        _log.Dispose();
    }
}
