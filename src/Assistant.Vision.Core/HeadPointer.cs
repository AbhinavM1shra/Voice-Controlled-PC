using System.Globalization;

namespace Assistant.Vision;

/// <summary>
/// The 1€ filter (Casiez, Roussel and Vogel, 2012): a low-pass filter whose cutoff rises with speed, so a still head
/// gives a still pointer and a turning head a prompt one (Step 4). One axis.
/// </summary>
public sealed class OneEuroFilter(double minCutoffHz, double beta, double dCutoffHz)
{
    private double? _x;
    private double _dx;
    private long _lastMs;

    public double MinCutoffHz { get; set; } = minCutoffHz;
    public double Beta { get; set; } = beta;

    public void Reset() => _x = null;

    public double Filter(double value, long tMs)
    {
        if (_x is not { } previous)
        {
            _x = value;
            _dx = 0;
            _lastMs = tMs;
            return value;
        }
        var dt = Math.Max(1, tMs - _lastMs) / 1000.0;
        _lastMs = tMs;
        var dx = (value - previous) / dt;
        _dx += Alpha(dCutoffHz, dt) * (dx - _dx);
        var cutoff = MinCutoffHz + Beta * Math.Abs(_dx);
        var x = previous + Alpha(cutoff, dt) * (value - previous);
        _x = x;
        return x;
    }

    private static double Alpha(double cutoffHz, double dt)
    {
        var tau = 1.0 / (2 * Math.PI * cutoffHz);
        return 1.0 / (1.0 + tau / dt);
    }

    /// <summary>
    /// pointer.steadiness (0-1) applied to the written min_cutoff and beta: 0.5 keeps them, 1 divides them by 10
    /// (steadier, slower), 0 multiplies them by 10.
    /// </summary>
    public static (double MinCutoffHz, double Beta) Steadied(PointerConfig config)
    {
        var factor = Math.Pow(10, -(config.Steadiness - 0.5) * 2);
        return (config.MinCutoffHz * factor, config.Beta * factor);
    }
}

/// <summary>
/// A Kalman filter that tracks a position only (22 Dec 2026). It takes the camera's frame-to-frame noise out ahead of the
/// 1€ filter, which would otherwise read that noise as speed and open up. It does not track speed: one that did swung
/// up to 78 px past the target after a fast turn (the user's recordings). One axis.
/// </summary>
/// <param name="driftDeg">How far a head at rest drifts, degrees per square root of a second: higher follows sooner.</param>
/// <param name="noiseDeg">The camera's noise in the angle, degrees: higher smooths more; 0 turns the filter off.</param>
public sealed class KalmanFilter(double driftDeg, double noiseDeg)
{
    private double? _x;
    private double _variance;
    private long _lastMs;

    public void Reset() => _x = null;

    public double Filter(double value, long tMs)
    {
        if (noiseDeg <= 0) return value;
        var noise = noiseDeg * noiseDeg;
        if (_x is not { } previous)
        {
            _x = value;
            _variance = noise;
            _lastMs = tMs;
            return value;
        }
        _variance += driftDeg * driftDeg * Math.Max(1, tMs - _lastMs) / 1000.0;
        _lastMs = tMs;
        var gain = _variance / (_variance + noise);
        _variance *= 1 - gain;
        var x = previous + gain * (value - previous);
        _x = x;
        return x;
    }
}

/// <summary>One angle of the head made steady for the pointer: the Kalman filter, then the 1€ filter.</summary>
public sealed class HeadSmoother
{
    private readonly KalmanFilter _kalman;
    private readonly OneEuroFilter _euro;

    public HeadSmoother(PointerConfig config)
    {
        var (minCutoff, beta) = OneEuroFilter.Steadied(config);
        _kalman = new KalmanFilter(config.KalmanDriftDeg, config.KalmanNoiseDeg);
        _euro = new OneEuroFilter(minCutoff, beta, config.DCutoffHz);
    }

    public void Reset()
    {
        _kalman.Reset();
        _euro.Reset();
    }

    public double Filter(double value, long tMs) => _euro.Filter(_kalman.Filter(value, tMs), tMs);
}

