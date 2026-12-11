using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform.Windows;
using Assistant.Contracts;
using Assistant.Speech.VoicePc;
using Assistant.Understand;
using Assistant.Understand.Commands;
using Assistant.Understand.Text;
using VoicePc.Platform.Windows.Focus;
using VoicePc.Routing;

namespace Assistant.Voice;

/// <summary>
/// The full pipeline, live: the partner's Blocks 1-4 hear an utterance; when speech starts the
/// screen is read (the Part 3 stand-in) so the snapshot is ready when the transcript arrives, and
/// block 6b's menu is sent ahead; Part 2 makes the mode.decision and intent; Block 9 gates it and
/// Block 10 acts. Focus changes keep Part 2's listening mode, and so Block 2's end-of-speech pause,
/// current before anyone speaks. One utterance at a time, in order. Block 11: with a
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
    private readonly ModeSync _mode;
    private readonly nint _console;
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
    private int _lastUtteranceId;
    private int _lastSnapshotId;

    private sealed record ScreenRead(Task<ScreenSnapshot> Snapshot, long StartedMs)
    {
        public long DoneMs { get; set; }
    }

    public VoiceSession(VoiceOptions options, UnderstandData data, UnderstandPipeline pipeline, LiveScreenModel screen, IntentBus bus,
        WindowsPlatform windows, VoicePcSpeechSource speech, IClock clock, BarFeed? bar = null)
    {
        _bar = bar;
        Options = options;
        _data = data;
        _pipeline = pipeline;
        _screen = screen;
        _bus = bus;
        _windows = windows;
        _speech = speech;
        _clock = clock;
        _log = new VoiceLog(options.LogPath, options.LogWords);
        _console = windows.Platform.Windows.Foreground();
        _mode = new ModeSync(pipeline.State, mode =>
        {
            speech.SetMode(mode);
            bar?.ModeChanged(mode, pipeline.State.ChosenMode is not null);
        });
        pipeline.Escalation.Log += message => Print($"  (6b: {message})");
        pipeline.Escalation.NotAsked += (intent, why) => _notAsked[intent.IntentId] = why;
    }

    public VoiceOptions Options { get; set; }

    public Mode? ListeningMode => _mode.Current;

    public void Start()
    {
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
        _speech.OnFinal += speech => Post(() => HeardAsync(speech));
        _speech.OnNoSpeech += none => Post(() =>
        {
            _reads.TryRemove(none.UtteranceId, out _);
            _times.TryRemove(none.UtteranceId, out _);
            Print($"#{none.UtteranceId} (sound but no words, {none.AudioMs} ms: speech.no_speech)");
            return Task.CompletedTask;
        });
        _speech.OnPartial += partial => Print($"  ... {partial.Text}");
        _speech.OnNotice += notice => Print($"  ({notice})");
        _bus.ResultPublished += result =>
        {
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
        _ = Task.Run(() =>
        {
            try
            {
                var snapshot = CaptureSafely();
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
        if (_lastFull is { } full && full.FocusedApp.Process != snapshot.FocusedApp.Process) _lastFull = null;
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
        _speech.SetScreenHotwords(names, CommandPhrases.Hotwords(_data.Commands, mode));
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

        if (_bus.Pending is not null && YesOrNo(speech.Text) is { } yes)
        {
            _reads.TryRemove(speech.UtteranceId, out _);
            var answer = yes ? "yes" : "no";
            var answered = new List<ActionResult>();
            // Block 9, 2026-12-10: "close window" in Claude, the user said no, and Claude closed: a
            // yes was heard, from anyone, at any confidence ("Yeah." from the room came at 0.07-0.72).
            // A yes now has to be clear; a no stops at any confidence, since it only cancels.
            if (yes && speech.Confidence < Options.YesMinConfidence - 1e-9)
            {
                answer = "yes_unclear";
                Print($"  Block 9: a yes at confidence {speech.Confidence:0.00}, below {Options.YesMinConfidence:0.00}: not taken. Say \"yes\" or \"no\" again.");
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

        var (snapshot, readMs, waitMs) = await SnapshotFor(speech.UtteranceId).ConfigureAwait(false);
        times.ScreenReadMs = readMs;
        times.ScreenWaitMs = waitMs;
        var field = snapshot.FocusedField is { } f ? $"field \"{f.Name}\" ({ContractEnum.ToWire(f.Kind)}{(f.IsPassword ? ", password" : "")})" : "no text field";
        Print($"  screen: {snapshot.FocusedApp.Name} \"{snapshot.FocusedApp.WindowTitle}\", {field}, {snapshot.Controls.Count} controls, " +
              $"snapshot {snapshot.SnapshotId}, read in {readMs} ms from the start of speech{(waitMs > 0 ? $", the transcript waited {waitMs} ms for it" : ", ready before the transcript")}");

        var results = await _pipeline.ProcessAllAsync(speech, snapshot).ConfigureAwait(false);
        times.IntentMs = _clock.NowMs;
        _bar?.Routed(speech, results);
        var actions = new List<ActionResult>();
        foreach (var (decision, intent) in results)
        {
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
            if (ActsOnForeground(intent.Action) && _windows.Platform.Windows.Foreground() == _console)
            {
                Print($"  ! Not run: {ContractEnum.ToWire(intent.Action)} would act on this console. Switch to the app first.");
                _bar?.Warn(speech.UtteranceId, "Not run: it would act on the voice console. Switch to the app first.");
                continue;
            }
            var result = await _bus.Publish(intent).ConfigureAwait(false); // Block 8: the only way to Block 9
            actions.Add(result);
            Report(result);
        }
        times.ActionDoneMs = _clock.NowMs;
        if (_mode.Update(snapshot)) Print($"  (listening mode: {ContractEnum.ToWire(_mode.Current!.Value)})");

        Print($"  timings: speech {VoiceLog.Ms(UtteranceTimes.Between(times.SpeechStartMs, times.SpeechEndMs))}; " +
              $"end of speech -> transcript {VoiceLog.Ms(UtteranceTimes.Between(times.SpeechEndMs, times.TranscriptMs))} (decode {VoiceLog.Ms(times.DecodeMs)}) " +
              $"-> intent {VoiceLog.Ms(UtteranceTimes.Between(times.TranscriptMs, times.IntentMs))} " +
              $"-> action done {VoiceLog.Ms(UtteranceTimes.Between(times.IntentMs, times.ActionDoneMs))}");
        _log.Write(VoiceLog.Entry(speech, results, actions, times, Options.LogWords));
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
    private async Task<ActionResult?> AnswerAsync(bool yes)
    {
        if (!yes)
        {
            var rejected = await _bus.Reject().ConfigureAwait(false);
            if (rejected is not null) Report(rejected);
            _askedIntentId = null;
            return rejected;
        }
        if (await _bus.Confirm().ConfigureAwait(false) is { } confirmed)
        {
            _askedIntentId = null;
            Report(confirmed);
            return confirmed;
        }
        Print("  (nothing is waiting for a yes any more)");
        return null;
    }

    // ---- Block 11's buttons ------------------------------------------------------------------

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
    private static bool ActsOnForeground(IntentAction action) =>
        action is not (IntentAction.OpenApp or IntentAction.SwitchApp or IntentAction.Stop) && !InternalHandler.Actions.Contains(action);

    private void Report(ActionResult result)
    {
        Print(BlockLines.Block9And10(result));
        if (Options.Json)
        {
            Print("-- action.result");
            Print(ContractJson.Serialize(result, Options.Pretty));
        }
        Print($"  Block 11 would say: {(result.Say is { } s ? $"{s.Key} {s.Args.ToJsonString()}" : "(nothing)")}");
        if (result.Status == ActionStatus.NeedsConfirm)
        {
            _askedIntentId = result.IntentId;
            Print("  Block 9 asks first: say yes or no within 10 s.");
        }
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
        await _speech.DisposeAsync().ConfigureAwait(false);
        _work.Writer.TryComplete();
        if (_worker is not null) await _worker.ConfigureAwait(false);
        _log.Dispose();
    }
}
