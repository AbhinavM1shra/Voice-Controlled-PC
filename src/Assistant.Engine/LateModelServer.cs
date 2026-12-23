namespace Assistant.Voice;

/// <summary>
/// The model server of an engine that started with longer requests off (<see cref="VoiceOptions.ModelServerWhenWanted"/>): it
/// starts when they are turned on, once. It is on the stop list from the start, so it stops where the other one would.
/// </summary>
internal sealed class LateModelServer(Func<SlmServer?> start) : IDisposable
{
    private readonly Lock _gate = new();
    private SlmServer? _server;
    private bool _done;

    public void Start()
    {
        lock (_gate)
        {
            if (_done) return;
            _done = true;
            _server = start();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _done = true;
            _server?.Dispose();
        }
    }
}