/// <summary>
/// The user's head range (Step 4): where they look at the screen's centre and edges, degrees of
/// <see cref="HeadPose"/>, and (Step 5) their own range for each face gesture. Numbers only; stored encrypted.
/// </summary>
public sealed record HeadProfile(double NeutralYaw, double NeutralPitch, double LeftYaw, double RightYaw, double UpPitch, double DownPitch)
{
    /// <summary>Each face gesture's resting and largest score as this user makes it (Step 5), by gesture id.</summary>
    public IReadOnlyDictionary<string, GestureRange> Gestures { get; init; } = System.Collections.ObjectModel.ReadOnlyDictionary<string, GestureRange>.Empty;

    /// <summary>When it was made, "yyyy-MM-dd" (no time of day kept).</summary>
    public string Made { get; init; } = "";

    /// <summary>
    /// The head's part was calibrated (it has a date). A profile saved with gesture ranges only (the head's
    /// calibration did not work) keeps the default head ranges and is not.
    /// </summary>
    public bool HeadCalibrated => Made.Length > 0;

    /// <summary>
    /// Before calibration: centred where the head is now, calibration.default_yaw_range_deg each side and
    /// default_pitch_range_deg up and down. Turning to the user's left turns the face to the camera image's right
    /// (the image is not mirrored), so left is +yaw; looking up is +pitch.
    /// </summary>
    public static HeadProfile Default(CalibrationConfig config, double yaw = 0, double pitch = 0) =>
        new(yaw, pitch, yaw + config.DefaultYawRangeDeg, yaw - config.DefaultYawRangeDeg, pitch + config.DefaultPitchRangeDeg, pitch - config.DefaultPitchRangeDeg);

    /// <summary>The same ranges around a new centre ("recenter", "pointer on").</summary>
    public HeadProfile CentredOn(double yaw, double pitch) => this with
    {
        NeutralYaw = yaw,
        NeutralPitch = pitch,
        LeftYaw = LeftYaw - NeutralYaw + yaw,
        RightYaw = RightYaw - NeutralYaw + yaw,
        UpPitch = UpPitch - NeutralPitch + pitch,
        DownPitch = DownPitch - NeutralPitch + pitch,
    };
}

/// <summary>One face gesture's calibrated range: its score at rest and at the user's fullest.</summary>
public sealed record GestureRange(double Neutral, double Max);

/// <summary>The primary screen, physical pixels.</summary>
public readonly record struct ScreenArea(int X, int Y, int Width, int Height)
{
    public (double X, double Y) Centre => (X + Width / 2.0, Y + Height / 2.0);

    public (int X, int Y) Clamp(double x, double y) =>
        ((int)Math.Round(Math.Clamp(double.IsFinite(x) ? x : X, X, X + Math.Max(1, Width) - 1)),
         (int)Math.Round(Math.Clamp(double.IsFinite(y) ? y : Y, Y, Y + Math.Max(1, Height) - 1)));
}

/// <summary>Head direction to a screen point (Step 4).</summary>
public static class HeadMapper
{
    /// <summary>
    /// pointer.mode absolute: the calibrated range, piecewise linear on each side of neutral, covers the screen
    /// plus pointer.margin of its size beyond each edge (so the edges are reached before the head's limit).
    /// </summary>
    public static (double X, double Y) Absolute(HeadProfile profile, double yaw, double pitch, ScreenArea screen, double margin)
    {
        var (cx, cy) = screen.Centre;
        var halfW = screen.Width / 2.0 + margin * screen.Width;
        var halfH = screen.Height / 2.0 + margin * screen.Height;
        // Towards LeftYaw is towards the left edge, towards RightYaw the right; the same for pitch.
        var tx = Side(yaw, profile.NeutralYaw, profile.RightYaw, profile.LeftYaw);
        var ty = Side(pitch, profile.NeutralPitch, profile.DownPitch, profile.UpPitch);
        return (cx + tx * halfW, cy + ty * halfH);
    }

