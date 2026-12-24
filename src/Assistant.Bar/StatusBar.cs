using System.Collections.Concurrent;
using System.Windows.Threading;
using Assistant.Theme;
using VoicePc;
using VoicePc.Feedback;
using VoicePc.Routing;
using VoicePc.Speech;

namespace Assistant.Bar;

/// <summary>What the bar's controls do while voice control runs. They are called away from the bar's thread, so none can hold it up.</summary>
public sealed record BarButtons
{
    /// <summary>The talk key as people write it: "Right Shift".</summary>
    public string TalkKey { get; init; } = "Right Shift";

    /// <summary>The mode follows the text box that has the keyboard.</summary>
    public bool FollowsFocus { get; init; }

    public Action HandsFree { get; init; } = () => { };

    public Action<ControlAction> Mode { get; init; } = _ => { };

    public Action Stop { get; init; } = () => { };

    public Action Undo { get; init; } = () => { };

    /// <summary>Yes or no to the question with this number.</summary>
    public Action<int, bool> Answer { get; init; } = (_, _) => { };

    /// <summary>Type the words that question is about.</summary>
    public Action<int> TypeIt { get; init; } = _ => { };

    /// <summary>Ask that question once more.</summary>
    public Action<int> AskAgain { get; init; } = _ => { };

    /// <summary>What "camera off" does.</summary>
    public Action CameraOff { get; init; } = () => { };

    /// <summary>What can be said in a mode. Called on the bar's thread: a list that is ready.</summary>
    public Func<RecognitionMode, IReadOnlyList<HelpSection>>? Help { get; init; }

    /// <summary>A sound is about to play for this long. False: not now.</summary>
    public Func<TimeSpan, bool> PlaysSound { get; init; } = _ => true;
}

/// <summary>What the user and the app have chosen for the bar.</summary>
public sealed record BarWishes
{
    /// <summary>The app's name, for its windows and messages.</summary>
    public string AppName { get; init; } = "";

    public bool IsShown { get; init; }

    public Appearance Appearance { get; init; }

    /// <summary>Above the taskbar, with its cards above it; otherwise at the top of the screen.</summary>
    public bool AtBottom { get; init; }

    public bool Sounds { get; init; } = true;

    /// <summary>A card of the app's own is there, in the design's pixels: the bar's cards go beside it. Null: none.</summary>
    public System.Windows.Rect? KeepFree { get; init; }

    /// <summary>What was dictated, for the panel; null: the panel is off.</summary>
    public PanelFacts? Words { get; init; }

    /// <summary>What the panel's buttons do.</summary>
    public PanelButtons? WordButtons { get; init; }

    public BarPhase Phase { get; init; }

    /// <summary>The user has pressed "Pause", and not said "go to sleep".</summary>
    public bool PausedByHand { get; init; }

    /// <summary>It is paused until this microphone is there; empty: not for that.</summary>
    public string WaitsFor { get; init; } = "";

    /// <summary>Why voice control has stopped.</summary>
    public string Why { get; init; } = "";
}

/// <summary>
/// The app's status bar, from any thread. It lives as long as the app and stays the same one: hiding it, showing it again or a new start of voice
/// control keep its history. Everything returns at once. The bar runs on its own thread, and when that one hangs or fails there is a new one with
/// the state of the moment; after a few times it gives up and says so (<see cref="Failed"/>).
/// </summary>
public sealed class StatusBar : IAsyncDisposable
{
    /// <summary>New bars in <see cref="Memory"/>, before it gives up.</summary>
    internal const int Tries = 3;

    private static readonly TimeSpan Memory = TimeSpan.FromMinutes(10);

    private readonly Lock _gate = new();
    private readonly ConcurrentQueue<object> _news = new();
    /// <summary>What a new bar has to know: the last connection, and the last word about each thing that lasts.</summary>
    private readonly Dictionary<Type, object> _lasting = [];
    private readonly Queue<long> _failures = new();
    private readonly Timer _watch;
    private InputLevel? _level;
    private BarWishes _wishes;
    private BarThread? _thread;
    private int _woken;
    private bool _ended;

    /// <summary>Starts it. It is on the screen a moment later, when it is wanted there.</summary>
    /// <param name="every">How often the bar's thread is asked whether it is there; it is given up after <see cref="BarThread.Silent"/> times.</param>
    public StatusBar(BarWishes? wishes = null, TimeSpan? every = null)
    {
        _wishes = wishes ?? new BarWishes();
        _thread = new BarThread(this);
        var beat = every ?? TimeSpan.FromSeconds(3);
        _watch = new Timer(_ => Look(), null, beat, beat);
    }

