using VoicePc.Bar;
using VoicePc.Execution;
using VoicePc.Routing;
using VoicePc.Speech;

namespace Assistant.Voice;

/// <summary>One status bar on the screen. The tests have one that is not.</summary>
internal interface IBarWindow : IAsyncDisposable
{
    /// <summary>Shows one event. Returns at once.</summary>
    void Post(SpeechEvent e);

    /// <summary>Completes when it is gone: the user closed it, or <see cref="IAsyncDisposable.DisposeAsync"/>.</summary>
    Task Closed { get; }
}

/// <summary>The partner's bar.</summary>
internal sealed class BarWindow(FeedbackBar bar) : IBarWindow
{
    public void Post(SpeechEvent e) => bar.Post(e);

    public Task Closed => bar.Closed;

    public ValueTask DisposeAsync() => bar.DisposeAsync();
}

/// <summary>What a <see cref="BarKeeper"/> tells the engine. Called from any thread, never while it holds its lock.</summary>
internal interface IBarOwner
{
    /// <summary>The bar was shown or hidden.</summary>
    void OnBarChanged();

    /// <summary>The user closed it with its ✕.</summary>
    void OnBarClosed();

    /// <summary>It was hidden, and is back because something must be seen.</summary>
    void OnBarCameBack();

    /// <summary>Everything stops: no bar comes back now.</summary>
    bool IsStopping { get; }

    void Print(string line);
}

/// <summary>
/// Shows and hides the status bar while the engine runs (stage 3 of the new UI, 23 Dec 2026). The partner's bar can't be
/// shown again once it is closed, so each time there is a new one. It starts with the state of that moment: this follows the
/// same events as the bar does, also while there is none, and remembers what a new bar has to know.
/// <para>
/// A question must be seen, and so must a warning that something was not done. When one comes while the bar is hidden, the bar
/// comes back with it, and stays.
/// </para>
/// </summary>
internal sealed class BarKeeper : IBarKeeper
{
    private readonly BarFeed _feed;
    private readonly IBarOwner _owner;
    private readonly Func<RoutingModeChanged?, Task<IBarWindow>> _open;
    private readonly Lock _gate = new();
    private readonly Memory _memory = new();
    private IBarWindow? _bar;
    /// <summary>What the bar that is just being opened will be told; null when none is.</summary>
    private List<SpeechEvent>? _forNewBar;
    /// <summary>Opening and closing, one after another.</summary>
    private Task _work = Task.CompletedTask;
    private bool _stopped;

    /// <param name="open">Opens a bar that starts in this mode; null: none is known yet.</param>
    public BarKeeper(BarFeed feed, IBarOwner owner, Func<RoutingModeChanged?, Task<IBarWindow>> open)
    {
        (_feed, _owner, _open) = (feed, owner, open);
        _feed.Published += OnEvent;
    }

    /// <summary>It is on the screen, or about to be.</summary>
    public bool IsShown
    {
        get
        {
            lock (_gate) return _bar is not null || _forNewBar is not null;
        }
    }

    /// <summary>Opens a bar when there is none; done when it is on the screen.</summary>
    public Task ShowAsync()
    {
        Task opened;
        lock (_gate)
        {
            if (_stopped || _bar is not null || _forNewBar is not null) return _work;
            opened = Open();
        }
        _owner.OnBarChanged();
        return opened;
    }

    /// <summary>Takes the bar away. Returns at once: nothing goes to it any more.</summary>
    public void Hide()
    {
        lock (_gate)
        {
            if (_bar is null && _forNewBar is null) return;
            _forNewBar = null; // the one that is being opened finds out when it is there
            if (_bar is { } bar) _work = After(_work, () => bar.DisposeAsync().AsTask());
            _bar = null;
        }
        _owner.OnBarChanged();
    }

    // His bar reads that only when it opens.
    public void OnSounds() => Renew();

