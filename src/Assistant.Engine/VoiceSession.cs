using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
using Assistant.Act.Platform.Windows;
using Assistant.Act.Safety;
using Assistant.Contracts;
using Assistant.Feedback;
using Assistant.Speech.VoicePc;
using Assistant.Understand;
using Assistant.Understand.Assist;
using Assistant.Understand.Commands;
using Assistant.Understand.Config;
using Assistant.Understand.Dictation;
using Assistant.Understand.Dictation.Formatting;
using Assistant.Understand.Feedback;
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
public sealed partial class VoiceSession : IAsyncDisposable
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
    /// <summary>Feedback experiment 1: null without --feedback (then nothing here changes).</summary>
    private readonly FeedbackLog? _feedback;
    /// <summary>Feedback experiment 1: where each dictation landed in the document; null without --feedback.</summary>
    private readonly DocumentTracker? _tracker;
    private readonly CancellationTokenSource _trackerStop = new();
    private Task? _tracking;
    /// <summary>Feedback experiment 1: each dictation's decode without hotwords, until its utterance is handled.</summary>
    private readonly ConcurrentDictionary<int, UnboostedText> _unboosted = new();
    /// <summary>Feedback round 3: how much audio each utterance had, until it is handled.</summary>
    private readonly ConcurrentDictionary<int, SegmentAudio> _audio = new();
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
    private readonly Action<string> _print;
    private FocusWatcher? _focus;
    private Task? _worker;
    private ScreenSnapshot? _lastFull;
    private int? _askedIntentId;
    private string? _askedReason; // Block 9's reason for the question asked (vision lane, Step 6: thumbs up)
    private bool _askedForGood; // that question is about something a wrong yes could not take back
    private int _lastUtteranceId;
    private int _lastSnapshotId;
    private int _posted; // work that waits for the worker, or that it does
    /// <summary>Utterances that have begun and whose words are not there yet, and since when.</summary>
    private readonly ConcurrentDictionary<int, long> _hearing = new();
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
    /// <summary>Vision lane: its voice command phrases, read even without --gesture (to answer "Gestures are off"); may be null.</summary>
    private readonly Assistant.Vision.VisionPhrases? _visionPhrases;
    /// <summary>Vision lane: null without --gesture (then nothing here changes but that answer).</summary>
    private readonly Assistant.Vision.VisionLane? _vision;

    private sealed record ScreenRead(Task<ScreenSnapshot> Snapshot, long StartedMs)
    {
        public long DoneMs { get; set; }
    }

    public VoiceSession(VoiceOptions options, UnderstandData data, UnderstandPipeline pipeline, LiveScreenModel screen, IntentBus bus,
        WindowsPlatform windows, VoicePcSpeechSource speech, IClock clock, Action<string> print, BarFeed? bar = null, OwnConsole.Snapshot? console = null,
        FeedbackLog? feedback = null, DocumentTracker? tracker = null, IScreenTextReader? ocr = null,
        Assistant.Vision.VisionPhrases? visionPhrases = null, Assistant.Vision.VisionLane? vision = null, IScreenImager? imager = null)
    {
        _bar = bar;
        _visionPhrases = visionPhrases;
        _vision = vision;
        _feedback = feedback;
        _tracker = feedback is null ? null : tracker;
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
        _print = print;
        _log = new VoiceLog(options.LogPath, options.LogWords);
        // The planner's live prompt, with words and screen text: only with --log-words (development).
        _promptLog = options.LogWords && options.LogPath is { } logPath
            ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(logPath))!, "slm-prompts.txt")
            : null;
        _console = OwnConsole.Resolve(console, windows.Platform.Windows.TopLevelWindows(),
            windows.Platform.Windows.ProcessName);
        _mode = new ModeSync(pipeline.State, mode =>
        {
            speech.SetMode(mode);
            bar?.ModeChanged(mode, pipeline.State.ChosenMode is not null);
            ModeChanged?.Invoke(mode);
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
                    File.AppendAllText(_promptLog, string.Create(CultureInfo.InvariantCulture, $"---- {DateTimeOffset.Now:HH:mm:ss} {message}\n"));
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
                    File.AppendAllText(_promptLog, string.Create(CultureInfo.InvariantCulture, $"==== {DateTimeOffset.Now:HH:mm:ss} \"{heard}\" ({(tokens is int n ? $"{n} tokens" : "tokens unknown")})\n{user}\n"));
                }
                catch (IOException) { } // the log is a development aid
            }
        };
        if (vision is not null) windows.Platform.Switches.Turn = wire => Assistant.Vision.VisionPhrases.TurnOff.Where(c => Assistant.Vision.VisionPhrases.Wire(c) == wire).Select(c => !vision.Command(c, "voice, after a yes: " + wire).Warning).FirstOrDefault();
        pipeline.NumbersShown = () => _windows.Platform.Overlay is { IsShown: true, GridShown: false };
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

    /// <summary>The listening mode changed. Keep handlers short: the session waits for them.</summary>
    public event Action<Mode>? ModeChanged;

    /// <summary>
    /// The window this app runs in: its console, or the program whose terminal it is (OwnConsole, 10 Dec); nothing without a console.
    /// See <see cref="WhyNotOnConsole(Intent, bool, Func{bool})"/>.
    /// </summary>
    public string GuardedConsole => _console.Description;

    /// <summary>
    /// The guarded console's description when the window in front is it, else null. The window the
    /// user sees (SeenInFront): with a hidden foreground window, Block 10 acts on that one.
    /// </summary>
    private string? OnOwnConsole()
    {
        var front = _windows.Platform.Windows.SeenInFront();
        return _console.Owns(front, front == 0 ? 0 : _windows.Platform.Windows.ProcessIdOf(front)) ? _console.Description : null;
    }

    public void Start()
    {
        _windows.Platform.Opening.SomethingWaits = SomethingElseWaits;
        _feedback?.Start();
        if (_feedback is not null)
        {
            _speech.OnUnboosted += plain => _unboosted[plain.UtteranceId] = plain;
            _speech.OnAudio += audio => _audio[audio.UtteranceId] = audio;
        }
        if (_tracker is not null)
        {
            _tracker.WordChanged += change =>
            {
                Print(FeedbackLog.Line(change));
                _feedback!.Write(FeedbackLog.Action(_feedback.Session, change, _clock.NowMs));
            };
            _tracking = Task.Run(() => _tracker.RunAsync(_trackerStop.Token));
        }
        _speech.OnSpeechStarted += s =>
        {
            _hearing[s.UtteranceId] = Environment.TickCount64;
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
                _hearing.TryRemove(e.UtteranceId, out _);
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
                Print(string.Create(CultureInfo.InvariantCulture, $"  (nothing in that press sounded like speech: {hold.Duration.TotalMilliseconds:0} ms, {hold.SpeechFrames} of {hold.Frames} frames, peak {hold.PeakDbfs:0} dBFS)"));
                SayNotHeard(NotHeard.NoSpeech, null, Contracts.Activation.PushToTalk, (long)hold.Duration.TotalMilliseconds,
                    $"speech frames {hold.SpeechFrames} of {hold.Frames}, peak {hold.PeakDbfs.ToString("0", System.Globalization.CultureInfo.InvariantCulture)} dBFS");
            }
        };
        _speech.OnEvent += e =>
        {
            if (e is UtteranceStarted started) _beingSaid[started.UtteranceId] = true;
            else if (e is TranscriptFinal or RecognitionError or UtteranceEnded { Segment.EndReason: SegmentEndReason.Cancelled })
                _beingSaid.TryRemove(e switch { TranscriptFinal f => f.Segment.Id, RecognitionError r => r.UtteranceId, UtteranceEnded u => u.Segment.Id, _ => 0 }, out _);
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
                _hearing.TryRemove(speech.UtteranceId, out _);
                Print($"#{speech.UtteranceId} (heard while an answer was read aloud: not acted on)");
                NothingCame(speech.UtteranceId);
                SayNotHeard(NotHeard.WhileSpeaking, speech.UtteranceId, speech.Activation, speech.AudioMs);
                return;
            }
            // What is thought over ("Should I think more?" - "yes") must not hold up what is said next, nor a "stop". Sounds from the room don't end it.
            if (_pipeline.Escalation.IsThinkingOver && _mode.Current != Mode.Sleep && (IsStopWords(speech.Text, _data.Commands) || speech.Confidence >= 0.45)
                && !_pipeline.Escalation.WantsItThoughtOver(speech) && _pipeline.Escalation.StopThinking(speech.UtteranceId))
                Print("  (something else was said: no longer thinking it over)");
            // "stop" while an action runs (review issue 6): straight to Block 8 like the bar's stop
            // button, not behind the action on the worker. Everything else still waits its turn.
            // Also while Part 2 is still working out the last utterance (block 6b can take seconds),
            // so a stop said then stops it before its intents are sent.
            var busy = Volatile.Read(ref _acting) > 0 || _understanding.IsBusy;
            if (StopsAtOnce(speech, acting: busy, asking: _bus.Pending is not null, _data.Commands))
                _stoppedAtOnce[speech.UtteranceId] = StopAtOnceAsync(speech);
            else if (PausesAtOnce(speech, planning: _data.Config.Act.PausePlans && _mode.Current != Mode.Sleep && (_pipeline.Escalation.AnyQueued || _understanding.IsBusy), asking: _bus.Pending is not null, Options))
            {
                var planRuns = _pipeline.Escalation.AnyQueued;
                _pausedAtOnce[speech.UtteranceId] = planRuns;
                _hold.Ask();
                if (planRuns) _bar?.Notice(speech.UtteranceId, BarFeed.Pausing);
            }
            var heardIn = _hold.Generation;
            Interlocked.Increment(ref _saidWaits);
            Post(() =>
            {
                Interlocked.Decrement(ref _saidWaits);
                return HeardAsync(speech, heardIn);
            });
            _hearing.TryRemove(speech.UtteranceId, out _);
        };
        _speech.OnNoSpeech += none => Post(() =>
        {
            _hearing.TryRemove(none.UtteranceId, out _);
            _reads.TryRemove(none.UtteranceId, out _);
            _times.TryRemove(none.UtteranceId, out var times);
            _audio.TryRemove(none.UtteranceId, out _);
            Print($"#{none.UtteranceId} ({(times?.Ignored is { } why ? $"not acted on, {why}" : "sound but no words")}, {none.AudioMs} ms: speech.no_speech)");
            _bar?.NothingCame(none.UtteranceId);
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

        Activity?.Watch(_bus);
        if (_bar is not null)
        {
            _bar.StepsOf = _pipeline.Escalation.PlanSteps;
            _bar.PlaceOf = PlaceOf;
            _bar.ThumbsUpAnswers = ThumbsUpAnswers;
            _windows.Overlay.Changed += TellNumbers;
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

    /// <summary>The bar stops working on it. In its turn: while something said before is still being worked out, "Working on it" is true.</summary>
    private void NothingCame(int utteranceId) => Post(() =>
    {
        _bar?.NothingCame(utteranceId);
        return Task.CompletedTask;
    });

    /// <summary>Runs on the session's worker, after anything queued before it.</summary>
    public void Post(Func<Task> work) => TryPost(work);

    /// <summary>False: the session has ended, and nothing runs any more.</summary>
    private bool TryPost(Func<Task> work)
    {
        Interlocked.Increment(ref _posted);
        if (_work.Writer.TryWrite(work)) return true;
        Interlocked.Decrement(ref _posted);
        return false;
    }

    /// <summary>
    /// The user is speaking, or something that was said is being worked out, done or asked about. For the app, which does not
    /// start the engine again in the middle of that.
    /// </summary>
    public bool IsBusy => _speech.Activation.TalkKeyHeld || Volatile.Read(ref _posted) > 0 || Volatile.Read(ref _acting) > 0 || _understanding.IsBusy || _bus.Pending is not null
        // An utterance whose end never came (its decode failed) must not count for ever: a long dictation is cut well before this.
        || _hearing.Values.Any(since => Environment.TickCount64 - since < 120_000);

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
        if (_windows.Fence is { } fence) _speech.OnUserKey += () => fence.Break("somebody uses the keyboard");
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
                SeePerson(e);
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
            _windows.Fence?.Break("it can't be seen whether somebody uses the mouse");
        }
    }

    private int _personMoved;

    /// <summary>So many parts of what was said come after the one that runs now.</summary>
    private int _partsAfter;

    /// <summary>So many utterances wait for the one that is being done.</summary>
    private int _saidWaits;

    /// <summary>
    /// 28 Dec 2026: an app that is slow to open doesn't hold up what is said next. It still does when something of the same request comes after the opening,
    /// a part or a step of a plan, since that is for its window.
    /// </summary>
    private bool SomethingElseWaits() => Volatile.Read(ref _saidWaits) > 0 && Volatile.Read(ref _partsAfter) == 0 && _held is null && !_pipeline.Escalation.AnyQueued;

    /// <summary>What acts on the window in front waits for the app that is still opening, as before; anything else goes ahead.</summary>
    private async Task AfterOpeningAsync(Intent intent, int heardIn)
    {
        var coming = _windows.Platform.Opening.Coming;
        if (coming.IsCompleted || intent.Kind is IntentKind.None or IntentKind.Clarify || !ActsOnForeground(intent.Action, intent.Args)) return;
        Print($"  ({ContractEnum.ToWire(intent.Action)} waits for the app that is opening)");
        Interlocked.Increment(ref _acting); // so that a "stop" said meanwhile is heard at once
        try
        {
            while (!coming.IsCompleted && !StoppedSince(heardIn)) await Task.WhenAny(coming, Task.Delay(100)).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref _acting);
        }
    }

    /// <summary>open_app ended before its window was there: when none comes, the bar says so.</summary>
    private void TellIfItDoesntOpen(ActionResult result)
    {
        if (result.Say is not { Key: SayKeys.AppOpening } say) return;
        var coming = _windows.Platform.Opening.Coming;
        var app = say.Args["app"]?.GetValue<string>() ?? "The app";
        _ = Task.Run(async () =>
        {
            if (await coming.ConfigureAwait(false)) return;
            Print($"  ({app} has shown no window)");
            _bar?.Notice(result.UtteranceId, $"{app} hasn’t opened a window yet.", warning: true);
        });
    }

    /// <summary>For tests that really act (<see cref="Assistant.Act.Platform.Fence"/>): as soon as a person uses the mouse, nothing more is done. The hook must not wait.</summary>
    private void SeePerson(MouseHookEvent e)
    {
        const int Shakes = 8; // pixels: a mouse on a table that somebody touched
        if (_windows.Fence is not { Broken: null } fence || e.Injected) return;
        if (e.Kind == MouseHookKind.Move && Interlocked.Add(ref _personMoved, Math.Abs(e.Dx) + Math.Abs(e.Dy)) <= Shakes) return;
        ThreadPool.QueueUserWorkItem(_ => fence.Break("somebody uses the mouse"));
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
    /// runs (as the stop button does) and let nothing more of it run. act.pause_plans (23 Dec 2026): a plan is
    /// kept for "continue"; so is one still being worked out, once it is there.
    /// </summary>
    private async Task TookOverAsync(string why)
    {
        try
        {
            var acting = Volatile.Read(ref _acting) > 0;
            var hasActed = acting && _bus.HasActed;
            var canPause = _data.Config.Act.PausePlans && _bus.Pending is null;
            // A plan whose last step has been done has nothing left to carry on with.
            var atItsEnd = canPause && hasActed && !_pipeline.Escalation.AnyMore;
            var planRuns = canPause && !atItsEnd && _pipeline.Escalation.AnyQueued;
            var pausing = planRuns || canPause && _understanding.IsBusy;
            _log.Write(VoiceLog.TakeoverEntry(Volatile.Read(ref _lastUtteranceId), why, Volatile.Read(ref _acting) > 0 ? "acting" : "thinking", pausing));
            _hold.TakeOver(hold: pausing);
            var plans = pausing ? 0 : _pipeline.Escalation.ForgetAll();
            // 27 Dec 2026 ("click this" in our own window): the click was made, and it was only being looked what came of it. Whoever goes on with the
            // mouse then takes nothing over, and "Stopped" would not be true.
            if (hasActed && !pausing && (plans == 0 || atItsEnd) && Volatile.Read(ref _partsAfter) == 0)
            {
                Print($"  ({why}, after it was done: nothing to stop)");
                return;
            }
            Print("");
            Print($"  (you took control: {why}; stopped{(planRuns ? ", and the plan is paused" : ", and nothing more of what you said runs")})");
            _bar?.Warn(Volatile.Read(ref _lastUtteranceId), planRuns ? BarFeed.PausedByYou : BarFeed.StoppedByYou(why));
            if (acting || plans > 0)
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
    private readonly ConcurrentDictionary<long, bool> _beingSaid = new();

    /// <summary>Somebody is speaking, or their last words are not on the worker yet.</summary>
    public bool IsHearing => !_beingSaid.IsEmpty;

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
                return string.Create(CultureInfo.InvariantCulture, $"  (at rest after {since.TotalMilliseconds:0} ms{(_bus.Pending is not null ? "; a question waits for yes or no" : "")})");
            await Task.Delay(50).ConfigureAwait(false);
        }
        return string.Create(CultureInfo.InvariantCulture, $"  (still busy after {limit.TotalSeconds:0} s: {BusyWith() ?? "something waits its turn"})");
    }

    /// <summary>What goes on right now, or null. A plan whose step asks waits for the user, so it is not busy.</summary>
    private string? BusyWith() =>
        !_beingSaid.IsEmpty ? "hearing"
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
                try
                {
                    _hold.Clear();
                    Print($"  ! {e.GetType().Name}: {e.Message}");
                    _log.Write(VoiceLog.ErrorEntry(Volatile.Read(ref _lastUtteranceId), e));
                    _bar?.Warn(Volatile.Read(ref _lastUtteranceId), "Something went wrong, so nothing more was done. Say it again.");
                }
                catch (Exception)
                {
                    // Saying what went wrong went wrong, too. This loop must go on: without it nothing that is said is heard
                    // any more, and nothing shows it (24 Dec 2026: the log was open in another program).
                }
            }
            finally
            {
                Interlocked.Decrement(ref _posted);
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
    /// field alone, so the words still reach Part 2 instead of being dropped. An app that doesn't answer at all
    /// leaves what Windows itself knows (28 Dec 2026), so "open Word" still works.
    /// </summary>
    private ScreenSnapshot CaptureSafely() => _screen.CaptureSafely(line => Print($"  ({line})"));

    /// <summary>The focused app and field only. An app that doesn't answer fails nothing (28 Dec 2026: the bar said "something went wrong" when only the focus had moved).</summary>
    private ScreenSnapshot CaptureFocusSafely() => _screen.CaptureFocusSafely(line => Print($"  ({line})"));

    /// <summary>Where the control is that an intent is about, for our bar's outline.</summary>
    private Bar.OnScreen? PlaceOf(Intent intent) => intent.Target?.ControlId is { } id ? PlaceOf(id) : null;

    private Bar.OnScreen? PlaceOf(string controlId) =>
        _screen.Current.Controls.FirstOrDefault(c => c.Id == controlId)?.Rect is [var x, var y, > 0 and var width, > 0 and var height] ? new Bar.OnScreen(_windows.Platform.Windows.Foreground(), x, y, width, height) : null;

    private void TellNumbers()
    {
        var overlay = _windows.Overlay;
        // The numbers on the choices of "which one" belong to that question.
        var shown = overlay.GridShown ? Bar.NumbersShown.Grid : overlay is { IsShown: true, Subset: null } ? Bar.NumbersShown.Numbers : Bar.NumbersShown.None;
        _bar?.Fact(now => new Bar.NumbersAre(now, shown));
    }

    /// <summary>Focus moved: the focused app and field only (fast), so the mode follows before the next word.</summary>
    private Task FocusMovedAsync()
    {
        var snapshot = CaptureFocusSafely();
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

    private string? _barFront;

    /// <summary>Every snapshot: the mode to Block 2, the hotwords to Block 4, and block 6b's menu sent ahead in command mode.</summary>
    private void Prepare(ScreenSnapshot snapshot)
    {
        Volatile.Write(ref _lastSnapshotId, snapshot.SnapshotId);
        if (snapshot.Controls.Count > 1) _lastFull = snapshot;
        // A window that was not read may have the text field or the password box all the same: what was known of it stays, and of another app's window
        // nothing is known, so what is heard there is not shown.
        var wasRead = _screen.WasRead(snapshot.SnapshotId);
        if (wasRead || snapshot.FocusedApp.Name != _barFront) _bar?.Front(_barFront = snapshot.FocusedApp.Name, !wasRead || snapshot.FocusedField?.IsPassword == true);
        if (wasRead && _mode.Update(snapshot))
        {
            Print($"  (listening mode: {ContractEnum.ToWire(_mode.Current!.Value)}, {snapshot.FocusedApp.Name}{(snapshot.FocusedField is { } f ? $" \"{f.Name}\"" : "")})");
        }
        var mode = _mode.Current ?? Mode.Command;
        // Names that read like text (a document's first line as a tab name, a chat message) are not
        // biased towards: what was typed must not pull the next decode to itself (15 Dec 2026).
        var names = (_lastFull?.Controls ?? []).Skip(1).Select(c => c.Name)
            .Where(n => n.Length is > 0 and <= 40 && !CommandPhrases.ReadsLikeText(n)).Distinct().Take(MaxHotwordControls);
        _speech.SetScreenHotwords(names, Block4Phrases.For(_data, mode, Options.ExtraHotwords,
            _vision is { } vision && _visionPhrases is { } said ? vision.PhrasesToHear(said) : null));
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
    private Task HeardAsync(SpeechResult speech, int heardIn) => HeardAsync(speech, heardIn, wasKept: false);

    private KeptSentence? _kept;

    /// <summary>The language model has loaded: what was said for it meanwhile is done now (<see cref="KeptSentence"/>).</summary>
    public void LongerRequestsWork() => Post(async () =>
    {
        if (Interlocked.Exchange(ref _kept, null) is not { } kept) return;
        switch (kept.WhatThen(CaptureSafely().FocusedApp.Name, _clock.NowMs, StoppedSince(kept.HeardIn), asleep: _mode.Current == Mode.Sleep))
        {
            case KeptSentence.Then.DoIt:
                Print("  (the language model is ready: now what was said while it loaded)");
                await HeardAsync(kept.Speech with { TMs = _clock.NowMs }, _hold.Generation, wasKept: true).ConfigureAwait(false);
                break;
            case KeptSentence.Then.SayItAgain:
                Print("  (the language model is ready; what was said while it loaded was for another window, or long ago)");
                _bar?.Notice(kept.Speech.UtteranceId, "Longer requests are ready. Say it again if you still want it.");
                break;
        }
    });

    /// <param name="wasKept">It was said while the model loaded, and is done now.</param>
    private async Task HeardAsync(SpeechResult speech, int heardIn, bool wasKept)
    {
        var times = Times(speech.UtteranceId);
        // What it hears while it is paused is nobody's business, "wake up" included.
        if (_mode.Current == Mode.Sleep) Activity?.Leave(speech.UtteranceId);
        _times.TryRemove(speech.UtteranceId, out _);
        times.TranscriptMs = speech.TMs;
        Volatile.Write(ref _lastUtteranceId, speech.UtteranceId);
        Print("");
        Print(string.Create(CultureInfo.InvariantCulture, $"#{speech.UtteranceId} heard \"{speech.Text}\" confidence {speech.Confidence:0.00} ") +
              $"(words {string.Join(" ", speech.Words.Select(w => w.Conf is { } c ? c.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) : "?"))}) " +
              $"· {ContractEnum.ToWire(speech.Activation)}, {ContractEnum.ToWire(speech.EndReason)}, audio {speech.AudioMs} ms · mode {(_mode.Current is { } m ? ContractEnum.ToWire(m) : "?")}");
        if (Options.Json)
        {
            Print("-- speech.final");
            Print(ContractJson.Serialize(speech, Options.Pretty));
        }
        UnboostedText? unboosted = null;
        if (_feedback is not null && _unboosted.TryRemove(speech.UtteranceId, out unboosted))
            Print($"  (feedback: decoded again without hotwords in {unboosted.DecodeMs} ms: " +
                  $"{(WordDoubt.Disagreements(speech.Words.Select(w => w.W).ToList(), unboosted.Words) is { } d && d.Any(x => x) ? $"\"{unboosted.Text}\", {d.Count(x => x)} word(s) differ" : "the same words")})");
        _audio.TryRemove(speech.UtteranceId, out var audio);
        if (audio is { CarriedOutMs: > 0 }) Print($"  (feedback: cut at the length limit, so its last {audio.CarriedOutMs} ms go into the next dictation)");

        if (_stoppedAtOnce.TryRemove(speech.UtteranceId, out var stopping))
        {
            _reads.TryRemove(speech.UtteranceId, out _);
            var stopped = await stopping.ConfigureAwait(false);
            times.ActionDoneMs = _clock.NowMs;
            Print("  (handled when it was heard: it stopped the action that was running)");
            _log.Write(VoiceLog.Entry(speech, [], [stopped], times, Options.LogWords));
            Remember(speech, [], null, "Stopped");
            return;
        }

        // act.pause_plans (23 Dec 2026): "pause" while a plan's step asks: the step is not done, and it asks again after "continue".
        if (_data.Config.Act.PausePlans && _bus.Pending is { } waiting && IsPauseWords(speech.Text)
            && Options.TakesYes(speech.Activation, speech.Confidence) && await _hold.QuestionAsync(waiting).ConfigureAwait(false))
        {
            _pausedAtOnce.TryRemove(speech.UtteranceId, out _);
            if (await _bus.Reject().ConfigureAwait(false) is { } unasked)
            {
                Settle(unasked);
                Report(unasked);
            }
            _askedIntentId = null;
            DropHeld("the plan was paused");
            _hold.Clear();
            SayPaused(speech.UtteranceId, PauseBy.Said);
            PauseLogged("pause", "Paused the request");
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
            // 28 Dec 2026: "Yeah" doesn't count at all with a recogniser that makes one of a sound such as "uh" (MayBeNoise).
            var yesBar = YesNeeds(speech, _askedForGood, Options);
            var noise = MayBeNoise(speech.Text, _speech.HearsYeahInNoise);
            if (yes && (noise || speech.Confidence < yesBar - 1e-9))
            {
                answer = "yes_unclear";
                Print(noise ? "  Block 9: \"yeah\" can be a noise: not taken. Say \"yes\" or \"no\"."
                    : string.Create(CultureInfo.InvariantCulture, $"  Block 9: a yes at confidence {speech.Confidence:0.00}, below {yesBar:0.00}: not taken. Say \"yes\" or \"no\" again."));
                var again = noise ? "Was that a yes? Say \"yes\" or \"no\"." : "Was that a yes? Say \"yes\" or \"no\" again.";
                // 17 Dec 2026 (live run 14:59): asked to say it again with 1.5 s left, the user was too late. The question
                // gets its whole time again, and the bar asks it again.
                if (_bus.AskAgain() && _bus.Pending is { } asked) _bar?.AskAgain(asked.UtteranceId, again);
                else _bar?.Warn(speech.UtteranceId, again);
            }
            else if (await AnswerAsync(yes).ConfigureAwait(false) is { } given)
            {
                answered.Add(given);
                if (!PasswordHasFocus()) Activity?.Answered(given.UtteranceId, yes);
                await RunHeldAsync(given, answered).ConfigureAwait(false);
            }
            else _bar?.NothingCame(speech.UtteranceId); // the question had just run out
            times.ActionDoneMs = _clock.NowMs;
            var entry = VoiceLog.Entry(speech, [], answered, times, Options.LogWords);
            entry["answer"] = answer; // the answers were not logged at all before
            if (answer == "yes_unclear") Remember(speech, [], null);
            _log.Write(entry);
            return;
        }

        // Nothing was asked, and "yeah" is no command: most likely nobody said it, so nothing is said about it either. Nor is it typed when it comes
        // hands-free; whoever holds the talk key has said something.
        if (Practice is null && MayBeNoise(speech.Text, _speech.HearsYeahInNoise) && LeavesAlone(_mode.Current, speech.Activation))
        {
            _reads.TryRemove(speech.UtteranceId, out _);
            Print("  (\"yeah\" with no question open can be a noise: left alone)");
            _bar?.NothingCame(speech.UtteranceId);
            times.ActionDoneMs = _clock.NowMs;
            var ignored = VoiceLog.Entry(speech, [], [], times, Options.LogWords);
            ignored["ignored"] = "yeah_may_be_noise";
            _log.Write(ignored);
            return;
        }

        // Vision lane (18 Dec 2026): "camera off" and the other vision commands said alone never reach Part 2 or Block 6b.
        // With --gesture the lane does them; without it they only get "Gestures are off. Start with --gesture."
        // 24 Dec 2026: "pointer of" is "pointer off", too, while the pointer is on and no command is called that.
        if (CameraWords.Of(speech.Text, _visionPhrases, _vision is { } lane ? lane.IsOn : null, _mode.Current, () => _pipeline.IsCommand(speech, _lastFull ?? CaptureFocusSafely())) is { } forTheCamera)
        {
            _reads.TryRemove(speech.UtteranceId, out _);
            if (_vision is null || !forTheCamera.IsOff && CameraWords.WhatThen(forTheCamera, speech.Confidence, _data.Config.Thresholds.Confident) == CameraWords.Then.DoIt)
                VisionCommandHeard(speech, forTheCamera.Command, times, forTheCamera.IsNear);
            else await UnsureCameraWordsAsync(speech, forTheCamera, times).ConfigureAwait(false);
            return;
        }

        // 24 Dec 2026: "quit voice control", with any window in front. Not while it is paused.
        var ourName = _windows.Platform.Host?.Name ?? "voice control";
        if (_mode.Current != Mode.Sleep && HostWords.AsksToQuit(speech.Text, ourName) || _mode.Current == Mode.Command && HostWords.MayAskToQuit(speech.Text, ourName))
        {
            _reads.TryRemove(speech.UtteranceId, out _);
            await QuitHeardAsync(speech, times).ConfigureAwait(false);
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
                Remember(speech, [], null, "Turned hands-free off");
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
                PauseLogged("pause", "Paused the request");
                return;
            }
            _hold.Clear();
        }
        if (_bus.Pending is null && _mode.Current != Mode.Sleep && PausedPlanNow() is { } paused && IsContinueWords(speech.Text) && Options.TakesYes(speech.Activation, speech.Confidence))
        {
            Print($"  (going on with the paused plan at step {paused.Step} of {paused.Of})");
            _bar?.Notice(speech.UtteranceId, BarFeed.GoingOn(paused.Step, paused.Of));
            await GoOnWithPlanAsync(heardIn).ConfigureAwait(false);
            PauseLogged("continue", "Carried on with the request");
            return;
        }

        void PauseLogged(string what, string did)
        {
            _reads.TryRemove(speech.UtteranceId, out _);
            times.ActionDoneMs = _clock.NowMs;
            var entry = VoiceLog.Entry(speech, [], [], times, Options.LogWords);
            entry["plan"] = what;
            _log.Write(entry);
            Remember(speech, [], null, did);
        }

        // Vision lane (Step 2): "click this", "scroll here" said alone, with --gesture: the pointer decides what they mean.
        var deictic = _vision?.MatchDeixis(speech);

        // The held rest of a list goes only with its question: a question no longer open leaves nothing to wait for.
        DropHeldIfUnasked("the question was not answered");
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
        if (deictic is null && snapshot.Controls.Count > 0 && snapshot.Controls.All(c => c.Source is null) && OcrOn && _data.Config.Perception.SecondChance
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

        var windowRead = _screen.WasRead(snapshot.SnapshotId);
        if (!windowRead && _mode.Current == Mode.Dictation && _pipeline.State.ListeningMode(snapshot) != Mode.Dictation)
        {
            // The mode follows the text field, and nobody knows whether it is there: what is dictated must not become a command.
            Print("  ! Not done: dictated, and the window in front does not answer.");
            _bar?.Warn(speech.UtteranceId, "The window in front doesn’t answer, so nothing was typed. Say it again in a moment.");
            times.ActionDoneMs = _clock.NowMs;
            var dropped = VoiceLog.Entry(speech, [], [], times, Options.LogWords);
            dropped["screen"] = "no_answer";
            _log.Write(dropped);
            Remember(speech, [], null);
            return;
        }
        var answers = _bus.Pending is null && YesOrNo(speech.Text) is not null;

        var listening = _mode.Current; // the mode the words were heard in (feedback logs dictation mode only)
        // Vision lane (Step 2): a pointing phrase never reaches Part 2; its intents go through the same loop below.
        var pointing = deictic is null ? null : _vision!.PlanDeixis(deictic, speech, snapshot, _bus.NextId);
        var results = pointing is not null ? PointingResults(pointing) : await _pipeline.ProcessAllAsync(speech, snapshot).ConfigureAwait(false);
        // 17 Dec 2026 (live run 14:44:50-58): three requests to click a product on a shop page were rejected, since what
        // they named was only text on the page; "click Nike" right after worked, as only a command's miss read the page
        // with OCR. Block 6b's first step not on screen gets the same second chance, once.
        if (pointing is null && PlanMissedScreen(results) is { } missed && snapshot.Controls.Count > 0 && snapshot.Controls.All(c => c.Source is null)
            && OcrOn && _data.Config.Perception.SecondChance && OnOwnConsole() is null
            && await OcrFuseAsync(snapshot, OcrTrigger.SecondChance, times).ConfigureAwait(false) is { } withText)
        {
            snapshot = withText;
            Prepare(snapshot);
            times.Controls = snapshot.Controls.Count;
            _pipeline.NotSent(missed.IntentId);
            results = await _pipeline.ProcessAllAsync(speech, snapshot).ConfigureAwait(false);
        }
        understanding.Dispose();
        // 28 Dec 2026: "close" with this program's name is "quit", whoever understood it so: only its window went, and it listened on.
        if (HostWords.MeansToQuit(speech.Text, ourName, [.. results.Select(r => r.intent)]))
        {
            _pipeline.Forget(results[0].intent!.IntentId);
            _pipeline.NotSent(results[0].intent!.IntentId);
            await QuitHeardAsync(speech, times).ConfigureAwait(false);
            return;
        }
        MarkWhatIsToBeClosed([.. results.Select(r => r.intent)]);
        times.IntentMs = _clock.NowMs;
        _bar?.Routed(speech, results, pointing is { Intents.Count: 0, Say: { } why } ? why : null);
        // With --no-act nothing comes after this: our bar says what it would do.
        if (!Options.Act && results.Select(r => r.intent).OfType<Intent>().Where(i => i.Kind is not (IntentKind.None or IntentKind.Clarify)).ToList() is { Count: > 0 } would)
            _bar?.Fact(now => new Bar.Did(now, speech.UtteranceId, Bar.DidKind.Done, ActivityWords.Would(would)));
        var actions = new List<ActionResult>();
        var refused = new List<string>();
        var windowChanged = false;
        var seen = snapshot; // the screen the last command was read on
        ScreenSnapshot? changedFrom = null; // the window a command that ran moved away from
        int? heldFrom = null;            // Week 4: an earlier part of this utterance is waiting for a yes
        var held = new List<Intent>();
        var notRun = new List<string>(); // parts not sent: a stop (or the user taking over) came after the words
        var planPaused = false;          // act.pause_plans: a plan of this utterance is held, or will be after the step it is at
        var planSent = 0;                // ... the intent of its first step
        var notAskedWhy = new List<string>(); // 21 Dec 2026: why the model was not asked, for the log (no words)
        for (var index = 0; index < results.Count; index++)
        {
            var (decision, understood) = results[index];
            var intent = understood;
            string? notAsked = null;
            if (intent is not null) _notAsked.TryRemove(intent.IntentId, out notAsked);
            if (notAsked is not null) notAskedWhy.Add(notAsked);
            if (notAsked is SlmEscalation.NotAskedOff or SlmEscalation.NotAskedNoModel && _pipeline.Escalation.IsForTheModel(decision, intent, speech))
            {
                // "Work": it has just become ready, and LongerRequestsWork waits behind this utterance.
                var missing = notAsked == SlmEscalation.NotAskedOff ? Bar.LongerRequests.Off : Longer() is Bar.LongerRequests.GettingReady or Bar.LongerRequests.Work ? Bar.LongerRequests.GettingReady : Bar.LongerRequests.DontWork;
                if (missing == Bar.LongerRequests.GettingReady && !wasKept) _kept = new KeptSentence(speech, snapshot.FocusedApp.Name, _clock.NowMs, heardIn);
                if (Options.Act) _bar?.Missed(speech.UtteranceId, missing);
            }
            else if (notAsked is not null && SlmEscalation.WasUnclear(notAsked)) _bar?.Unclear(speech.UtteranceId);
            foreach (var line in BlockLines.Part2(decision, intent, notAsked)) Print(line);
            if (Options.Json)
            {
                Print("-- mode.decision");
                Print(ContractJson.Serialize(decision, Options.Pretty));
                Print("-- intent");
                Print(intent is null ? "(none)" : ContractJson.Serialize(intent, Options.Pretty));
            }
            if (!Options.Act && intent is not null && IsReason(intent, UnderstandPipeline.ReasonDictationOff))
            {
                Print($"  ({UnderstandPipeline.DictationOff})");
                _bar?.Warn(speech.UtteranceId, UnderstandPipeline.DictationOff);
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
                _pipeline.NotSent(intent.IntentId);
                _restNotDone = true;
                notRun.Add(ContractEnum.ToWire(intent.Action));
                refused.Add($"{ContractEnum.ToWire(intent.Action)}: the plan before it was paused");
                continue;
            }
            if (heldFrom is not null && intent.Kind != IntentKind.None)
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
                var fresh = await WindowAfterChangeAsync(changedFrom).ConfigureAwait(false);
                Prepare(fresh);
                seen = fresh;
                if (changedFrom is { } from && SameWindow(fresh, from))
                {
                    // 17 Dec 2026 (live run 14:57): "open Chrome and type ...": read again 350 ms after Chrome was
                    // brought up, VS Code was still in front, and the typing was aimed at its terminal. The window
                    // never changed: what was said for the new one is not done on the old one.
                    refused.Add($"{ContractEnum.ToWire(intent.Action)}: the window did not change");
                    Print($"  ! Not run: {ContractEnum.ToWire(intent.Action)}: {from.FocusedApp.Name} is still in front.");
                    _bar?.Warn(speech.UtteranceId, $"Not run: {from.FocusedApp.Name} is still in front.");
                    _pipeline.Forget(intent.IntentId); // or a plan never begun would count as running
                    _pipeline.NotSent(intent.IntentId);
                    continue;
                }
                var rebound = _pipeline.Rebind(intent, fresh);
                Print($"  (next command read again on {fresh.FocusedApp.Name} \"{fresh.FocusedApp.WindowTitle}\", snapshot {fresh.SnapshotId}" +
                      $"{(rebound.Target?.Name != intent.Target?.Name ? $": target \"{rebound.Target?.Name}\"" : "")})");
                intent = rebound;
            }
            await AfterOpeningAsync(intent, heardIn).ConfigureAwait(false);
            var stopped = StoppedSince(heardIn); // read first: a takeover asks for its pause and stops in one go
            if (await HoldUnsentAsync(intent, heardIn).ConfigureAwait(false))
            {
                planPaused = true;
                notRun.Add(ContractEnum.ToWire(intent.Action));
                refused.Add($"{ContractEnum.ToWire(intent.Action)}: paused before it ran");
                _pipeline.NotSent(intent.IntentId);
                continue;
            }
            if (stopped || _hold.EndedSince(heardIn))
            {
                _pipeline.Forget(intent.IntentId); // or a plan never begun would count as running
                // Idea from Opensky (16 Dec 2026): what was worked out after a stop must not act.
                notRun.Add(ContractEnum.ToWire(intent.Action));
                refused.Add($"{ContractEnum.ToWire(intent.Action)}: stopped before it ran");
                _pipeline.NotSent(intent.IntentId);
                continue;
            }
            if (behind is not null && PressesEnter(intent)) intent.Args[CommandEngine.AskFirstArg] = true; // it may send something the user had not looked at
            if (OnOwnConsole() is { } where && WhyNotOnConsole(intent) is { } onConsole)
            {
                // Logged too (practice-run gap 2, 10 Dec): an action never run used to leave no trace.
                refused.Add($"{ContractEnum.ToWire(intent.Action)}: would act on this console ({where})");
                Print($"  ! {ContractEnum.ToWire(intent.Action)} would act on this console. {onConsole}");
                _bar?.Warn(speech.UtteranceId, onConsole);
                _pipeline.Forget(intent.IntentId);
                _pipeline.NotSent(intent.IntentId);
                continue;
            }
            if (NotInPractice(intent) is { } practised)
            {
                refused.Add($"{ContractEnum.ToWire(intent.Action)}: {practised}");
                Print($"  ({ContractEnum.ToWire(intent.Action)} is not done: {practised})");
                _pipeline.Forget(intent.IntentId);
                _pipeline.NotSent(intent.IntentId);
                continue;
            }
            // Feedback experiment 1: the field is read right before and after Block 10 types a dictation.
            var follow = _tracker is not null && FeedbackLog.Shows(listening, decision, intent, snapshot);
            if (follow && await _tracker!.BeforeTypingAsync(intent.Args["text"]?.GetValue<string>().Length ?? 0).ConfigureAwait(false) is { } over)
                intent = FeedbackLog.Over(intent, over, _data.Config);
            // Stage 6 of the new UI: a program that shows what was dictated. Typing waits a moment at most for the reading before it.
            var words = Dictated is { } kept && ShowsWords(intent, snapshot) ? kept : null;
            if (words is not null) await words.BeforeAsync(intent.Args["text"]?.GetValue<string>().Length ?? 0).ConfigureAwait(false);
            Volatile.Write(ref _partsAfter, results.Skip(index + 1).Count(r => r.intent is { Kind: not IntentKind.None }));
            var told = NothingDone.Of(intent, answers, windowRead) is { } because && _bar?.Nothing(intent, because) == true;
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
            Settle(result);
            actions.Add(result);
            words?.After(() => result.Status != ActionStatus.Done || result.Say?.Key == SayKeys.TypedToClipboard ? null : FeedbackLog.Of("", _data.Config.Feedback, speech, intent, snapshot, result));
            var typed = _feedback is null ? null : FeedbackLog.Utterance(_feedback.Session, _feedback.Config, speech, listening, decision, intent, snapshot, result, unboosted, audio);
            if (typed is not null) _feedback!.Write(typed);
            if (follow && await _tracker!.AfterTypingAsync(result.Status is ActionStatus.Done or ActionStatus.Failed ? typed : null).ConfigureAwait(false) is { } followed)
                Print(FeedbackLog.Line(followed));
            if (UnderstandPipeline.ChangesWindow(result.Action) && result.Status is ActionStatus.Done or ActionStatus.Already) windowChanged = true;
            if (UnderstandPipeline.ChangesWindow(result.Action) && result.Status == ActionStatus.Done) changedFrom = seen;
            Report(result);
            SayIfNothingChanged(result);
            TellIfItDoesntOpen(result);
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
                if (!told || result.Say?.Key != SayKeys.HeardTypeThat) _bar?.Warn(speech.UtteranceId, nothing);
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
        // The held rest of a list goes only with its question (a clear new command, a no, the 10 s):
        // stray words from the room leave both waiting (14 Dec 2026).
        DropHeldIfUnasked("their question is gone");
        if (heldFrom is { } askedId && held.Count > 0)
        {
            _held = (askedId, held, heardIn);
            Print($"  ({held.Count} more part{(held.Count == 1 ? "" : "s")} of what you said wait{(held.Count == 1 ? "s" : "")} for your answer)");
        }
        times.ActionDoneMs = _clock.NowMs;
        if (_screen.WasRead(snapshot.SnapshotId) && _mode.Update(snapshot)) Print($"  (listening mode: {ContractEnum.ToWire(_mode.Current!.Value)})");

        Print($"  timings: speech {VoiceLog.Ms(UtteranceTimes.Between(times.SpeechStartMs, times.SpeechEndMs))}; " +
              $"end of speech -> transcript {VoiceLog.Ms(UtteranceTimes.Between(times.SpeechEndMs, times.TranscriptMs))} (decode {VoiceLog.Ms(times.DecodeMs)}) " +
              $"-> intent {VoiceLog.Ms(UtteranceTimes.Between(times.TranscriptMs, times.IntentMs))} " +
              $"-> action done {VoiceLog.Ms(UtteranceTimes.Between(times.IntentMs, times.ActionDoneMs))}");
        _planTools.TryRemove(speech.UtteranceId, out var planTools);
        _looked.TryRemove(speech.UtteranceId, out var looked);
        _visionDecided.TryRemove(speech.UtteranceId, out var decided);
        var logged = VoiceLog.Entry(speech, results, actions, times, Options.LogWords, refused, VoiceLog.Slm(planTools, DrainRepairs(), looked is not null || decided is not null
            ? VoiceLog.Vision(looked, _aimed.TryRemove(speech.UtteranceId, out var aim) ? aim : null,
                _fastClicks.TryRemove(speech.UtteranceId, out var fast) ? fast : 0,
                _anchored.TryRemove(speech.UtteranceId, out var anchored) ? anchored : null, decided)
            : null, SlmModel(results), notAskedWhy));
        if (pointing is not null)
        {
            // Vision lane: the pointing verb (no words), and a vision.deixis line per pointing word.
            logged["deixis"] = Assistant.Vision.DeixisGrammar.Wire(deictic!.Verb);
            _vision!.LogDeixis(pointing, speech.UtteranceId, actions.Count > 0 ? actions[0].IntentId : null);
        }
        if (!windowRead) logged["screen"] = "no_answer";
        _log.Write(logged);
        Remember(speech, results, snapshot);
    }

    /// <summary>A line in the list of what was said and done, unless a password box had the keyboard.</summary>
    /// <param name="screen">The screen it was said at; null: it was not read, so the box with the keyboard is looked at now.</param>
    /// <param name="did">What it did, when that was not a step of Block 8.</param>
    private void Remember(SpeechResult speech, IReadOnlyList<(ModeDecision Decision, Intent? Intent)> results, ScreenSnapshot? screen, string? did = null)
    {
        Practice?.Invoke(PracticeRules.Of(speech.Text, [.. results.Select(r => r.Intent).OfType<Intent>()], Options.Act, YesOrNo(speech.Text)));
        if (Activity is null) return;
        if (screen is null || !_screen.WasRead(screen.SnapshotId) ? PasswordHasFocus() : screen.FocusedField?.IsPassword == true) Activity.Leave(speech.UtteranceId);
        else Activity.Heard(speech, results, screen?.FocusedApp.Name ?? "", Options.Act, did);
    }

    /// <summary>The words into the field of our own window that has the keyboard, as a dictation is typed. Null: not tried.</summary>
    public Task<bool?> TryTypingAsync(string text)
    {
        if (!Options.Act) return Task.FromResult<bool?>(null);
        var done = new TaskCompletionSource<bool?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(async () =>
        {
            try
            {
                var windows = _windows.Platform.Windows;
                if (windows.ProcessIdOf(windows.Foreground()) != Environment.ProcessId)
                {
                    done.SetResult(null);
                    return;
                }
                var snapshot = CaptureFocusSafely();
                // As a dictation is.
                var args = IntentArgs.From(new DictationArgs { Text = text, Verbatim = text, Removed = [], Highlight = [], Format = snapshot.FocusedField?.Kind ?? FieldKind.Other });
                var intent = Pressed(IntentAction.TypeText, args, Volatile.Read(ref _lastUtteranceId), snapshot.SnapshotId, _clock.NowMs) with { Kind = IntentKind.Dictation, Target = snapshot.FocusedField is { } field ? new IntentTarget(null, field.Name, field.ControlType, snapshot.FocusedApp.Name) : null };
                var result = await _bus.Publish(intent).ConfigureAwait(false);
                done.SetResult(result.Status == ActionStatus.Done);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Print($"  ! trying to type: {e.GetType().Name}: {e.Message}");
                done.SetResult(false);
            }
        });
        return done.Task;
    }

    /// <summary>Practice is on, and this gets what is heard. Then only what stays in this program's own window is done.</summary>
    public Action<PracticeHeard>? Practice
    {
        get => Volatile.Read(ref _practice);
        set
        {
            var before = Interlocked.Exchange(ref _practice, value);
            if (before is null || value is not null) return;
            // What was said for practice and is still being worked out, such as by the language model, must not be done after it.
            _hold.Stop();
            _pipeline.Escalation.DropPaused();
            _pipeline.Escalation.ForgetAll();
        }
    }

    private Action<PracticeHeard>? _practice;

    /// <summary>Not in practice; null: it is done. The last look before anything is sent to Block 8.</summary>
    private string? NotInPractice(Intent intent)
    {
        var fence = _windows.Fence;
        if (Practice is null && fence is null) return null;
        var windows = _windows.Platform.Windows;
        var pointIsOurs = intent.Args["x"] is not JsonValue atX || intent.Args["y"] is not JsonValue atY || !atX.TryGetValue<int>(out var x) || !atY.TryGetValue<int>(out var y)
            || IsOurs(_windows.Platform.Pointer?.WindowAt(x, y) ?? 0);
        var spokenAt = _screen.WindowOf(intent.SnapshotId);
        var inFront = IsOurs(windows.Foreground());
        var why = PracticeRules.WhyNot(intent.Action, inFront, pointIsOurs, spokenAt == 0 || IsOurs(spokenAt));
        // A test that really acts ends when it would have acted anywhere else.
        if (why is not null && !inFront) fence?.WhyNot();
        return why;

        bool IsOurs(nint window) => window != 0 && (fence?.IsInside(window) ?? windows.ProcessIdOf(window) == Environment.ProcessId);
    }

    private bool PasswordHasFocus()
    {
        if (Activity is null) return false;
        try
        {
            return _windows.Platform.Tree.FocusedElement() is { IsPassword: true };
        }
        catch (Exception e) when (e is ActException or InvalidOperationException or TimeoutException or System.Runtime.InteropServices.ExternalException)
        {
            return true; // it can't be known, so nothing is written down
        }
    }

    /// <summary>
    /// Vision lane (Step 2): a pointing phrase's plan as Part 2's results would be, so the loop that publishes them
    /// treats it as it treats speech (the console guard, Block 9's questions, the rest held for an answer). With
    /// nothing to do, its line is said and no intent goes anywhere.
    /// </summary>
    private List<(ModeDecision decision, Intent? intent)> PointingResults(Assistant.Vision.DeixisPlan plan)
    {
        foreach (var (word, outcome) in plan.Outcomes) Print($"  Vision: {Assistant.Vision.DeixisPlanner.Line(word, outcome)}");
        if (plan.Say is { } say) VisionSaid(say, warning: true);
        // The user looks at the pointer, and not at the bar, which can also be hidden (24 Dec 2026: "nobody was listening").
        if (plan.NothingToClick) _bar?.Fact(now => new Bar.SmallNote(now, Bar.SmallNoteKind.NothingToClick) { At = plan.At });
        return plan.Intents.Count == 0 ? [(plan.Decision, null)] : [.. plan.Intents.Select(i => (plan.Decision, (Intent?)i))];
    }

    /// <summary>
    /// "Quit voice control": Block 9 asks, and after a yes the program quits as from its own menu. Also with --no-act, because it touches nothing of the
    /// PC's, and in practice. The console only says how to quit.
    /// </summary>
    private async Task QuitHeardAsync(SpeechResult speech, UtteranceTimes times)
    {
        if (_windows.Platform.Host is not { Quit: not null } host)
        {
            Print($"  {HostWords.InTheConsole}");
            _bar?.Notice(speech.UtteranceId, HostWords.InTheConsole);
            times.ActionDoneMs = _clock.NowMs;
            _log.Write(VoiceLog.Entry(speech, [], [], times, Options.LogWords));
            Remember(speech, [], null, "Said how to quit");
            return;
        }
        var snapshot = CaptureSafely();
        var intent = HostWords.Quit(speech, host.Name, _bus.NextId(), snapshot.SnapshotId, _clock.NowMs);
        var decision = new ModeDecision
        {
            TMs = _clock.NowMs, UtteranceId = speech.UtteranceId, SnapshotId = intent.SnapshotId, Mode = Mode.Command,
            NormalizedText = Assistant.Vision.VisionPhrases.Normalize(speech.Text), Checks = new ModeChecks(true, true, true, true), DictationStyle = DictationStyle.Clean,
        };
        times.IntentMs = _clock.NowMs;
        foreach (var line in BlockLines.Part2(decision, intent, null)) Print(line);
        var result = await _bus.Publish(intent).ConfigureAwait(false);
        Settle(result);
        Report(result);
        times.ActionDoneMs = _clock.NowMs;
        _log.Write(VoiceLog.Entry(speech, [(decision, intent)], [result], times, Options.LogWords));
        Remember(speech, [(decision, intent)], snapshot);
    }

    /// <summary>
    /// Words for the camera that were not clear (27 Dec 2026): Block 9 asks, or nothing is done. Or what they turn off is off already: then it says how to
    /// turn it on, and does not guess.
    /// </summary>
    private async Task UnsureCameraWordsAsync(SpeechResult speech, CameraWords.Heard heard, UtteranceTimes times)
    {
        var id = Assistant.Vision.VisionPhrases.Wire(heard.Command);
        var then = heard.IsOff ? CameraWords.Then.Nothing : CameraWords.WhatThen(heard, speech.Confidence, _data.Config.Thresholds.Confident);
        List<ActionResult> actions = [];
        if (then == CameraWords.Then.Ask)
        {
            var intent = CameraWords.Ask(speech, heard.Command, _bus.NextId(), CaptureSafely().SnapshotId, _clock.NowMs);
            times.IntentMs = _clock.NowMs;
            Print(string.Create(CultureInfo.InvariantCulture, $"  Vision: probably {id}, at {speech.Confidence:0.00}: asking first"));
            var result = await _bus.Publish(intent).ConfigureAwait(false);
            Settle(result);
            Report(result);
            actions.Add(result);
        }
        else if (heard.IsOff)
        {
            var words = CameraWords.SayInstead(heard.Command);
            Print($"  Vision: probably {id}, and it is off already. {words}");
            _bar?.Notice(speech.UtteranceId, words);
        }
        else
        {
            Print(string.Create(CultureInfo.InvariantCulture, $"  Vision: probably {id}, at {speech.Confidence:0.00}: too unsure, so nothing was done"));
            _bar?.Fact(now => new Bar.Did(now, speech.UtteranceId, Bar.DidKind.NotHeard, "Didn’t catch that"));
        }
        times.ActionDoneMs = _clock.NowMs;
        var entry = VoiceLog.Entry(speech, [], actions, times, Options.LogWords);
        entry["vision_command"] = id;
        if (heard.IsNear) entry["near_match"] = true;
        entry["not_done"] = heard.IsOff ? "it is off already" : then == CameraWords.Then.Ask ? "asked first" : "too unsure";
        _log.Write(entry);
        Remember(speech, [], null, then == CameraWords.Then.Ask ? "Asked first" : null);
    }

    /// <summary>
    /// A vision voice command said alone: with --gesture the lane applies it (and says so through
    /// <see cref="VisionSaid"/>); without, Block 11 says gestures are off. One utterance log line either way, with the
    /// command's id (no words).
    /// </summary>
    private void VisionCommandHeard(SpeechResult speech, Assistant.Vision.VisionCommand command, UtteranceTimes times, bool isNear = false)
    {
        var id = Assistant.Vision.VisionPhrases.Wire(command);
        var entry = VoiceLog.Entry(speech, [], [], times, Options.LogWords);
        entry["vision_command"] = id;
        if (isNear) entry["near_match"] = true; // the words were not quite these
        var done = false;
        if (_vision is null)
        {
            var isMissing = Options.Gestures is { IsMissing: true };
            entry["gesture_off"] = true;
            var off = Options.Gestures is not { } chosen ? Assistant.Vision.VisionState.OffNotice : chosen.IsMissing ? Assistant.Vision.VisionState.MissingInApp : Assistant.Vision.VisionState.OffInApp;
            Print($"  Vision: {id} is a gesture command. {off}");
            _bar?.Notice(speech.UtteranceId, off, warning: true);
            if (isMissing) _bar?.Fact(now => new Bar.AppNote(now, Bar.AppNoteKind.NotInstalled) { Name = "Face and hands" });
        }
        else
        {
            done = !_vision.Command(command, "voice: " + id).Warning;
        }
        times.ActionDoneMs = _clock.NowMs;
        _log.Write(entry);
        Remember(speech, [], null, !done ? null : $"Did “{id.Replace('_', ' ')}”");
    }

    /// <summary>Vision lane: a line for the user, on the console and on Block 11's bar. Any thread.</summary>
    public void VisionSaid(string text, bool warning)
    {
        if (text.Length == 0) return;
        Print($"  Vision: {text}");
        _bar?.Notice(Volatile.Read(ref _lastUtteranceId), text, warning);
    }

    /// <summary>A gesture that had to wait longer than this is not done any more: the lane has given it up, too (<see cref="Assistant.Vision.VisionLane"/>).</summary>
    internal static readonly TimeSpan GestureIsOld = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Vision lane (Steps 4-6): a gesture's or a dwell's intent (source vision.gesture) onto Block 8, on the session's
    /// worker in order with speech, as a bar button's is: it carries the last utterance and a fresh snapshot of the
    /// window in front (its target gets that app). Blocks 9 and 10 judge and run it like speech; a risky one asks and
    /// waits for a spoken yes. Any thread.
    /// </summary>
    public Task<ActionResult?> PublishVisionAsync(Intent intent, string line)
    {
        // --no-act: Part 2 only, as for speech; the gesture is said, nothing is done.
        if (!Options.Act)
        {
            Print($"  Vision: {line} (--no-act: not done)");
            return Task.FromResult<ActionResult?>(null);
        }
        var done = new TaskCompletionSource<ActionResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var made = System.Diagnostics.Stopwatch.StartNew();
        Post(async () =>
        {
            try
            {
                // The app before it didn't answer for long: by now something else is at that place. Only a button that is held always comes up.
                if (made.Elapsed > GestureIsOld && intent.Action != IntentAction.PointerUp)
                {
                    Print($"  Vision: {line} (not done: it is {(int)made.Elapsed.TotalSeconds} s old)");
                    done.TrySetResult(null);
                    return;
                }
                var snapshot = CaptureFocusSafely();
                var ready = intent with
                {
                    UtteranceId = Math.Max(1, Volatile.Read(ref _lastUtteranceId)),
                    SnapshotId = Math.Max(1, snapshot.SnapshotId),
                    Target = intent.Target is { } target ? target with { App = snapshot.FocusedApp.Name } : null,
                };
                Print("");
                Print($"  Vision: {line}");
                if (NotInPractice(ready) is not null)
                {
                    done.TrySetResult(null);
                    return;
                }
                // A setting (the smile's set_mode listening) moves Part 2's own state as a bar button does.
                _pipeline.Accept(ready, snapshot);
                Prepare(snapshot);
                var result = await _bus.Publish(ready).ConfigureAwait(false);
                Settle(result);
                Report(result);
                done.TrySetResult(result);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                done.TrySetException(e);
            }
        });
        return done.Task;
    }

    /// <summary>
    /// Vision lane (Step 6): the open palm's stop, straight onto Block 8 as the bar's stop button is, so it does not
    /// wait behind the utterance being handled. Any thread.
    /// </summary>
    public async Task<ActionResult?> PublishVisionNowAsync(Intent intent, string line)
    {
        if (!Options.Act)
        {
            Print($"  Vision: {line} (--no-act: not done)");
            return null;
        }
        var ready = intent with
        {
            UtteranceId = Math.Max(1, Volatile.Read(ref _lastUtteranceId)),
            SnapshotId = Math.Max(1, Volatile.Read(ref _lastSnapshotId)),
        };
        Print("");
        Print($"  Vision: {line}");
        var result = await _bus.Publish(ready).ConfigureAwait(false);
        Report(result);
        return result;
    }

    /// <summary>
    /// Vision lane (Step 6): a thumbs up or down on Block 9's question, on the session's worker as the bar's Yes and
    /// No are. A thumbs up does not answer a risky question (a risky control, risky keys, closing a window, or one
    /// whose reason is not known): that wants a spoken yes, and the bar says so. Any thread.
    /// </summary>
    /// <param name="question">The question it is for (its intent id); null: whichever is open.</param>
    public Task<Assistant.Vision.GestureAnswer> GestureAnswerAsync(bool yes, int? question = null)
    {
        var done = new TaskCompletionSource<Assistant.Vision.GestureAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(async () =>
        {
            try
            {
                if (_bus.Pending is not { } pending || (question is { } asked && pending.IntentId != asked))
                {
                    done.TrySetResult(Assistant.Vision.GestureAnswer.NoQuestion);
                    return;
                }
                var reason = pending.IntentId == _askedIntentId ? _askedReason : null;
                if (yes && !ThumbsUpAnswers(reason))
                {
                    VisionSaid("Say yes for this one.", warning: true);
                    _bar?.Fact(now => new Bar.ThumbNotTaken(now, TooEarly: false));
                    done.TrySetResult(Assistant.Vision.GestureAnswer.Risky);
                    return;
                }
                Print("");
                Print($"  Vision: thumbs {(yes ? "up: yes" : "down: no")}");
                if (await AnswerAsync(yes).ConfigureAwait(false) is { } given) await RunHeldAsync(given, []).ConfigureAwait(false);
                done.TrySetResult(Assistant.Vision.GestureAnswer.Answered);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                done.TrySetException(e);
            }
        });
        return done.Task;
    }

    /// <summary>
    /// Vision lane (Step 6): whether a thumbs up may answer a question Block 9 asked for this reason. Not a risky
    /// one (a risky control or risky keys: Block 9's risk list) and not one whose reason is not known: those want
    /// a spoken yes. Other questions (closing a window, a low confidence, type or do) take a thumbs up, as the
    /// brief says. A thumbs down (no) answers any question.
    /// </summary>
    public static bool ThumbsUpAnswers(string? reason) =>
        reason is not (null or Assistant.Act.Safety.GateReasons.RiskyControl or Assistant.Act.Safety.GateReasons.RiskyKeys or Assistant.Act.Safety.GateReasons.QuitHost);

    private static bool IsReason(Intent intent, string reason) => intent.Args["reason"] is JsonValue r && r.TryGetValue<string>(out var is1) && is1 == reason;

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
            UnderstandPipeline.ReasonDictationOff => UnderstandPipeline.DictationOff,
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

    /// <summary>Whether longer requests work now, and why not.</summary>
    public Func<Bar.LongerRequests> Longer { get; set; } = () => Bar.LongerRequests.DontWork;

    private bool _modelHasAnswered;

    /// <summary>Block 6b's model started or stopped answering: say so on the bar too (third field run, 10 Dec: it stopped, and only the console said so).</summary>
    public void ModelChanged(bool up)
    {
        _bar?.Notice(Volatile.Read(ref _lastUtteranceId), up
            ? _modelHasAnswered ? "The language model is answering again: longer commands work." : "Longer requests are ready."
            : "The language model stopped answering: only exact commands work until it is back.", warning: !up);
        _modelHasAnswered |= up;
        if (!up) _bar?.Fact(now => new Bar.OnlyShortCommands(now));
    }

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

    /// <summary>17 Dec 2026: the one result is Block 6b's plan rejected because its first step names nothing on screen.</summary>
    public static Intent? PlanMissedScreen(IReadOnlyList<(ModeDecision decision, Intent? intent)> results) =>
        results is [(_, { Kind: IntentKind.None } intent)]
        && intent.Args["slm_reject"]?.GetValue<string>() is "step1_not_found" or "not_on_screen" ? intent : null;

    /// <summary>17 Dec 2026: how long a command said after another that changed the window waits for that change to show.</summary>
    private static readonly TimeSpan WindowChangeWait = TimeSpan.FromSeconds(3);

    /// <summary>The same window: same process, same title.</summary>
    public static bool SameWindow(ScreenSnapshot a, ScreenSnapshot b) =>
        a.FocusedApp.Process == b.FocusedApp.Process && a.FocusedApp.WindowTitle == b.FocusedApp.WindowTitle;

    /// <summary>
    /// The screen now; when a command just moved away from <paramref name="from"/>, read again until another window is
    /// in front (an app brought up can take a moment), for up to <see cref="WindowChangeWait"/>.
    /// </summary>
    private async Task<ScreenSnapshot> WindowAfterChangeAsync(ScreenSnapshot? from)
    {
        var fresh = CaptureSafely();
        if (from is null) return fresh;
        var waited = Stopwatch.StartNew();
        while (SameWindow(fresh, from) && waited.Elapsed < WindowChangeWait)
        {
            await Task.Delay(200).ConfigureAwait(false);
            fresh = CaptureSafely();
        }
        return fresh;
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
            var last = snapshot;
            using var thinking = _understanding.Enter();
            // 17 Dec 2026: a step whose control is not drawn yet (a website loading) has the screen read again until it is.
            next = await _pipeline.NextStepAsync(seen, snapshot, default, _ =>
            {
                var again = CaptureSafely();
                Prepare(again);
                last = again;
                return Task.FromResult(again);
            }, unchanged).ConfigureAwait(false);
            if (next.Stop is { } stop) _log.Write(VoiceLog.StopEntry(result.UtteranceId, stop, last));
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
        Print($"  (the plan paused more than {PausedFor.Minutes} minutes ago is dropped)");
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
            var last = snapshot;
            next = await _pipeline.ResumePlanAsync(snapshot, default, _ =>
            {
                var again = CaptureSafely();
                Prepare(again);
                last = again;
                return Task.FromResult(again);
            }).ConfigureAwait(false);
            if (next.Stop is { } stop) _log.Write(VoiceLog.StopEntry(utteranceId, stop, last));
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
            if (await HoldUnsentAsync(intent, stepOf).ConfigureAwait(false))
            {
                _pipeline.NotSent(intent.IntentId);
                return;
            }
            if (stopped || _hold.EndedSince(stepOf))
            {
                _pipeline.Escalation.ForgetAll();
                _pipeline.NotSent(intent.IntentId);
                Print($"  (Block 6b: stopped, so the {what} is not sent: {ContractEnum.ToWire(intent.Action)})");
                return;
            }
            Print(string.Create(CultureInfo.InvariantCulture, $"  Block 6b  {what}: {ContractEnum.ToWire(intent.Action)}{(intent.Target is { } t ? $" \"{t.Name}\"" : "")}, confidence {intent.Confidence:0.00}"));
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
                _pipeline.NotSent(intent.IntentId);
                continue;
            }
            if (NotInPractice(intent) is { } practised)
            {
                Print($"  ({ContractEnum.ToWire(intent.Action)} is not done, and nothing after it: {practised})");
                _pipeline.Forget(intent.IntentId);
                _pipeline.NotSent(intent.IntentId);
                return;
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
            Settle(result);
            Report(result);
            // The plan came to a name that several have, and asks (28 Dec 2026).
            if (intent.Kind == IntentKind.Clarify && result.Status == ActionStatus.Done) ShowChoices(intent, _screen.Current);
        }
    }

    /// <summary>
    /// "Switch to X" opens an X that isn't open (28 Dec 2026). "Close X" and "switch to X and close it" come as a switch, too, and there only an X that is
    /// open is meant: it must not be opened to be closed. Marked before the first part runs, since the rest may wait for an answer.
    /// </summary>
    public static void MarkWhatIsToBeClosed(IReadOnlyList<Intent?> parts)
    {
        for (var i = 0; i < parts.Count; i++)
            if (parts[i] is { Action: IntentAction.SwitchApp } to && parts.Skip(i + 1).Any(p => p is { Action: IntentAction.CloseWindow or IntentAction.MinimizeWindow }))
                to.Args[Assistant.Act.Handlers.SwitchAppHandler.OnlyIfOpenArg] = true;
    }

    /// <summary>Whether a "yeah" that may be a noise (<see cref="MayBeNoise"/>) is left alone when no question is open.</summary>
    public static bool LeavesAlone(Mode? mode, Contracts.Activation activation) =>
        mode == Mode.Command || mode == Mode.Dictation && activation != Contracts.Activation.PushToTalk;

    /// <summary>
    /// 28 Dec 2026: nothing but "yeah", from a recogniser that hears it in sounds (ModelSpec.HearsYeahInNoise): of 140 sounds such as "uh", "eh" and "ah"
    /// Parakeet Unified made a confident "Yeah." of 9, and never a "Yes.". So it confirms nothing, however sure it is.
    /// </summary>
    public static bool MayBeNoise(string text, bool hearsYeahInNoise) => hearsYeahInNoise && TextNorm.Parts(text) is { Count: > 0 } words && words.All(w => w is "yeah" or "yea" or "yeh" or "ya" or "yah");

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

    /// <summary>
    /// Hands the answer to Block 8; the result it gave, or null when nothing was waiting. The parts of a list held
    /// for the answer are dropped with a no; after a yes the caller runs them (<see cref="RunHeldAsync"/>).
    /// </summary>
    private async Task<ActionResult?> AnswerAsync(bool yes)
    {
        // The question was there before practice began, and is about another window: a yes that is said for practice is not for it.
        if (yes && _bus.Pending is { } waiting && NotInPractice(waiting) is { } practised)
        {
            Print($"  (the question about {ContractEnum.ToWire(waiting.Action)} is dropped: {practised})");
            yes = false;
        }
        if (!yes)
        {
            var rejected = await _bus.Reject().ConfigureAwait(false);
            if (rejected is not null)
            {
                Settle(rejected);
                Report(rejected);
            }
            _askedIntentId = null;
            DropHeld("you said no");
            return rejected;
        }
        var asked = _lastAsked = _bus.Pending; // a near miss's yes teaches its wording (15 Dec 2026)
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
            // "pause listening", "command mode": the listening mode moves now, not at the next utterance.
            if (Settle(confirmed)) await FocusMovedAsync().ConfigureAwait(false);
            if (asked is not null && confirmed.IntentId == asked.IntentId && confirmed.Status is ActionStatus.Done or ActionStatus.Already
                && _pipeline.Learn(asked))
            {
                Print($"  (learned: \"{asked.Args[UnderstandPipeline.LearnPhraseArg]}\" now runs without asking)");
            }
            Report(confirmed);
            TellIfItDoesntOpen(confirmed);
            return confirmed;
        }
        Print("  (nothing is waiting for a yes any more)");
        DropHeld("the question had expired");
        return null;
    }

    /// <summary>
    /// The parts of an utterance after one that asked first, waiting for the answer (14 Dec 2026: "close calculator,
    /// start a new tab": the close asked, and the new tab went to Calculator before the yes), and the stop
    /// generation the words were heard in.
    /// </summary>
    private (int AskedIntentId, List<Intent> Intents, int Generation)? _held;

    /// <summary>Drops the held parts, saying why; Part 2's state goes back to before them.</summary>
    private void DropHeld(string why)
    {
        if (_held is not { } held) return;
        _held = null;
        NotRun(held.Intents, why);
    }

    /// <summary>Drops the held parts when the question they wait on is not the one open now.</summary>
    private void DropHeldIfUnasked(string why)
    {
        if (_held is { } held && _bus.Pending?.IntentId != held.AskedIntentId) DropHeld(why);
    }

    private void NotRun(IEnumerable<Intent> intents, string why)
    {
        var dropped = intents.ToList();
        foreach (var intent in dropped)
        {
            _pipeline.Forget(intent.IntentId); // a plan among them would still count as running
            _pipeline.NotSent(intent.IntentId);
        }
        Print($"  (not run, {why}: {string.Join(", ", dropped.Select(i => ContractEnum.ToWire(i.Action)))})");
    }

    /// <summary>
    /// The answer to a list part's question came: after a yes that acted, the held parts run in order, each read
    /// again on the window now in front, and one that asks first holds the rest again. After a failure, or a stop
    /// or takeover since the words were heard, they are dropped.
    /// </summary>
    private async Task RunHeldAsync(ActionResult answered, List<ActionResult> results)
    {
        if (_held is not { } held || held.AskedIntentId != answered.IntentId) return;
        if (_bus.Pending?.IntentId == held.AskedIntentId) return; // the same question again: they go on waiting
        _held = null;
        if (answered.Status is not (ActionStatus.Done or ActionStatus.Already))
        {
            NotRun(held.Intents, $"the step before did not work ({ContractEnum.ToWire(answered.Status)})");
            return;
        }
        for (var i = 0; i < held.Intents.Count; i++)
        {
            // The yes, and the step it answered, came after the words: a new window gets a moment to draw.
            await Task.Delay(SettleBeforeNextRound).ConfigureAwait(false);
            var stopped = StoppedSince(held.Generation); // read first: a takeover asks for its pause and stops in one go
            if (await HoldUnsentAsync(held.Intents[i], held.Generation).ConfigureAwait(false))
            {
                _pipeline.NotSent(held.Intents[i].IntentId);
                if (i + 1 >= held.Intents.Count) return;
                NotRun(held.Intents.Skip(i + 1), "the plan before it was paused");
                _bar?.Notice(held.Intents[i].UtteranceId, BarFeed.PausedRestNotDone, hold: TimeSpan.FromSeconds(8));
                return;
            }
            // 17 Dec 2026 (review): a stop or a takeover since the words were heard drops what waited.
            if (stopped || _hold.EndedSince(held.Generation))
            {
                NotRun(held.Intents.Skip(i), "stopped since");
                return;
            }
            var fresh = CaptureSafely();
            Prepare(fresh);
            var intent = held.Intents[i].Kind == IntentKind.Command ? _pipeline.Rebind(held.Intents[i], fresh) : held.Intents[i];
            Print($"  (held command {ContractEnum.ToWire(intent.Action)}, read again on {fresh.FocusedApp.Name} \"{fresh.FocusedApp.WindowTitle}\")");
            if (OnOwnConsole() is not null && WhyNotOnConsole(intent) is { } onConsole)
            {
                Print($"  ! {ContractEnum.ToWire(intent.Action)} would act on this console. {onConsole}");
                _bar?.Warn(intent.UtteranceId, onConsole);
                _pipeline.Forget(intent.IntentId);
                _pipeline.NotSent(intent.IntentId);
                continue;
            }
            if (NotInPractice(intent) is not null)
            {
                _pipeline.Forget(intent.IntentId);
                _pipeline.NotSent(intent.IntentId);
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
            Settle(result);
            results.Add(result);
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
    public void AnswerPressed(bool yes) => AnswerPressed(null, yes);

    /// <summary>The same for one question: a click that comes when another one is asked by now does nothing.</summary>
    public void AnswerPressed(int question, bool yes) => AnswerPressed((int?)question, yes);

    /// <summary>"Type it" on the card: what "type that" does, when that question still waits.</summary>
    public void TypeItPressed(int question) => Post(async () =>
    {
        if (_bus.Pending?.IntentId != question) return;
        Print("");
        Print("  (the bar's \"Type it\": the same as \"type that\")");
        // Said, it is a clear new command and takes the question's place; here the question goes first.
        await AnswerAsync(false).ConfigureAwait(false);
        await SayPressedAsync("type that").ConfigureAwait(false);
    });

    /// <summary>"Ask me again" on the card: the same request, about the screen as it is now. Block 9 asks as it did before.</summary>
    public void AskAgainPressed(int question) => Post(async () =>
    {
        if (_lastAsked is not { } asked || asked.IntentId != question || !Options.Act || Practice is not null || OnOwnConsole() is not null) return;
        _lastAsked = null;
        Print("");
        Print("  (the bar's \"Ask me again\")");
        var fresh = CaptureSafely();
        Prepare(fresh);
        var again = _pipeline.Rebind(asked, fresh) with { IntentId = _bus.NextId(), TMs = _clock.NowMs };
        var result = await _bus.Publish(again).ConfigureAwait(false);
        Settle(result);
        Report(result);
    });

    private Intent? _lastAsked;

    private void AnswerPressed(int? question, bool yes) => Post(async () =>
    {
        if (question is { } its && _bus.Pending is { } other && other.IntentId != its) return;
        Print("");
        Print($"  (Block 11: the bar's {(yes ? "Yes" : "No")} button)");
        if (_bus.Pending is null)
        {
            Print("  (nothing is waiting for an answer any more)");
            return;
        }
        if (await AnswerAsync(yes).ConfigureAwait(false) is { } given) await RunHeldAsync(given, []).ConfigureAwait(false);
    });

    // ---- After a dictation (20 Dec 2026) -----------------------------------------------------------

    private CorrectionWatch? _corrections;
    /// <summary>The list of what was said and done, for a program that shows it; null: nobody does.</summary>
    internal ActivityFeed? Activity { get; init; }

    /// <summary>The fixes seen so far.</summary>
    public required CorrectionPairs Pairs { get; init; }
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
        foreach (var fix in Pairs.Record(found))
        {
            if (!_data.Formatting.User.Add(fix.Term, [fix.Heard], learned: true)) continue;
            Print($"  (learnt a word from your corrections: \"vocabulary\" lists them)");
            _bar?.Notice(Volatile.Read(ref _lastUtteranceId), $"Learnt “{fix.Term}”.");
            _bar?.Fact(now => new Bar.WordFixed(now, fix.Heard, fix.Term, Learnt: true));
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
        var snapshot = CaptureFocusSafely();
        var pressed = new SpeechResult
        {
            TMs = _clock.NowMs, UtteranceId = Math.Max(1, id), Text = "", Confidence = 1, Words = [], Activation = Contracts.Activation.PushToTalk,
            EndReason = EndReason.KeyReleased, Profile = Profile.Default, AudioMs = 0, LatencyMs = 0, Model = "",
        };
        if (_data.Config.Dictation.IsOff)
        {
            _bar?.Notice(id, UnderstandPipeline.DictationOff, warning: true);
            return;
        }
        if (!Options.Act) return;
        if (Practice is not null) return;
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

    /// <summary>The bar's "Undo" under typed words: what "scratch that" does. On the session's worker, in order with speech.</summary>
    public void UndoPressed() => Post(async () =>
    {
        Print("");
        Print("  (the bar's Undo: the same as \"scratch that\")");
        await SayPressedAsync("scratch that").ConfigureAwait(false);
    });

    /// <summary>One of the recovery commands, from a button: understood and done as if it had been said.</summary>
    private async Task SayPressedAsync(string words)
    {
        if (!Options.Act || Practice is not null || OnOwnConsole() is not null) return;
        var snapshot = CaptureFocusSafely();
        var now = _clock.NowMs;
        var said = new SpeechResult
        {
            TMs = now, UtteranceId = Math.Max(1, Volatile.Read(ref _lastUtteranceId)), Text = words, Confidence = 1, Words = [.. words.Split(' ').Select(w => new WordInfo(w, 0, 0, 1))],
            Activation = Contracts.Activation.PushToTalk, EndReason = EndReason.KeyReleased, Profile = Profile.Default, AudioMs = 0, LatencyMs = 0, Model = "",
        };
        if (_pipeline.Process(said, snapshot).intent is not { } intent) return;
        var result = await _bus.Publish(intent with { Source = IntentSource.Key }).ConfigureAwait(false);
        Settle(result);
        Report(result);
    }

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
        for (var i = 0; i < entries.Count; i++) Print(string.Create(CultureInfo.InvariantCulture, $"    {i + 1}. {entries[i].At.ToLocalTime():HH:mm} {entries[i].App}: {entries[i].Text.Replace("\n", " / ")}"));
        return Task.CompletedTask;
    }

    /// <summary>What to tell the user when dictated words did not arrive; null when they did, or when the bar already says where they are.</summary>
    public static string? LostWords(Intent intent, ActionResult result, string shortcut) =>
        intent is { Kind: IntentKind.Dictation, Action: IntentAction.TypeText } && result.Status is ActionStatus.Blocked or ActionStatus.Failed
            && result.Say?.Key != SayKeys.TypedToClipboard
            ? $"Not typed. Say \"type that again\"{(shortcut.Length > 0 ? $" or press {VoicePc.Activation.Input.KeyShortcut.Parse(shortcut).Name}" : "")} where you want it."
            : null;

    /// <summary>
    /// Feedback experiment 1: the panel's 🗑 on a typed word. On the session's worker, in order with
    /// speech (never while Block 10 types a dictation): the tracker selects the word after checking
    /// it, and Block 10 presses Delete (press_keys, source pointer: the click is the person's yes).
    /// Any thread.
    /// </summary>
    public Task<PanelResult> FeedbackDeleteAsync(WordRef word)
    {
        if (_tracker is null) return Task.FromResult(PanelResult.NotFollowed);
        var done = new TaskCompletionSource<PanelResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(async () =>
        {
            try
            {
                done.SetResult(await _tracker.DeleteAsync(word, async _ =>
                {
                    var press = Pressed(IntentAction.PressKeys, new JsonObject { ["keys"] = new JsonArray("delete") },
                        Volatile.Read(ref _lastUtteranceId), Volatile.Read(ref _lastSnapshotId), _clock.NowMs);
                    Print("");
                    Print("  (feedback panel: delete the selected word)");
                    var result = await _bus.Publish(press).ConfigureAwait(false);
                    Report(result);
                    return result.Status == ActionStatus.Done;
                }).ConfigureAwait(false));
            }
            catch (Exception e)
            {
                done.TrySetException(e);
            }
        });
        return done.Task;
    }

    /// <summary>Feedback experiment 1, step 6: ":report", the session's numbers so far.</summary>
    public void FeedbackReportTyped()
    {
        if (_feedback is null)
        {
            Print("  (no report: feedback mode is off; start with --feedback)");
            return;
        }
        foreach (var line in _feedback.ReportLines()) Print(line);
    }

    /// <summary>
    /// Feedback experiment 1, step 5: the mark hotkey. The dictated words in the app's selection are
    /// marked wrong (logged, how: hotkey). Any thread; nothing is typed or pressed.
    /// </summary>
    public void FeedbackMarkPressed()
    {
        if (_tracker is null) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var result = await _tracker.MarkSelectionAsync().ConfigureAwait(false);
                if (result == PanelResult.NotFollowed) Print("  (feedback: mark hotkey: no dictated word is selected)");
                else if (result == PanelResult.Busy) Print("  (feedback: mark hotkey: not while Block 10 is typing; press it again)");
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Print($"  (feedback: mark hotkey failed: {e.Message})");
            }
        });
    }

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
        if (_data.Config.Dictation.IsOff && mode == "dictation")
        {
            _bar?.Notice(Volatile.Read(ref _lastUtteranceId), UnderstandPipeline.DictationOff, warning: true);
            return;
        }
        Post(() => SettingPressedAsync(IntentAction.SetMode, new JsonObject { ["mode"] = mode }, $"  (Block 11: the bar asked for {mode} mode)"));
    }

    /// <summary>
    /// The app's Pause and Resume (stage 3 of the new UI, 23 Dec 2026): what "go to sleep" and "wake up" do when they are said.
    /// Pressed twice, the second time finds it done.
    /// </summary>
    public void PausePressed(bool pause) => Post(() =>
        pause == (_mode.Current == Mode.Sleep) ? Task.CompletedTask
        : pause ? SettingPressedAsync(IntentAction.PauseListening, [], "  (the app asked to pause)")
        : SettingPressedAsync(IntentAction.SetMode, new JsonObject { ["mode"] = ModeArg(ControlAction.Wake) }, "  (the app asked to listen again)"));

    private async Task SettingPressedAsync(IntentAction action, JsonObject args, string line)
    {
        var snapshot = CaptureFocusSafely();
        var intent = Pressed(action, args, Volatile.Read(ref _lastUtteranceId), snapshot.SnapshotId, _clock.NowMs);
        Print("");
        Print(line);
        _pipeline.Accept(intent, snapshot);
        Prepare(snapshot);
        var result = await _bus.Publish(intent).ConfigureAwait(false);
        Settle(result);
        Report(result);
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
        IntentAction.OpenApp or IntentAction.SwitchApp or IntentAction.Stop or IntentAction.Describe or IntentAction.SystemGet or IntentAction.SystemSet => false,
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

    /// <summary>
    /// Part 2's own state (asleep, the spoken mode, the list) follows what Block 9 and 10 did with
    /// its intent: undone while Block 9 asks, made again on a yes that runs it (14 Dec 2026: "exit
    /// list" asked about had already ended the list). On the worker only. True when the state moved.
    /// </summary>
    private bool Settle(ActionResult result)
    {
        if (!_pipeline.Settle(result)) return false;
        var action = ContractEnum.ToWire(result.Action);
        Print(result.Status switch
        {
            ActionStatus.NeedsConfirm => $"  (Part 2: {action} changes listening, mode or list only after a yes)",
            ActionStatus.Done or ActionStatus.Already or ActionStatus.Failed or ActionStatus.Timeout => $"  (Part 2: {action} ran: its change is made)",
            _ => $"  (Part 2: {action} did not run: its change is undone)",
        });
        return true;
    }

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
            _askedReason = result.Say?.Args["reason"]?.GetValue<string>();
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
                var conf = line.Words.Any(w => w.Confidence is not null) ? string.Create(CultureInfo.InvariantCulture, $" (lowest word {line.Words.Min(w => w.Confidence ?? 1):0.00})") : "";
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
        // Our bar draws a line around each of them.
        if (clarify.Args["question"]?.GetValue<string>() is { } question)
            _bar?.Fact(now => new Bar.WhichOne(now, clarify.UtteranceId, question) { Places = [.. ids.OfType<string>().Select(PlaceOf).OfType<Bar.OnScreen>()] });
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
            if (windows.IsOverlay(w.Handle) || _console.Owns(w.Handle, w.ProcessId)) continue;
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

    public void Print(string line) => _print(line);

    public async ValueTask DisposeAsync()
    {
        _spoken?.Dispose();
        _focus?.Dispose();
        _mouseHook?.Dispose();
        _corrections?.Dispose();
        Dictated?.Connect(null);
        SlmRepairs.Fired -= _onRepair;
        await _speech.DisposeAsync().ConfigureAwait(false);
        _work.Writer.TryComplete();
        if (_worker is not null) await _worker.ConfigureAwait(false);
        _log.Dispose();
        await _trackerStop.CancelAsync().ConfigureAwait(false);
        if (_tracking is not null) await _tracking.ConfigureAwait(false);
        if (_tracker is not null) await _tracker.FlushAsync().ConfigureAwait(false);
        _trackerStop.Dispose();
        if (_feedback is not null)
        {
            // Feedback experiment 1, step 6: the numbers at the end (quit, the bar's X, input closed).
            Print("");
            foreach (var line in _feedback.ReportLines()) Print(line);
            Print($"  (written to {_feedback.Path}; tools/feedback-report re-scores it at other thresholds)");
        }
        _feedback?.End();
        _feedback?.Dispose();
    }
}
