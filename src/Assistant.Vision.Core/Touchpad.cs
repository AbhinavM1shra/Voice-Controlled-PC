using Assistant.Contracts;

namespace Assistant.Vision;

/// <summary>Which fingers a hand holds up (21 Dec 2026): the pose the touchpad gestures go by. The thumb does not count.</summary>
public enum FingerPose
{
    /// <summary>No hand, or fingers in no pose below.</summary>
    None,
    /// <summary>Index and middle up, ring and little finger down: two-finger scroll (point them up or down).</summary>
    Two,
    /// <summary>Index, middle and ring up, the little finger down: three-finger swipe left or right (tabs).</summary>
    Three,
    /// <summary>All four up (an open hand): four-finger swipe up or down (Task View, the desktop).</summary>
    Four,
}

/// <summary>Reads the fingers from the hand's 21 world points (metres, centred on the hand). Pure.</summary>
public static class Fingers
{
    // MediaPipe's hand points: the wrist, then each finger's base (MCP), middle joint (PIP), next joint (DIP), tip.
    private const int Wrist = 0;
    private static readonly (int Pip, int Tip)[] Long = [(6, 8), (10, 12), (14, 16), (18, 20)]; // index, middle, ring, little

    /// <summary>
    /// Which of index, middle, ring and little finger are up: a finger is up when its tip is at least
    /// <paramref name="ratio"/> times as far from the wrist as its middle joint (straight: about 1.35; bent: under 1.1).
    /// </summary>
    public static bool[] Up(ReadOnlySpan<float> world, double ratio)
    {
        var ratios = Ratios(world);
        return [.. ratios.Select(r => r >= ratio)];
    }

    /// <summary>
    /// For index, middle, ring and little finger: the tip's distance from the wrist over the middle joint's (straight
    /// about 1.35, bent under 1.1); all 0 without the 21 world points. The gesture stream records them.
    /// </summary>
    public static double[] Ratios(ReadOnlySpan<float> world)
    {
        var ratios = new double[4];
        if (world.Length < 63) return ratios;
        for (var i = 0; i < 4; i++)
        {
            var (pip, tip) = Long[i];
            var toPip = Distance(world, Wrist, pip);
            ratios[i] = toPip > 1e-6 ? Distance(world, Wrist, tip) / toPip : 0;
        }
        return ratios;
    }

    public static FingerPose Pose(HandObservation? hand, double ratio) => hand is null ? FingerPose.None : PoseOf(Ratios(hand.World), ratio);

    /// <summary>The pose from the four finger ratios (<see cref="Ratios"/>).</summary>
    public static FingerPose PoseOf(IReadOnlyList<double> ratios, double ratio)
    {
        if (ratios.Count < 4) return FingerPose.None;
        var up = ratios.Select(r => r >= ratio).ToArray();
        return (up[0], up[1], up[2], up[3]) switch
        {
            (true, true, false, false) => FingerPose.Two,
            (true, true, true, false) => FingerPose.Three,
            (true, true, true, true) => FingerPose.Four,
            _ => FingerPose.None,
        };
    }

    /// <summary>
    /// Which way the index and middle finger point, from their bases to their tips in the image: degrees, 0 up, 90 to
    /// the user's right, -90 to the user's left, 180 (or -180) down. Null without the 21 image points. The user's right
    /// is the image's left unless the camera mirrors.
    /// </summary>
    public static double? Pointing(ReadOnlySpan<float> image, bool mirrored)
    {
        if (image.Length < 63) return null;
        double vx = image[8 * 3] - image[5 * 3] + image[12 * 3] - image[9 * 3];
        double vy = image[8 * 3 + 1] - image[5 * 3 + 1] + image[12 * 3 + 1] - image[9 * 3 + 1];
        if (Math.Abs(vx) + Math.Abs(vy) < 1e-3) return null;
        var right = mirrored ? vx : -vx;
        return Math.Round(Math.Atan2(right, -vy) * 180 / Math.PI, 1);
    }

