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
public sealed class TakeoverWatch(int tolerancePixels)
{
    private readonly Lock _lock = new();
    private int _armed;
    private long _dx;
    private long _dy;
    private bool _fired;

    /// <summary>How far the mouse may drift (straight-line distance since arming) before it counts.</summary>
    public int TolerancePixels { get; } = Math.Max(1, tolerancePixels);

    /// <summary>True while at least one <see cref="Arm"/> is open.</summary>
    public bool Armed => Volatile.Read(ref _armed) > 0;

    /// <summary>
    /// Raised at most once per arming, with what the user did ("mouse moved", "mouse clicked",
    /// "key pressed"). Raised on the hook's thread: hand the work to another thread.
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
        string? why = null;
        lock (_lock)
        {
            if (_armed == 0 || _fired) return;
            _dx += dx;
            _dy += dy;
            if (_dx * _dx + _dy * _dy > (long)TolerancePixels * TolerancePixels) why = Fire("mouse moved");
        }
        if (why is not null) TookOver?.Invoke(why);
    }

    /// <summary>A mouse button or the wheel.</summary>
    public void OnMouseButton(bool injected) => OnInput(injected, "mouse clicked");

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
