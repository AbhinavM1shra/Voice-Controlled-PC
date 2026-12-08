using System.Text.Json.Nodes;
using Assistant.Act.Handlers;
using Assistant.Act.Safety;
using Assistant.Contracts;

namespace Assistant.Act.Execution;

/// <summary>
/// Block 10: runs intents one at a time, in arrival order, and reports an action.result for
/// every one. The safety gate decides first: drop, ask (one pending slot, expires after
/// <see cref="ExecutorOptions.ConfirmWindow"/>), or run. <c>stop</c> skips the queue: it cancels
/// the running action, the queued ones and any pending question. Never throws: every failure
/// becomes a result. In the apps it is reached only through Block 8 (<see cref="IntentBus"/>).
/// </summary>
public sealed class Executor : IDisposable, IIntentRunner
{
    private readonly SafetyGate _gate;
    private readonly IReadOnlyDictionary<IntentAction, IActionHandler> _handlers;
    private readonly IScreenModel _screen;
    private readonly IClock _clock;
    private readonly ExecutorOptions _options;
    private readonly TimeProvider _time;
    private readonly ActLog? _log;
    private readonly UndoJournal _journal;

    private readonly Lock _lock = new();
    private readonly Queue<Work> _queue = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Task _worker;
    private Work? _current;
    private PendingConfirm? _pending;
    private TypedRecord? _lastTyped;
    private bool _disposed;

    public Executor(
        SafetyGate gate,
        IReadOnlyDictionary<IntentAction, IActionHandler> handlers,
        IScreenModel screen,
        IClock clock,
        ExecutorOptions? options = null,
        TimeProvider? time = null)
    {
        _gate = gate;
        _handlers = handlers;
        _screen = screen;
        _clock = clock;
        _options = options ?? new ExecutorOptions();
        _time = time ?? TimeProvider.System;
        _log = _options.LogPath is { Length: > 0 } path ? new ActLog(path) : null;
        _journal = new UndoJournal(_options.UndoJournalSize);
        _worker = Task.Run(WorkLoop);
    }

    /// <summary>Every result, including needs_confirm, expiry, rejection and cancellation. For Block 11.</summary>
    public event Action<ActionResult>? ResultReady;

    /// <summary>The intent waiting for a yes, if any.</summary>
    public Intent? Pending
    {
        get { lock (_lock) return _pending?.Intent; }
    }

    /// <summary>The last results that can be undone, oldest first.</summary>
    public IReadOnlyList<ActionResult> UndoJournal => _journal.Items;

    /// <summary>The last type_text, while nothing else has acted since; what the delete of the last dictation removes.</summary>
    public TypedRecord? LastTyped
    {
        get { lock (_lock) return _lastTyped; }
    }

    /// <summary>
    /// Gate, then act. Completes when the intent's result is known: at once for dropped,
    /// needs_confirm and stop; after the queue reaches it otherwise.
    /// </summary>
    public Task<ActionResult> Run(Intent intent)
    {
        try
        {
            if (IsDisposed) return Task.FromResult(Publish(intent, ActOutcome.Cancelled(), [], "executor disposed"));
            var verdict = _gate.Judge(intent);
            switch (verdict.Decision)
            {
                case GateDecision.Drop:
                    return Task.FromResult(Publish(intent, ActOutcome.Dropped(HeardHint.For(intent)), [], $"gate: dropped ({verdict.Reason}: kind {ContractEnum.ToWire(intent.Kind)}, confidence {intent.Confidence})"));
                case GateDecision.Ask:
                    return Task.FromResult(Ask(intent, verdict.Reason ?? GateReasons.Confidence));
            }
            return intent.Action == IntentAction.Stop ? Task.FromResult(Stop(intent)) : Enqueue(intent);
        }
        catch (Exception e)
        {
            return Task.FromResult(Publish(intent, Failure(intent, e), [], e.ToString()));
        }
    }

    /// <summary>The user said yes: runs the pending intent. Null when nothing is waiting (or it expired).</summary>
    public Task<ActionResult>? Confirm()
    {
        var pending = TakePending();
        if (pending is null) return null;
        try
        {
            return pending.Intent.Action == IntentAction.Stop ? Task.FromResult(Stop(pending.Intent)) : Enqueue(pending.Intent, pending.AskedOn);
        }
        catch (Exception e)
        {
            return Task.FromResult(Publish(pending.Intent, Failure(pending.Intent, e), [], e.ToString()));
        }
    }