    /// <summary>The palm's centre in the image (wrist and the four finger bases, pixels) and its size (wrist to middle base, pixels).</summary>
    public static (double X, double Y, double Size) Palm(ReadOnlySpan<float> image)
    {
        if (image.Length < 63) return (0, 0, 0);
        double x = 0, y = 0;
        foreach (var i in (ReadOnlySpan<int>)[0, 5, 9, 13, 17])
        {
            x += image[i * 3];
            y += image[i * 3 + 1];
        }
        var dx = image[9 * 3] - image[0];
        var dy = image[9 * 3 + 1] - image[1];
        return (x / 5, y / 5, Math.Sqrt(dx * dx + dy * dy));
    }

    private static double Distance(ReadOnlySpan<float> p, int a, int b)
    {
        var dx = p[a * 3] - p[b * 3];
        var dy = p[a * 3 + 1] - p[b * 3 + 1];
        var dz = p[a * 3 + 2] - p[b * 3 + 2];
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }
}

/// <summary>What a touchpad gesture does.</summary>
public enum TouchpadAction
{
    ScrollUp,
    ScrollDown,
    /// <summary>Ctrl+Tab: the next tab (three fingers to the right).</summary>
    NextTab,
    /// <summary>Ctrl+Shift+Tab: the tab before (three fingers to the left).</summary>
    PreviousTab,
    /// <summary>Win+Tab (four fingers up).</summary>
    TaskView,
    /// <summary>Win+D (four fingers down).</summary>
    ShowDesktop,
}

/// <summary>A touchpad gesture that fired or was held back.</summary>
/// <param name="Gesture">two_finger_scroll, three_finger_swipe, four_finger_swipe.</param>
/// <param name="Amount">Scroll: wheel notches; a swipe: 1.</param>
/// <param name="Distance">A swipe: how far the hand moved from where it rested, in palm sizes; a scroll: 0.</param>
public sealed record TouchpadEvent(string Gesture, TouchpadAction Action, int Amount, GestureOutcome Outcome, GestureSuppressed? Reason, int HeldMs, double Distance)
{
    public string ActionWire => Wire(Action);

    public static string Wire(TouchpadAction action) => action switch
    {
        TouchpadAction.ScrollUp => "scroll_up",
        TouchpadAction.ScrollDown => "scroll_down",
        TouchpadAction.NextTab => "next_tab",
        TouchpadAction.PreviousTab => "previous_tab",
        TouchpadAction.TaskView => "task_view",
        _ => "show_desktop",
    };

    /// <summary>The gesture's name in the vision log and the intent: by the action.</summary>
    public static string GestureOf(TouchpadAction action) => action switch
    {
        TouchpadAction.ScrollUp or TouchpadAction.ScrollDown => "two_finger_scroll",
        TouchpadAction.NextTab or TouchpadAction.PreviousTab => "three_finger_swipe",
        _ => "four_finger_swipe",
    };

    /// <summary>The keys a swipe presses (Block 10 wire names), empty for a scroll.</summary>
    public static string[] Keys(TouchpadAction action) => action switch
    {
        TouchpadAction.NextTab => ["ctrl", "tab"],
        TouchpadAction.PreviousTab => ["ctrl", "shift", "tab"],
        TouchpadAction.TaskView => ["win", "tab"],
        TouchpadAction.ShowDesktop => ["win", "d"],
        _ => [],
    };

    /// <summary>The opposite swipe (a return stroke would make it).</summary>
    public static TouchpadAction Opposite(TouchpadAction action) => action switch
    {
        TouchpadAction.NextTab => TouchpadAction.PreviousTab,
        TouchpadAction.PreviousTab => TouchpadAction.NextTab,
        TouchpadAction.TaskView => TouchpadAction.ShowDesktop,
        TouchpadAction.ShowDesktop => TouchpadAction.TaskView,
        TouchpadAction.ScrollUp => TouchpadAction.ScrollDown,
        _ => TouchpadAction.ScrollUp,
    };
}

