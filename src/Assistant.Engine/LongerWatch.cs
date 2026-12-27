namespace Assistant.Voice;

/// <summary>
/// How longer requests are now, for the bar (27 Dec 2026: they were off for two hours of a test, and later their model was still loading, and both times
/// the bar said only "that's not a command"). Told each time it is something else. From any thread.
/// </summary>
internal sealed class LongerWatch(bool on, Action<Bar.LongerRequests> tell)
{
    private readonly Lock _gate = new();
    private bool _on = on, _answers, _loads;

    public Bar.LongerRequests Now { get; private set; }

    /// <summary>The user's switch.</summary>
    public void Switch(bool on) => Set(() => _on = on);

    /// <summary>The model answers, or no longer.</summary>
    public void Answers(bool yes) => Set(() => (_answers, _loads) = (yes, _loads && !yes));

    /// <summary>Its server was started and loads the model; or it has ended before the model answered.</summary>
    public void Loads(bool yes) => Set(() => _loads = yes);

    private void Set(Action change)
    {
        lock (_gate)
        {
            change();
            var now = !_on ? Bar.LongerRequests.Off : _answers ? Bar.LongerRequests.Work : _loads ? Bar.LongerRequests.GettingReady : Bar.LongerRequests.DontWork;
            if (now == Now) return;
            tell(Now = now);
        }
    }
}
