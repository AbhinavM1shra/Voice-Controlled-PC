using System.Globalization;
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
    private readonly HashSet<int> _approvedPlans = [];
    private TypedRecord? _lastTyped;
    private TypedRecord? _goesOnAfter;
    private OwnChange? _lastChange;
    private (int UtteranceId, FocusedApp App)? _broughtUp;
    private int? _actedIn; // the last utterance that did something other than type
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
            // 17 Dec 2026 (live run): a repaired plan starts at step 1 again, and asked a second time after its yes.
            if (PlanOf(intent) is { } plan && (plan.Step > 1 || Approved(plan.Id))) return PlanFollower(intent, plan);
            var verdict = _gate.Judge(intent);
            switch (verdict.Decision)
            {
                case GateDecision.Drop:
                    return Task.FromResult(Publish(intent, ActOutcome.Dropped(HeardHint.ForDrop(intent, verdict.Reason)), [], string.Create(CultureInfo.InvariantCulture, $"gate: dropped ({verdict.Reason}: kind {ContractEnum.ToWire(intent.Kind)}, confidence {intent.Confidence})")));
                case GateDecision.Ask:
                    return Task.FromResult(Ask(intent, verdict.Reason ?? GateReasons.Confidence));
            }
            if (intent.Action != IntentAction.Stop) DropOlderQuestion(intent);
            return intent.Action == IntentAction.Stop ? Task.FromResult(Stop(intent)) : Enqueue(intent);
        }
        catch (Exception e)
        {
            return Task.FromResult(Publish(intent, Failure(intent, e), [], e.ToString()));
        }
    }

    /// <summary>
    /// 14 Dec 2026 live run: "open calculator?" was asked, then a plan for Chrome ran, then the
    /// "yes" opened Calculator between the plan's steps, and Ctrl+T went to Calculator. A question
    /// from an earlier utterance is dropped when something new runs: the yes must never land on a
    /// screen the person has since moved on from. The same utterance's later parts keep it.
    /// </summary>
    private void DropOlderQuestion(Intent intent)
    {
        PendingConfirm? stale;
        lock (_lock)
        {
            stale = _pending is { } p && p.Intent.UtteranceId != intent.UtteranceId && Clear(intent) ? p : null;
            if (stale is not null) _pending = null;
        }
        if (stale is null) return;
        stale.Timer?.Dispose();
        Publish(stale.Intent, ActOutcome.Dropped(), [], "a newer command ran, so this question was dropped");
        SkipFollowers(stale.Followers, "a newer command ran before the plan's question was answered");
    }

    /// <summary>The user said yes: runs the pending intent. Null when nothing is waiting (or it expired).</summary>
    public Task<ActionResult>? Confirm()
    {
        var pending = TakePending();
        if (pending is null) return null;
        try
        {
            if (pending.Intent.Action == IntentAction.Stop) return Task.FromResult(Stop(pending.Intent));
            if (pending.PlanId is { } planId)
            {
                lock (_lock)
                {
                    if (_approvedPlans.Count > 64) _approvedPlans.Clear();
                    _approvedPlans.Add(planId);
                }
            }
            var first = Enqueue(pending.Intent, pending.AskedOn);
            ContinuePlan(pending.Followers, pending.AskedOn);
            return first;
        }
        catch (Exception e)
        {
            return Task.FromResult(Publish(pending.Intent, Failure(pending.Intent, e), [], e.ToString()));
        }
    }

    /// <summary>
    /// 17 Dec 2026 (live run 14:59): a yes heard 8 s into the question was too unclear to take; "say it again" left
    /// 1.5 s, and the repeat came after the question had gone. The question waiting gets its whole time again.
    /// </summary>
    public bool AskAgain()
    {
        lock (_lock)
        {
            if (_pending is not { Timer: { } timer }) return false;
            timer.Change(_options.ConfirmWindow, Timeout.InfiniteTimeSpan);
            return true;
        }
    }

    /// <summary>The user said no: drops the pending intent. Null when nothing is waiting.</summary>
    public ActionResult? Reject()
    {
        var pending = TakePending();
        if (pending is null) return null;
        var rejected = Publish(pending.Intent, ActOutcome.Dropped(ConfirmSay(SayKeys.ConfirmRejected, pending.Intent)), [], "the user said no");
        SkipFollowers(pending.Followers, "the user said no to the plan");
        return rejected;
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

    /// <summary>
    /// 14 Dec 2026 live run: a question was asked, and 2 s later one word from the room (a near-match
    /// guess) asked its own and the first was gone. A waiting question from an earlier utterance gives
    /// way only to a clear command: at Block 9's run confidence or more, and no near-match guess.
    /// </summary>
    private bool Clear(Intent intent) =>
        intent.Kind == IntentKind.Command
        && intent.Confidence >= _gate.Options.RunAt - 1e-9
        && intent.Args[SafetyGate.NearHeardArg] is null;

    private ActionResult Ask(Intent intent, string reason)
    {
        PendingConfirm? waiting;
        lock (_lock) waiting = _pending;
        if (waiting is not null && waiting.Intent.UtteranceId != intent.UtteranceId && !Clear(intent))
        {
            // The new words are unsure: the question already waiting stays, and these are let go.
            return Publish(intent, ActOutcome.Dropped(), [], $"a question is already waiting (intent {waiting.Intent.IntentId}); these unsure words do not replace it");
        }
        // The screen the user is asked about: a "yes" must still find that app in front (PreFlight).
        var pending = new PendingConfirm(intent) { AskedOn = CurrentScreen(), PlanId = PlanOf(intent)?.Id };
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
            SkipFollowers(replaced.Followers, "a newer question replaced the plan's");
        }
        var say = ConfirmSay(SayKeys.ConfirmAsk, intent);
        say.Args["reason"] = reason;
        if (PlanOf(intent) is { Step: 1 } whole) say.Args["plan_steps"] = whole.Steps; // one question for the whole plan
        else if (PlanOf(intent) is { } part) say.Args["plan_from"] = part.Step; // Phase 4: one question for the rest, from the first risky step
        var outcome = new ActOutcome { Status = ActionStatus.NeedsConfirm, Say = say };
        return Publish(intent, outcome, [], string.Create(CultureInfo.InvariantCulture, $"gate: ask ({reason}, confidence {intent.Confidence})"));
    }

    private void Expire(PendingConfirm pending)
    {
        try
        {
            var answering = _options.Answering?.Invoke() == true;
            lock (_lock)
            {
                if (_pending != pending) return;
                if (answering && pending.Extended < _options.ConfirmExtensions)
                {
                    pending.Extended++;
                    pending.Timer?.Change(_options.ConfirmExtension, Timeout.InfiniteTimeSpan);
                    return;
                }
                _pending = null;
            }
            pending.Timer?.Dispose();
            Publish(pending.Intent, ActOutcome.Dropped(), [], string.Create(CultureInfo.InvariantCulture, $"no answer within {_options.ConfirmWindow.TotalSeconds:0.#} s"));
            SkipFollowers(pending.Followers, "no answer to the plan's question");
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

    // ---- 6b plans (issue 7): one question, then each step through its own risk rules ------

    /// <summary>The plan <paramref name="planId"/> was said yes to.</summary>
    private bool Approved(int planId)
    {
        lock (_lock) return _approvedPlans.Contains(planId);
    }

    /// <summary>A step of a 6b plan: args plan_id, plan_step (1-based), plan_steps.</summary>
    private readonly record struct PlanStep(int Id, int Step, int Steps);

    private static PlanStep? PlanOf(Intent intent) =>
        Int(intent.Args["plan_id"]) is { } id && Int(intent.Args["plan_step"]) is { } step && Int(intent.Args["plan_steps"]) is { } steps
            ? new PlanStep(id, step, steps)
            : null;

    private static int? Int(System.Text.Json.Nodes.JsonNode? node) =>
        node is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<int>(out var i) ? i : null;

    /// <summary>
    /// A later step of a plan: it waits for the answer to the plan's question (asked on step 1),
    /// goes through the approved-step rules if the plan was already approved, and is skipped if
    /// the plan's question is gone (no, no answer, dropped, stopped).
    /// </summary>
    private Task<ActionResult> PlanFollower(Intent intent, PlanStep plan)
    {
        bool held, approved;
        lock (_lock)
        {
            held = _pending is { } p && p.PlanId == plan.Id;
            if (held) _pending!.Followers.Add(intent);
            approved = !held && _approvedPlans.Contains(plan.Id);
        }
        if (held)
        {
            return Task.FromResult(Publish(intent, new ActOutcome { Status = ActionStatus.NeedsConfirm, Say = PlanSay(SayKeys.ConfirmPlanStep, intent, plan) }, [],
                $"gate: waits for the plan's question (step {plan.Step} of {plan.Steps})"));
        }
        if (!approved && SafetyGate.IsSlm(intent))
        {
            // Phase 4: nothing was asked yet, since the steps before were safe; this
            // one runs if it is safe too, else asks once (its read-back holds the rest of the plan).
            var own = _gate.Judge(intent);
            return own.Decision switch
            {
                GateDecision.Run => Enqueue(intent),
                GateDecision.Ask => Task.FromResult(Ask(intent, own.Reason ?? GateReasons.Confidence)),
                _ => Task.FromResult(Publish(intent, ActOutcome.Dropped(), [], $"gate: dropped ({own.Reason})")),
            };
        }
        if (!approved) return Task.FromResult(Publish(intent, ActOutcome.Dropped(PlanSay(SayKeys.PlanStepSkipped, intent, plan)), [], "an earlier step of this plan did not run"));
        var verdict = _gate.JudgeApprovedStep(intent);
        return verdict.Decision switch
        {
            GateDecision.Run => Enqueue(intent),
            GateDecision.Ask => Task.FromResult(Ask(intent, verdict.Reason ?? GateReasons.Confidence)),
            _ => Task.FromResult(Publish(intent, ActOutcome.Dropped(), [], $"gate: dropped ({verdict.Reason})")),
        };
    }

    /// <summary>After a yes: each later step in order runs, asks (its own risk; the rest wait for that answer), or is dropped with the rest.</summary>
    private void ContinuePlan(IReadOnlyList<Intent> followers, ScreenSnapshot? askedOn)
    {
        for (var i = 0; i < followers.Count; i++)
        {
            var step = followers[i];
            var verdict = _gate.JudgeApprovedStep(step);
            switch (verdict.Decision)
            {
                case GateDecision.Run:
                    _ = Enqueue(step, askedOn);
                    continue;
                case GateDecision.Ask:
                    Ask(step, verdict.Reason ?? GateReasons.Confidence);
                    lock (_lock)
                    {
                        if (_pending?.Intent == step) _pending.Followers.AddRange(followers.Skip(i + 1));
                    }
                    return;
                default:
                    Publish(step, ActOutcome.Dropped(), [], $"gate: dropped ({verdict.Reason})");
                    SkipFollowers([.. followers.Skip(i + 1)], "an earlier step of this plan was dropped");
                    return;
            }
        }
    }

    private void SkipFollowers(IReadOnlyList<Intent> followers, string why)
    {
        foreach (var f in followers)
        {
            var plan = PlanOf(f);
            Publish(f, ActOutcome.Dropped(plan is { } p ? PlanSay(SayKeys.PlanStepSkipped, f, p) : null), [], why);
        }
    }

    private static SayMessage PlanSay(string key, Intent intent, PlanStep plan)
    {
        var say = ConfirmSay(key, intent);
        say.Args["step"] = plan.Step;
        say.Args["of"] = plan.Steps;
        return say;
    }

    // ---- Stop -----------------------------------------------------------------------------

    /// <inheritdoc/>
    public bool HasActed
    {
        get
        {
            lock (_lock) return _current is { Context.Acted: not null } && _queue.Count == 0 && _pending is null;
        }
    }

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
            // What has been done already can't be stopped any more, and to say that it was would not be true.
            if (Volatile.Read(ref work.Context) is { Acted: { } acted } context) Finish(work, acted, context, TimeSpan.Zero, TimeSpan.Zero, "stopped when it was done already");
            else if (Finish(work, ActOutcome.Cancelled(), null, TimeSpan.Zero, TimeSpan.Zero, why)) count++;
            work.Cancel.Cancel();
        }
        if (pending is not null)
        {
            pending.Timer?.Dispose();
            Publish(pending.Intent, ActOutcome.Cancelled(), [], why);
            count++;
            foreach (var follower in pending.Followers)
            {
                Publish(follower, ActOutcome.Cancelled(), [], why);
                count++;
            }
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

        var screen = CurrentScreen();
        var context = new ActContext(intent, screen, _time)
        {
            LastTyped = LastTyped,
            GoesOnAfter = Volatile.Read(ref _goesOnAfter),
            LastChange = Volatile.Read(ref _lastChange),
            AskedOn = work.AskedOn,
            ExpectedApp = ExpectedApp(intent, screen, work.AskedOn),
            TargetControl = TargetControl(intent, screen, work.AskedOn, out var targetWindow),
            TargetWindowRect = targetWindow,
            StartWindow = StartWindow(intent),
        };
        Volatile.Write(ref work.Context, context);
        var start = _time.GetTimestamp();
        ActOutcome outcome;
        string? note = null;
        try
        {
            var task = Task.Run(() => handler.ExecuteAsync(context, work.Cancel.Token), CancellationToken.None);
            outcome = await task.WaitAsync(_options.TimeoutFor(intent, context.LastTyped), _time, work.Cancel.Token).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            work.Cancel.Cancel(); // ask the handler to give up; it is not waited for
            outcome = TimedOut(context);
            note = string.Create(CultureInfo.InvariantCulture, $"no result within {_options.TimeoutFor(intent, context.LastTyped).TotalSeconds:0.#} s");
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

        if (context.InFront is { } inFront && intent.Source != IntentSource.VisionGesture)
        {
            lock (_lock) _broughtUp = (intent.UtteranceId, inFront);
        }
        var total = _time.GetElapsedTime(start);
        var verify = context.VerifyElapsed;
        Finish(work, outcome, context, total - verify, verify, note);
    }

    /// <summary>
    /// The app that must be in front for an intent (PreFlight's focus_changed): the one an earlier
    /// step of the same utterance brought to the front ("switch to word and select all"), else the
    /// app of the snapshot the intent was made from, which the screen model still knows after newer
    /// reads (the focus moved while the intent waited in the queue, or the next utterance started),
    /// else the app of the screen Block 9 asked on. Null when none is known (no screen
    /// model, or the snapshot was forgotten): the check is skipped and logged.
    /// A gesture is no step of an utterance, though it carries the last one's id (22 Dec 2026: after "open VS Code"
    /// every gesture in another app was blocked until the next words): only its own snapshot counts.
    /// </summary>
    private FocusedApp? ExpectedApp(Intent intent, ScreenSnapshot? latest, ScreenSnapshot? askedOn)
    {
        lock (_lock)
        {
            if (_broughtUp is { } up && up.UtteranceId == intent.UtteranceId && intent.Source != IntentSource.VisionGesture) return up.App;
        }
        var own = latest is not null && latest.SnapshotId == intent.SnapshotId ? latest : FindSnapshot(intent.SnapshotId);
        if (own is not null) return own.FocusedApp;
        return askedOn is { FocusedApp.Process.Length: > 0 } ? askedOn.FocusedApp : null;
    }

    private nint StartWindow(Intent intent)
    {
        if (intent.Action != IntentAction.TypeText || _options.WindowOf is not { } windowOf) return 0;
        lock (_lock)
        {
            if (_actedIn == intent.UtteranceId) return 0; // "new window, then type hello": the new one is meant
        }
        try
        {
            return windowOf(intent.SnapshotId);
        }
        catch (Exception)
        {
            return 0;
        }
    }

    /// <summary>Week 2: the target control in the snapshot the intent was made from (same id and name), or null.</summary>
    private ControlInfo? TargetControl(Intent intent, ScreenSnapshot? latest, ScreenSnapshot? askedOn, out IReadOnlyList<int>? windowRect)
    {
        windowRect = null;
        if (intent.Target is not { ControlId: { Length: > 0 } id } target) return null;
        // With a question in between, so many others can have been read that its own is forgotten; of several "Delete" the right one must be pressed all the same.
        var own = latest is not null && latest.SnapshotId == intent.SnapshotId ? latest : FindSnapshot(intent.SnapshotId) ?? (askedOn?.SnapshotId == intent.SnapshotId ? askedOn : null);
        var control = own?.Controls.FirstOrDefault(c => c.Id == id && c.Name == target.Name);
        if (control is not null) windowRect = own!.Controls.FirstOrDefault(c => c.Id == "c1" && c.ControlType == "Window")?.Rect;
        return control;
    }

    private ScreenSnapshot? FindSnapshot(int snapshotId)
    {
        try
        {
            return _screen.Find(snapshotId);
        }
        catch (Exception)
        {
            return null;
        }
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
        KeepChange(intent, outcome, context);
        // A type_text that changed a word of an earlier dictation says itself what that one is now.
        if (intent.Action == IntentAction.TypeText && context is { TypedAfterSet: true } && outcome.Status == ActionStatus.Done)
        {
            lock (_lock) _lastTyped = context.TypedAfter;
            return;
        }
        if (intent.Action != IntentAction.TypeText && !InternalHandler.Actions.Contains(intent.Action) && outcome.Status == ActionStatus.Done)
        {
            lock (_lock) _actedIn = intent.UtteranceId;
        }
        if (intent.Action == IntentAction.TypeText)
        {
            // Also after a failed check: "scratch that" takes away what stands there, which it looks at itself (27 Dec 2026).
            next = outcome is { Status: ActionStatus.Done, TextLength: > 0 } or { Status: ActionStatus.Failed, TextLength: > 0, TypedText: not null }
                ? new TypedRecord(intent.IntentId, outcome.TextLength.Value, outcome.TypedInto, context?.Screen?.FocusedApp.Process)
                {
                    Text = outcome.TypedText,
                    LeadingSpaces = outcome.LeadingSpaces,
                    LastChar = outcome.LastChar,
                    CharBefore = outcome.CharBefore,
                }
                : null;
        }
        else if (context is { TypedAfterSet: true }) next = context.TypedAfter; // format: "bold that" keeps it
        else if (intent.Action == IntentAction.Delete && outcome.Status is not (ActionStatus.NotSupported or ActionStatus.Blocked)) next = null;
        else if (InternalHandler.Actions.Contains(intent.Action)
            || outcome.Status is ActionStatus.NotSupported or ActionStatus.Blocked or ActionStatus.Already) return;
        else next = null;
        lock (_lock)
        {
            // All of the last dictation is gone: what comes next goes on after the one before it (24 Dec 2026: "on Friday.Our new office").
            if (intent.Action != IntentAction.Delete || outcome.Status == ActionStatus.Done || _lastTyped is not null)
                _goesOnAfter = intent.Action is IntentAction.Delete or IntentAction.Undo && outcome.Say?.Key == SayKeys.DeletedDictation && _lastTyped is { CharBefore: { } before } gone && outcome.TextLength == gone.Chars
                    ? new TypedRecord(0, 0, gone.Element, gone.Process) { LastChar = before } : null;
            _lastTyped = next;
        }
    }

    /// <summary>
    /// Keeps <see cref="OwnChange"/>: what a handler says it has changed, or the text that was typed. Whatever else ran ends it, because then something else can
    /// be what Ctrl+Z takes back. What did not act, and settings, leave it as it is.
    /// </summary>
    private void KeepChange(Intent intent, ActOutcome outcome, ActContext? context)
    {
        if (InternalHandler.Actions.Contains(intent.Action) || outcome.Status is ActionStatus.NotSupported or ActionStatus.Blocked or ActionStatus.Already) return;
        OwnChange? change = null;
        if (outcome.Status == ActionStatus.Done)
        {
            change = context?.Change;
            // Not a changed word on the panel: that one has an "Undo" of its own.
            if (change is null && intent.Action == IntentAction.TypeText && context is not { TypedAfterSet: true } && outcome is { TextLength: > 0, TypedText: { } text })
                change = new OwnChange(outcome.TypedInto) { Typed = new TypedRecord(intent.IntentId, outcome.TextLength.Value, outcome.TypedInto, null) { Text = text } };
        }
        else if (intent.Action == IntentAction.TypeText && outcome is { Status: ActionStatus.Failed, TextLength: > 0, TypedText: { } wrong })
        {
            change = new OwnChange(outcome.TypedInto) { Typed = new TypedRecord(intent.IntentId, outcome.TextLength.Value, outcome.TypedInto, null) { Text = wrong } };
        }
        Volatile.Write(ref _lastChange, change);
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

        /// <summary>Once it runs.</summary>
        public ActContext? Context;
    }

    private sealed class PendingConfirm(Intent intent)
    {
        public Intent Intent { get; } = intent;

        /// <summary>The screen model's latest snapshot when the question was asked.</summary>
        public ScreenSnapshot? AskedOn { get; init; }

        public ITimer? Timer { get; set; }

        /// <summary>How often it waited longer because somebody was speaking (<see cref="ExecutorOptions.Answering"/>).</summary>
        public int Extended { get; set; }

        /// <summary>The 6b plan this question is for (its first step's intent_id), or null.</summary>
        public int? PlanId { get; init; }

        /// <summary>Later steps of that plan, in order: they run, ask or drop after a yes.</summary>
        public List<Intent> Followers { get; } = [];
    }
}

/// <summary>
/// Block 11's hint for a command-mode kind none that no SLM pick replaced: "Heard '&lt;words&gt;'.
/// Say 'type that' to type it." Only when Part 2 did not understand the words as a command (no
/// match, a failed check, no control by that name, or 6b found nothing); not for a command
/// contract v1 lacks (needs_v2_action: since 10 Dec that says failed.not_supported_yet, or
/// help.shown for "what can I say"), a model pick below its threshold (silent by design), a
/// recovery with nothing to act on, or a kind none without heard words (fillers only).
/// </summary>
public static class HeardHint
{
    /// <summary>The args.reason values that get the hint.</summary>
    public static IReadOnlySet<string> Reasons { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "no_match", "not_valid_in_state", "not_said_alone", "not_confident", "no_control_match",
        "slm_not_a_command", "slm_unavailable", "slm_invalid",
        "unsure", // a longer dictation heard too unsure to type (14 Dec 2026)
    };

    /// <summary>
    /// What Block 9's drop says (practice-run gap 3, 10 Dec 2026): a command below the ask band says
    /// failed.not_caught ("Didn't catch that"); kind none gets <see cref="For"/>.
    /// </summary>
    public static SayMessage? ForDrop(Intent intent, string? gateReason) =>
        intent.Kind == IntentKind.Command && gateReason == GateReasons.LowConfidence ? Say.Of(SayKeys.FailedNotCaught) : For(intent);

    public static SayMessage? For(Intent intent)
    {
        if (intent.Kind != IntentKind.None) return null;
        // A command contract v1 lacks (practice-run gap 1, 10 Dec 2026): "what can I say" opens the
        // bar's help; the rest say "not supported yet" instead of nothing.
        if (intent.Args["reason"] is JsonValue v2 && v2.TryGetValue<string>(out var v2Reason) && v2Reason == "needs_v2_action")
        {
            var wanted = intent.Args["v2_action"] is JsonValue a && a.TryGetValue<string>(out var name) ? name : "";
            return wanted == "show_help" ? Say.Of(SayKeys.HelpShown) : Say.Of(SayKeys.FailedNotSupportedYet, ("action", wanted));
        }
        // "click 9" with no 9 on screen (2026-12-09, review issue 5): say so rather than nothing.
        if (intent.Args["reason"]?.GetValueKind() == System.Text.Json.JsonValueKind.String
            && intent.Args["reason"]!.GetValue<string>() == "no_such_number"
            && intent.Args["number"] is JsonValue number && number.TryGetValue<int>(out var n))
        {
            return Say.Of(SayKeys.FailedNoSuchNumber, ("number", n));
        }
        // "scratch that" with nothing to scratch (2026-12-09, review issue 6): say so rather than nothing.
        if (intent.Args["reason"] is JsonValue r && r.TryGetValue<string>(out var reasonText) && reasonText == "no_dictation")
            return Say.Of(SayKeys.FailedNoDictation);
        if (intent.Args["reason"] is not JsonValue reason || !reason.TryGetValue<string>(out var why) || !Reasons.Contains(why)) return null;
        if (intent.Args["heard"] is not JsonValue heard || !heard.TryGetValue<string>(out var words) || string.IsNullOrWhiteSpace(words)) return null;
        return Say.Of(SayKeys.HeardTypeThat, ("heard", words));
    }
}