    /// <summary>0 at neutral, +1 at <paramref name="towardsPlus"/> (the screen's right or bottom), -1 at
    /// <paramref name="towardsMinus"/> (its left or top); linear on each side, and on past them.</summary>
    private static double Side(double value, double neutral, double towardsPlus, double towardsMinus)
    {
        var plus = towardsPlus - neutral;
        var minus = towardsMinus - neutral;
        var d = value - neutral;
        // On the plus side when d has plus's sign.
        if (Math.Abs(plus) > 1e-6 && Math.Sign(d) == Math.Sign(plus)) return d / plus;
        if (Math.Abs(minus) > 1e-6 && Math.Sign(d) == Math.Sign(minus)) return -d / minus;
        return 0;
    }

    /// <summary>
    /// pointer.mode joystick: outside the dead zone, the angle past it sets the speed (pixels a second per degree);
    /// the new point from the last after <paramref name="dtMs"/>.
    /// </summary>
    public static (double X, double Y) Joystick(HeadProfile profile, double yaw, double pitch, (double X, double Y) from, long dtMs, ScreenArea screen,
        double deadZoneDeg, double speed)
    {
        var tx = Side(yaw, profile.NeutralYaw, profile.RightYaw, profile.LeftYaw);
        var ty = Side(pitch, profile.NeutralPitch, profile.DownPitch, profile.UpPitch);
        // Back to degrees on the screen's axes (signs from the profile).
        var dxDeg = tx * Math.Abs(profile.RightYaw - profile.NeutralYaw);
        var dyDeg = ty * Math.Abs(profile.DownPitch - profile.NeutralPitch);
        static double Past(double deg, double dead) => Math.Abs(deg) <= dead ? 0 : (Math.Abs(deg) - dead) * Math.Sign(deg);
        var seconds = dtMs / 1000.0;
        var x = from.X + Past(dxDeg, deadZoneDeg) * speed * seconds;
        var y = from.Y + Past(dyDeg, deadZoneDeg) * speed * seconds;
        var (cx, cy) = screen.Clamp(x, y);
        return (cx, cy);
    }
}

/// <summary>
/// 27 Dec 2026: the pointer stuck at the top edge. The head had gone further up than on the day it was measured (another way to sit, or a laptop's lid opened
/// further), and until it had come all the way back nothing moved. Now it is as with a mouse at the edge of the table: whoever pushes on past an edge takes
/// the range along, and the pointer comes back with the first movement back. Not for a look over to another screen or to somebody in the room, and at most
/// by <see cref="Most"/> of the screen, so that the middle never gets lost. Pure; absolute mode only.
/// </summary>
public sealed class EdgeSlip
{
    /// <summary>Of the screen's width or height.</summary>
    public const double Most = 0.30;

    /// <summary>So far past the edge it is no pointing: the user looks somewhere else.</summary>
    private const double Elsewhere = 0.60;

    /// <summary>So long it has to be there: a look away passes the edge more quickly.</summary>
    private const int AfterMs = 300;

    private sealed class Axis
    {
        private double _slip;
        private long? _sinceMs;

        /// <summary>Past the edge, and it can't go along any further: since when.</summary>
        public long? StuckSinceMs { get; private set; }

        public double Update(double at, double from, double length, long tMs)
        {
            var (low, high) = (from, from + length - 1);
            var over = at + _slip < low ? at + _slip - low : at + _slip > high ? at + _slip - high : 0;
            if (over == 0 || Math.Abs(over) > Elsewhere * length)
            {
                (_sinceMs, StuckSinceMs) = (null, null);
                return at + _slip;
            }
            _sinceMs ??= tMs;
            if (tMs - _sinceMs < AfterMs) return at + _slip;
            var slip = Math.Clamp(_slip - over, -Most * length, Most * length);
            StuckSinceMs = Math.Abs(slip - (_slip - over)) > 0.02 * length ? StuckSinceMs ?? tMs : null;
            _slip = slip;
            return at + _slip;
        }

        public void Reset() => (_slip, _sinceMs, StuckSinceMs) = (0, null, null);
    }

    private readonly Axis _x = new(), _y = new();

