using Assistant.Contracts;

namespace Assistant.Vision;

/// <summary>Which fingers a hand holds up (21 Dec 2026): the pose the touchpad gestures go by.</summary>
public enum FingerPose
{
    /// <summary>No hand, or fingers in no pose below.</summary>
    None,
    /// <summary>Index and middle up, ring and little finger down (the thumb does not count): two-finger scroll.</summary>
    Two,
    /// <summary>
    /// Index, middle and ring up, the little finger either way (it rises with the ring finger in most hands: the first
    /// recording read it at 1.22-1.33): three-finger swipe. An open hand counts too.
    /// </summary>
    Three,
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
            (true, true, true, _) => FingerPose.Three,
            _ => FingerPose.None,
        };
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
    /// <summary>Alt+Tab: the app used before this one.</summary>
    NextApp,
    /// <summary>Alt+Shift+Tab.</summary>
    PreviousApp,
    /// <summary>Win+Tab.</summary>
    TaskView,
    /// <summary>Win+D.</summary>
    ShowDesktop,
}

/// <summary>A touchpad gesture that fired or was held back.</summary>
/// <param name="Gesture">two_finger_scroll, three_finger_swipe.</param>
/// <param name="Amount">Scroll: wheel notches; a swipe: 1.</param>
/// <param name="Distance">How far the hand moved for it, in palm sizes.</param>
public sealed record TouchpadEvent(string Gesture, TouchpadAction Action, int Amount, GestureOutcome Outcome, GestureSuppressed? Reason, int HeldMs, double Distance)
{
    public string ActionWire => Wire(Action);

    public static string Wire(TouchpadAction action) => action switch
    {
        TouchpadAction.ScrollUp => "scroll_up",
        TouchpadAction.ScrollDown => "scroll_down",
        TouchpadAction.NextApp => "next_app",
        TouchpadAction.PreviousApp => "previous_app",
        TouchpadAction.TaskView => "task_view",
        _ => "show_desktop",
    };

    /// <summary>The keys a swipe presses (Block 10 wire names), empty for a scroll.</summary>
    public static string[] Keys(TouchpadAction action) => action switch
    {
        TouchpadAction.NextApp => ["alt", "tab"],
        TouchpadAction.PreviousApp => ["alt", "shift", "tab"],
        TouchpadAction.TaskView => ["win", "tab"],
        TouchpadAction.ShowDesktop => ["win", "d"],
        _ => [],
    };
}

/// <summary>
/// --gesture=hands (21 Dec 2026): Windows touchpad gestures with the hand in the air. Two fingers up (index and middle),
/// held hands.engage_ms, then moved up or down: the wheel, a notch for every hands.scroll_step palm sizes, sent at most
/// every hands.scroll_every_ms (natural, as Windows' touchpad default: the page follows the hand). Three fingers up
/// (index, middle, ring; the little finger either way), held hands.engage_ms, then moved hands.swipe_distance palm
/// sizes within hands.swipe_ms, or quickly enough that the camera loses the hand (a flick: see <see cref="Flick"/>):
/// right / left switch apps, up Task View, down the desktop; one swipe per pose (lower the hand or change the pose for
/// the next). Moves are in pixels over a slowly followed palm size, so a hand that blurs or comes closer does not
/// seem to move. Directions are the user's: the camera's image is not mirrored. Pure: frames in, events out.
/// </summary>
public sealed class TouchpadGestures(HandsConfig config)
{
    private FingerPose _pose;
    private long _poseSinceMs;
    private int _missing;
    private bool _engaged;
    private bool _swiped;
    private bool _suppressedSaid;
    private double _smoothX, _smoothY; // pixels, the user's way round (right and up positive): the scroll
    private double _lastY;
    private double _refSize;           // the palm's size, slowly followed: a blur or a hand coming closer changes it at once
    private double _scrollAcc;
    private int _pendingNotches;
    private long _lastSendMs;
    private readonly Queue<(long T, double X, double Y, double Size)> _track = new();