    /// <summary>The user said no: drops the pending intent. Null when nothing is waiting.</summary>
    public ActionResult? Reject()
    {
        var pending = TakePending();
        return pending is null ? null : Publish(pending.Intent, ActOutcome.Dropped(ConfirmSay(SayKeys.ConfirmRejected, pending.Intent)), [], "the user said no");
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
        }
        CancelEverything("executor disposed");
        _shutdown.Cancel();
        try
        {
            _worker.Wait(TimeSpan.FromSeconds(1));
        }
        catch (AggregateException)
        {
        }
        _shutdown.Dispose();
        _signal.Dispose();
    }

    private bool IsDisposed
    {
        get { lock (_lock) return _disposed; }
    }

    // ---- Asking ---------------------------------------------------------------------------

    private ActionResult Ask(Intent intent, string reason)
    {
        // The screen the user is asked about: a "yes" must still find that app in front (PreFlight).
        var pending = new PendingConfirm(intent) { AskedOn = CurrentScreen() };
        pending.Timer = _time.CreateTimer(_ => Expire(pending), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        PendingConfirm? replaced;
        lock (_lock)
        {
            replaced = _pending;
            _pending = pending;
        }
        pending.Timer.Change(_options.ConfirmWindow, Timeout.InfiniteTimeSpan);
        if (replaced is not null)
        {
            replaced.Timer?.Dispose();
            Publish(replaced.Intent, ActOutcome.Dropped(), [], "a newer question replaced this one");
        }
        var say = ConfirmSay(SayKeys.ConfirmAsk, intent);
        say.Args["reason"] = reason;
        var outcome = new ActOutcome { Status = ActionStatus.NeedsConfirm, Say = say };
        return Publish(intent, outcome, [], $"gate: ask ({reason}, confidence {intent.Confidence})");
    }

    private void Expire(PendingConfirm pending)
    {
        try
        {
            lock (_lock)
            {
                if (_pending != pending) return;
                _pending = null;
            }
            pending.Timer?.Dispose();
            Publish(pending.Intent, ActOutcome.Dropped(), [], $"no answer within {_options.ConfirmWindow.TotalSeconds:0.#} s");
        }
        catch (Exception)
        {
            // A timer callback must never take the process down.
        }
    }

    private PendingConfirm? TakePending()
    {
        PendingConfirm? pending;
        lock (_lock)
        {
            pending = _pending;
            _pending = null;
        }
        pending?.Timer?.Dispose();
        return pending;
    }

    private static SayMessage ConfirmSay(string key, Intent intent) => Say.Of(key,
        ("action", ContractEnum.ToWire(intent.Action)),
        ("name", NameOf(intent)));

    private static string NameOf(Intent intent) =>
        intent.Target is { Name.Length: > 0 } target ? target.Name
        : intent.Args["app"]?.ToString() is { Length: > 0 } app ? app
        : "";

    // ---- Stop -----------------------------------------------------------------------------

    private ActionResult Stop(Intent stop)
    {
        var count = CancelEverything("cancelled by stop");
        var outcome = ActOutcome.Done(ExecMethod.Internal, Say.Of(SayKeys.Stopped, ("cancelled", count)));
        return Publish(stop, outcome, [], null);
    }

    /// <summary>Cancels the running action, everything queued and the pending question. Returns how many.</summary>
    private int CancelEverything(string why)
    {
        List<Work> queued;
        Work? current;
        PendingConfirm? pending;
        lock (_lock)
        {
            queued = [.. _queue];
            _queue.Clear();
            current = _current;
            pending = _pending;
            _pending = null;
        }

        var count = 0;
        foreach (var work in current is null ? queued : [current, .. queued])
        {
            // Publish first: cancelling the token can finish the running work inline, as plain "cancelled".
            if (Finish(work, ActOutcome.Cancelled(), null, TimeSpan.Zero, TimeSpan.Zero, why)) count++;
            work.Cancel.Cancel();
        }
        if (pending is not null)
        {
            pending.Timer?.Dispose();
            Publish(pending.Intent, ActOutcome.Cancelled(), [], why);
            count++;
        }
        return count;
    }

    // ---- The queue ------------------------------------------------------------------------

    private Task<ActionResult> Enqueue(Intent intent, ScreenSnapshot? askedOn = null)
    {
        var work = new Work(intent) { AskedOn = askedOn };
        lock (_lock)
        {
            if (_disposed) return Task.FromResult(Publish(intent, ActOutcome.Cancelled(), [], "executor disposed"));
            _queue.Enqueue(work);
        }
        _signal.Release();
        return work.Done.Task;
    }

    private async Task WorkLoop()
    {
        while (true)
        {
            try
            {
                await _signal.WaitAsync(_shutdown.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            Work? work;
            lock (_lock)
            {
                if (!_queue.TryDequeue(out work)) continue; // stop already took it
                _current = work;
            }
            try
            {
                await Execute(work).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                Finish(work, Failure(work.Intent, e), null, TimeSpan.Zero, TimeSpan.Zero, e.ToString());
            }
            finally
            {
                lock (_lock)
                {
                    if (_current == work) _current = null;
                }
            }
        }
    }

    private async Task Execute(Work work)
    {
        var intent = work.Intent;
        if (!_handlers.TryGetValue(intent.Action, out var handler))
        {
            Finish(work, ActOutcome.NotSupported(intent.Action), null, TimeSpan.Zero, TimeSpan.Zero, null);
            return;
        }

        var context = new ActContext(intent, CurrentScreen(), _time) { LastTyped = LastTyped, AskedOn = work.AskedOn };
        var start = _time.GetTimestamp();
        ActOutcome outcome;
        string? note = null;
        try
        {
            var task = Task.Run(() => handler.ExecuteAsync(context, work.Cancel.Token), CancellationToken.None);
            outcome = await task.WaitAsync(_options.TimeoutFor(intent), _time, work.Cancel.Token).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            work.Cancel.Cancel(); // ask the handler to give up; it is not waited for
            outcome = TimedOut(context);
            note = $"no result within {_options.TimeoutFor(intent).TotalSeconds:0.#} s";
        }
        catch (OperationCanceledException) when (work.Cancel.IsCancellationRequested)
        {
            outcome = ActOutcome.Cancelled();
        }
        catch (Exception e)
        {
            outcome = Failure(intent, e, context);
            note = e.ToString();
        }

        var total = _time.GetElapsedTime(start);
        var verify = context.VerifyElapsed;
        Finish(work, outcome, context, total - verify, verify, note);
    }

    private ScreenSnapshot? CurrentScreen()
    {
        try
        {
            return _screen.Current;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ---- Results --------------------------------------------------------------------------

    private static ActOutcome TimedOut(ActContext context) => new()
    {
        Status = ActionStatus.Timeout,
        Error = ActionErrors.AppNotResponding,
        Say = Say.App(SayKeys.FailedAppNotResponding, context.AppName),
    };

    private static ActOutcome Failure(Intent intent, Exception e, ActContext? context = null)
    {
        if (e is ActException act)
        {
            var name = context?.TargetName ?? NameOf(intent);
            var say = act.Error switch
            {
                ActionErrors.TargetGone => Say.Name(SayKeys.FailedTargetGone, name),
                ActionErrors.AppNotResponding => Say.App(SayKeys.FailedAppNotResponding, context?.AppName ?? NameOf(intent)),
                _ => Say.Of(SayKeys.FailedError, ("action", ContractEnum.ToWire(intent.Action))),
            };
            return new ActOutcome { Status = act.Status, Error = act.Error, Say = say };
        }
        return ActOutcome.Failed(ActionErrors.Exception, Say.Of(SayKeys.FailedError, ("action", ContractEnum.ToWire(intent.Action))));
    }

    /// <summary>Publishes a queued intent's result once; false if it already had one.</summary>
    private bool Finish(Work work, ActOutcome outcome, ActContext? context, TimeSpan exec, TimeSpan verify, string? note)
    {
        if (Interlocked.Exchange(ref work.Finished, 1) == 1) return false;
        Track(work.Intent, outcome, context);
        var notes = context?.Notes ?? [];
        var result = Publish(work.Intent, outcome, notes, note, exec, verify);
        work.Done.TrySetResult(result);
        return true;
    }

    /// <summary>
    /// Keeps <see cref="LastTyped"/>: set by a finished type_text, kept across what did not act
    /// (settings, not_supported, blocked, already), cleared by anything else that ran, by a
    /// type_text that did not finish (its length is unknown) and by the delete that used it.
    /// </summary>
    private void Track(Intent intent, ActOutcome outcome, ActContext? context)
    {
        TypedRecord? next;
        if (intent.Action == IntentAction.TypeText)
        {
            next = outcome is { Status: ActionStatus.Done, TextLength: > 0 }
                ? new TypedRecord(intent.IntentId, outcome.TextLength.Value, outcome.TypedInto, context?.Screen?.FocusedApp.Process)
                : null;
        }
        else if (intent.Action == IntentAction.Delete && outcome.Status != ActionStatus.NotSupported) next = null;
        else if (InternalHandler.Actions.Contains(intent.Action)
            || outcome.Status is ActionStatus.NotSupported or ActionStatus.Blocked or ActionStatus.Already) return;
        else next = null;
        lock (_lock) _lastTyped = next;
    }

    private ActionResult Publish(Intent intent, ActOutcome outcome, IReadOnlyList<string> notes, string? note,
        TimeSpan exec = default, TimeSpan verify = default)
    {
        var result = new ActionResult
        {
            TMs = SafeNow(),
            IntentId = intent.IntentId,
            UtteranceId = intent.UtteranceId,
            SnapshotId = intent.SnapshotId,
            Action = intent.Action,
            Target = intent.Target,
            Status = outcome.Status,
            Verified = outcome.Verified,
            Method = outcome.Method,
            StateBefore = outcome.StateBefore,
            StateAfter = outcome.StateAfter,
            Error = outcome.Error,
            Sensitive = outcome.Sensitive,
            Say = outcome.Say,
            Undo = outcome.Undo,
            ExecMs = Ms(exec),
            VerifyMs = Ms(verify),
        };

        _journal.Add(result);
        _log?.Write(result, outcome.TextLength, note is null ? notes : [.. notes, note]);
        foreach (var listener in ResultReady?.GetInvocationList() ?? [])
        {
            try
            {
                ((Action<ActionResult>)listener)(result);
            }
            catch (Exception)
            {
                // Block 11's handler must not break Block 10.
            }
        }
        return result;
    }

    private long SafeNow()
    {
        try
        {
            return _clock.NowMs;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private static int Ms(TimeSpan span) => (int)Math.Clamp(Math.Round(span.TotalMilliseconds), 0, int.MaxValue);

    private sealed class Work(Intent intent)
    {
        public Intent Intent { get; } = intent;

        /// <summary>For a confirmed intent: the latest snapshot when Block 9 asked.</summary>
        public ScreenSnapshot? AskedOn { get; init; }

        public CancellationTokenSource Cancel { get; } = new();
        public TaskCompletionSource<ActionResult> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Finished;
    }

    private sealed class PendingConfirm(Intent intent)
    {
        public Intent Intent { get; } = intent;

        /// <summary>The screen model's latest snapshot when the question was asked.</summary>
        public ScreenSnapshot? AskedOn { get; init; }

        public ITimer? Timer { get; set; }
    }
}

/// <summary>
/// Block 11's hint for a command-mode kind none that no SLM pick replaced: "Heard '&lt;words&gt;'.
/// Say 'type that' to type it." Only when Part 2 did not understand the words as a command (no
/// match, a failed check, no control by that name, or 6b found nothing); not for a command
/// contract v1 lacks (needs_v2_action), a model pick below its threshold (silent by design), a
/// recovery with nothing to act on, or a kind none without heard words (fillers only).
/// </summary>
public static class HeardHint
{
    /// <summary>The args.reason values that get the hint.</summary>
    public static IReadOnlySet<string> Reasons { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "no_match", "not_valid_in_state", "not_said_alone", "not_confident", "no_control_match",
        "slm_not_a_command", "slm_unavailable", "slm_invalid",
    };

    public static SayMessage? For(Intent intent)
    {
        if (intent.Kind != IntentKind.None) return null;
        if (intent.Args["reason"] is not JsonValue reason || !reason.TryGetValue<string>(out var why) || !Reasons.Contains(why)) return null;
        if (intent.Args["heard"] is not JsonValue heard || !heard.TryGetValue<string>(out var words) || string.IsNullOrWhiteSpace(words)) return null;
        return Say.Of(SayKeys.HeardTypeThat, ("heard", words));
    }
}
