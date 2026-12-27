using Assistant.Contracts;

namespace Assistant.Vision;

/// <summary>Which fingers a hand holds up (21 Dec 2026): the pose the touchpad gestures go by.</summary>
public enum FingerPose
{
    /// <summary>No hand, or fingers in no pose below.</summary>
    None,
    /// <summary>The index finger alone up: point it up / down to scroll (21 Dec 2026, hands.one_finger).</summary>
    One,
    /// <summary>Index and middle up, ring and little finger down: held up / down, the top / end of the page; right / left changes tab.</summary>
    Two,
    /// <summary>Index, middle and ring up, the little finger down: swipe right / left to change app.</summary>
    Three,
    /// <summary>All four up (an open hand): held straight up, Task View; pointing down, the desktop.</summary>
    Four,
    /// <summary>The four fingers folded, the thumb out: pointing left, back; right, forward.</summary>
    Thumb,
    /// <summary>Index and little finger up, middle and ring down (the "rock" sign), held: copy (21 Dec 2026).</summary>
    Rock,
    /// <summary>The thumb and little finger out, the other three folded (the "call me" sign), held: paste (21 Dec 2026).</summary>
    Call,
    /// <summary>The little finger alone up, the thumb tucked in, held: mute (22 Dec 2026).</summary>
    Little,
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

    public static FingerPose Pose(HandObservation? hand, double ratio, double thumbOut = 0.8) =>
        hand is null ? FingerPose.None : PoseOf(Ratios(hand.World), ratio, ThumbOut(hand.World), thumbOut);

    /// <summary>
    /// The pose from the four finger ratios (<see cref="Ratios"/>) and, for <see cref="FingerPose.Thumb"/>, how far the
    /// thumb is out (<see cref="ThumbOut"/>, at least <paramref name="thumbOutRatio"/> with all four fingers down).
    /// </summary>
    public static FingerPose PoseOf(IReadOnlyList<double> ratios, double ratio, double? thumbOut = null, double thumbOutRatio = 0.8)
    {
        if (ratios.Count < 4) return FingerPose.None;
        var up = ratios.Select(r => r >= ratio).ToArray();
        return (up[0], up[1], up[2], up[3]) switch
        {
            (true, false, false, false) => FingerPose.One,
            (true, true, false, false) => FingerPose.Two,
            (true, true, true, false) => FingerPose.Three,
            (true, true, true, true) => FingerPose.Four,
            (true, false, false, true) => FingerPose.Rock,
            (false, false, false, false) when thumbOut >= thumbOutRatio => FingerPose.Thumb,
            (false, false, false, true) when thumbOut >= thumbOutRatio => FingerPose.Call,
            // The thumb clearly in: between the two it could be the "call me" sign half made.
            (false, false, false, true) when thumbOut <= thumbOutRatio - LittleThumbGap => FingerPose.Little,
            _ => FingerPose.None,
        };
    }

    /// <summary>The little finger alone is mute when the thumb is this much further in than "out" (between: no pose).</summary>
    public const double LittleThumbGap = 0.1;

    /// <summary>
    /// How far the thumb is out: its tip's distance from the middle finger's base over the palm's length (wrist to
    /// middle finger base), from the world points. Tucked into a fist about 0.3-0.6; out to the side (hitchhiking)
    /// about 1.1; 0 without the 21 points.
    /// </summary>
    public static double ThumbOut(ReadOnlySpan<float> world)
    {
        if (world.Length < 63) return 0;
        var palm = Distance(world, Wrist, 9);
        return palm > 1e-6 ? Distance(world, 4, 9) / palm : 0;
    }

