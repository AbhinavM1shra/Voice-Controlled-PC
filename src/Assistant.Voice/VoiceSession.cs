using System.Collections.Concurrent;
using System.Diagnostics;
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

namespace Assistant.Voice;

/// <summary>
/// The full pipeline, live: the partner's Blocks 1-4 hear an utterance; when speech starts the
/// screen is read (the Part 3 stand-in) so the snapshot is ready when the transcript arrives, and
/// block 6b's menu is sent ahead; Part 2 makes the mode.decision and intent; Block 9 gates it and
/// Block 10 acts. Focus changes keep Part 2's listening mode, and so Block 2's end-of-speech pause,
/// current before anyone speaks. One utterance at a time, in order.
/// </summary>
public sealed class VoiceSession : IAsyncDisposable
{
    private const int MaxHotwordControls = 100;

    private readonly IUnderstandPipeline _pipeline;
    private readonly UnderstandData _data;
    private readonly LiveScreenModel _screen;
    private readonly Executor _executor;
    private readonly WindowsPlatform _windows;
    private readonly VoicePcSpeechSource _speech;
    private readonly IClock _clock;
    private readonly VoiceLog _log;
    private readonly ModeSync _mode;
    private readonly nint _console;
    private readonly Channel<Func<Task>> _work = Channel.CreateUnbounded<Func<Task>>(new UnboundedChannelOptions { SingleReader = true });
    private readonly ConcurrentDictionary<int, ScreenRead> _reads = new();
    private readonly ConcurrentDictionary<int, UtteranceTimes> _times = new();
    private readonly Lock _printGate = new();
    private FocusWatcher? _focus;
    private Task? _worker;
    private ScreenSnapshot? _lastFull;
    private int? _askedIntentId;

    private sealed record ScreenRead(Task<ScreenSnapshot> Snapshot, long StartedMs)
    {
        public long DoneMs { get; set; }
    }

    public VoiceSession(VoiceOptions options, UnderstandData data, UnderstandPipeline pipeline, LiveScreenModel screen, Executor executor,
        WindowsPlatform windows, VoicePcSpeechSource speech, IClock clock)
    {
        Options = options;
        _data = data;
        _pipeline = pipeline;
        _screen = screen;
        _executor = executor;
        _windows = windows;
        _speech = speech;
        _clock = clock;
        _log = new VoiceLog(options.LogPath, options.LogWords);
        _console = windows.Platform.Windows.Foreground();
        _mode = new ModeSync(pipeline.State, speech.SetMode);
        pipeline.Escalation.Log += message => Print($"  (6b: {message})");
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
        _executor.ResultReady += result =>
        {
            if (result.IntentId == _askedIntentId && result.Status == ActionStatus.Dropped && result.Say is null)
            {
                _askedIntentId = null;
                Print("  (Block 9: no yes or no within 10 s: dropped)");
            }
        };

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
                var snapshot = _screen.Capture();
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
        var now = _screen.Capture(); // no start of speech was seen: read it now
        Prepare(now);
        return (now, watch.ElapsedMilliseconds, watch.ElapsedMilliseconds);
    }

    // ---- One utterance ---------------------------------------------------------------------

    private async Task HeardAsync(SpeechResult speech)
    {
        var times = Times(speech.UtteranceId);
        _times.TryRemove(speech.UtteranceId, out _);
        times.TranscriptMs = speech.TMs;
        Print("");
        Print($"#{speech.UtteranceId} heard \"{speech.Text}\" confidence {speech.Confidence:0.00} " +
              $"(words {string.Join(" ", speech.Words.Select(w => w.Conf is { } c ? c.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) : "?"))}) " +
              $"· {ContractEnum.ToWire(speech.Activation)}, {ContractEnum.ToWire(speech.EndReason)}, audio {speech.AudioMs} ms · mode {(_mode.Current is { } m ? ContractEnum.ToWire(m) : "?")}");
        Print("-- speech.final");
        Print(ContractJson.Serialize(speech, Options.Pretty));

        if (_executor.Pending is not null && YesOrNo(speech.Text) is { } yes)
        {
            _reads.TryRemove(speech.UtteranceId, out _);
            await AnswerAsync(yes).ConfigureAwait(false);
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
        var actions = new List<ActionResult>();
        foreach (var (decision, intent) in results)
        {
            Print("-- mode.decision");
            Print(ContractJson.Serialize(decision, Options.Pretty));
            Print("-- intent");
            Print(intent is null ? "(none)" : ContractJson.Serialize(intent, Options.Pretty));
            if (intent is null || !Options.Act) continue;
            if (ActsOnForeground(intent.Action) && _windows.Platform.Windows.Foreground() == _console)
            {
                Print($"  ! Not run: {ContractEnum.ToWire(intent.Action)} would act on this console. Switch to the app first.");
                continue;
            }
            var result = await _executor.Run(intent).ConfigureAwait(false);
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

    /// <summary>"yes" / "no" (and close forms) while Block 9 waits for an answer; null for anything else.</summary>
    public static bool? YesOrNo(string text) => TextNorm.Simplify(text) switch
    {
        "yes" or "yeah" or "yep" or "yes please" or "confirm" or "do it" => true,
        "no" or "nope" or "no thanks" or "cancel" or "don t" or "dont" => false,
        _ => null,
    };

    private async Task AnswerAsync(bool yes)
    {
        if (!yes)
        {
            if (_executor.Reject() is { } rejected) Report(rejected);
            _askedIntentId = null;
            return;
        }
        if (_executor.Confirm() is { } confirmed)
        {
            _askedIntentId = null;
            Report(await confirmed.ConfigureAwait(false));
        }
        else
        {
            Print("  (nothing is waiting for a yes any more)");
        }
    }

    /// <summary>Everything but opening or switching apps, stop and the internal actions acts on the window in front.</summary>
    private static bool ActsOnForeground(IntentAction action) =>
        action is not (IntentAction.OpenApp or IntentAction.SwitchApp or IntentAction.Stop) && !InternalHandler.Actions.Contains(action);

    private void Report(ActionResult result)
    {
        Print("-- action.result");
        Print(ContractJson.Serialize(result, Options.Pretty));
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