/// <summary>
/// --gesture=hands (21 Dec 2026, second version after the user's runs): Windows touchpad gestures with the hand in the
/// air. A pose counts once it has held hands.pose_confirm_ms (one finger misread for a frame or two during a move no
/// longer ends it) and hands.engage_ms.
/// <list type="bullet">
/// <item>Two fingers (index, middle) pointing up: the wheel up, again and again while they point up; pointing down:
/// down. Within hands.scroll_angle degrees of straight; sideways: nothing. The first notch after hands.scroll_start_ms,
/// then one every hands.scroll_every_ms, every hands.scroll_fast_every_ms after hands.scroll_fast_after_ms.</item>
/// <item>Three fingers (index, middle, ring) or four, held still (hands.swipe_still_ms within hands.swipe_still_range
/// palm sizes): where the hand rests. Moved hands.swipe_distance palm sizes from there within hands.swipe_ms, mostly
/// sideways: the next tab (to the user's right) or the tab before (left). Moved up: Task View; down: the desktop (with
/// hands.swipe_up_down_fingers 4, only with all four fingers up for most of the move). Only a move away from the rest point counts, so a return stroke never does; and for hands.swipe_reverse_ms
/// after a swipe the opposite one is held back (refractory). A quick move the camera loses (the hand blurs and the
/// model drops it) counts from the rest point too (a flick: hands.flick_min palm sizes, ending at hands.flick_speed
/// palm sizes a second), except down: a hand put down vanishes going down.</item>
/// </list>
/// Moves are in pixels over a slowly followed palm size. Directions are the user's: the camera's image is not mirrored.
/// Pure: frames in, events out.
/// </summary>
public sealed class TouchpadGestures(HandsConfig config)
{
    private FingerPose _pose;          // the pose that counts (Three stands for Three and Four: one swipe pose)
    private long _poseSinceMs;
    private FingerPose? _candidate;    // a different pose seen, not yet held hands.pose_confirm_ms
    private long _candidateSinceMs;
    private bool _engaged;
    private bool _suppressedSaid;

    // Swipes.
    private readonly List<(long T, double X, double Y, double Size)> _track = [];
    private double _refSize;           // the palm's size, slowly followed: a blur or a hand coming closer changes it at once
    private (double X, double Y)? _rest;
    private long _restMs;              // the last frame the hand was still
    private int _restFrames, _restFours;
    private (long T, TouchpadAction Action)? _lastSwipe;

    // The scroll.
    private int _zone;                 // +1 pointing up, -1 down, 0 neither
    private long _zoneSinceMs;
    private long _nextNotchMs;

    /// <summary>The pose that counts now, engaged (None: none), for the console and the live window.</summary>
    public FingerPose Engaged => _engaged ? _pose == FingerPose.Three ? Seen is FingerPose.Four ? FingerPose.Four : FingerPose.Three : _pose : FingerPose.None;

    /// <summary>The pose seen last frame, for the console.</summary>
    public FingerPose Seen { get; private set; }

    /// <summary>Two fingers: which way they pointed last frame (degrees, 0 up, 180 down), else null.</summary>
    public double? Angle { get; private set; }

    /// <summary>Two fingers: +1 scrolling up, -1 down, 0 neither.</summary>
    public int ScrollZone => _engaged && _pose == FingerPose.Two ? _zone : 0;

    /// <summary>Three or four fingers: the hand rests (a swipe may start from here).</summary>
    public bool Resting => _engaged && _pose == FingerPose.Three && _rest is not null;

    public List<TouchpadEvent> Update(HandObservation? hand, GestureSuppressed? whyNot, long tMs) =>
        hand is null || hand.World.Length < 63 || hand.Landmarks.Length < 63
            ? Update(null, null, null, whyNot, tMs)
            : Update(Fingers.Ratios(hand.World), Fingers.Palm(hand.Landmarks), Fingers.Pointing(hand.Landmarks, config.CameraMirrored), whyNot, tMs);