    /// <summary>Where the pointer goes, for where the head points. It can be past an edge still.</summary>
    public (double X, double Y) Update((double X, double Y) at, ScreenArea screen, long tMs) =>
        (_x.Update(at.X, screen.X, screen.Width, tMs), _y.Update(at.Y, screen.Y, screen.Height, tMs));

    /// <summary>How long it has been at an edge without being able to follow: then the middle has to be told anew.</summary>
    public long StuckMs(long tMs) => Math.Max(_x.StuckSinceMs is { } x ? tMs - x : 0, _y.StuckSinceMs is { } y ? tMs - y : 0);

    public void Reset()
    {
        _x.Reset();
        _y.Reset();
    }
}

/// <summary>
/// The bubble cursor (Step 4): the nearest targetable control within pointer.snap_radius_px of the pointer (distance
/// to its rectangle, 0 inside) is the target; it stays the target while within the radius grown by
/// pointer.snap_switch, until another is that much closer.
/// </summary>
public sealed class Snapper(PointerConfig config)
{
    public ControlRef? Target { get; private set; }

    public void Reset() => Target = null;

    public ControlRef? Update(double x, double y, IReadOnlyList<ControlRef> controls)
    {
        ControlRef? best = null;
        var bestDistance = double.MaxValue;
        foreach (var c in controls)
        {
            if (!c.Targetable) continue;
            var d = c.DistanceTo(x, y);
            // Inside two nested controls (both at distance 0): the smaller one.
            if (d < bestDistance || (d == bestDistance && best is not null && c.Area < best.Area))
            {
                best = c;
                bestDistance = d;
            }
        }
        if (Target is { } held && controls.FirstOrDefault(c => c.SameAs(held)) is { } current)
        {
            var currentDistance = current.DistanceTo(x, y);
            var taken = best is not null && !best.SameAs(current)
                && (bestDistance < currentDistance * (1 - config.SnapSwitch) || (bestDistance == 0 && currentDistance == 0 && best.Area < current.Area));
            if (currentDistance <= config.SnapRadiusPx * (1 + config.SnapSwitch) && !taken)
            {
                Target = current;
                return Target;
            }
        }
        Target = best is not null && bestDistance <= config.SnapRadiusPx ? best : null;
        return Target;
    }
}

/// <summary>
/// Dwell click (Step 4): snapped, and the pointer moving less than dwell.still_px for dwell.hold_ms, clicks once; it
/// re-arms when the pointer moves away or the target changes.
/// </summary>
public sealed class Dwell(DwellConfig config)
{
    private (double X, double Y) _anchor;
    private long _sinceMs = -1;
    private ControlRef? _target;
    private bool _fired;

    /// <summary>0-1, for the ring; 0 when not dwelling.</summary>
    public double Progress { get; private set; }

    public void Reset()
    {
        _sinceMs = -1;
        _target = null;
        _fired = false;
        Progress = 0;
    }

    /// <summary>True once, when the hold is complete.</summary>
    public bool Update(double x, double y, ControlRef? target, long tMs)
    {
        if (target is null)
        {
            Reset();
            return false;
        }
        var moved = Math.Sqrt((x - _anchor.X) * (x - _anchor.X) + (y - _anchor.Y) * (y - _anchor.Y));
        if (_sinceMs < 0 || _target is null || !_target.SameAs(target) || moved > config.StillPx)
        {
            _anchor = (x, y);
            _sinceMs = tMs;
            _target = target;
            _fired = false;
            Progress = 0;
            return false;
        }
        if (_fired) return false;
        Progress = Math.Clamp((tMs - _sinceMs) / (double)config.HoldMs, 0, 1);
        if (Progress < 1) return false;
        _fired = true;
        Progress = 0;
        return true;
    }
}

/// <summary>The points calibration asks the user to look at, in order.</summary>
public enum CalibrationPoint { Centre, TopLeft, TopRight, BottomRight, BottomLeft }

