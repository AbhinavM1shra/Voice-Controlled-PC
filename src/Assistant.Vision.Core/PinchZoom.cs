namespace Assistant.Vision;

/// <summary>
/// hands.zoom (21 Dec 2026, the user's ask: zoom in maps, without accidents in the browser): the index finger up and the
/// thumb stretched out (an L, hands.zoom_thumb_out or more; the user's thumb, scrolling with one finger, is out that far
/// in under 4% of frames), held hands.zoom_arm_ms: zoom starts. Then the thumb tip moving away from the index tip by
/// hands.zoom_step (pinch distance over palm length) zooms in a notch, closer zooms out a notch. It ends when the index
/// finger folds or another finger comes up (the thumb may close: that is zooming out). Where it may zoom is the lane's
/// (hands.zoom_apps). One way per zoom (the user's live run: opening and closing again and again, as pinches on a phone,
/// zoomed in and straight back out): the first step sets the way, strokes the other way are the hand going back and
/// do nothing; the gap held still hands.zoom_pause_ms (or the L made again) lets the next step set the way afresh.
/// Pure: frames in, actions out.
/// </summary>
public sealed class PinchZoom(HandsConfig config)
{
    /// <summary>The vision.gesture name.</summary>
    public const string Id = "pinch_zoom";

    private const int GapMs = 250;

    /// <summary>Zooming, the hand may be misread this long (a thumb meeting the index blurs both).</summary>
    private const int ArmedGapMs = 700;

    /// <summary>
    /// Zooming, the index finger still counts at this straightness: the thumb closing on it bends it (the user's second
    /// live run: 1.11-1.18 with the gap closed, under finger_up_ratio 1.2, so each close ended the zoom).
    /// </summary>
    public const double ArmedIndexRatio = 1.0;
    private long? _armSinceMs;
    private long _lastGoodMs = long.MinValue / 4;
    private double _reference;
    private int _way;           // this zoom's way: +1 in, -1 out, 0 not set yet
    private double _stillAt;
    private long _stillSinceMs;

    /// <summary>The gap counts as held still while it stays within this of where it settled (it jitters by about 0.05).</summary>
    private const double StillRange = 0.07;

    /// <summary>Zooming: the hand was held in the L and has not left the index-only pose.</summary>
    public bool Armed { get; private set; }

    /// <summary>Arming or armed: other index-finger gestures (scroll, wag) wait.</summary>
    public bool Busy => Armed || _armSinceMs is not null;

    /// <summary>When the zoom (or its arming) started.</summary>
    public long SinceMs { get; private set; }

    public void Reset()
    {
        Armed = false;
        _armSinceMs = null;
    }

    /// <summary>One frame: the four finger ratios, how far the thumb is out, the pinch distance. Zoom in / out, else null.</summary>
    public TouchpadAction? Update(IReadOnlyList<double>? ratios, double? thumbOut, double? pinch, long tMs)
    {
        if (!config.Zoom) return null;
        var indexOnly = ratios is { Count: >= 4 } r && r[0] >= (Armed ? ArmedIndexRatio : config.FingerUpRatio)
            && Math.Max(r[1], Math.Max(r[2], r[3])) < config.FingerUpRatio;
        if (!indexOnly || pinch is not { } p)
        {
            // A misread hand gets ArmedGapMs; another finger clearly up (a new pose) ends it as soon as before.
            var otherUp = ratios is { Count: >= 4 } o && Math.Max(o[1], Math.Max(o[2], o[3])) >= config.FingerUpRatio;
            if (tMs - _lastGoodMs > (Armed && !otherUp ? ArmedGapMs : GapMs)) Reset();
            return null;
        }
        _lastGoodMs = tMs;
        if (!Armed)
        {
            if (thumbOut is not { } t || t < config.ZoomThumbOut)
            {
                _armSinceMs = null;
                return null;
            }
            if (_armSinceMs is null)
            {
                _armSinceMs = tMs;
                SinceMs = tMs;
            }
            if (tMs - _armSinceMs < config.ZoomArmMs) return null;
            Armed = true;
            _reference = p;
            _way = 0;
            _stillAt = p;
            _stillSinceMs = tMs;
            return null;
        }
        // Held still a moment: the next step may go either way.
        if (Math.Abs(p - _stillAt) > StillRange)
        {
            _stillAt = p;
            _stillSinceMs = tMs;
        }
        else if (_way != 0 && tMs - _stillSinceMs >= config.ZoomPauseMs)
        {
            _way = 0;
            _reference = p;
        }
        var step = config.ZoomStep;
        if (_way >= 0 && p - _reference >= step)
        {
            _reference += step;
            _way = 1;
            return TouchpadAction.ZoomIn;
        }
        if (_way <= 0 && _reference - p >= step)
        {
            _reference -= step;
            _way = -1;
            return TouchpadAction.ZoomOut;
        }
        // The other way: the hand going back; the next step counts from where it turns.
        if (_way > 0 && p < _reference) _reference = p;
        if (_way < 0 && p > _reference) _reference = p;
        return null;
    }

    /// <summary>
    /// Whether the window in front may zoom: its process name or title contains one of hands.zoom_apps (case ignored;
    /// the user's list, e.g. "Maps" for the Maps app and a Google Maps tab, "Photos").
    /// </summary>
    public static bool Allowed(IReadOnlyList<string> apps, string? process, string? title) =>
        apps.Any(a => a.Length > 0 && ((process?.Contains(a, StringComparison.OrdinalIgnoreCase) ?? false) || (title?.Contains(a, StringComparison.OrdinalIgnoreCase) ?? false)));
}