    /// <summary>
    /// One frame from its numbers (a recorded stream's vision.frame hand.fingers, hand.palm and hand.angle); nulls: no
    /// hand (angle null: not known, the scroll keeps its direction).
    /// </summary>
    public List<TouchpadEvent> Update(IReadOnlyList<double>? ratios, (double X, double Y, double Size)? palm, double? angle, GestureSuppressed? whyNot, long tMs)
    {
        var events = new List<TouchpadEvent>();
        var seen = ratios is null || palm is null ? FingerPose.None : Fingers.PoseOf(ratios, config.FingerUpRatio);
        Seen = seen;
        Angle = seen == FingerPose.Two ? angle : null;
        var family = seen == FingerPose.Four ? FingerPose.Three : seen;
        if (family != _pose)
        {
            if (_candidate != family)
            {
                _candidate = family;
                _candidateSinceMs = tMs;
            }
            // A pose from no pose counts at once (engage_ms still applies); any other change once it has held.
            if (_pose == FingerPose.None || tMs - _candidateSinceMs >= config.PoseConfirmMs)
            {
                if (_pose == FingerPose.Three && _engaged) Flick(events, whyNot, _candidateSinceMs);
                _pose = family;
                _poseSinceMs = _pose == FingerPose.None ? tMs : _candidateSinceMs;
                _candidate = null;
                _engaged = false;
                _suppressedSaid = false;
                _track.Clear();
                _rest = null;
                _zone = 0;
            }
        }
        else
        {
            _candidate = null;
        }
        if (_pose == FingerPose.None || palm is not { } p || p.Size < 1) return events;
        if (!_engaged && tMs - _poseSinceMs >= config.EngageMs) _engaged = true;
        if (_pose == FingerPose.Two)
        {
            if (_engaged && _candidate is null) Scroll(events, whyNot, angle, tMs);
        }
        else
        {
            // Followed through a finger misread for a frame or two (the hand still moves); judged only while the pose holds.
            Track(p, seen == FingerPose.Four, tMs);
            if (_engaged && _candidate is null) Swipe(events, whyNot, seen == FingerPose.Four, tMs);
        }
        return events;
    }

    private void Scroll(List<TouchpadEvent> events, GestureSuppressed? whyNot, double? angle, long tMs)
    {
        var zone = angle is not { } a ? _zone
            : Math.Abs(a) <= config.ScrollAngle ? 1
            : Math.Abs(a) >= 180 - config.ScrollAngle ? -1
            : 0;
        if (zone != _zone)
        {
            _zone = zone;
            _zoneSinceMs = tMs;
            _nextNotchMs = 0;
            _suppressedSaid = false;
        }
        if (_zone == 0 || tMs - _zoneSinceMs < config.ScrollStartMs || tMs < _nextNotchMs) return;
        var scrolling = tMs - _zoneSinceMs - config.ScrollStartMs;
        _nextNotchMs = tMs + (scrolling >= config.ScrollFastAfterMs ? config.ScrollFastEveryMs : config.ScrollEveryMs) - 5;
        var action = _zone > 0 ? TouchpadAction.ScrollUp : TouchpadAction.ScrollDown;
        if (whyNot is not null)
        {
            if (!_suppressedSaid) events.Add(new(TouchpadEvent.GestureOf(action), action, 1, GestureOutcome.Suppressed, whyNot, (int)(tMs - _zoneSinceMs), 0));
            _suppressedSaid = true;
            return;
        }
        events.Add(new(TouchpadEvent.GestureOf(action), action, 1, GestureOutcome.Fired, null, (int)(tMs - _zoneSinceMs), 0));
    }

    private void Track((double X, double Y, double Size) palm, bool four, long tMs)
    {
        // Pixels, the user's way round: the user's right is the image's left (unless hands.camera_mirrored); up positive.
        var ux = config.CameraMirrored ? palm.X : -palm.X;
        var uy = -palm.Y;
        _refSize = _track.Count == 0 ? palm.Size : _refSize + 0.1 * (palm.Size - _refSize);
        _track.Add((tMs, ux, uy, palm.Size));
        _track.RemoveAll(q => tMs - q.T > 1000);
        if (_rest is not null && _candidate is null)
        {
            _restFrames++;
            if (four) _restFours++;
        }
    }

    private void Swipe(List<TouchpadEvent> events, GestureSuppressed? whyNot, bool four, long tMs)
    {
        // Still for swipe_still_ms: the hand rests here (and a swipe from here may start).
        var still = _track.Where(q => tMs - q.T <= config.SwipeStillMs).ToList();
        if (still.Count >= 3 && tMs - _track[0].T >= config.SwipeStillMs
            && Range(still, q => q.X) < config.SwipeStillRange && Range(still, q => q.Y) < config.SwipeStillRange)
        {
            _rest = (still.Average(q => q.X), still.Average(q => q.Y));
            _restMs = tMs;
            _restFrames = 1;
            _restFours = four ? 1 : 0;
            return;
        }
        if (_rest is not { } rest) return;
        if (tMs - _restMs > config.SwipeMs)
        {
            _rest = null; // too slow: a drift, not a swipe
            return;
        }
        var last = _track[^1];
        if (Direction((last.X - rest.X) / _refSize, (last.Y - rest.Y) / _refSize, Fours()) is { } move && move.Along >= config.SwipeDistance)
            Fire(events, whyNot, tMs, move.Action, move.Along);
    }

