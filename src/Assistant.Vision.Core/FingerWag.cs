namespace Assistant.Vision;

/// <summary>
/// hands.wag (21 Dec 2026, from the user's recording): the index finger alone, wagged (bent forward and straightened
/// again, the hand still), scrolls a notch a stroke once hands.wag_turns strokes of at least hands.wag_min_deg came
/// within hands.wag_window_ms. Which way: where the finger points on average over that window. Within
/// hands.wag_up_max_deg of straight up: scroll up; the hand turned over, the fingertip down (hands.wag_down_min_deg or
/// more from up): scroll down; in between, nothing. The user's run: about 3 wags a second, 50 degrees each, centred
/// 40-110 degrees from up (a fingertip-up wag leans a long way), the same speed both ways (so the stroke cannot say
/// the way).
/// Pure: frames in, actions out.
/// </summary>
public sealed class FingerWag(HandsConfig config)
{
    /// <summary>The vision.gesture name.</summary>
    public const string Id = "finger_wag";

    /// <summary>A frame or two misread does not end a wag; longer than this does.</summary>
    private const int GapMs = 250;

    private readonly Queue<(long T, double Sin, double Cos)> _window = new();
    private readonly Queue<long> _turns = new();
    private long _lastGoodMs = long.MinValue / 4;
    private double _lastRaw;
    private double _u;          // the angle unwrapped (a finger pointing down crosses +-180)
    private bool _have;
    private int _dir;           // +1 rising, -1 falling, 0 not yet known
    private double _max, _min;  // since the last turn
    private long _startMs;

    /// <summary>Strokes are coming in a wag now.</summary>
    public bool Wagging => _turns.Count >= config.WagTurns;

    /// <summary>When the current wag started (its first stroke), for the held time.</summary>
    public long SinceMs => _startMs;

    public void Reset()
    {
        _window.Clear();
        _turns.Clear();
        _have = false;
        _dir = 0;
    }

    /// <summary>
    /// One frame: the four fingers' straightness (index, middle, ring, little) and where the index finger points (0 up,
    /// 90 the user's right). A scroll action on each stroke of a wag, else null.
    /// </summary>
    public TouchpadAction? Update(IReadOnlyList<double>? ratios, double? indexAngle, long tMs)
    {
        if (!config.Wag) return null;
        var good = ratios is { Count: >= 4 } r && indexAngle is not null
            && r[0] >= config.WagMinRatio && Math.Max(r[1], Math.Max(r[2], r[3])) < config.FingerUpRatio;
        if (!good)
        {
            if (tMs - _lastGoodMs > GapMs) Reset();
            return null;
        }
        _lastGoodMs = tMs;
        var a = indexAngle!.Value;
        if (!_have)
        {
            _have = true;
            _u = a;
            _max = _min = a;
            _dir = 0;
        }
        else
        {
            var d = a - _lastRaw;
            d -= 360 * Math.Round(d / 360);
            _u += d;
        }
        _lastRaw = a;
        var rad = a * Math.PI / 180;
        _window.Enqueue((tMs, Math.Sin(rad), Math.Cos(rad)));
        while (tMs - _window.Peek().T > config.WagWindowMs) _window.Dequeue();
        while (_turns.Count > 0 && tMs - _turns.Peek() > config.WagWindowMs) _turns.Dequeue();
        var turned = false;
        if (_dir >= 0 && _u > _max) _max = _u;
        if (_dir <= 0 && _u < _min) _min = _u;
        if (_dir == 0)
        {
            if (_u - _min >= config.WagMinDeg) { _dir = 1; _max = _u; }
            else if (_max - _u >= config.WagMinDeg) { _dir = -1; _min = _u; }
        }
        else if (_dir > 0 && _max - _u >= config.WagMinDeg)
        {
            _dir = -1;
            _min = _u;
            turned = true;
        }
        else if (_dir < 0 && _u - _min >= config.WagMinDeg)
        {
            _dir = 1;
            _max = _u;
            turned = true;
        }
        if (!turned) return null;
        if (_turns.Count == 0) _startMs = tMs;
        _turns.Enqueue(tMs);
        if (!Wagging) return null;
        // Where the finger points on average: up-ish scrolls up, down-ish (the hand turned over) scrolls down.
        double s = 0, c = 0;
        foreach (var x in _window)
        {
            s += x.Sin;
            c += x.Cos;
        }
        var fromUp = Math.Abs(Math.Atan2(s, c) * 180 / Math.PI);
        return fromUp <= config.WagUpMaxDeg ? TouchpadAction.ScrollUp
            : fromUp >= config.WagDownMinDeg ? TouchpadAction.ScrollDown
            : null;
    }
}
