namespace Assistant.Vision;

/// <summary>
/// pointer.mouse_yield_ms: the head pointer gives way to the mouse. The cursor found away from where it was last
/// accounted for (where the head put it, or where the mouse left it) means the mouse moved by hand, or Block 10 moved
/// it: the head leaves the cursor alone until it has stayed put this long, then points again. Until 21 Dec 2026 the
/// head compared with where it had put the cursor itself, so one move by hand stopped the head pointer for good.
/// </summary>
public sealed class MouseYield(int yieldMs)
{
    private const int TolerancePx = 2;
    private (int X, int Y)? _accounted;
    private long _untilMs = long.MinValue;

    /// <summary>The head put the cursor here (or left it here): not the mouse's move.</summary>
    public void Put((int X, int Y)? at)
    {
        if (at is not null) _accounted = at;
    }

    /// <summary>
    /// One frame: true while the head should leave the cursor alone. While Block 10 acts (<paramref name="frozen"/>)
    /// its moves are not counted yet; where it leaves the cursor counts as a move once it is done.
    /// </summary>
    public bool Waiting(long nowMs, (int X, int Y)? cursor, bool frozen)
    {
        if (!frozen && cursor is { } at && _accounted is { } was && (Math.Abs(at.X - was.X) > TolerancePx || Math.Abs(at.Y - was.Y) > TolerancePx))
        {
            _untilMs = nowMs + yieldMs;
            _accounted = at;
        }
        return nowMs < _untilMs;
    }
}
