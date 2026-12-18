using System.Runtime.InteropServices;

namespace Assistant.Vision;

/// <summary>
/// A steady tick on a thread of its own, from a high-resolution waitable timer (Windows 10 1803+): 60 Hz means about
/// every 16.7 ms, where Thread.Sleep would round to the 15.6 ms system tick and give about 32 Hz. Used for the mouse
/// samples (Step 2) and the head pointer's cursor (Step 4). Falls back to Thread.Sleep when the timer cannot be made.
/// </summary>
public sealed partial class Ticker : IDisposable
{
    private const uint CreateWaitableTimerHighResolution = 0x00000002;
    private const uint TimerAllAccess = 0x1F0003;

    private readonly Thread _thread;
    private readonly TimeSpan _period;
    private readonly Action _tick;
    private volatile bool _stop;

    public Ticker(string name, double hz, Action tick)
    {
        _period = TimeSpan.FromSeconds(1 / Math.Max(1, hz));
        _tick = tick;
        _thread = new Thread(Loop) { IsBackground = true, Name = name, Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    private void Loop()
    {
        var timer = CreateWaitableTimerExW(0, null, CreateWaitableTimerHighResolution, TimerAllAccess);
        try
        {
            while (!_stop)
            {
                try
                {
                    _tick();
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    // One bad tick (a window gone mid-read) must not stop the rest.
                }
                if (timer != 0)
                {
                    var due = -_period.Ticks; // relative, in 100 ns units
                    if (SetWaitableTimer(timer, ref due, 0, 0, 0, false)) WaitForSingleObject(timer, 1000);
                    else Thread.Sleep(_period);
                }
                else
                {
                    Thread.Sleep(_period);
                }
            }
        }
        finally
        {
            if (timer != 0) CloseHandle(timer);
        }
    }

    public void Dispose()
    {
        _stop = true;
        if (Thread.CurrentThread != _thread) _thread.Join(TimeSpan.FromSeconds(2));
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWaitableTimerExW(nint attributes, string? name, uint flags, uint access);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWaitableTimer(nint timer, ref long dueTime, int period, nint completion, nint arg, [MarshalAs(UnmanagedType.Bool)] bool resume);

    [LibraryImport("kernel32.dll")]
    private static partial uint WaitForSingleObject(nint handle, uint milliseconds);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}

/// <summary>The mouse cursor's position (Step 2), and whether it was moved by this process (the head pointer, Step 4).</summary>
public static partial class Cursor
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out Point point);

    /// <summary>The cursor now, physical pixels (the process is per-monitor DPI aware); null when Windows will not say (a secure desktop).</summary>
    public static (int X, int Y)? Position() => GetCursorPos(out var p) ? (p.X, p.Y) : null;
}
