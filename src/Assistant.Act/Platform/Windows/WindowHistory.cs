namespace Assistant.Act.Platform.Windows;

/// <summary>
/// Which windows were used last, for "go back" (19 Dec 2026, goal bench: the next window behind was a dictation
/// tool's panel that is always on top, and the project window nobody had asked for). Told of the open windows at
/// every read of the screen. A window counts when it was in front and another took its place, or when it was hidden,
/// by the assistant or the person. One that came up only because another was hidden or closed counts once it has
/// stayed in front for <see cref="StayedMs"/>.
/// </summary>
public sealed class WindowHistory
{
    /// <summary>How many windows it remembers.</summary>
    public const int Kept = 5;

    public const long StayedMs = 10_000;

    private readonly object _gate = new();
    private readonly List<nint> _used = []; // the last used first
    private HashSet<nint> _hidden = [];
    private bool _started;
    private nint _front;
    private long _frontSince;
    private bool _byChance;

    /// <param name="windows">The apps' windows, front first, and whether each is minimized.</param>
    public void Update(IReadOnlyList<(nint Handle, bool Minimized)> windows, nint front, long nowMs)
    {
        lock (_gate)
        {
            var open = windows.Select(w => w.Handle).ToHashSet();
            var hidden = windows.Where(w => w.Minimized).Select(w => w.Handle).ToHashSet();
            var justHidden = _started ? windows.Select(w => w.Handle).Where(h => hidden.Contains(h) && !_hidden.Contains(h)).ToList() : [];
            if (front != _front)
            {
                if (_front != 0 && (!_byChance || nowMs - _frontSince >= StayedMs)) Use(_front);
                _byChance = justHidden.Count > 0 || (_front != 0 && !open.Contains(_front));
                (_front, _frontSince, var before) = (front, nowMs, _front);
                // Hidden together (the desktop was shown): the one that was in front is the one to go back to.
                if (justHidden.Remove(before)) justHidden.Insert(0, before);
            }
            for (var i = justHidden.Count - 1; i >= 0; i--) Use(justHidden[i]);
            _used.RemoveAll(h => !open.Contains(h));
            if (_used.Count > Kept) _used.RemoveRange(Kept, _used.Count - Kept);
            _hidden = hidden;
            _started = true;
        }
    }

    /// <summary>1 for the window used last before the one in front, 2 for the one before it; null when it is not known to have been used.</summary>
    public int? Rank(nint window)
    {
        lock (_gate)
        {
            var at = _used.Where(h => h != _front).ToList().IndexOf(window);
            return at < 0 ? null : at + 1;
        }
    }

    private void Use(nint window)
    {
        _used.Remove(window);
        _used.Insert(0, window);
    }
}
