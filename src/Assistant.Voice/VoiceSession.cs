using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
using Assistant.Act.Platform.Windows;
using Assistant.Contracts;
using Assistant.Feedback;
using Assistant.Speech.VoicePc;
using Assistant.Understand;
using Assistant.Understand.Assist;
using Assistant.Understand.Commands;
using Assistant.Understand.Config;
using Assistant.Understand.Feedback;
using Assistant.Understand.Text;
using VoicePc.Platform.Windows.Focus;
using VoicePc.Routing;

namespace Assistant.Voice;

/// <summary>
/// The full pipeline, live: the partner's Blocks 1-4 hear an utterance; when speech starts the
/// screen is read (the Part 3 stand-in) so the snapshot is ready when the transcript arrives, and
/// block 6b's menu is sent ahead; Part 2 makes the mode.decision and intent; Block 9 gates it and
/// Block 10 acts. Focus changes keep Part 2's listening mode, and so Block 2's end-of-speech pause,
/// current before anyone speaks. One utterance at a time, in order; the one exception is "stop" or
/// "cancel" said alone while an action runs, which goes to Block 8 at once to cancel it. Block 11: with a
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
    private string? _askedReason; // Block 9's reason for the question asked (vision lane, Step 6: thumbs up)
    private int _lastUtteranceId;
    private int _lastSnapshotId;
    private int _acting; // > 0 while the worker waits for Block 10 to finish an action
    private readonly ConcurrentDictionary<int, Task<ActionResult>> _stoppedAtOnce = new();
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
        WindowsPlatform windows, VoicePcSpeechSource speech, IClock clock, BarFeed? bar = null, OwnConsole.Snapshot? console = null,
        FeedbackLog? feedback = null, DocumentTracker? tracker = null, IScreenTextReader? ocr = null,
        Assistant.Vision.VisionPhrases? visionPhrases = null, Assistant.Vision.VisionLane? vision = null)
    {
        _bar = bar;
        _visionPhrases = visionPhrases;
        _vision = vision;
        _feedback = feedback;
        _tracker = feedback is null ? null : tracker;
        _ocr = ocr;
        Options = options;
        _data = data;
        _pipeline = pipeline;
        _screen = screen;
        _bus = bus;
        _windows = windows;
        _speech = speech;
        _clock = clock;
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
        pipeline.Escalation.Log += message => Print($"  (6b: {message})");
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
    }

    public VoiceOptions Options { get; set; }

    public Mode? ListeningMode => _mode.Current;

    /// <summary>The window no action may touch: this console, or the terminal hosting it (OwnConsole, 10 Dec).</summary>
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
            Times(s.UtteranceId).SpeechStartMs = s.TMs;
            StartScreenRead(s.UtteranceId);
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
            }
        };
        _speech.OnDecoded += d =>
        {
            var times = Times(d.UtteranceId);
            times.DecodeMs = d.DecodeMs;
            times.Hotwords = d.Hotwords;
        };
        _speech.OnFinal += speech =>
        {
            // "stop" while an action runs (review issue 6): straight to Block 8 like the bar's stop
            // button, not behind the action on the worker. Everything else still waits its turn.
            if (StopsAtOnce(speech, acting: Volatile.Read(ref _acting) > 0, asking: _bus.Pending is not null, _data.Commands))
                _stoppedAtOnce[speech.UtteranceId] = StopAtOnceAsync(speech);
            Post(() => HeardAsync(speech));
        };
        _speech.OnNoSpeech += none => Post(() =>
        {
            _reads.TryRemove(none.UtteranceId, out _);
            _times.TryRemove(none.UtteranceId, out _);
            _audio.TryRemove(none.UtteranceId, out _);
            Print($"#{none.UtteranceId} (sound but no words, {none.AudioMs} ms: speech.no_speech)");
            return Task.CompletedTask;
        });
        _speech.OnPartial += partial => Print($"  ... {partial.Text}");
        _speech.OnNotice += notice => Print($"  ({notice})");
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
            if (result.Action == IntentAction.Stop && _pipeline.Escalation.ForgetAll() > 0) Print("  (Block 6b: stop: the rest of the plan is dropped)");
            // Block 6b's planner queue: each step's result sends the next step, bound to a fresh screen.
            if (_pipeline.Escalation.IsQueued(result.IntentId))
            {
                if (result.Status != ActionStatus.NeedsConfirm) Post(() => NextStepAsync(result));
            }
            if (result.IntentId == _askedIntentId && result.Status == ActionStatus.Dropped && result.Say is null)
            {
                _askedIntentId = null;
                Print("  (Block 9: no yes or no within 10 s: dropped)");
            }
        };

        if (_bar is not null)
        {
            _speech.OnEvent += _bar.Speech; // his Blocks 1-4: mic, levels, captions, transcripts
            _bar.Watch(_bus);               // Block 8: each intent and its action.result
        }

        Post(FocusMovedAsync); // the mode before the first word
        _worker = Task.Run(WorkAsync);
        _speech.Start();
        _focus = new FocusWatcher();
        _focus.Changed += _ => Post(FocusMovedAsync);
        _focus.Failed += message => Print($"  ({message}: the listening mode will not follow focus)");
        _focus.Start();
    }

    /// <summary>Runs on the session's worker, after anything queued before it.</summary>
    public void Post(Func<Task> work) => _work.Writer.TryWrite(work);

    /// <summary>Waits for the replayed file's last utterance to be handled (WAV replay only).</summary>
    public async Task DrainAsync()
    {
        await _speech.Finished.ConfigureAwait(false);
        var done = new TaskCompletionSource();
        Post(() => { done.TrySetResult(); return Task.CompletedTask; });
        await done.Task.ConfigureAwait(false);
    }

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
                Print($"  ! {e.GetType().Name}: {e.Message}");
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
        if (_ocr is null || Options.NoOcr || _mode.Current == Mode.Dictation || OnOwnConsole() is not null) return null;
        return OcrTrigger.Why(snapshot, _screen.UnnamedCount(snapshot.SnapshotId));
    }

    /// <summary>
    /// Week 2: OCR the snapshot's window and fold the text into the snapshot (LiveScreenModel.Fuse:
    /// same id, so Block 10 and the numbers see it too). Null when OCR is off, failed, or the screen
    /// moved on. Words stay in memory; the log gets counts.
    /// </summary>
    private async Task<ScreenSnapshot?> OcrFuseAsync(ScreenSnapshot snapshot, string trigger, UtteranceTimes times)
    {
        if (_ocr is null || Options.NoOcr) return null;
        var window = _screen.WindowOf(snapshot.SnapshotId);
        if (window == 0) return null;
        var watch = Stopwatch.StartNew();
        try
        {
            var read = await _ocr.ReadAsync(window, 1, CancellationToken.None).ConfigureAwait(false);
            if (_screen.Fuse(snapshot.SnapshotId, read) is not { } fused) return null;
            var use = new OcrUse(trigger, read.Lines.Count, fused.Fused.Named, fused.Fused.Added, fused.Fused.Covered, read.CaptureMs, read.OcrMs, watch.ElapsedMilliseconds);
            times.Ocr = use;
            Print($"  (OCR, {trigger}: {use.Lines} lines; named {use.Named} unnamed controls, added {use.Added} text targets, {use.Covered} words already known; {use.TotalMs} ms)");
            return fused.Snapshot;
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
        // Names that read like text (a document's first line as a tab name, a chat message) are not
        // biased towards: what was typed must not pull the next decode to itself (15 Dec 2026).
        var names = (_lastFull?.Controls ?? []).Skip(1).Select(c => c.Name)
            .Where(n => n.Length is > 0 and <= 40 && !CommandPhrases.ReadsLikeText(n)).Distinct().Take(MaxHotwordControls);
        _speech.SetScreenHotwords(names, Block4Phrases.For(_data, mode, Options.ExtraHotwords));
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

    private async Task HeardAsync(SpeechResult speech)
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
            return;
        }

        if (_bus.Pending is not null && YesOrNo(speech.Text) is { } yes)
        {
            _reads.TryRemove(speech.UtteranceId, out _);
            var answer = yes ? "yes" : "no";
            var answered = new List<ActionResult>();
            // Block 9, 2026-12-10: "close window" in Claude, the user said no, and Claude closed: a
            // yes was heard, from anyone, at any confidence ("Yeah." from the room came at 0.07-0.72).
            // A yes now has to be clear; a no stops at any confidence, since it only cancels.
            // 15 Dec 2026 (soft speech): how clear depends on how it was heard. Holding the talk key
            // shows it is the user (0.50); hands-free, room talk can answer too (0.65).
            var yesBar = Options.YesConfidenceFor(speech.Activation);
            if (yes && !Options.TakesYes(speech.Activation, speech.Confidence))
            {
                answer = "yes_unclear";
                Print($"  Block 9: a yes at confidence {speech.Confidence:0.00}, below {yesBar:0.00}: not taken. Say \"yes\" or \"no\" again.");
                // 17 Dec 2026 (live run 14:59): asked to say it again with 1.5 s left, the user was too late. The question
                // gets its whole time again, and the bar asks it again.
                if (_bus.AskAgain() && _bus.Pending is { } asked) _bar?.AskAgain(asked.UtteranceId, "Was that a yes? Say \"yes\" or \"no\" again.");
                else _bar?.Warn(speech.UtteranceId, "Was that a yes? Say \"yes\" or \"no\" again.");
            }
            else if (await AnswerAsync(yes).ConfigureAwait(false) is { } given)
            {
                answered.Add(given);
                await RunHeldAsync(given, answered).ConfigureAwait(false);
            }
            times.ActionDoneMs = _clock.NowMs;
            var entry = VoiceLog.Entry(speech, [], answered, times, Options.LogWords);
            entry["answer"] = answer; // the answers were not logged at all before
            _log.Write(entry);
            return;
        }

        // Vision lane (18 Dec 2026): "camera off" and the other vision commands said alone never reach Part 2 or Block 6b.
        // With --gesture the lane does them; without it they only get "Gestures are off. Start with --gesture."
        if (_visionPhrases?.Match(speech.Text) is { } visionCommand)
        {
            _reads.TryRemove(speech.UtteranceId, out _);
            VisionCommandHeard(speech, visionCommand, times);
            return;
        }

        // Vision lane (Step 2): "click this", "scroll here" said alone, with --gesture: the pointer decides what they mean.
        var deictic = _vision?.MatchDeixis(speech);

        var (snapshot, readMs, waitMs) = await SnapshotFor(speech.UtteranceId).ConfigureAwait(false);
        // Week 2: "click Programmer" and nothing on screen is called that: read the window with OCR
        // and try once more, before Block 6b is asked to guess.
        if (deictic is null && snapshot.Controls.Count > 0 && snapshot.Controls.All(c => c.Source is null) && _ocr is not null && !Options.NoOcr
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

        var listening = _mode.Current; // the mode the words were heard in (feedback logs dictation mode only)
        // Vision lane (Step 2): a pointing phrase never reaches Part 2; its intents go through the same loop below.
        var pointing = deictic is null ? null : _vision!.PlanDeixis(deictic, speech, snapshot, _bus.NextId);
        var results = pointing is not null ? PointingResults(pointing) : await _pipeline.ProcessAllAsync(speech, snapshot).ConfigureAwait(false);
        // 17 Dec 2026 (live run 14:44:50-58): three requests to click a product on a shop page were rejected, since what
        // they named was only text on the page; "click Nike" right after worked, as only a command's miss read the page
        // with OCR. Block 6b's first step not on screen gets the same second chance, once.
        if (pointing is null && PlanMissedScreen(results) is { } missed && snapshot.Controls.Count > 0 && snapshot.Controls.All(c => c.Source is null)
            && _ocr is not null && !Options.NoOcr && OnOwnConsole() is null
            && await OcrFuseAsync(snapshot, OcrTrigger.SecondChance, times).ConfigureAwait(false) is { } withText)
        {
            snapshot = withText;
            Prepare(snapshot);
            times.Controls = snapshot.Controls.Count;
            _pipeline.NotSent(missed.IntentId);
            results = await _pipeline.ProcessAllAsync(speech, snapshot).ConfigureAwait(false);
        }
        times.IntentMs = _clock.NowMs;
        _bar?.Routed(speech, results);
        var actions = new List<ActionResult>();
        var refused = new List<string>();
        var windowChanged = false;
        var seen = snapshot; // the screen the last command was read on
        ScreenSnapshot? changedFrom = null; // the window a command that ran moved away from
        for (var index = 0; index < results.Count; index++)
        {
            var (decision, understood) = results[index];
            var intent = understood;
            string? notAsked = null;
            if (intent is not null) _notAsked.TryRemove(intent.IntentId, out notAsked);
            foreach (var line in BlockLines.Part2(decision, intent, notAsked)) Print(line);
            if (Options.Json)
            {
                Print("-- mode.decision");
                Print(ContractJson.Serialize(decision, Options.Pretty));
                Print("-- intent");
                Print(intent is null ? "(none)" : ContractJson.Serialize(intent, Options.Pretty));
            }
            if (intent is null || !Options.Act) continue;
            if (windowChanged && intent.Kind == IntentKind.Command)
            {
                // "switch to notepad and close it": close is read again on the window now in front
                // (third field run, 10 Dec: it asked to close Chrome, the window the words were heard on).
                await Task.Delay(SettleBeforeNextRound).ConfigureAwait(false);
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
                    _pipeline.NotSent(intent.IntentId);
                    continue;
                }
                var rebound = _pipeline.Rebind(intent, fresh);
                Print($"  (next command read again on {fresh.FocusedApp.Name} \"{fresh.FocusedApp.WindowTitle}\", snapshot {fresh.SnapshotId}" +
                      $"{(rebound.Target?.Name != intent.Target?.Name ? $": target \"{rebound.Target?.Name}\"" : "")})");
                intent = rebound;
            }
            if (ActsOnForeground(intent.Action) && OnOwnConsole() is { } where)
            {
                // Logged too (practice-run gap 2, 10 Dec): an action never run used to leave no trace.
                refused.Add($"{ContractEnum.ToWire(intent.Action)}: would act on this console ({where})");
                Print($"  ! Not run: {ContractEnum.ToWire(intent.Action)} would act on this console. Switch to the app first.");
                _bar?.Warn(speech.UtteranceId, "Not run: it would act on the voice console. Switch to the app first.");
                _pipeline.NotSent(intent.IntentId);
                continue;
            }
            // Feedback experiment 1: the field is read right before and after Block 10 types a dictation.
            var follow = _tracker is not null && FeedbackLog.Shows(listening, decision, intent, snapshot);
            if (follow && await _tracker!.BeforeTypingAsync(intent.Args["text"]?.GetValue<string>().Length ?? 0).ConfigureAwait(false) is { } over)
                intent = FeedbackLog.Over(intent, over, _data.Config);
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
            var typed = _feedback is null ? null : FeedbackLog.Utterance(_feedback.Session, _feedback.Config, speech, listening, decision, intent, snapshot, result, unboosted, audio);
            if (typed is not null) _feedback!.Write(typed);
            if (follow && await _tracker!.AfterTypingAsync(result.Status is ActionStatus.Done or ActionStatus.Failed ? typed : null).ConfigureAwait(false) is { } followed)
                Print(FeedbackLog.Line(followed));
            if (UnderstandPipeline.ChangesWindow(result.Action) && result.Status is ActionStatus.Done or ActionStatus.Already) windowChanged = true;
            if (UnderstandPipeline.ChangesWindow(result.Action) && result.Status == ActionStatus.Done) changedFrom = seen;
            Report(result);
            // 16 Dec 2026 (as Voice Access does): a number said takes the numbers down; "show numbers" brings them back.
            // Week 2: numbers drawn for a "which one?" go once anything else is done.
            if (_windows.Platform.Overlay is { IsShown: true } shown && result.Status == ActionStatus.Done
                && (result.Action == IntentAction.ClickNumber || (shown.Subset is not null && result.Action is not (IntentAction.AskUser or IntentAction.ShowNumbers))))
            {
                shown.Hide();
            }
            if (intent.Kind == IntentKind.Clarify && result.Status == ActionStatus.Done) ShowChoices(intent, snapshot);
            if (result.Status == ActionStatus.NeedsConfirm && results.Skip(index + 1).Any(r => r.intent is { Kind: not IntentKind.None }))
            {
                // 14 Dec 2026: "close calculator, start a new tab": the close asked, and the new tab
                // went to Calculator before the yes. The rest of the list waits for the answer.
                _held.AddRange(results.Skip(index + 1).Select(r => r.intent).OfType<Intent>());
                _heldFor = result.IntentId;
                Print($"  (the rest of the list, {_held.Count} more, waits for the answer)");
                break;
            }
        }
        // The held rest of a list goes only with its question (a clear new command, a no, the 10 s):
        // stray words from the room leave both waiting (14 Dec 2026).
        if (_held.Count > 0 && _bus.Pending?.IntentId != _heldFor)
        {
            Print($"  (the {_held.Count} held command{(_held.Count == 1 ? "" : "s")} of the last list dropped: their question is gone)");
            _held.Clear();
        }
        times.ActionDoneMs = _clock.NowMs;
        if (_mode.Update(snapshot)) Print($"  (listening mode: {ContractEnum.ToWire(_mode.Current!.Value)})");

        Print($"  timings: speech {VoiceLog.Ms(UtteranceTimes.Between(times.SpeechStartMs, times.SpeechEndMs))}; " +
              $"end of speech -> transcript {VoiceLog.Ms(UtteranceTimes.Between(times.SpeechEndMs, times.TranscriptMs))} (decode {VoiceLog.Ms(times.DecodeMs)}) " +
              $"-> intent {VoiceLog.Ms(UtteranceTimes.Between(times.TranscriptMs, times.IntentMs))} " +
              $"-> action done {VoiceLog.Ms(UtteranceTimes.Between(times.IntentMs, times.ActionDoneMs))}");
        _planTools.TryRemove(speech.UtteranceId, out var planTools);
        var logged = VoiceLog.Entry(speech, results, actions, times, Options.LogWords, refused, VoiceLog.Slm(planTools, DrainRepairs()));
        if (pointing is not null)
        {
            // Vision lane: the pointing verb (no words), and a vision.deixis line per pointing word.
            logged["deixis"] = Assistant.Vision.DeixisGrammar.Wire(deictic!.Verb);
            _vision!.LogDeixis(pointing, speech.UtteranceId, actions.Count > 0 ? actions[0].IntentId : null);
        }
        _log.Write(logged);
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
        return plan.Intents.Count == 0 ? [(plan.Decision, null)] : [.. plan.Intents.Select(i => (plan.Decision, (Intent?)i))];
    }

    /// <summary>
    /// A vision voice command said alone: with --gesture the lane applies it (and says so through
    /// <see cref="VisionSaid"/>); without, Block 11 says gestures are off. One utterance log line either way, with the
    /// command's id (no words).
    /// </summary>
    private void VisionCommandHeard(SpeechResult speech, Assistant.Vision.VisionCommand command, UtteranceTimes times)
    {
        var id = Assistant.Vision.VisionPhrases.Wire(command);
        var entry = VoiceLog.Entry(speech, [], [], times, Options.LogWords);
        entry["vision_command"] = id;
        if (_vision is null)
        {
            entry["gesture_off"] = true;
            Print($"  Vision: {id} is a gesture command. {Assistant.Vision.VisionState.OffNotice}");
            _bar?.Notice(speech.UtteranceId, Assistant.Vision.VisionState.OffNotice, warning: true);
        }
        else
        {
            _vision.Command(command, "voice: " + id);
        }
        times.ActionDoneMs = _clock.NowMs;
        _log.Write(entry);
    }

    /// <summary>Vision lane: a line for the user, on the console and on Block 11's bar. Any thread.</summary>
    public void VisionSaid(string text, bool warning)
    {
        if (text.Length == 0) return;
        Print($"  Vision: {text}");
        _bar?.Notice(Volatile.Read(ref _lastUtteranceId), text, warning);
    }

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
        Post(async () =>
        {
            try
            {
                var snapshot = _screen.CaptureFocus();
                var ready = intent with
                {
                    UtteranceId = Math.Max(1, Volatile.Read(ref _lastUtteranceId)),
                    SnapshotId = Math.Max(1, snapshot.SnapshotId),
                    Target = intent.Target is { } target ? target with { App = snapshot.FocusedApp.Name } : null,
                };
                Print("");
                Print($"  Vision: {line}");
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
        reason is not (null or Assistant.Act.Safety.GateReasons.RiskyControl or Assistant.Act.Safety.GateReasons.RiskyKeys);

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

    /// <summary>How long a new window gets to draw its controls before block 6b reads it for the next round.</summary>
    private static readonly TimeSpan SettleBeforeNextRound = TimeSpan.FromMilliseconds(350);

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
    private async Task NextStepAsync(ActionResult result)
    {
        if (result.Status is ActionStatus.Done or ActionStatus.Already or ActionStatus.Failed) await Task.Delay(SettleBeforeNextRound).ConfigureAwait(false);
        var snapshot = CaptureSafely();
        Prepare(snapshot);
        var last = snapshot;
        // 17 Dec 2026: a step whose control is not drawn yet (a website loading) has the screen read again until it is.
        var next = await _pipeline.NextStepAsync(result, snapshot, default, _ =>
        {
            var again = CaptureSafely();
            Prepare(again);
            last = again;
            return Task.FromResult(again);
        }).ConfigureAwait(false);
        if (next.Stop is { } stop) _log.Write(VoiceLog.StopEntry(result.UtteranceId, stop, last));
        if (next.Notice is { } notice)
        {
            Print($"  Block 6b: {notice}");
            _bar?.Notice(result.UtteranceId, notice, warning: true);
        }
        else if (next.Say is { Key: SayKeys.PlanDone } done && BarFeed.Notice(done) is { } said)
        {
            Print($"  Block 6b: {said}"); // Phase 4
        }
        await SendStepsAsync(next.Intents, "next step").ConfigureAwait(false);
    }

    /// <summary>Sends a plan's next intents through Block 8, one at a time, never onto this console.</summary>
    private async Task SendStepsAsync(IReadOnlyList<Intent> intents, string what)
    {
        foreach (var intent in intents)
        {
            Print($"  Block 6b  {what}: {ContractEnum.ToWire(intent.Action)}{(intent.Target is { } t ? $" \"{t.Name}\"" : "")}, confidence {intent.Confidence:0.00}");
            if (Options.Json)
            {
                Print("-- intent");
                Print(ContractJson.Serialize(intent, Options.Pretty));
            }
            if (!Options.Act) continue;
            if (ActsOnForeground(intent.Action) && OnOwnConsole() is { } where)
            {
                Print($"  ! Not run: {ContractEnum.ToWire(intent.Action)} would act on this console ({where}).");
                _pipeline.Forget(intent.IntentId);
                _pipeline.NotSent(intent.IntentId);
                continue;
            }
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
        }
    }

    /// <summary>
    /// "yes" / "no" (and close forms) while Block 9 waits for an answer; null for anything else.
    /// A word said twice counts once ("yeah yeah", "no no": both timed out before, 2026-12-10).
    /// "wait" is a no: it only cancels.
    /// </summary>
    public static bool? YesOrNo(string text)
    {
        var words = TextNorm.Parts(text);
        var once = words.Where((w, i) => i == 0 || w != words[i - 1]);
        return string.Join(' ', once) switch
        {
            "yes" or "yeah" or "yep" or "yes please" or "confirm" or "do it" => true,
            "no" or "nope" or "nah" or "no thanks" or "cancel" or "cancel that" or "no cancel" or "don t" or "dont"
                or "no dont" or "dont do it" or "do not" or "wait" or "no wait" => false,
            _ => null,
        };
    }

    /// <summary>Hands the answer to Block 8; the result it gave, or null when nothing was waiting.</summary>
    /// <summary>The rest of a spoken list, after a part of it asked: run once the yes has acted.</summary>
    private readonly List<Intent> _held = [];

    /// <summary>The intent whose question the held commands wait on.</summary>
    private int _heldFor;

    /// <summary>
    /// The answer to a list part's question came: after a yes that acted, the held commands run in
    /// order, each read again on the window now in front, stopping again at the next question;
    /// after a no or a failure they are dropped.
    /// </summary>
    private async Task RunHeldAsync(ActionResult answered, List<ActionResult> results)
    {
        if (_held.Count == 0) return;
        if (answered.Status is not (ActionStatus.Done or ActionStatus.Already))
        {
            Print($"  (the rest of the list, {_held.Count} more, dropped: {ContractEnum.ToWire(answered.Status)})");
            _held.Clear();
            return;
        }
        while (_held.Count > 0)
        {
            var intent = _held[0];
            _held.RemoveAt(0);
            await Task.Delay(SettleBeforeNextRound).ConfigureAwait(false);
            var fresh = CaptureSafely();
            Prepare(fresh);
            intent = intent.Kind == IntentKind.Command ? _pipeline.Rebind(intent, fresh) : intent;
            Print($"  (held command {ContractEnum.ToWire(intent.Action)}, read again on {fresh.FocusedApp.Name} \"{fresh.FocusedApp.WindowTitle}\")");
            if (ActsOnForeground(intent.Action) && OnOwnConsole() is not null)
            {
                Print($"  ! Not run: {ContractEnum.ToWire(intent.Action)} would act on this console. Switch to the app first.");
                _pipeline.NotSent(intent.IntentId);
                continue;
            }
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
            if (result.Status == ActionStatus.NeedsConfirm)
            {
                _heldFor = result.IntentId;
                if (_held.Count > 0) Print($"  (the rest of the list, {_held.Count} more, waits for the answer)");
                return;
            }
        }
    }

    private async Task<ActionResult?> AnswerAsync(bool yes)
    {
        if (!yes)
        {
            var rejected = await _bus.Reject().ConfigureAwait(false);
            if (rejected is not null)
            {
                Settle(rejected);
                Report(rejected);
            }
            _askedIntentId = null;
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
            // "pause listening", "command mode": the listening mode moves now, not at the next utterance.
            if (Settle(confirmed)) await FocusMovedAsync().ConfigureAwait(false);
            if (asked is not null && confirmed.IntentId == asked.IntentId && confirmed.Status is ActionStatus.Done or ActionStatus.Already
                && _pipeline.Learn(asked))
            {
                Print($"  (learned: \"{asked.Args[UnderstandPipeline.LearnPhraseArg]}\" now runs without asking)");
            }
            Report(confirmed);
            return confirmed;
        }
        Print("  (nothing is waiting for a yes any more)");
        return null;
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
        if (await AnswerAsync(yes).ConfigureAwait(false) is { } given) await RunHeldAsync(given, []).ConfigureAwait(false);
    });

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
    /// The least confidence for "stop" to skip the queue: Block 9's run threshold (0.85), so it runs
    /// rather than asks (a yes would wait behind the action). Below it, "stop" waits its turn as before.
    /// </summary>
    public const double StopAtOnceConfidence = 0.85;

    /// <summary>Whether these words skip the queue: "stop" or "cancel" alone, clearly heard, while an action runs and no question waits.</summary>
    public static bool StopsAtOnce(SpeechResult speech, bool acting, bool asking, CommandCatalog commands) =>
        acting && !asking && speech.Confidence >= StopAtOnceConfidence && IsStopWords(speech.Text, commands);

    /// <summary>The stop intent for words that skip the queue: like the bar's button, but spoken (source speech, the words' confidence).</summary>
    public static Intent StopIntent(SpeechResult speech, int snapshotId, long nowMs) =>
        Pressed(IntentAction.Stop, [], speech.UtteranceId, snapshotId, nowMs) with { Source = IntentSource.Speech, Confidence = speech.Confidence };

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
            var result = await _bus.Publish(intent).ConfigureAwait(false);
            Settle(result);
            Report(result);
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
    private static bool ActsOnForeground(IntentAction action) =>
        action is not (IntentAction.OpenApp or IntentAction.SwitchApp or IntentAction.Stop or IntentAction.Describe) && !InternalHandler.Actions.Contains(action);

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
        _focus?.Dispose();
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
