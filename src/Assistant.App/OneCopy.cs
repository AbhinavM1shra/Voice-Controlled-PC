using System.Runtime.InteropServices;

namespace Assistant.App;

/// <summary>The app runs once. Opening it again shows the window of the copy that runs, and the new copy ends.</summary>
internal sealed class OneCopy : IDisposable
{
    private readonly EventWaitHandle _show;
    private readonly ManualResetEvent _end = new(false);
    private readonly Thread _waiting;

    private OneCopy(EventWaitHandle show)
    {
        _show = show;
        // A thread of its own: the thread pool would keep the name for a moment after the end, and a copy that is opened
        // just then would think that this one still runs.
        _waiting = new Thread(() =>
        {
            while (WaitHandle.WaitAny([_end, _show]) == 1) Opened?.Invoke();
        })
        { IsBackground = true, Name = "Opened again" };
        _waiting.Start();
    }

    /// <summary>The app was opened again. Raised on a thread of its own, which must not be made to wait.</summary>
    public event Action? Opened;

    /// <summary>Null: another copy runs, and has been asked to show its window.</summary>
    /// <param name="name">Tests: another name, so that they don't meet the app when it runs.</param>
    public static OneCopy? First(string name = "Assistant.App")
    {
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{name}.show", out var first);
        if (first) return new OneCopy(show);
        // The user has just opened this copy, so Windows lets it come to the front; the other one may do that in its place.
        AllowSetForegroundWindow(AnyProcess);
        show.Set();
        show.Dispose();
        return null;
    }

    /// <summary>From now on another copy is the first. Done as soon as this one begins to stop.</summary>
    public void Dispose()
    {
        _end.Set();
        _waiting.Join();
        _show.Dispose();
        _end.Dispose();
    }

    private const int AnyProcess = -1;

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int process);
}
