namespace Assistant.Vision;

/// <summary>
/// hands.wag (21 Dec 2026, from the user's recording): the index finger alone, wagged (bent forward and straightened
/// again, the hand still), scrolls a notch a stroke once hands.wag_turns strokes of at least hands.wag_min_deg came
/// within hands.wag_window_ms. Which way: where the finger points on average over that window. Within
/// hands.wag_up_max_deg of straight up: scroll up; the hand turned over, the fingertip down (hands.wag_down_min_deg or
/// more from up): scroll down; in between, nothing. The user's run: about 3 wags a second, 50 degrees each, centred
/// 40-110 degrees from up (a fingertip-up wag leans a long way), the same speed both ways (so the stroke cannot say
/// the way). The live run (18:48) with the fingertip down: the finger then swings toward the camera, so the angle moves
/// 10-30 degrees and the bending shows in the finger's straightness (1.2-1.45 a stroke): a stroke counts from either
/// (hands.wag_min_deg, hands.wag_min_swing). Each stroke takes its way from where the finger pointed when it was
/// straightest over the last <see cref="WayMs"/> ms (bent, both ways lean toward the camera's horizontal: the user's
/// up-wag straight at 20-80 degrees from up, the down-wag at 100-170), and a wag scrolls only when its last
/// hands.wag_turns strokes agree (a hand turning between up and down is no wag either way).
/// Pure: frames in, actions out.
/// </summary>
public sealed class FingerWag(HandsConfig config)
{
    /// <summary>The vision.gesture name.</summary>
    public const string Id = "finger_wag";

    /// <summary>A frame or two misread does not end a wag; longer than this does.</summary>
    private const int GapMs = 250;

    /// <summary>A stroke's way: where the finger pointed over this long before it.</summary>
    public const int WayMs = 600;

    /// <summary>The angle and the straightness turn together in a stroke: turns closer than this are one.</summary>
    private const int SameTurnMs = 90;

    private readonly Queue<(long T, double Sin, double Cos, double Straight)> _window = new();
    private readonly Queue<(long T, TouchpadAction? Way)> _turns = new();
    private long _lastGoodMs = long.MinValue / 4;
    private long _lastTurnMs = long.MinValue / 4;
    private double _lastRaw;
    private double _u;          // the angle unwrapped (a finger pointing down crosses +-180)
    private bool _have;
    private Swing _angle;
    private Swing _bend;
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
        var straight = ratios![0];
        if (!_have)
        {
            _have = true;
            _u = a;
            _angle = new Swing(_u);
            _bend = new Swing(straight);
        }
        else
        {
            var d = a - _lastRaw;
            d -= 360 * Math.Round(d / 360);
            _u += d;
        }
        _lastRaw = a;
        var rad = a * Math.PI / 180;
        _window.Enqueue((tMs, Math.Sin(rad), Math.Cos(rad), straight));
        while (tMs - _window.Peek().T > Math.Max(config.WagWindowMs, WayMs)) _window.Dequeue();
        while (_turns.Count > 0 && tMs - _turns.Peek().T > config.WagWindowMs) _turns.Dequeue();
        var turned = _angle.Turned(_u, config.WagMinDeg) | _bend.Turned(straight, config.WagMinSwing);
        if (!turned || tMs - _lastTurnMs < SameTurnMs) return null;
        _lastTurnMs = tMs;
        if (_turns.Count == 0) _startMs = tMs;
        var way = Way(tMs);
        _turns.Enqueue((tMs, way));
        if (!Wagging || way is null) return null;
        // The last wag_turns strokes all the same way.
        return _turns.Skip(_turns.Count - config.WagTurns).All(t => t.Way == way) ? way : null;
    }

    /// <summary>
    /// Where the finger pointed at its straightest (the straightest quarter of the frames) over the last
    /// <see cref="WayMs"/>: up-ish up, down-ish down, between none.
    /// </summary>
    private TouchpadAction? Way(long tMs)
    {
        var recent = _window.Where(x => tMs - x.T <= WayMs).OrderByDescending(x => x.Straight).ToList();
        double s = 0, c = 0;
        foreach (var x in recent.Take(Math.Max(3, recent.Count / 4)))
        {
            s += x.Sin;
            c += x.Cos;
        }
        var fromUp = Math.Abs(Math.Atan2(s, c) * 180 / Math.PI);
        return fromUp <= config.WagUpMaxDeg ? TouchpadAction.ScrollUp
            : fromUp >= config.WagDownMinDeg ? TouchpadAction.ScrollDown
            : null;
    }

    /// <summary>One value's back-and-forth: a turn when it comes back at least the threshold from its last extreme.</summary>
    private struct Swing(double start)
    {
        private int _dir;
        private double _max = start, _min = start;

        public bool Turned(double v, double threshold)
        {
            if (_dir >= 0 && v > _max) _max = v;
            if (_dir <= 0 && v < _min) _min = v;
            if (_dir == 0)
            {
                if (v - _min >= threshold) { _dir = 1; _max = v; }
                else if (_max - v >= threshold) { _dir = -1; _min = v; }
                return false;
            }
            if (_dir > 0 && _max - v >= threshold)
            {
                _dir = -1;
                _min = v;
                return true;
            }
            if (_dir < 0 && v - _min >= threshold)
            {
                _dir = 1;
                _max = v;
                return true;
            }
            return false;
        }
    }
}
