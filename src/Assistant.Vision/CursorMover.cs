using System.Runtime.InteropServices;
using Assistant.Act.Platform;

namespace Assistant.Vision;

/// <summary>
/// Moves the cursor for the head pointer (Step 4): an absolute SendInput move over the virtual desktop, marked with
/// <see cref="OwnInput.Marker"/> so the talk-key hook ignores it, at most pointer.rate_hz times a second. Physical
/// pixels (the process is per-monitor DPI aware).
/// </summary>
public sealed class CursorMover(int rateHz)
{
    private readonly long _minGapTicks = System.Diagnostics.Stopwatch.Frequency / Math.Max(1, rateHz);
    private long _lastTicks;

    /// <summary>Where this put the cursor last (null before the first move).</summary>
    public (int X, int Y)? Last { get; private set; }

    /// <summary>Moves unless the last move was less than 1/rate_hz ago or the cursor is there already. True when it moved.</summary>
    public bool MoveTo(int x, int y)
    {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (now - _lastTicks < _minGapTicks) return false;
        if (Cursor.Position() is { } at && at == (x, y))
        {
            Last = (x, y);
            return false;
        }
        var vx = GetSystemMetrics(76);
        var vy = GetSystemMetrics(77);
        var vw = Math.Max(2, GetSystemMetrics(78));
        var vh = Math.Max(2, GetSystemMetrics(79));
        var input = new Input
        {
            Type = 0, // INPUT_MOUSE
            Mouse = new MouseInput
            {
                Dx = (int)Math.Round((x - vx) * 65535.0 / (vw - 1)),
                Dy = (int)Math.Round((y - vy) * 65535.0 / (vh - 1)),
                Flags = 0x0001 | 0x4000 | 0x8000, // MOVE | VIRTUALDESK | ABSOLUTE
                ExtraInfo = OwnInput.Marker,
            },
        };
        if (SendInput(1, [input], Marshal.SizeOf<Input>()) != 1) return false;
        _lastTicks = now;
        Last = Cursor.Position() ?? (x, y);
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint Data;
        public uint Flags;
        public uint Time;
        public nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public MouseInput Mouse;
        // The union is as large as its largest member (MOUSEINPUT on x64): no padding needed after it.
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