    /// <summary>Puts another bar in place of the one that is shown, with the state of this moment: some of its options are only read when it opens.</summary>
    public void Renew()
    {
        lock (_gate)
        {
            if (_stopped || (_bar is null && _forNewBar is null)) return;
            if (_bar is { } bar) _work = After(_work, () => bar.DisposeAsync().AsTask());
            _bar = null;
            Open();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _feed.Published -= OnEvent;
        Hide();
        Task work;
        lock (_gate)
        {
            _stopped = true;
            work = _work;
        }
        await work.ConfigureAwait(false);
    }

    /// <summary>Something the user has to know now: a question, a warning, or a command that did not work. Not words that were only not caught.</summary>
    internal static bool MustBeSeen(SpeechEvent e) => e switch
    {
        UserNotice { Kind: NoticeKind.Question or NoticeKind.Warning or NoticeKind.Error } => true,
        PlanFinished { Outcome: PlanOutcome.Failed, Message: not BarFeed.NotCaught } => true,
        RecognitionError => true,
        _ => false,
    };

    // The feed waits for this, so it only passes the event on.
    private void OnEvent(SpeechEvent e)
    {
        var cameBack = false;
        lock (_gate)
        {
            if (_bar is null && _forNewBar is null && !_stopped && MustBeSeen(e) && !_owner.IsStopping)
            {
                Open();
                cameBack = true;
            }
            if (_bar is not null) _bar.Post(e);
            else if (e is not InputLevel) _forNewBar?.Add(e);
            _memory.Take(e);
        }
        if (cameBack) _owner.OnBarCameBack();
    }

    /// <summary>Under the lock.</summary>
    private Task Open()
    {
        var events = _forNewBar = _memory.Events();
        var mode = _memory.Mode;
        return _work = After(_work, () => OpenAsync(events, mode));
    }

    private async Task OpenAsync(List<SpeechEvent> events, RoutingModeChanged? mode)
    {
        IBarWindow bar;
        try
        {
            bar = await _open(mode).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            _owner.Print($"  Block 11: the bar did not open ({e.GetType().Name}: {e.Message}); carrying on without it.");
            lock (_gate)
            {
                if (_forNewBar == events) _forNewBar = null;
            }
            _owner.OnBarChanged();
            return;
        }
        bool wanted;
        lock (_gate)
        {
            wanted = _forNewBar == events;
            if (wanted)
            {
                foreach (var e in events)
                    if (AsOfNow(e) is { } now) bar.Post(now);
                (_bar, _forNewBar) = (bar, null);
            }
        }
        if (wanted) _ = bar.Closed.ContinueWith(_ => OnClosed(bar), TaskScheduler.Default);
        else await bar.DisposeAsync().ConfigureAwait(false); // hidden before it was there
    }

    private void OnClosed(IBarWindow bar)
    {
        lock (_gate)
        {
            if (_bar != bar) return; // hidden by us
            _bar = null;
        }
        _owner.OnBarClosed();
        _owner.OnBarChanged();
    }

    /// <summary>An event that a bar gets later than it happened: what has a time of its own has less of it left, or none (null).</summary>
    private static SpeechEvent? AsOfNow(SpeechEvent e)
    {
        if (e is not UserNotice { Duration: { } whole } notice) return e;
        var left = whole - (global::VoicePc.MonoClock.Now - notice.Time);
        return left > TimeSpan.Zero ? notice with { Duration = left } : null;
    }

    private static Task After(Task before, Func<Task> work) => Task.Run(async () =>
    {
        await before.ConfigureAwait(false);
        await work().ConfigureAwait(false);
    });

    /// <summary>
    /// What a new bar has to be told, as the last events that said so: the microphone, the talk key and hands-free, the mode, who
    /// is speaking, what is being done, and the question that waits for an answer. Not what was said before.
    /// </summary>
    private sealed class Memory
    {
        private CaptureStatusChanged? _microphone;
        private ActivationChanged? _talkKey;
        private UtteranceStarted? _speaking;
        private UserNotice? _question;
        private readonly SortedDictionary<long, List<SpeechEvent>> _plans = [];

        public RoutingModeChanged? Mode { get; private set; }

        public void Take(SpeechEvent e)
        {
            switch (e)
            {
                case CaptureStatusChanged microphone: _microphone = microphone; break;
                case ActivationChanged talkKey: _talkKey = talkKey; break;
                case RoutingModeChanged mode: Mode = mode; break;
                case UtteranceStarted speaking: _speaking = speaking; break;
                case UtteranceEnded ended when ended.Segment.Id == _speaking?.UtteranceId: _speaking = null; break;
                case UserNotice { Kind: NoticeKind.Question } question: _question = question; break;
                case PlanQueued plan: _plans[plan.PlanId] = [plan]; break;
                case StepStarted step when _plans.TryGetValue(step.PlanId, out var started): started.Add(step); break;
                case StepFinished step when _plans.TryGetValue(step.PlanId, out var finished): finished.Add(step); break;
                case PlanFinished plan when _plans.Remove(plan.PlanId, out var done):
                    // Answered, or its time was over.
                    if (_question?.UtteranceId == ((PlanQueued)done[0]).UtteranceId) _question = null;
                    break;
            }
        }

        public List<SpeechEvent> Events() =>
            [.. ((SpeechEvent?[])[_microphone, _talkKey, Mode, _speaking]).OfType<SpeechEvent>(), .. _plans.Values.SelectMany(p => p), .. _question is null ? [] : (SpeechEvent[])[_question]];
    }
}
