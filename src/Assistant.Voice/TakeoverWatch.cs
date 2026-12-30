namespace Assistant.Voice;

/// <summary>
/// Notices the user taking the mouse or keyboard back while the assistant works on what they said
/// (idea from Opensky, 16 Dec 2026): while armed, a physical key press, mouse click or wheel turn,
/// or the mouse moved more than <see cref="TolerancePixels"/> from where it was, fires
/// <see cref="TookOver"/> once. The session then stops what is running and drops what has not run
/// yet. Only physical input counts: this app's own SendInput is ignored, and so is input injected by
/// other tools (eye trackers, on-screen keyboards), which would otherwise stop every action they
/// overlap with. Pure logic, fed by the hooks; thread-safe.
/// </summary>
/// <param name="tolerancePixels">How far the mouse may drift while a move counts.</param>
/// <param name="movesCount">
/// Whether a move or the wheel counts now; null: whenever the watch is armed. 28 Dec 2026: while the words are only being
/// worked out nothing can get in the mouse's way, yet every move of more than 10 pixels threw the command away, which looks
/// as if it had never been heard. A click or a key counts then too: it can change the window the command is about.
/// </param>
public sealed class TakeoverWatch(int tolerancePixels, Func<bool>? movesCount = null)
{
    private readonly Lock _lock = new();
    private int _armed;
    private long _dx;
    private long _dy;
    private bool _fired;

    /// <summary>How far the mouse may drift (straight-line distance since moves began to count) before it is a takeover.</summary>
    public int TolerancePixels { get; } = Math.Max(1, tolerancePixels);

    /// <summary>True while at least one <see cref="Arm"/> is open.</summary>
    public bool Armed => Volatile.Read(ref _armed) > 0;

    /// <summary>
    /// Raised at most once per arming, with what the user did ("mouse moved", "mouse clicked",
    /// "mouse wheel turned", "key pressed"). Raised on the hook's thread: hand the work to another thread.
    /// </summary>
    public event Action<string>? TookOver;

    /// <summary>Starts watching until the returned handle is disposed. Nested arms share one watch.</summary>
    public IDisposable Arm()
    {
        lock (_lock)
        {
            if (_armed++ == 0)
            {
                _dx = 0;
                _dy = 0;
                _fired = false;
            }
        }
        return new Handle(this);
    }

    /// <summary>A pointer move of (<paramref name="dx"/>, <paramref name="dy"/>) pixels.</summary>
    public void OnMouseMove(int dx, int dy, bool injected)
    {
        if (injected || !Armed) return;
        var counts = movesCount?.Invoke() ?? true;
        string? why = null;
        lock (_lock)
        {
            if (_armed == 0 || _fired) return;
            if (!counts)
            {
                _dx = 0; // the distance is taken from where the mouse is when moves begin to count
                _dy = 0;
                return;
            }
            _dx += dx;
            _dy += dy;
            if (_dx * _dx + _dy * _dy > (long)TolerancePixels * TolerancePixels) why = Fire("mouse moved");
        }
        if (why is not null) TookOver?.Invoke(why);
    }

    /// <summary>A mouse button.</summary>
    public void OnMouseButton(bool injected) => OnInput(injected, "mouse clicked");

    /// <summary>The wheel: like a move, it counts only while moves do.</summary>
    public void OnMouseWheel(bool injected)
    {
        if (movesCount?.Invoke() ?? true) OnInput(injected, "mouse wheel turned");
    }

    /// <summary>A key other than the talk key went down.</summary>
    public void OnKey(bool injected) => OnInput(injected, "key pressed");

    private void OnInput(bool injected, string what)
    {
        if (injected || !Armed) return;
        string? why;
        lock (_lock)
        {
            if (_armed == 0 || _fired) return;
            why = Fire(what);
        }
        TookOver?.Invoke(why);
    }

    private string Fire(string why)
    {
        _fired = true;
        return why;
    }

    private void Disarm()
    {
        lock (_lock)
        {
            if (_armed > 0) _armed--;
        }
    }

    private sealed class Handle(TakeoverWatch watch) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) watch.Disarm();
        }
    }
}

/// <summary>A count of work in progress; <see cref="Enter"/>'s handle leaves once, however often it is disposed.</summary>
public sealed class BusyCount
{
    private int _count;

    public bool IsBusy => Volatile.Read(ref _count) > 0;

    public IDisposable Enter()
    {
        Interlocked.Increment(ref _count);
        return new Handle(this);
    }

    private sealed class Handle(BusyCount owner) : IDisposable
    {
        private int _left;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _left, 1) == 0) Interlocked.Decrement(ref owner._count);
        }
    }
}
