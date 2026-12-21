using Assistant.Contracts;

namespace Assistant.Vision;

/// <summary>Which fingers a hand holds up (21 Dec 2026): the pose the touchpad gestures go by.</summary>
public enum FingerPose
{
    /// <summary>No hand, or fingers in no pose below.</summary>
    None,
    /// <summary>Index and middle up, ring and little finger down (the thumb does not count): two-finger scroll.</summary>
    Two,
    /// <summary>Index, middle and ring up, little finger down: three-finger swipe.</summary>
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

    public static FingerPose Pose(HandObservation? hand, double ratio)
    {
        if (hand is null) return FingerPose.None;
        var up = Up(hand.World, ratio);
        return (up[0], up[1], up[2], up[3]) switch
        {
            (true, true, false, false) => FingerPose.Two,
            (true, true, true, false) => FingerPose.Three,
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
/// (index, middle, ring), held hands.engage_ms, then moved quickly hands.swipe_distance palm sizes within hands.swipe_ms:
/// right / left switch apps, up Task View, down the desktop; one swipe per pose (lower the hand or change the pose for
/// the next). Directions are the user's: the camera's image is not mirrored. Pure: frames in, events out.
/// </summary>
public sealed class TouchpadGestures(HandsConfig config)
{
    private FingerPose _pose;
    private long _poseSinceMs;
    private int _missing;
    private bool _engaged;
    private bool _swiped;
    private bool _suppressedSaid;
    private double _smoothX, _smoothY;
    private double _lastY;
    private double _scrollAcc;
    private int _pendingNotches;
    private long _lastSendMs;
    private readonly Queue<(long T, double X, double Y)> _track = new();

    /// <summary>Frames without a hand (or with another pose) that still keep the pose (the model blinks).</summary>
    public const int MissingFrames = 3;

    /// <summary>The pose engaged now (None: none), for the console.</summary>
    public FingerPose Engaged => _engaged ? _pose : FingerPose.None;

    /// <summary>The pose seen last frame, for the console.</summary>
    public FingerPose Seen { get; private set; }

    public List<TouchpadEvent> Update(HandObservation? hand, GestureSuppressed? whyNot, long tMs)
    {
        var events = new List<TouchpadEvent>();
        var pose = Fingers.Pose(hand, config.FingerUpRatio);
        Seen = pose;
        if (pose != _pose)
        {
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
        if (pose == FingerPose.None || hand is null) return events;

        var (x, y, size) = Fingers.Palm(hand.Landmarks);
        if (size < 1) return events;
        // Palm sizes; the user's right is the image's left (the camera is not mirrored unless hands.camera_mirrored).
        var ux = (config.CameraMirrored ? x : -x) / size;
        var uy = -y / size; // up is positive
        if (!_engaged)
        {
            if (tMs - _poseSinceMs < config.EngageMs) return events;
            _engaged = true;
            _smoothX = ux;
            _smoothY = uy;
            _lastY = uy;
            _scrollAcc = 0;
            _pendingNotches = 0;
            _lastSendMs = tMs;
        }
        _smoothX += 0.5 * (ux - _smoothX);
        _smoothY += 0.5 * (uy - _smoothY);

        if (pose == FingerPose.Two) Scroll(events, whyNot, tMs);
        else Swipe(events, whyNot, tMs);
        return events;
    }

    private void Scroll(List<TouchpadEvent> events, GestureSuppressed? whyNot, long tMs)
    {
        // Natural: the hand up moves the page up, which is the wheel down (further into the page).
        var moved = _smoothY - _lastY;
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
        _track.Enqueue((tMs, _smoothX, _smoothY));
        while (_track.Count > 0 && tMs - _track.Peek().T > config.SwipeMs) _track.Dequeue();
        var (_, fromX, fromY) = _track.Peek();
        var dx = _smoothX - fromX;
        var dy = _smoothY - fromY;
        var (along, across) = Math.Abs(dx) >= Math.Abs(dy) ? (Math.Abs(dx), Math.Abs(dy)) : (Math.Abs(dy), Math.Abs(dx));
        if (along < config.SwipeDistance || along < 2 * across) return;
        var action = Math.Abs(dx) >= Math.Abs(dy)
            ? (dx > 0 ? TouchpadAction.NextApp : TouchpadAction.PreviousApp)
            : (dy > 0 ? TouchpadAction.TaskView : TouchpadAction.ShowDesktop);
        _swiped = true;
        events.Add(new("three_finger_swipe", action, 1, whyNot is null ? GestureOutcome.Fired : GestureOutcome.Suppressed, whyNot,
            (int)(tMs - _poseSinceMs), Math.Round(along, 2)));
    }
}