/// <summary>
/// Head calibration (Step 4): the centre, then each corner; at each, calibration.settle_ms to turn there, then
/// calibration.hold_ms of poses whose medians are kept. Done: the profile, or why not (a range under
/// calibration.min_range_deg: the head did not move).
/// </summary>
public sealed class HeadCalibration(CalibrationConfig config, long startMs)
{
    private readonly List<(double Yaw, double Pitch)> _samples = [];
    private readonly Dictionary<CalibrationPoint, (double Yaw, double Pitch)> _points = [];
    private long _pointStartMs = startMs;

    public CalibrationPoint Point { get; private set; } = CalibrationPoint.Centre;

    public bool Done { get; private set; }

    public HeadProfile? Profile { get; private set; }

    public string? Failed { get; private set; }

    /// <summary>The centre and the four corners.</summary>
    public const int Points = 5;

    /// <summary><see cref="Failed"/> when no face was seen at a point.</summary>
    public const string NoFace = "no face was seen";

    /// <summary>0-1 through the current point's hold (0 while settling).</summary>
    public double Progress { get; private set; }

    /// <summary>Where on the screen the current point is (0-1 each way).</summary>
    public static (double U, double V) Where(CalibrationPoint point) => point switch
    {
        CalibrationPoint.Centre => (0.5, 0.5),
        CalibrationPoint.TopLeft => (0.05, 0.05),
        CalibrationPoint.TopRight => (0.95, 0.05),
        CalibrationPoint.BottomRight => (0.95, 0.95),
        _ => (0.05, 0.95),
    };

    /// <summary>One frame's pose (null: no face then). True when the point changed or calibration ended.</summary>
    public bool Add(HeadPose? pose, long tMs)
    {
        if (Done) return false;
        var into = tMs - _pointStartMs - config.SettleMs;
        if (into < 0)
        {
            Progress = 0;
            return false;
        }
        if (pose is { } p) _samples.Add((p.Yaw, p.Pitch));
        Progress = Math.Clamp(into / (double)config.HoldMs, 0, 1);
        if (Progress < 1) return false;
        if (_samples.Count < 3)
        {
            Done = true;
            Failed = NoFace;
            return true;
        }
        _points[Point] = (Median(_samples.Select(s => s.Yaw)), Median(_samples.Select(s => s.Pitch)));
        _samples.Clear();
        _pointStartMs = tMs;
        Progress = 0;
        if (Point != CalibrationPoint.BottomLeft)
        {
            Point++;
            return true;
        }
        Done = true;
        Finish();
        return true;
    }

    private void Finish()
    {
        var c = _points[CalibrationPoint.Centre];
        // Corners are 5% in from the edges: stretch to the edges.
        const double stretch = 0.5 / 0.45;
        double Stretch(double edge, double centre) => centre + (edge - centre) * stretch;
        var left = Stretch((_points[CalibrationPoint.TopLeft].Yaw + _points[CalibrationPoint.BottomLeft].Yaw) / 2, c.Yaw);
        var right = Stretch((_points[CalibrationPoint.TopRight].Yaw + _points[CalibrationPoint.BottomRight].Yaw) / 2, c.Yaw);
        var up = Stretch((_points[CalibrationPoint.TopLeft].Pitch + _points[CalibrationPoint.TopRight].Pitch) / 2, c.Pitch);
        var down = Stretch((_points[CalibrationPoint.BottomLeft].Pitch + _points[CalibrationPoint.BottomRight].Pitch) / 2, c.Pitch);
        var ranges = new[] { left - c.Yaw, c.Yaw - right, up - c.Pitch, c.Pitch - down };
        if (ranges.Any(r => Math.Abs(r) < config.MinRangeDeg) || Math.Sign(left - c.Yaw) == Math.Sign(right - c.Yaw) || Math.Sign(up - c.Pitch) == Math.Sign(down - c.Pitch))
        {
            Failed = string.Create(CultureInfo.InvariantCulture, $"the head turned less than {config.MinRangeDeg:0.#} degrees towards a corner");
            return;
        }
        Profile = new HeadProfile(c.Yaw, c.Pitch, left, right, up, down);
    }

    public static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        return sorted.Count == 0 ? 0 : sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2;
    }
}