    /// <summary>What the user sees of it. False also when it has given up.</summary>
    public bool IsShown
    {
        get
        {
            lock (_gate) return _wishes.IsShown && _thread is not null;
        }
    }

    /// <summary>The user has pressed its ✕: it has hidden itself.</summary>
    public event Action? HiddenByUser;

    /// <summary>One of its buttons that are not the engine's.</summary>
    public event Action<BarAct>? Pressed;

    /// <summary>Something went wrong in it, for the app's notes.</summary>
    public event Action<string, Exception?>? Trouble;

    /// <summary>It does not come back by itself any more. <see cref="Show"/> tries again.</summary>
    public event Action? Failed;

    /// <summary>What happens, in the partner's events. Never waits; the sound level may be left out when the bar is busy.</summary>
    public void Post(SpeechEvent e)
    {
        switch (e)
        {
            case UtteranceAudio: return;
            case InputLevel level:
                Volatile.Write(ref _level, level);
                break;
            default:
                Tell(e);
                break;
        }
        Wake();
    }

    /// <summary>The engine starts and this is what the buttons do; null: it has stopped, and what it was doing is over.</summary>
    public void Connect(BarButtons? buttons)
    {
        lock (_gate)
        {
            // What the last engine said about itself is not true of the next.
            _lasting.Clear();
        }
        Tell(new Connected(buttons));
        Wake();
    }

    public void Show(bool on)
    {
        lock (_gate)
        {
            if (on && _thread is null && !_ended)
            {
                _failures.Clear();
                _thread = new BarThread(this);
            }
        }
        Change(w => w with { IsShown = on });
    }

    public void Change(Func<BarWishes, BarWishes> change)
    {
        lock (_gate) _wishes = change(_wishes);
        Wake();
    }

    /// <summary>What was heard is gone from it.</summary>
    public void Forget()
    {
        Tell(new Forgotten());
        Wake();
    }

    public async ValueTask DisposeAsync()
    {
        BarThread? thread;
        lock (_gate)
        {
            (_ended, thread, _thread) = (true, _thread, null);
        }
        await _watch.DisposeAsync().ConfigureAwait(false);
        if (thread is not null) await thread.EndAsync().ConfigureAwait(false);
    }

    // ---- For the bar's thread --------------------------------------------------------------------------------

    internal BarWishes Wishes
    {
        get
        {
            lock (_gate) return _wishes;
        }
    }

    /// <summary>What is new, one after another; the sound level last, and only the newest.</summary>
    internal IEnumerable<object> News()
    {
        Volatile.Write(ref _woken, 0);
        while (_news.TryDequeue(out var one)) yield return one;
        if (Interlocked.Exchange(ref _level, null) is { } level) yield return level;
    }

    /// <summary>What a bar has to know that starts now. What nobody has read yet comes after it, and may say some of it once more.</summary>
    internal IReadOnlyList<object> Lasting()
    {
        lock (_gate) return [.. _lasting.Values];
    }

    /// <summary>What was heard, the newest first, for as long as the app is open: another bar goes on with it. Only in memory.</summary>
    internal IReadOnlyList<HeardLine> Lines
    {
        get => Volatile.Read(ref _lines);
        set => Volatile.Write(ref _lines, value);
    }

    private IReadOnlyList<HeardLine> _lines = [];

    internal void OnHidden() => Task.Run(() => HiddenByUser?.Invoke());

    internal void OnPressed(BarAct act) => Task.Run(() => Pressed?.Invoke(act));

    internal void OnButtonFailed(Exception e) => Trouble?.Invoke("A button of the bar", e);

    /// <summary>A thread of the bar has an error that nothing has caught.</summary>
    internal void OnError(BarThread thread, Exception e)
    {
        Trouble?.Invoke("The bar had an error", e);
        Renew(thread);
    }

    // ---- Watching ----------------------------------------------------------------------------------------------

    private void Look()
    {
        BarThread? thread;
        lock (_gate) thread = _thread;
        if (thread is null || thread.IsThere()) return;
        Trouble?.Invoke("The bar did not answer", null);
        Renew(thread);
    }

