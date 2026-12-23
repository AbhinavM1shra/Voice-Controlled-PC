using Assistant.Voice;

namespace Assistant.App.Engine;

/// <summary>
/// The real engine behind the windows, and the only place in the app that uses it. Whatever is asked of the engine is done
/// on other threads, one thing after another, so a window never waits for it.
/// </summary>
internal sealed class RealVoice : IVoice
{
    /// <summary>What the engine prints holds spoken words: this many lines stay in memory, and none goes to a file.</summary>
    public const int LinesKept = 500;

    /// <summary>Why it can't start next to the voice console.</summary>
    private const string ConsoleRuns = "The voice console is running. It uses the talk key too, so only one of the two can run. Close the console, and then try again.";

    private readonly Func<Action<string>, VoiceEngine> _make;
    private readonly EngineTurn? _turn;
    private readonly Lock _gate = new();
    private readonly Queue<string> _lines = new();
    private VoiceEngine _engine;
    private Task _work = Task.CompletedTask;
    private bool _stopping;

    /// <param name="make">Makes an engine that prints to what it is given. An engine starts once, so each start needs a new one.</param>
    /// <param name="turn">Keeps it apart from the voice console, and from a copy of the app that is still stopping. Null in tests.</param>
    public RealVoice(Func<Action<string>, VoiceEngine> make, EngineTurn? turn = null)
    {
        (_make, _turn) = (make, turn);
        // From now on, so that a console that starts now finds it.
        _turn?.Take();
        _engine = make(Keep);
        Now = Look(_engine);
    }

    /// <param name="act">False: it understands and shows what it would do, and does nothing.</param>
    /// <param name="startModelServer">False: longer requests only work when their model already runs.</param>
    public static RealVoice Create(bool act, bool startModelServer) =>
        new(print => new VoiceEngine(new VoiceOptions { Act = act, StartSlm = startModelServer }, new EngineHost { Print = print }), new EngineTurn(EngineProgram.App));

    /// <summary>Why it is of no use to open the app now; null when it can start.</summary>
    public string? WhyNot => _turn is { OtherRuns: true } ? ConsoleRuns : null;

    public VoiceNow Now { get; private set; }

    public event Action? Changed;

    /// <summary>The engine's last lines, the oldest first.</summary>
    public IReadOnlyList<string> Lines
    {
        get
        {
            lock (_lines) return [.. _lines];
        }
    }

    public void Start() => Do(StartAsync);

    public void TryAgain() => Do(async () =>
    {
        lock (_gate)
        {
            if (_stopping || Now.State != VoiceState.Failed) return; // pressed twice
            _engine = _make(Keep);
        }
        await StartAsync().ConfigureAwait(false);
    });

    public void Pause(bool on) => Do(() =>
    {
        _engine.SetPaused(on);
        return Task.CompletedTask;
    });

    public void ShowBar(bool on) => Do(() =>
    {
        _engine.ShowBar(on);
        return Task.CompletedTask;
    });

    public IReadOnlyList<SayGroup> WhatCanISay() => [.. _engine.WhatCanISay().Select(g => new SayGroup(g.Title, [.. g.Items.Select(i => new SayItem(i.Words, i.Note))]))];

    public bool IsPretend => false;

    public Task StopAsync()
    {
        lock (_gate)
        {
            _stopping = true;
            var work = _work;
            return Task.Run(async () =>
            {
                // It goes from the screen now, and not when its turn comes in the order of the stop.
                _engine.ShowBar(false);
                // Before the work that waits its turn: a start that runs ends early this way.
                await _engine.DisposeAsync().ConfigureAwait(false);
                await work.ConfigureAwait(false);
                await _engine.DisposeAsync().ConfigureAwait(false);
                _turn?.Dispose();
            });
        }
    }

    private async Task StartAsync()
    {
        var engine = _engine;
        engine.Changed += () => Update(engine);
        Update(engine);
        if (!await IsMyTurnAsync(engine).ConfigureAwait(false)) return;
        try
        {
            await engine.StartAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The engine has said why (Problem), and has stopped whatever it had started.
        }
    }

    private async Task<bool> IsMyTurnAsync(VoiceEngine engine)
    {
        while (_turn is not null && !_turn.Take())
        {
            if (_turn.OtherRuns)
            {
                lock (_gate) Now = new VoiceNow(VoiceState.Failed, engine.TalkKeyName, ConsoleRuns);
                Changed?.Invoke();
                return false;
            }
            // The copy before this one has let go of the screen but not yet of the microphone: at most a few seconds.
            await Task.Delay(100).ConfigureAwait(false);
            lock (_gate)
            {
                if (_stopping) return false;
            }
        }
        return true;
    }

    /// <summary>Does something with the engine after everything asked before it, never on the caller's thread.</summary>
    private void Do(Func<Task> work)
    {
        lock (_gate)
        {
            if (_stopping) return;
            var before = _work;
            _work = Task.Run(async () =>
            {
                await before.ConfigureAwait(false);
                lock (_gate)
                {
                    if (_stopping) return;
                }
                await work().ConfigureAwait(false);
            });
        }
    }

    private void Update(VoiceEngine engine)
    {
        lock (_gate)
        {
            // What an engine says while it stops is no news: it stops because the app ends, or another one takes its place.
            if (engine != _engine || engine.State is EngineState.Stopping or EngineState.Stopped) return;
            // Looked at under the lock: when two threads bring news, the later one is what stays.
            var now = Look(engine);
            if (now == Now) return;
            Now = now;
        }
        Changed?.Invoke();
    }

    private static VoiceNow Look(VoiceEngine engine)
    {
        var problem = engine.Problem;
        var state = engine.State switch
        {
            EngineState.Failed => VoiceState.Failed,
            EngineState.Ready when problem is not null => VoiceState.CantHear,
            EngineState.Ready when engine.Paused => VoiceState.Paused,
            EngineState.Ready => VoiceState.Ready,
            _ => VoiceState.Starting,
        };
        return new VoiceNow(state, engine.TalkKeyName, state is VoiceState.Failed or VoiceState.CantHear ? problem?.Text ?? "" : "", engine.Paused, engine.BarShown);
    }

    private void Keep(string line)
    {
        lock (_lines)
        {
            _lines.Enqueue(line);
            while (_lines.Count > LinesKept) _lines.Dequeue();
        }
    }
}