    /// <summary>Which way the thumb points, from its base (MCP) to its tip in the image: degrees as <see cref="Pointing"/>.</summary>
    public static double? ThumbPointing(ReadOnlySpan<float> image, bool mirrored)
    {
        if (image.Length < 63) return null;
        double vx = image[4 * 3] - image[2 * 3];
        double vy = image[4 * 3 + 1] - image[2 * 3 + 1];
        if (Math.Abs(vx) + Math.Abs(vy) < 1e-3) return null;
        var right = mirrored ? vx : -vx;
        return Math.Round(Math.Atan2(right, -vy) * 180 / Math.PI, 1);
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

    /// <summary>Which way the index finger alone points (one finger: a folded middle finger would pull the two-finger way off), degrees as <see cref="Pointing"/>.</summary>
    public static double? IndexPointing(ReadOnlySpan<float> image, bool mirrored)
    {
        if (image.Length < 63) return null;
        double vx = image[8 * 3] - image[5 * 3];
        double vy = image[8 * 3 + 1] - image[5 * 3 + 1];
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
    /// <summary>Ctrl+Tab (two fingers pointing right).</summary>
    NextTab,
    /// <summary>Ctrl+Shift+Tab (two fingers pointing left).</summary>
    PreviousTab,
    /// <summary>Alt+Tab (three fingers swiped right).</summary>
    NextApp,
    /// <summary>Alt+Shift+Tab (three fingers swiped left).</summary>
    PreviousApp,
    /// <summary>Win+Tab (four fingers held straight up).</summary>
    TaskView,
    /// <summary>Win+D (four fingers held pointing down).</summary>
    ShowDesktop,
    /// <summary>Alt+Left, the page before (the thumb pointing left).</summary>
    Back,
    /// <summary>Alt+Right (the thumb pointing right).</summary>
    Forward,
    /// <summary>Ctrl+C (the rock sign held, 21 Dec 2026).</summary>
    Copy,
    /// <summary>Ctrl+V (the "call me" sign held, 21 Dec 2026).</summary>
    Paste,
    /// <summary>Ctrl+Home (two fingers held pointing up, 22 Dec 2026).</summary>
    PageTop,
    /// <summary>Ctrl+End (two fingers held pointing down).</summary>
    PageEnd,
    /// <summary>Ctrl+wheel up at the pointer (the L opened, 21 Dec 2026).</summary>
    ZoomIn,
    /// <summary>Ctrl+wheel down at the pointer (the L closed).</summary>
    ZoomOut,
    /// <summary>The volume up a step (thumbs up with no question open, 22 Dec 2026, <see cref="ThumbRules"/>).</summary>
    VolumeUp,
    /// <summary>The volume down a step (thumbs down with no question open).</summary>
    VolumeDown,
    /// <summary>Mute, or sound again (the little finger alone held).</summary>
    Mute,
}

/// <summary>A touchpad gesture that fired or was held back.</summary>
/// <param name="Gesture">two_finger_scroll, two_finger_point, three_finger_swipe, four_finger_point, thumb_point.</param>
/// <param name="Amount">Scroll: wheel notches; volume: percent; others: 1.</param>
/// <param name="Distance">A swipe: how far the hand moved from where it rested, in palm sizes; others: 0.</param>
public sealed record TouchpadEvent(string Gesture, TouchpadAction Action, int Amount, GestureOutcome Outcome, GestureSuppressed? Reason, int HeldMs, double Distance)
{
    public string ActionWire => Wire(Action);

    public static string Wire(TouchpadAction action) => action switch
    {
        TouchpadAction.ScrollUp => "scroll_up",
        TouchpadAction.ScrollDown => "scroll_down",
        TouchpadAction.NextTab => "next_tab",
        TouchpadAction.PreviousTab => "previous_tab",
        TouchpadAction.NextApp => "next_app",
        TouchpadAction.PreviousApp => "previous_app",
        TouchpadAction.TaskView => "task_view",
        TouchpadAction.ShowDesktop => "show_desktop",
        TouchpadAction.Back => "back",
        TouchpadAction.Copy => "copy",
        TouchpadAction.Paste => "paste",
        TouchpadAction.PageTop => "page_top",
        TouchpadAction.PageEnd => "page_end",
        TouchpadAction.VolumeUp => "volume_up",
        TouchpadAction.VolumeDown => "volume_down",
        TouchpadAction.Mute => "mute",
        TouchpadAction.ZoomIn => "zoom_in",
        TouchpadAction.ZoomOut => "zoom_out",
        _ => "forward",
    };

    /// <summary>The gesture's name in the vision log and the intent: by the action.</summary>
    public static string GestureOf(TouchpadAction action) => action switch
    {
        TouchpadAction.ScrollUp or TouchpadAction.ScrollDown => "two_finger_scroll",
        TouchpadAction.NextTab or TouchpadAction.PreviousTab or TouchpadAction.PageTop or TouchpadAction.PageEnd => "two_finger_point",
        TouchpadAction.NextApp or TouchpadAction.PreviousApp => "three_finger_swipe",
        TouchpadAction.TaskView or TouchpadAction.ShowDesktop => "four_finger_point",
        TouchpadAction.Copy => "rock_sign",
        TouchpadAction.Paste => "call_sign",
        TouchpadAction.VolumeUp => "thumbs_up",
        TouchpadAction.VolumeDown => "thumbs_down",
        TouchpadAction.Mute => "little_finger",
        TouchpadAction.ZoomIn or TouchpadAction.ZoomOut => PinchZoom.Id,
        _ => "thumb_point",
    };

    /// <summary>The keys it presses (Block 10 wire names), empty for a scroll and the volume.</summary>
    public static string[] Keys(TouchpadAction action) => action switch
    {
        TouchpadAction.NextTab => ["ctrl", "tab"],
        TouchpadAction.PreviousTab => ["ctrl", "shift", "tab"],
        TouchpadAction.NextApp => ["alt", "tab"],
        TouchpadAction.PreviousApp => ["alt", "shift", "tab"],
        TouchpadAction.TaskView => ["win", "tab"],
        TouchpadAction.ShowDesktop => ["win", "d"],
        TouchpadAction.Back => ["alt", "left"],
        TouchpadAction.Forward => ["alt", "right"],
        TouchpadAction.Copy => ["ctrl", "c"],
        TouchpadAction.Paste => ["ctrl", "v"],
        TouchpadAction.PageTop => ["ctrl", "home"],
        TouchpadAction.PageEnd => ["ctrl", "end"],
        _ => [],
    };

    /// <summary>The opposite action (a return stroke would make it).</summary>
    public static TouchpadAction Opposite(TouchpadAction action) => action switch
    {
        TouchpadAction.ScrollUp => TouchpadAction.ScrollDown,
        TouchpadAction.ScrollDown => TouchpadAction.ScrollUp,
        TouchpadAction.NextTab => TouchpadAction.PreviousTab,
        TouchpadAction.PreviousTab => TouchpadAction.NextTab,
        TouchpadAction.NextApp => TouchpadAction.PreviousApp,
        TouchpadAction.PreviousApp => TouchpadAction.NextApp,
        TouchpadAction.TaskView => TouchpadAction.ShowDesktop,
        TouchpadAction.ShowDesktop => TouchpadAction.TaskView,
        TouchpadAction.Back => TouchpadAction.Forward,
        TouchpadAction.Copy => TouchpadAction.Paste,
        TouchpadAction.Paste => TouchpadAction.Copy,
        TouchpadAction.PageTop => TouchpadAction.PageEnd,
        TouchpadAction.PageEnd => TouchpadAction.PageTop,
        TouchpadAction.VolumeUp => TouchpadAction.VolumeDown,
        TouchpadAction.VolumeDown => TouchpadAction.VolumeUp,
        TouchpadAction.Mute => TouchpadAction.Mute,
        TouchpadAction.ZoomIn => TouchpadAction.ZoomOut,
        TouchpadAction.ZoomOut => TouchpadAction.ZoomIn,
        _ => TouchpadAction.Back,
    };
}

/// <summary>Which way fingers point, by hands.point_angle: within it of straight up, down, right or left, else none.</summary>
public enum PointZone
{
    None,
    Up,
    Down,
    Right,
    Left,
}

/// <summary>
/// --gesture=hands (21 Dec 2026, third version, the user's layout): Windows touchpad gestures with the hand in the air.
/// A pose counts once it has held hands.pose_confirm_ms (a finger misread for a frame or two in a move does not end it)
/// and hands.engage_ms. Pointing is within hands.point_angle degrees of straight up, down, right or left.
/// <list type="bullet">
/// <item>One finger (the index) pointing up / down: the wheel up / down while it points (the first notch after
/// hands.scroll_start_ms, then every hands.scroll_every_ms, every hands.scroll_fast_every_ms after
/// hands.scroll_fast_after_ms).</item>
/// <item>Two fingers (index, middle) held pointing up / down for hands.page_hold_ms (22 Dec 2026): the top / the end of the
/// page, once a hold (page_hold_ms 0: they scroll, as one finger does). Pointing right / left: the next tab / the tab
/// before after hands.tab_hold_ms, again every hands.tab_repeat_ms while they point (0: once).</item>
/// <item>Three fingers (index, middle, ring; four count too), held still (hands.swipe_still_ms within
/// hands.swipe_still_range palm sizes): where the hand rests. Moved hands.swipe_distance palm sizes from there within
/// hands.swipe_ms, mostly sideways: the next app (to the user's right) or the one before (left). The opposite swipe
/// waits hands.swipe_reverse_ms (the way back; held back as refractory). A quick swipe the camera loses (the hand
/// blurs and vanishes) counts from the rest point too (hands.flick_min palm sizes, ending at hands.flick_speed).</item>
/// <item>Four fingers held straight up and still (within <see cref="HoldRange"/> palm sizes) for hands.four_hold_ms: Task
/// View; pointing down (with <see cref="FourDown"/>'s lower line): the desktop.</item>
/// <item>The thumb out (hands.thumb_out_ratio), the four fingers folded, pointing left for hands.thumb_hold_ms: back;
/// right: forward. (Thumbs up and down stay the classifier's yes and no.)</item>
/// <item>21 Dec 2026: the rock sign (index and little finger up) held hands.copy_hold_ms: copy (Ctrl+C); the "call me"
/// sign (thumb and little finger out) held hands.paste_hold_ms: paste (Ctrl+V). Once a hold (hands.copy_paste).</item>
/// <item>22 Dec 2026: the little finger alone up (the thumb tucked in) held hands.mute_hold_ms: mute, or sound again, once
/// a hold. Thumbs up and down with no question open are the volume (<see cref="ThumbRules"/>).</item>
/// <item>21 Dec 2026: the index finger wagged scrolls (<see cref="FingerWag"/>).</item>
/// </list>
/// A hold (two fingers up / down, four fingers, the thumb) fires once, and again only after the hand has left it hands.hold_again_ms. No swipe
/// while the fingers point more than hands.swipe_max_angle degrees from straight up (a hand turning over).
/// Moves are in pixels over a slowly followed palm size. Directions are the user's: the camera's image is not mirrored.
/// Pure: frames in, events out.
/// </summary>
public sealed class TouchpadGestures(HandsConfig config)
{
    private FingerPose _pose;          // the pose that counts (Three stands for Three and Four: they share the swipe)
    private long _poseSinceMs;
    private FingerPose? _candidate;    // a different pose seen, not yet held hands.pose_confirm_ms
    private long _candidateSinceMs;
    private long? _leftPoseMs;         // the first frame not in the pose that counts (a quick swipe ends there)
    private bool _engaged;

    // Pointing (two fingers, four fingers, the thumb).
    private PointZone _zone;
    private long _zoneSinceMs;
    private long _nextMs;
    private bool _zoneSaid;            // the zone fired once (four fingers, the thumb) or was said held back
    private long? _tabSinceMs;         // two fingers (not one) pointing sideways since ...
    private long? _tabOneSinceMs;      // ... and one finger since (held pose_confirm_ms, it starts the tab again)
    private readonly Queue<(long T, bool One)> _oneWindow = new(); // pointing up / down: the last scroll_start_ms, one finger or two
    private long? _scrollSinceMs;      // pointing up / down with one finger (in half or more of those frames) since
    private readonly Queue<(long T, bool Four)> _fourWindow = new(); // four fingers: the last four_hold_ms, all four up or not
    private (double X, double Y)? _holdAt; // four fingers: where the hold started (a hand that moves starts it again)

    // Holds (four fingers, the thumb): a hold starts when the hand makes it and ends once the hand has left it
    // hands.hold_again_ms (a frame or two out of it does not end it); it fires once, after its hold time.
    private TouchpadAction? _hold;
    private long _holdSinceMs;
    private long? _holdAwayMs;
    private bool _holdFired;
    private TouchpadAction? _holdWants;    // this frame: the hold the hand makes (null: none) ...
    private bool _holdReady;               // ... its fingers right and still long enough ...
    private int _holdMs;                   // ... and how long it takes
    private readonly Queue<(long T, bool In)> _holdWindow = new(); // the hold's last _holdMs: which frames made it

    /// <summary>Four fingers: a hold starts again when the palm moves this many palm sizes from where it started.</summary>
    public const double HoldRange = 0.3;

    // Swipes.
    private readonly List<(long T, double X, double Y, double Size, bool Four)> _track = [];
    private double _refSize;           // the palm's size, slowly followed: a blur or a hand coming closer changes it at once
    private (double X, double Y)? _rest;
    private double? _lastAngle;            // which way the fingers pointed last (a swipe needs them up-ish)
    private long _restMs;
    private (long T, TouchpadAction Action)? _lastSwipe;

    // 21 Dec 2026: the index finger wagged scrolls (FingerWag); said once a wag when held back.
    private readonly FingerWag _wag = new(config);
    private bool _wagSaid;

    // 21 Dec 2026: the L opened and closed zooms (PinchZoom).
    private readonly PinchZoom _zoom = new(config);

    /// <summary>The L: zooming (true) or being held to start it.</summary>
    public bool Zooming => _zoom.Armed;

    /// <summary>The pose that counts now, engaged (None: none), for the console and the live window.</summary>
    public FingerPose Engaged => !_engaged ? FingerPose.None : _pose == FingerPose.Three && Seen == FingerPose.Four ? FingerPose.Four : _pose;

    /// <summary>The pose seen last frame, for the console.</summary>
    public FingerPose Seen { get; private set; }

    /// <summary>Which way the fingers (or the thumb) pointed last frame, degrees (0 up, 90 the user's right), else null.</summary>
    public double? Angle { get; private set; }

    /// <summary>The pointing zone of the engaged pose, and how long it has held (ms), for the live window.</summary>
    public PointZone Zone => _engaged ? _zone : PointZone.None;

    public long ZoneHeldMs { get; private set; }

    /// <summary>One finger (two when hands.page_hold_ms is 0): +1 scrolling up, -1 down, 0 neither.</summary>
    public int ScrollZone => _engaged && _pose == FingerPose.Two && _scrollSinceMs is not null ? _zone switch { PointZone.Up => 1, PointZone.Down => -1, _ => 0 } : 0;

    /// <summary>
    /// The thumb points left or right (back, forward), or makes the "call me" sign (paste): the classifier's thumbs up
    /// and down (yes, no) do not count then, a sideways thumb is easily read as one of them.
    /// </summary>
    public bool ThumbSideways => _engaged && ((_pose == FingerPose.Thumb && _zone is PointZone.Left or PointZone.Right) || _pose == FingerPose.Call);

    /// <summary>Three or four fingers: the hand rests (a swipe may start from here).</summary>
    public bool Resting => _engaged && _pose == FingerPose.Three && _rest is not null;

    /// <summary>The hand rests, so one finger is no pointing (<see cref="RestingHand"/>). For the next frame.</summary>
    public bool OneFingerRests { get; set; }

    public List<TouchpadEvent> Update(HandObservation? hand, GestureSuppressed? whyNot, long tMs) =>
        hand is null || hand.World.Length < 63 || hand.Landmarks.Length < 63
            ? Update(null, null, null, whyNot, tMs)
            : Update(Fingers.Ratios(hand.World), Fingers.Palm(hand.Landmarks), Fingers.Pointing(hand.Landmarks, config.CameraMirrored), whyNot, tMs,
                (Fingers.ThumbOut(hand.World), Fingers.ThumbPointing(hand.Landmarks, config.CameraMirrored)), Fingers.IndexPointing(hand.Landmarks, config.CameraMirrored), hand.Pinch);

    /// <summary>
    /// One frame from its numbers (a recorded stream's vision.frame hand.fingers, hand.palm, hand.angle, hand.thumb and
    /// hand.index_angle); nulls: no hand (an angle null: not known, the pointing keeps its zone; no index angle: the
    /// two-finger angle).
    /// </summary>
    public List<TouchpadEvent> Update(IReadOnlyList<double>? ratios, (double X, double Y, double Size)? palm, double? angle, GestureSuppressed? whyNot, long tMs,
        (double Out, double? Angle)? thumb = null, double? indexAngle = null, double? pinch = null)
    {
        _holdWants = null;
        _holdReady = false;
        var events = new List<TouchpadEvent>();
        Zoom(events, ratios, thumb?.Out, pinch, whyNot, tMs);
        events.AddRange(Step(ratios, palm, angle, whyNot, tMs, thumb, indexAngle ?? angle));
        Hold(events, whyNot, tMs);
        return events;
    }

    /// <summary>
    /// The holds (four fingers, the thumb): one fires once its hand has made it hands.four_hold_ms or
    /// hands.thumb_hold_ms, once; it ends (and may fire again) once the hand has left it hands.hold_again_ms, so the
    /// thumb read out of its zone for a frame or two, or the little finger read down, does not repeat it.
    /// </summary>
    private void Hold(List<TouchpadEvent> events, GestureSuppressed? whyNot, long tMs)
    {
        var wants = _holdWants;
        if (_hold is { } hold)
        {
            if (wants == hold)
            {
                _holdAwayMs = null;
            }
            else
            {
                _holdAwayMs ??= tMs;
                if (tMs - _holdAwayMs >= config.HoldAgainMs) _hold = null;
            }
        }
        if (_hold is { } current)
        {
            _holdWindow.Enqueue((tMs, wants == current));
            while (tMs - _holdWindow.Peek().T > _holdMs) _holdWindow.Dequeue();
        }
        if (wants is not { } action) return;
        if (_hold is null)
        {
            _hold = action;
            _holdSinceMs = tMs;
            _holdAwayMs = null;
            _holdFired = false;
            _holdWindow.Clear();
            _holdWindow.Enqueue((tMs, true));
        }
        // Made in most of its last frames (the user's fourth run: a thumb half out, in 55% of the frames, went forward).
        if (_hold != action || _holdFired || !_holdReady || tMs - _holdSinceMs < _holdMs
            || _holdWindow.Count(f => f.In) < 0.7 * _holdWindow.Count) return;
        _holdFired = true;
        Emit(events, whyNot, tMs, action, said: false);
    }

    /// <summary>
    /// Four fingers pointing down read lower than pointing up (the user's run: 1.05-1.25 a finger, 1.15-1.30 on
    /// average; two fingers pointing down keep the other two at 0.95 or less): every finger at least
    /// hands.four_down_min_ratio and on average hands.four_down_mean_ratio counts as four, pointing down.
    /// </summary>
    public static bool FourDown(IReadOnlyList<double> ratios, double? angle, HandsConfig config) =>
        ratios.Count >= 4 && angle is { } a && Math.Abs(a) >= 180 - config.FourAngle
        && ratios.Take(4).Min() >= config.FourDownMinRatio && ratios.Take(4).Average() >= config.FourDownMeanRatio;

    private List<TouchpadEvent> Step(IReadOnlyList<double>? ratios, (double X, double Y, double Size)? palm, double? angle, GestureSuppressed? whyNot, long tMs,
        (double Out, double? Angle)? thumb, double? indexAngle)
    {
        var events = new List<TouchpadEvent>();
        var seen = ratios is null || palm is null ? FingerPose.None : Fingers.PoseOf(ratios, config.FingerUpRatio, thumb?.Out, config.ThumbOutRatio);
        if (seen != FingerPose.Four && ratios is not null && palm is not null && FourDown(ratios, angle, config)) seen = FingerPose.Four;
        if (seen == FingerPose.One && (!config.OneFinger || OneFingerRests)) seen = FingerPose.None;
        if (seen is FingerPose.Rock or FingerPose.Call && !config.CopyPaste) seen = FingerPose.None;
        if (seen == FingerPose.Little && config.MuteHoldMs == 0) seen = FingerPose.None;
        Seen = seen;
        // The L (zoom) takes the index finger: no wag, no pointing scroll while it is held.
        if (!_zoom.Busy && !OneFingerRests) Wag(events, ratios, indexAngle, whyNot, tMs);
        else _wag.Reset();
        // One finger points by the index alone; two (and three, four) by index and middle.
        var pointing = seen == FingerPose.One ? indexAngle : angle;
        Angle = seen switch
        {
            FingerPose.One or FingerPose.Two or FingerPose.Four => pointing,
            FingerPose.Thumb => thumb?.Angle,
            _ => null,
        };
        // Families: four fingers swipe and hold as three (the little finger flickers); one finger scrolls as two (the
        // middle finger flickers).
        var family = seen switch
        {
            FingerPose.Four => FingerPose.Three,
            FingerPose.One => FingerPose.Two,
            _ => seen,
        };
        if (family != _pose)
        {
            _leftPoseMs ??= tMs;
            if (_candidate != family)
            {
                _candidate = family;
                _candidateSinceMs = tMs;
            }
            // A pose from no pose counts at once (engage_ms still applies); any other change once it has held.
            if (_pose == FingerPose.None || tMs - _candidateSinceMs >= config.PoseConfirmMs)
            {
                // A hand closing flickers through poses (thumb, one finger, fist) while it moves: a quick swipe ends
                // where the three fingers were first lost, not where the new pose was confirmed.
                if (_pose == FingerPose.Three && _engaged) Flick(events, whyNot, _leftPoseMs ?? _candidateSinceMs);
                _leftPoseMs = null;
                _pose = family;
                _poseSinceMs = _pose == FingerPose.None ? tMs : _candidateSinceMs;
                _candidate = null;
                _engaged = false;
                _track.Clear();
                _rest = null;
                SetZone(PointZone.None, tMs);
            }
        }
        else
        {
            _candidate = null;
            _leftPoseMs = null;
        }
        ZoneHeldMs = 0;
        if (_pose == FingerPose.None || palm is not { } p || p.Size < 1) return events;
        if (!_engaged && tMs - _poseSinceMs >= config.EngageMs) _engaged = true;
        if (_pose == FingerPose.Three) Track(p, tMs, seen == FingerPose.Four);
        // Judged only while the pose holds (a finger misread for a frame or two is tracked, not judged).
        if (!_engaged || _candidate is not null) return events;
        switch (_pose)
        {
            case FingerPose.Two:
                SetZone(ZoneOf(pointing), tMs);
                // A wag scrolls by its strokes: its finger passing straight up or down is no pointing.
                if (_zone is PointZone.Up or PointZone.Down) { if (!_wag.Wagging && !_zoom.Busy) ScrollOrPage(events, whyNot, tMs, seen); }
                else if (_zone is PointZone.Right or PointZone.Left) TabOrNot(events, whyNot, tMs, seen); // one finger sideways: nothing
                break;
            case FingerPose.Three:
                // Four fingers held up or down (within hands.four_angle: a left hand leans 30-55 degrees).
                SetZone(angle is not { } fourWay ? _zone
                    : Math.Abs(fourWay) <= config.FourAngle ? PointZone.Up
                    : Math.Abs(fourWay) >= 180 - config.FourAngle ? PointZone.Down
                    : PointZone.None, tMs);
                // Held still: a hand on the move (an app swipe with four fingers) starts the hold again.
                var at = (_track[^1].X, _track[^1].Y);
                var moved = false;
                if (_holdAt is not { } from || Math.Abs(at.X - from.X) > HoldRange * _refSize || Math.Abs(at.Y - from.Y) > HoldRange * _refSize)
                {
                    _holdAt = at;
                    _zoneSinceMs = tMs;
                    moved = true;
                }
                if (moved) _fourWindow.Clear();
                _fourWindow.Enqueue((tMs, seen == FingerPose.Four));
                while (tMs - _fourWindow.Peek().T > config.FourHoldMs) _fourWindow.Dequeue();
                if (_zone != PointZone.None && seen == FingerPose.Four && !moved)
                {
                    // Three fingers (the little finger read down) leave the hold; it is ready once the hand has been
                    // still four_hold_ms with all four up in most of those frames.
                    _holdWants = _zone == PointZone.Up ? TouchpadAction.TaskView : TouchpadAction.ShowDesktop;
                    _holdMs = config.FourHoldMs;
                    _holdReady = tMs - _zoneSinceMs >= config.FourHoldMs && _fourWindow.Count(f => f.Four) >= 0.7 * _fourWindow.Count;
                }
                Swipe(events, whyNot, tMs, angle);
                break;
            case FingerPose.Rock or FingerPose.Call:
                // Held still (no zone): copy / paste once a hold, like the thumb's back and forward.
                _holdWants = _pose == FingerPose.Rock ? TouchpadAction.Copy : TouchpadAction.Paste;
                _holdMs = _pose == FingerPose.Rock ? config.CopyHoldMs : config.PasteHoldMs;
                _holdReady = true;
                break;
            case FingerPose.Little:
                _holdWants = TouchpadAction.Mute;
                _holdMs = config.MuteHoldMs;
                _holdReady = true;
                break;
            case FingerPose.Thumb:
                // Left or right: hands.thumb_angle or more from straight up or down (thumbs up and down are yes and no).
                SetZone(thumb?.Angle is not { } thumbWay ? _zone
                    : Math.Abs(thumbWay) >= config.ThumbAngle && Math.Abs(thumbWay) <= 180 - config.ThumbAngle ? (thumbWay > 0 ? PointZone.Right : PointZone.Left)
                    : PointZone.None, tMs);
                if (_zone != PointZone.None)
                {
                    _holdWants = _zone == PointZone.Left ? TouchpadAction.Back : TouchpadAction.Forward;
                    _holdMs = config.ThumbHoldMs;
                    _holdReady = true;
                }
                break;
        }
        if (_zone != PointZone.None) ZoneHeldMs = tMs - _zoneSinceMs;
        return events;
    }

    /// <summary>The zone of a pointing (null: not known, the zone kept).</summary>
    private PointZone ZoneOf(double? angle)
    {
        if (angle is not { } a) return _zone;
        var w = config.PointAngle;
        return Math.Abs(a) <= w ? PointZone.Up
            : Math.Abs(a) >= 180 - w ? PointZone.Down
            : Math.Abs(a - 90) <= w ? PointZone.Right
            : Math.Abs(a + 90) <= w ? PointZone.Left
            : PointZone.None;
    }

    private void SetZone(PointZone zone, long tMs)
    {
        if (zone == _zone) return;
        _zone = zone;
        _zoneSinceMs = tMs;
        _nextMs = 0;
        _zoneSaid = false;
        _tabSinceMs = null;
        _tabOneSinceMs = null;
        _scrollSinceMs = null;
        _oneWindow.Clear();
        _fourWindow.Clear();
        _holdAt = null;
    }

    /// <summary>
    /// Pointing up or down: one finger scrolls, two held hands.page_hold_ms go to the top or the end of the page. The
    /// middle finger flickers, so the last hands.scroll_start_ms decide: a two-finger frame now and then does not stop
    /// a scroll, and a one-finger frame in a two-finger hold does not start one.
    /// </summary>
    private void ScrollOrPage(List<TouchpadEvent> events, GestureSuppressed? whyNot, long tMs, FingerPose seen)
    {
        _oneWindow.Enqueue((tMs, config.PageHoldMs == 0 || seen == FingerPose.One));
        while (tMs - _oneWindow.Peek().T > config.ScrollStartMs) _oneWindow.Dequeue();
        if (_oneWindow.Count(f => f.One) * 2 >= _oneWindow.Count)
        {
            _scrollSinceMs ??= tMs;
            Scroll(events, whyNot, tMs, _scrollSinceMs.Value);
            return;
        }
        _scrollSinceMs = null;
        if (seen != FingerPose.Two) return;
        _holdWants = _zone == PointZone.Up ? TouchpadAction.PageTop : TouchpadAction.PageEnd;
        _holdMs = config.PageHoldMs;
        _holdReady = true;
    }

    private void Scroll(List<TouchpadEvent> events, GestureSuppressed? whyNot, long tMs, long sinceMs)
    {
        if (tMs - sinceMs < config.ScrollStartMs || tMs < _nextMs) return;
        var scrolling = tMs - sinceMs - config.ScrollStartMs;
        _nextMs = tMs + (scrolling >= config.ScrollFastAfterMs ? config.ScrollFastEveryMs : config.ScrollEveryMs) - 5;
        Emit(events, whyNot, tMs, _zone == PointZone.Up ? TouchpadAction.ScrollUp : TouchpadAction.ScrollDown);
    }

    /// <summary>
    /// Two fingers pointing sideways change tab; one finger does nothing, and one finger held pose_confirm_ms starts the
    /// tab's time again (a hand turning down as one finger, with a two-finger frame now and then, is no tab).
    /// </summary>
    private void TabOrNot(List<TouchpadEvent> events, GestureSuppressed? whyNot, long tMs, FingerPose seen)
    {
        if (seen == FingerPose.Two)
        {
            _tabOneSinceMs = null;
            _tabSinceMs ??= tMs;
            Tab(events, whyNot, tMs);
            return;
        }
        _tabOneSinceMs ??= tMs;
        if (tMs - _tabOneSinceMs >= config.PoseConfirmMs) _tabSinceMs = null;
    }

    private void Tab(List<TouchpadEvent> events, GestureSuppressed? whyNot, long tMs)
    {
        if (_tabSinceMs is not { } since || tMs - since < config.TabHoldMs || tMs < _nextMs) return;
        _nextMs = config.TabRepeatMs > 0 ? tMs + config.TabRepeatMs - 5 : long.MaxValue;
        Emit(events, whyNot, tMs, _zone == PointZone.Right ? TouchpadAction.NextTab : TouchpadAction.PreviousTab);
    }

    /// <summary>
    /// The fingers point within hands.swipe_max_angle of straight up (a swipe pivots the hand at the wrist, the fingers
    /// swing up to 70 degrees either way; a hand turning over points them down).
    /// </summary>
    private bool UpIsh() => _lastAngle is not { } a || Math.Abs(a) <= config.SwipeMaxAngle;

    /// <summary>An action from pointing: fired, or held back (said once a zone).</summary>
    private void Emit(List<TouchpadEvent> events, GestureSuppressed? whyNot, long tMs, TouchpadAction action, bool said = true)
    {
        var held = (int)(tMs - _zoneSinceMs);
        if (whyNot is not null)
        {
            if (!said || !_zoneSaid) events.Add(new(TouchpadEvent.GestureOf(action), action, 1, GestureOutcome.Suppressed, whyNot, held, 0));
            _zoneSaid = true;
            return;
        }
        events.Add(new(TouchpadEvent.GestureOf(action), action, 1, GestureOutcome.Fired, null, held, 0));
    }

    /// <summary>The pinch zoom: a notch at a time, fired or held back (each: the lane checks where it may zoom).</summary>
    private void Zoom(List<TouchpadEvent> events, IReadOnlyList<double>? ratios, double? thumbOut, double? pinch, GestureSuppressed? whyNot, long tMs)
    {
        if (_zoom.Update(ratios, thumbOut, pinch, tMs) is not { } action) return;
        var held = (int)(tMs - _zoom.SinceMs);
        events.Add(whyNot is null
            ? new(PinchZoom.Id, action, 1, GestureOutcome.Fired, null, held, 0)
            : new(PinchZoom.Id, action, 1, GestureOutcome.Suppressed, whyNot, held, 0));
    }

    /// <summary>The finger wag: a notch a stroke, fired or held back (said once a wag).</summary>
    private void Wag(List<TouchpadEvent> events, IReadOnlyList<double>? ratios, double? indexAngle, GestureSuppressed? whyNot, long tMs)
    {
        if (!_wag.Wagging) _wagSaid = false;
        if (_wag.Update(ratios, indexAngle, tMs) is not { } action) return;
        var held = (int)(tMs - _wag.SinceMs);
        if (whyNot is not null)
        {
            if (!_wagSaid) events.Add(new(FingerWag.Id, action, 1, GestureOutcome.Suppressed, whyNot, held, 0));
            _wagSaid = true;
            return;
        }
        events.Add(new(FingerWag.Id, action, 1, GestureOutcome.Fired, null, held, 0));
    }

    private void Track((double X, double Y, double Size) palm, long tMs, bool four)
    {
        // Pixels, the user's way round: the user's right is the image's left (unless hands.camera_mirrored); up positive.
        // The palm, not the fingertips: a swipe pivots at the wrist and its fingertips swing back on the way back too.
        var ux = config.CameraMirrored ? palm.X : -palm.X;
        var uy = -palm.Y;
        _refSize = _track.Count == 0 ? palm.Size : _refSize + 0.1 * (palm.Size - _refSize);
        _track.Add((tMs, ux, uy, palm.Size, four));
        _track.RemoveAll(q => tMs - q.T > 1000);
    }

    private void Swipe(List<TouchpadEvent> events, GestureSuppressed? whyNot, long tMs, double? angle)
    {
        _lastAngle = angle ?? _lastAngle;
        if (!UpIsh())
        {
            _rest = null; // the fingers point down: a hand turning over moves its palm sideways, but it is no swipe
            return;
        }
        // Still for swipe_still_ms: the hand rests here (and a swipe from here may start).
        var still = _track.Where(q => tMs - q.T <= config.SwipeStillMs).ToList();
        if (still.Count >= 3 && tMs - _track[0].T >= config.SwipeStillMs
            && Range(still, q => q.X) < config.SwipeStillRange && Range(still, q => q.Y) < config.SwipeStillRange)
        {
            _rest = (still.Average(q => q.X), still.Average(q => q.Y));
            _restMs = tMs;
            return;
        }
        if (_rest is not { } rest) return;
        if (tMs - _restMs > config.SwipeMs)
        {
            _rest = null; // too slow: a drift, not a swipe
            return;
        }
        var last = _track[^1];
        if (Sideways((last.X - rest.X) / _refSize, (last.Y - rest.Y) / _refSize) is { } move && move.Along >= config.SwipeDistance)
        {
            // Three fingers: a hand holding four up (Task View, the desktop) that drifts or drops away is no swipe.
            if (MostlyFour(tMs))
            {
                _rest = null;
                return;
            }
            Fire(events, whyNot, tMs, move.Action, move.Along);
        }
    }

    /// <summary>
    /// Three or four fingers ended (the hand vanished or the pose changed, held hands.pose_confirm_ms) right after a
    /// quick move from where the hand rested: a swipe too quick for the camera (a hand blurs at 30 frames a second).
    /// </summary>
    private void Flick(List<TouchpadEvent> events, GestureSuppressed? whyNot, long brokeMs)
    {
        if (_rest is not { } rest || !UpIsh()) return;
        var before = _track.Where(q => q.T < brokeMs).ToList();
        if (before.Count < 2) return;
        var last = before[^1];
        if (Sideways((last.X - rest.X) / _refSize, (last.Y - rest.Y) / _refSize) is not { } move || move.Along < config.FlickMin) return;
        // Fast at the end (its last 100 ms), the same way.
        var end = before.Where(q => last.T - q.T <= 100).ToList();
        if (end.Count < 2) return;
        if (Sideways((end[^1].X - end[0].X) / _refSize, (end[^1].Y - end[0].Y) / _refSize) is not { } fast || fast.Action != move.Action) return;
        var seconds = Math.Max((end[^1].T - end[0].T) / 1000.0, 0.033);
        if (fast.Along / seconds >= config.FlickSpeed && !MostlyFour(brokeMs)) Fire(events, whyNot, brokeMs, move.Action, move.Along);
    }

    /// <summary>
    /// All four fingers up in most frames from the rest (its still time) to <paramref name="untilMs"/>: a four-finger
    /// hold, not a three-finger swipe (the user's fifth run: Task View held, then the hand dropped away, folding).
    /// </summary>
    private bool MostlyFour(long untilMs)
    {
        var frames = _track.Where(q => q.T >= _restMs - config.SwipeStillMs && q.T < untilMs + 1).ToList();
        return frames.Count(q => q.Four) * 2 > frames.Count;
    }

    /// <summary>A move (palm sizes, the user's way round) as a swipe: mostly sideways (hands.swipe_dominance times up or down), else null.</summary>
    private (TouchpadAction Action, double Along)? Sideways(double dx, double dy) =>
        Math.Abs(dx) > 0 && Math.Abs(dx) >= config.SwipeDominance * Math.Abs(dy)
            ? (dx > 0 ? TouchpadAction.NextApp : TouchpadAction.PreviousApp, Math.Abs(dx))
            : null;

    private void Fire(List<TouchpadEvent> events, GestureSuppressed? whyNot, long tMs, TouchpadAction action, double along)
    {
        _rest = null;
        var held = (int)(tMs - _poseSinceMs);
        // The way back of the swipe just made (a hand that rested at the far end): held back.
        var reason = whyNot ?? (_lastSwipe is { } before && before.Action == TouchpadEvent.Opposite(action) && tMs - before.T < config.SwipeReverseMs
            ? GestureSuppressed.Refractory : null);
        if (reason is null) _lastSwipe = (tMs, action);
        events.Add(new(TouchpadEvent.GestureOf(action), action, 1, reason is null ? GestureOutcome.Fired : GestureOutcome.Suppressed, reason, held, Math.Round(along, 2)));
    }

    private double Range(List<(long T, double X, double Y, double Size, bool Four)> points, Func<(long T, double X, double Y, double Size, bool Four), double> axis) =>
        (points.Max(axis) - points.Min(axis)) / Math.Max(_refSize, 1);
}
