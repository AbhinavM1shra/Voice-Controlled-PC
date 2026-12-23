using System.Runtime.InteropServices;

namespace Assistant.App;

/// <summary>The app runs once. Opening it again shows the window of the copy that runs, and the new copy ends.</summary>
internal sealed class OneCopy : IDisposable
{
    private readonly EventWaitHandle _show;
    private readonly RegisteredWaitHandle _waiting;

    private OneCopy(EventWaitHandle show)
    {
        _show = show;
        _waiting = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => Opened?.Invoke(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    /// <summary>The app was opened again. Raised on any thread.</summary>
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
        _waiting.Unregister(null);
        _show.Dispose();
    }

    private const int AnyProcess = -1;

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int process);
}
