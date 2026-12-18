using System.Runtime.InteropServices;

namespace Assistant.Vision;

/// <summary>
/// Step 9: the user's own keyboard and mouse, looked at once a frame on the frame thread: any key or mouse button
/// down, or the cursor moved by something other than the head pointer. Gestures give way for
/// face/hands.quiet_after_input_ms after it (hands on the keyboard or the mouse look like pinches). Only the time is
/// kept: no key, no position. Input while Block 10 acts (and just after) is Block 10's and is not counted.
/// </summary>
internal sealed class UserInputWatch
{
    private const int AfterActingMs = 300;
    private (int X, int Y)? _seen;
    private long _actedMs = long.MinValue / 4;

    /// <summary>When the user's own input was last seen (the app clock); null: not yet.</summary>
    public long? LastMs { get; private set; }

    /// <summary>Ms since the user's own input; null: none seen.</summary>
    public long? Since(long nowMs) => LastMs is { } last ? nowMs - last : null;

    /// <summary>Block 10 finished something: its cursor moves and keys are not the user's for a moment.</summary>
    public void Acted(long nowMs) => Volatile.Write(ref _actedMs, nowMs);

    /// <param name="mine">Where the head pointer last put the cursor.</param>
    /// <param name="acting">Block 10 is acting now.</param>
    /// <param name="holdingButton">The lane holds the left button (a pinch drag).</param>
    public void Poll(long nowMs, (int X, int Y)? mine, bool acting, bool holdingButton)
    {
        var at = Cursor.Position();
        var moved = at is { } p && _seen is { } s && (p.X != s.X || p.Y != s.Y)
            && (mine is not { } m || Math.Abs(p.X - m.X) > 2 || Math.Abs(p.Y - m.Y) > 2);
        _seen = at;
        if (acting || nowMs - Volatile.Read(ref _actedMs) < AfterActingMs) return;
        if (moved || AnyDown(holdingButton)) LastMs = nowMs;
    }

    private static bool AnyDown(bool holdingButton)
    {
        for (var vk = 0x01; vk <= 0xFE; vk++)
        {
            // Mouse buttons: not while the lane holds one for a drag.
            if (holdingButton && vk is 0x01 or 0x02 or 0x04 or 0x05 or 0x06) continue;
            if ((GetAsyncKeyState(vk) & 0x8000) != 0) return true;
        }
        return false;
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
}