    /// <summary>
    /// Three or four fingers ended (the hand vanished or the pose changed, held hands.pose_confirm_ms) right after a
    /// quick move from where the hand rested: a swipe too quick for the camera (a hand blurs at 30 frames a second).
    /// </summary>
    private void Flick(List<TouchpadEvent> events, GestureSuppressed? whyNot, long brokeMs)
    {
        if (_rest is not { } rest) return;
        var before = _track.Where(q => q.T < brokeMs).ToList();
        if (before.Count < 2) return;
        var last = before[^1];
        if (Direction((last.X - rest.X) / _refSize, (last.Y - rest.Y) / _refSize, Fours()) is not { } move || move.Along < config.FlickMin) return;
        // A hand that vanishes going down is mostly a hand put down: the desktop only for a swipe followed all the way.
        if (move.Action == TouchpadAction.ShowDesktop) return;
        // Fast at the end (its last 100 ms), the same way.
        var end = before.Where(q => last.T - q.T <= 100).ToList();
        if (end.Count < 2) return;
        if (Direction((end[^1].X - end[0].X) / _refSize, (end[^1].Y - end[0].Y) / _refSize, Fours(), any: true) is not { } fast || fast.Action != move.Action) return;
        var seconds = Math.Max((end[^1].T - end[0].T) / 1000.0, 0.033);
        if (fast.Along / seconds >= config.FlickSpeed) Fire(events, whyNot, brokeMs, move.Action, move.Along);
    }

    /// <summary>The share of frames since the rest point with all four fingers up.</summary>
    private double Fours() => _restFrames == 0 ? 0 : (double)_restFours / _restFrames;

    /// <summary>
    /// A move (palm sizes, the user's way round) as a swipe: mostly sideways (hands.swipe_dominance times the other
    /// way) the tabs; mostly up or down with four fingers up for most of it, Task View or the desktop. Null otherwise
    /// (<paramref name="any"/>: up or down counts without four fingers, for a flick's last frames).
    /// </summary>
    private (TouchpadAction Action, double Along)? Direction(double dx, double dy, double fours, bool any = false)
    {
        if (Math.Abs(dx) >= config.SwipeDominance * Math.Abs(dy) && Math.Abs(dx) > 0)
            return (dx > 0 ? TouchpadAction.NextTab : TouchpadAction.PreviousTab, Math.Abs(dx));
        if (Math.Abs(dy) >= config.SwipeDominance * Math.Abs(dx) && Math.Abs(dy) > 0 && (any || config.SwipeUpDownFingers == 3 || fours >= 0.5))
            return (dy > 0 ? TouchpadAction.TaskView : TouchpadAction.ShowDesktop, Math.Abs(dy));
        return null;
    }

    private void Fire(List<TouchpadEvent> events, GestureSuppressed? whyNot, long tMs, TouchpadAction action, double along)
    {
        _rest = null;
        var held = (int)(tMs - _poseSinceMs);
        // The return stroke of the swipe just made (a hand that rested at the far end): held back.
        var reason = whyNot ?? (_lastSwipe is { } before && before.Action == TouchpadEvent.Opposite(action) && tMs - before.T < config.SwipeReverseMs
            ? GestureSuppressed.Refractory : null);
        if (reason is null) _lastSwipe = (tMs, action);
        events.Add(new(TouchpadEvent.GestureOf(action), action, 1, reason is null ? GestureOutcome.Fired : GestureOutcome.Suppressed, reason, held, Math.Round(along, 2)));
    }

    private double Range(List<(long T, double X, double Y, double Size)> points, Func<(long T, double X, double Y, double Size), double> axis) =>
        (points.Max(axis) - points.Min(axis)) / Math.Max(_refSize, 1);
}