    private void Renew(BarThread old)
    {
        var givesUp = false;
        lock (_gate)
        {
            if (_thread != old) return;
            var now = Environment.TickCount64;
            while (_failures.TryPeek(out var first) && now - first > Memory.TotalMilliseconds) _failures.Dequeue();
            _failures.Enqueue(now);
            givesUp = _failures.Count > Tries;
            _thread = null;
            if (!givesUp && !_ended) _thread = new BarThread(this);
        }
        old.Abandon();
        if (givesUp) Failed?.Invoke();
    }

    private void Tell(object one)
    {
        lock (_gate)
        {
            if (one is Connected or CaptureStatusChanged or VoicePc.Speech.ActivationChanged or RoutingModeChanged or InFront or CameraIs or NumbersAre or Asks or WordMarks) _lasting[one.GetType()] = one;
            // Nobody reads them: it has given up, or hangs. What lasts is kept above.
            if (_thread is null || _news.Count > 5000) return;
            _news.Enqueue(one);
        }
    }

    private void Wake()
    {
        BarThread? thread;
        lock (_gate) thread = _thread;
        if (thread is not null && Interlocked.Exchange(ref _woken, 1) == 0) thread.Wake();
    }

    /// <summary>For the tests: the bar's own windows and what they show, on its thread.</summary>
    internal T Ask<T>(Func<BarControl, T> look)
    {
        BarThread thread;
        lock (_gate) thread = _thread!;
        return thread.Ask(look);
    }

    internal sealed record Connected(BarButtons? Buttons);

    internal sealed record Forgotten;
}

/// <summary>One thread with a bar on it.</summary>
internal sealed class BarThread
{
    /// <summary>This many times without an answer, one after another, and it hangs. The PC's sleep is not counted: nothing asks then.</summary>
    public const int Silent = 5;

    private readonly StatusBar _bar;
    private readonly TaskCompletionSource<(Dispatcher Thread, BarControl Control)> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _over = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile bool _abandoned;
    private int _unanswered;

    /// <summary>The tests put the bar's thread on a desktop of their own, before there is a window.</summary>
    internal static Action? Before { get; set; }

    public BarThread(StatusBar bar)
    {
        _bar = bar;
        var thread = new Thread(Run) { IsBackground = true, Name = "Status bar" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    public void Wake() => With((thread, control) => thread.InvokeAsync(control.Drain));

    /// <summary>It has answered since the last few times it was asked.</summary>
    public bool IsThere()
    {
        if (_over.Task.IsCompleted) return false;
        if (Interlocked.Increment(ref _unanswered) > Silent) return false;
        With((thread, _) => thread.InvokeAsync(() => Volatile.Write(ref _unanswered, 0)));
        return true;
    }

    /// <summary>Another one takes its place. When it only was slow, it goes by itself as soon as it can.</summary>
    public void Abandon()
    {
        _abandoned = true;
        With((thread, control) =>
        {
            control.Vanish();
            thread.InvokeAsync(control.Close);
        });
    }

    public async Task EndAsync()
    {
        With((thread, control) => thread.InvokeAsync(control.Close));
        // It has a background thread: when it hangs it ends with the program.
        await Task.WhenAny(_over.Task, Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(false);
    }

    public T Ask<T>(Func<BarControl, T> look)
    {
        var (thread, control) = _ready.Task.GetAwaiter().GetResult();
        return thread.Invoke(() => look(control));
    }

    private void With(Action<Dispatcher, BarControl> what) => _ready.Task.ContinueWith(ready =>
    {
        if (ready.IsCompletedSuccessfully && !ready.Result.Thread.HasShutdownStarted) what(ready.Result.Thread, ready.Result.Control);
    }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    private void Run()
    {
        try
        {
            Before?.Invoke();
            var thread = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(thread));
            thread.UnhandledException += (_, e) =>
            {
                e.Handled = true;
                // An error can come again with every picture; the next bar is another chance.
                if (!_abandoned) _bar.OnError(this, e.Exception);
            };
            var control = new BarControl(_bar, () => !_abandoned);
            control.Drain();
            _ready.SetResult((thread, control));
            Dispatcher.Run();
            control.Close();
        }
        catch (Exception e)
        {
            _ready.TrySetCanceled();
            _over.TrySetResult();
            if (!_abandoned) _bar.OnError(this, e);
            return;
        }
        _over.TrySetResult();
    }
}
