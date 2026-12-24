namespace Assistant.App.Engine;

/// <summary>
/// How the installer's step "it is being removed" ends the app that still runs: by a name that Windows keeps as long as that app is there. Only an
/// installed copy listens, under its own ID, so that removing it never ends a copy from the repository.
/// </summary>
internal sealed class QuitSignal : IDisposable
{
    private readonly EventWaitHandle _mark;
    private readonly RegisteredWaitHandle _waiting;

    private QuitSignal(EventWaitHandle mark)
    {
        _mark = mark;
        _waiting = ThreadPool.RegisterWaitForSingleObject(mark, (_, _) => Asked?.Invoke(), null, Timeout.Infinite, executeOnlyOnce: true);
    }

    /// <summary>The app has to end. Raised on a thread of its own.</summary>
    public event Action? Asked;

    private static string Named(string id) => $@"Local\{id}.quit";

    public static QuitSignal Listen(string id) => new(new EventWaitHandle(false, EventResetMode.ManualReset, Named(id)));

    /// <summary>Asks the app with this ID to end, and waits for that. True: none runs any more.</summary>
    public static bool Ask(string id, TimeSpan longest)
    {
        if (!EventWaitHandle.TryOpenExisting(Named(id), out var mark)) return true;
        mark.Set();
        mark.Dispose();
        for (var until = Environment.TickCount64 + (long)longest.TotalMilliseconds; Environment.TickCount64 < until; Thread.Sleep(50))
        {
            if (!EventWaitHandle.TryOpenExisting(Named(id), out var still)) return true;
            still.Dispose();
        }
        return false;
    }

    public void Dispose()
    {
        _waiting.Unregister(null);
        _mark.Dispose();
    }
}