    /// <summary>Frames without a hand (or with another pose) that still keep the pose (the model blinks).</summary>
    public const int MissingFrames = 3;

    /// <summary>How much of each frame's move the smoothed position takes (1: none smoothed).</summary>
    private const double Smoothing = 0.7;

    /// <summary>The pose engaged now (None: none), for the console.</summary>
    public FingerPose Engaged => _engaged ? _pose : FingerPose.None;

    /// <summary>The pose seen last frame, for the console.</summary>
    public FingerPose Seen { get; private set; }

    public List<TouchpadEvent> Update(HandObservation? hand, GestureSuppressed? whyNot, long tMs) =>
        hand is null || hand.World.Length < 63 || hand.Landmarks.Length < 63
            ? Update(null, null, whyNot, tMs)
            : Update(Fingers.Ratios(hand.World), Fingers.Palm(hand.Landmarks), whyNot, tMs);

    /// <summary>One frame from its numbers (a recorded stream's vision.frame hand.fingers and hand.palm); nulls: no hand.</summary>
    public List<TouchpadEvent> Update(IReadOnlyList<double>? ratios, (double X, double Y, double Size)? palm, GestureSuppressed? whyNot, long tMs)
    {
        var events = new List<TouchpadEvent>();
        var pose = ratios is null || palm is null ? FingerPose.None : Fingers.PoseOf(ratios, config.FingerUpRatio);
        Seen = pose;
        if (pose != _pose)
        {
            // The three fingers vanished or changed: a fast move just before is a swipe the camera could not follow
            // (a quick hand blurs at 30 frames a second and the hand model loses it).
            if (_missing == 0 && _pose == FingerPose.Three && _engaged && !_swiped) Flick(events, whyNot, tMs);
            // A blink of the model or of one finger keeps the pose for a few frames.
            if (_pose != FingerPose.None && ++_missing <= MissingFrames) return events;
            _pose = pose;
            _poseSinceMs = tMs;
            _engaged = false;
            _swiped = false;
            _suppressedSaid = false;
            _track.Clear();
            _missing = 0;
            if (pose == FingerPose.None) return events;
        }
        _missing = 0;
        if (pose == FingerPose.None || palm is null) return events;

        var (x, y, size) = palm.Value;
        if (size < 1) return events;
        // Pixels, the user's way round: the user's right is the image's left (unless hands.camera_mirrored).
        var ux = config.CameraMirrored ? x : -x;
        var uy = -y;
        if (pose == FingerPose.Three)
        {
            // Raw points from the pose's first frame: a quick swipe starts as the fingers come up.
            _track.Enqueue((tMs, ux, uy, size));
            while (_track.Count > 0 && tMs - _track.Peek().T > Math.Max(config.SwipeMs, config.FlickMs)) _track.Dequeue();
        }
        if (!_engaged)
        {
            if (tMs - _poseSinceMs < config.EngageMs) return events;
            _engaged = true;
            _smoothX = ux;
            _smoothY = uy;
            _lastY = uy;
            _refSize = size;
            _scrollAcc = 0;
            _pendingNotches = 0;
            _lastSendMs = tMs;
        }
        _smoothX += Smoothing * (ux - _smoothX);
        _smoothY += Smoothing * (uy - _smoothY);
        _refSize += 0.1 * (size - _refSize);

        if (pose == FingerPose.Two) Scroll(events, whyNot, tMs);
        else Swipe(events, whyNot, tMs);
        return events;
    }

