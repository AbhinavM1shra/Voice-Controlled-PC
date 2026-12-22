using System.Runtime.InteropServices;

namespace Assistant.Vision;

/// <summary>
/// Step 9: the user's own keyboard and mouse, looked at once a frame on the frame thread. Gestures give way for
/// face/hands.quiet_after_input_ms after it (hands on the keyboard or the mouse look like pinches). This only reads
/// Windows; what counts is <see cref="UserInput"/>'s. Input while Block 10 acts (and just after) is Block 10's and is
/// not counted. The key codes stay in memory, for the screen only.
/// </summary>
/// <param name="stuckKeyMs">gesture.stuck_key_ms: a key down this long is stuck and left out until it is released.</param>
internal sealed class UserInputWatch(int stuckKeyMs)
{
    private const int AfterActingMs = 300;
    private readonly UserInput _input = new(stuckKeyMs);
    private readonly int[] _down = new int[256];
    private long _actedMs = long.MinValue / 4;

    /// <summary>Ms since the user's own input; null: none seen.</summary>
    public long? Since(long nowMs) => _input.Since(nowMs);

    /// <summary>Why gestures are held back, for the live window only: never log, record or print it (it names keys).</summary>
    public string? Why(long nowMs, int quietMs) => _input.Why(nowMs, quietMs);

    /// <summary>Block 10 finished something: its cursor moves and keys are not the user's for a moment.</summary>
    public void Acted(long nowMs) => Volatile.Write(ref _actedMs, nowMs);

    /// <param name="mine">Where the head pointer last put the cursor.</param>
    /// <param name="acting">Block 10 is acting now.</param>
    /// <param name="holdingButton">The lane holds the left button (a pinch drag).</param>
    /// <returns>The keys found stuck now, each once a run: for the console, never a log.</returns>
    public IReadOnlyList<int> Poll(long nowMs, (int X, int Y)? mine, bool acting, bool holdingButton)
    {
        var count = 0;
        for (var vk = 0x01; vk <= 0xFE; vk++)
        {
            // Mouse buttons: not while the lane holds one for a drag.
            if (holdingButton && vk is 0x01 or 0x02 or 0x04 or 0x05 or 0x06) continue;
            if ((GetAsyncKeyState(vk) & 0x8000) != 0) _down[count++] = vk;
        }
        return _input.Update(nowMs, _down.AsSpan(0, count), Cursor.Position(), mine,
            acting || nowMs - Volatile.Read(ref _actedMs) < AfterActingMs);
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
}
