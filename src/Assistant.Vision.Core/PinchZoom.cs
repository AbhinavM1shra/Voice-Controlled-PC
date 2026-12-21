namespace Assistant.Vision;

/// <summary>
/// hands.zoom (21 Dec 2026, the user's ask: zoom in maps, without accidents in the browser): the index finger up and the
/// thumb stretched out (an L, hands.zoom_thumb_out or more; the user's thumb, scrolling with one finger, is out that far
/// in under 4% of frames), held hands.zoom_arm_ms: zoom starts. Then the thumb tip moving away from the index tip by
/// hands.zoom_step (pinch distance over palm length) zooms in a notch, closer zooms out a notch. It ends when the index
/// finger folds or another finger comes up (the thumb may close: that is zooming out). Where it may zoom is the lane's
/// (hands.zoom_apps). Pure: frames in, actions out.
/// </summary>
public sealed class PinchZoom(HandsConfig config)
{
    /// <summary>The vision.gesture name.</summary>
    public const string Id = "pinch_zoom";

    private const int GapMs = 250;
    private long? _armSinceMs;
    private long _lastGoodMs = long.MinValue / 4;
    private double _reference;
    private int _last;          // the last notch's way: +1 in, -1 out, 0 none yet

    /// <summary>Turning back (in after out, out after in) takes this many steps: the pinch jitters by about one.</summary>
    private const double ReverseSteps = 1.5;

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
        var indexOnly = ratios is { Count: >= 4 } r && r[0] >= config.FingerUpRatio && Math.Max(r[1], Math.Max(r[2], r[3])) < config.FingerUpRatio;
        if (!indexOnly || pinch is not { } p)
        {
            if (tMs - _lastGoodMs > GapMs) Reset();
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
            _last = 0;
            return null;
        }
        var step = config.ZoomStep;
        if (p - _reference >= step * (_last < 0 ? ReverseSteps : 1))
        {
            _reference = _last < 0 ? p : _reference + step;
            _last = 1;
            return TouchpadAction.ZoomIn;
        }
        if (_reference - p >= step * (_last > 0 ? ReverseSteps : 1))
        {
            _reference = _last > 0 ? p : _reference - step;
            _last = -1;
            return TouchpadAction.ZoomOut;
        }
        return null;
    }

    /// <summary>
    /// Whether the window in front may zoom: its process name or title contains one of hands.zoom_apps (case ignored;
    /// the user's list, e.g. "Maps" for the Maps app and a Google Maps tab, "Photos").
    /// </summary>
    public static bool Allowed(IReadOnlyList<string> apps, string? process, string? title) =>
        apps.Any(a => a.Length > 0 && ((process?.Contains(a, StringComparison.OrdinalIgnoreCase) ?? false) || (title?.Contains(a, StringComparison.OrdinalIgnoreCase) ?? false)));
}