    private void Scroll(List<TouchpadEvent> events, GestureSuppressed? whyNot, long tMs)
    {
        // Natural: the hand up moves the page up, which is the wheel down (further into the page).
        var moved = (_smoothY - _lastY) / _refSize; // palm sizes
        _lastY = _smoothY;
        _scrollAcc += config.ScrollNatural ? -moved : moved;
        var notches = (int)(_scrollAcc / config.ScrollStep); // toward zero: jitter under a step never scrolls
        _scrollAcc -= notches * config.ScrollStep;
        _pendingNotches += notches; // positive: up
        if (_pendingNotches == 0 || tMs - _lastSendMs < config.ScrollEveryMs) return;
        var amount = Math.Min(Math.Abs(_pendingNotches), 10);
        var action = _pendingNotches > 0 ? TouchpadAction.ScrollUp : TouchpadAction.ScrollDown;
        _pendingNotches = 0;
        _lastSendMs = tMs;
        if (whyNot is not null)
        {
            if (!_suppressedSaid) events.Add(new("two_finger_scroll", action, amount, GestureOutcome.Suppressed, whyNot, (int)(tMs - _poseSinceMs), 0));
            _suppressedSaid = true;
            return;
        }
        events.Add(new("two_finger_scroll", action, amount, GestureOutcome.Fired, null, (int)(tMs - _poseSinceMs), Math.Round(amount * config.ScrollStep, 2)));
    }

    private void Swipe(List<TouchpadEvent> events, GestureSuppressed? whyNot, long tMs)
    {
        if (_swiped) return;
        // Followed all the way: swipe_distance palm sizes within swipe_ms.
        var window = _track.Where(p => tMs - p.T <= config.SwipeMs).ToList();
        if (Along(window) is { } move && move.Along >= config.SwipeDistance) Fire(events, whyNot, tMs, move.Action, move.Along);
    }

    /// <summary>
    /// The pose ended right after a fast move: at least hands.flick_min palm sizes in the last hands.flick_ms, mostly
    /// one way, ending at hands.flick_speed palm sizes a second or more (over its last 100 ms).
    /// </summary>
    private void Flick(List<TouchpadEvent> events, GestureSuppressed? whyNot, long tMs)
    {
        if (_track.Count < 2) return;
        var lastT = _track.Last().T;
        var recent = _track.Where(p => lastT - p.T <= config.FlickMs).ToList();
        if (Along(recent) is not { } move || move.Along < config.FlickMin) return;
        // A hand that vanishes going down is mostly a hand put down: the desktop only for a swipe followed all the way.
        if (move.Action == TouchpadAction.ShowDesktop) return;
        // The speed at the end (the last 100 ms), the same way: a hand still before the move does not slow it down.
        var end = recent.Where(p => lastT - p.T <= 100).ToList();
        if (Along(end) is not { } last || last.Action != move.Action) return;
        var seconds = Math.Max((end[^1].T - end[0].T) / 1000.0, 0.033);
        if (last.Along / seconds >= config.FlickSpeed) Fire(events, whyNot, tMs, move.Action, move.Along);
    }

    /// <summary>The move from the first point to the last, in palm sizes (the points' median size), and its direction; null when not mostly one way.</summary>
    private static (TouchpadAction Action, double Along)? Along(List<(long T, double X, double Y, double Size)> points)
    {
        if (points.Count < 2) return null;
        var size = points.Select(p => p.Size).Order().ElementAt(points.Count / 2);
        if (size < 1) return null;
        var dx = (points[^1].X - points[0].X) / size;
        var dy = (points[^1].Y - points[0].Y) / size;
        var (along, across) = Math.Abs(dx) >= Math.Abs(dy) ? (Math.Abs(dx), Math.Abs(dy)) : (Math.Abs(dy), Math.Abs(dx));
        if (along < 2 * across) return null;
        var action = Math.Abs(dx) >= Math.Abs(dy)
            ? (dx > 0 ? TouchpadAction.NextApp : TouchpadAction.PreviousApp)
            : (dy > 0 ? TouchpadAction.TaskView : TouchpadAction.ShowDesktop);
        return (action, along);
    }

    private void Fire(List<TouchpadEvent> events, GestureSuppressed? whyNot, long tMs, TouchpadAction action, double along)
    {
        _swiped = true;
        events.Add(new("three_finger_swipe", action, 1, whyNot is null ? GestureOutcome.Fired : GestureOutcome.Suppressed, whyNot,
            (int)(tMs - _poseSinceMs), Math.Round(along, 2)));
    }
}
