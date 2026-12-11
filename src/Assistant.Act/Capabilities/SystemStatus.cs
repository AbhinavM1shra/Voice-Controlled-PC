namespace Assistant.Act.Capabilities;

/// <summary>
/// Phase 3 (10 Dec 2026, slm.context_v2): the planner's state line, "volume 20%, not muted,
/// brightness 100%", from the capability registry. Cheap to ask: the last reading is returned
/// at once and a new one is taken in the background when it is older than <see cref="MaxAge"/>
/// (brightness through WMI takes tens of milliseconds).
/// </summary>
public sealed class SystemStatus(CapabilityRegistry registry)
{
    private readonly object _gate = new();
    private string? _line;
    private DateTime _read = DateTime.MinValue;
    private bool _reading;

    public TimeSpan MaxAge { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>The last line (null before the first reading); starts a new reading when it is old.</summary>
    public string? Line()
    {
        lock (_gate)
        {
            if (!_reading && DateTime.UtcNow - _read > MaxAge)
            {
                _reading = true;
                _ = Task.Run(Refresh);
            }
            return _line;
        }
    }

    /// <summary>Reads now (also called once at start, so the first plan has a line).</summary>
    public string? Refresh()
    {
        string? line;
        try
        {
            line = Describe(registry.Get("volume"), registry.Get("mute"), registry.Get("brightness"));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            line = null;
        }
        lock (_gate)
        {
            _line = line ?? _line;
            _read = DateTime.UtcNow;
            _reading = false;
            return _line;
        }
    }

    public static string? Describe(SystemValue? volume, SystemValue? mute, SystemValue? brightness)
    {
        var parts = new List<string>();
        if (volume?.Percent is { } v) parts.Add($"volume {v}%");
        if (mute?.On is { } m) parts.Add(m ? "muted" : "not muted");
        if (brightness?.Percent is { } b) parts.Add($"brightness {b}%");
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }
}
