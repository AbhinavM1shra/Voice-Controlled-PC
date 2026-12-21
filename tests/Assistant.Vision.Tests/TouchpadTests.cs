using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Vision;

namespace Assistant.Vision.Tests;

/// <summary>
/// 21 Dec 2026, --gesture=hands: touchpad gestures with the hand in the air, on synthetic hands (no images). Second
/// version, after the user's two recorded runs: two fingers pointing up or down scroll while held; three fingers swiped
/// sideways switch tabs; four fingers swiped up or down are Task View and the desktop; a swipe starts where the hand
/// rested, so its return stroke never counts.
/// </summary>
public class TouchpadTests
{
    private static readonly HandsConfig Config = GestureConfig.Default.Hands;

    /// <summary>
    /// A hand with these fingers up (index, middle, ring, little), its palm centred at (cx, cy) image pixels, the palm
    /// (wrist to middle finger base) about <paramref name="palm"/> pixels, index and middle finger pointing
    /// <paramref name="pointing"/> degrees (0 up, 90 the user's right, 180 down; the camera does not mirror).
    /// </summary>
    private static HandObservation Hand(bool[] up, double cx, double cy, double palm = 100, double pointing = 0, string gesture = "None")
    {
        var world = new float[63];
        void W(int i, double x, double y, double z) { world[i * 3] = (float)x; world[i * 3 + 1] = (float)y; world[i * 3 + 2] = (float)z; }
        W(0, 0, 0, 0);
        for (var t = 1; t <= 4; t++) W(t, 0.03 + 0.01 * t, -0.03 - 0.01 * t, 0); // thumb, out of the way
        double[] across = [-0.03, -0.01, 0.01, 0.03];
        for (var f = 0; f < 4; f++)
        {
            var mcp = 5 + f * 4;
            var x = across[f];
            W(mcp, x, -0.085, 0);
            if (up[f])
            {
                W(mcp + 1, x, -0.125, 0);
                W(mcp + 2, x, -0.15, 0);
                W(mcp + 3, x, -0.17, 0);
            }
            else
            {
                W(mcp + 1, x, -0.115, 0.01);
                W(mcp + 2, x, -0.095, 0.03);
                W(mcp + 3, x, -0.08, 0.04); // folded back toward the palm
            }
        }
        // The image: wrist below the four finger bases, so that their mean is (cx, cy); index and middle tips along
        // the pointing (the user's right is the image's left).
        var image = new float[63];
        void I(int i, double x, double y) { image[i * 3] = (float)x; image[i * 3 + 1] = (float)y; }
        var b = palm / 5;
        I(0, cx, cy + 4 * b);
        double[] offsets = [-15, -5, 5, 15];
        for (var f = 0; f < 4; f++) I(5 + f * 4, cx + offsets[f], cy - b);
        var (dx, dy) = (-Math.Sin(pointing * Math.PI / 180), -Math.Cos(pointing * Math.PI / 180));
        foreach (var (mcp, tip) in new[] { (5, 8), (9, 12) }) I(tip, image[mcp * 3] + dx * palm * 0.8, image[mcp * 3 + 1] + dy * palm * 0.8);
        return new HandObservation(0.95f, 0.9f, image, world, gesture, 0.9f, new float[8], 0.9f, new RotatedRect((float)cx, (float)cy, 100, 100, 0), false);
    }

    private static readonly bool[] TwoUp = [true, true, false, false];
    private static readonly bool[] ThreeUp = [true, true, true, false];
    private static readonly bool[] FourUp = [true, true, true, true];
    private static readonly bool[] Fist = [false, false, false, false];

    /// <summary>Runs frames every 33 ms from <paramref name="from"/> for <paramref name="ms"/>; the hand at each time.</summary>
    private static List<TouchpadEvent> Run(TouchpadGestures pad, Func<long, HandObservation?> hand, long from, long ms, GestureSuppressed? whyNot = null)
    {
        var events = new List<TouchpadEvent>();
        for (var t = from; t < from + ms; t += 33) events.AddRange(pad.Update(hand(t), whyNot, t));
        return events;
    }

    /// <summary>As <see cref="Run"/>, with each event's time.</summary>
    private static List<(long T, TouchpadEvent E)> Timed(TouchpadGestures pad, Func<long, HandObservation?> hand, long from, long ms, GestureSuppressed? whyNot = null)
    {
        var events = new List<(long, TouchpadEvent)>();
        for (var t = from; t < from + ms; t += 33) events.AddRange(pad.Update(hand(t), whyNot, t).Select(e => (t, e)));
        return events;
    }

    /// <summary>
    /// The hand rests at (300, 200) for 400 ms, moves (dx, dy) image pixels over 300 ms, then rests there for 400 ms
    /// (a palm of 100 px: 40 px is swipe_distance).
    /// </summary>
    private static HandObservation SwipeAt(long t, bool[] fingers, double dx, double dy, long start = 0)
    {
        var f = Math.Clamp((t - start - 400) / 300.0, 0, 1);
        return Hand(fingers, 300 + dx * f, 200 + dy * f);
    }

    private static List<TouchpadEvent> Swipe(bool[] fingers, double dx, double dy, TouchpadGestures? pad = null, GestureSuppressed? whyNot = null) =>
        Run(pad ?? new TouchpadGestures(Config), t => SwipeAt(t, fingers, dx, dy), 0, 1100, whyNot);

    // ---- Reading the fingers ------------------------------------------------------------------------------

    [Fact]
    public void Two_three_and_four_fingers_are_read_from_the_world_points()
    {
        Assert.Equal(TwoUp, Fingers.Up(Hand(TwoUp, 0, 0).World, Config.FingerUpRatio));
        Assert.Equal(FingerPose.Two, Fingers.Pose(Hand(TwoUp, 0, 0), Config.FingerUpRatio));
        Assert.Equal(FingerPose.Three, Fingers.Pose(Hand(ThreeUp, 0, 0), Config.FingerUpRatio));
        Assert.Equal(FingerPose.Four, Fingers.Pose(Hand(FourUp, 0, 0), Config.FingerUpRatio));
        Assert.Equal(FingerPose.None, Fingers.Pose(Hand([true, false, false, false], 0, 0), Config.FingerUpRatio)); // one finger
        Assert.Equal(FingerPose.None, Fingers.Pose(Hand(Fist, 0, 0), Config.FingerUpRatio));
        Assert.Equal(FingerPose.None, Fingers.Pose(null, Config.FingerUpRatio));
        // The 21 Dec recording: three fingers held, the little finger at 0.9-1.05; all four up, at 1.25-1.36.
        Assert.Equal(FingerPose.Three, Fingers.PoseOf([1.33, 1.45, 1.48, 1.02], Config.FingerUpRatio));
        Assert.Equal(FingerPose.Four, Fingers.PoseOf([1.36, 1.41, 1.49, 1.29], Config.FingerUpRatio));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(-90)]
    [InlineData(180)]
    [InlineData(30)]
    [InlineData(-150)]
    public void The_two_fingers_pointing_is_read_from_the_image(double pointing)
    {
        var angle = Fingers.Pointing(Hand(TwoUp, 300, 200, pointing: pointing).Landmarks, mirrored: false)!.Value;
        var difference = Math.Abs(((angle - pointing) % 360 + 540) % 360 - 180);
        Assert.True(difference < 1, $"{angle} for {pointing}");
        // A mirroring camera: the image's left is the user's left.
        if (pointing is not (0 or 180)) Assert.Equal(-angle, Fingers.Pointing(Hand(TwoUp, 300, 200, pointing: pointing).Landmarks, mirrored: true)!.Value, 1);
    }

    // ---- Two-finger scroll: pointing up or down ----------------------------------------------------------------

    [Fact]
    public void Two_fingers_pointing_up_keep_scrolling_up_faster_after_a_while()
    {
        var events = Timed(new TouchpadGestures(Config), _ => Hand(TwoUp, 300, 200, pointing: 0), 0, 3000);
        Assert.All(events, e => Assert.Equal((TouchpadAction.ScrollUp, GestureOutcome.Fired, 1, "two_finger_scroll"), (e.E.Action, e.E.Outcome, e.E.Amount, e.E.Gesture)));
        // Engaged after engage_ms, the first notch scroll_start_ms later.
        Assert.InRange(events[0].T, Config.EngageMs + Config.ScrollStartMs, Config.EngageMs + Config.ScrollStartMs + 70);
        Assert.InRange(events[1].T - events[0].T, Config.ScrollEveryMs - 5, Config.ScrollEveryMs + 33);
        Assert.InRange(events[^1].T - events[^2].T, Config.ScrollFastEveryMs - 5, Config.ScrollFastEveryMs + 33);
        Assert.InRange(events.Count, 18, 30);
    }

    [Theory]
    [InlineData(180, TouchpadAction.ScrollDown)]
    [InlineData(-170, TouchpadAction.ScrollDown)]
    [InlineData(150, TouchpadAction.ScrollDown)]
    [InlineData(25, TouchpadAction.ScrollUp)]
    [InlineData(-30, TouchpadAction.ScrollUp)]
    public void Pointing_within_scroll_angle_of_straight_scrolls_that_way(double pointing, TouchpadAction expected)
    {
        var events = Run(new TouchpadGestures(Config), _ => Hand(TwoUp, 300, 200, pointing: pointing), 0, 1500);
        Assert.NotEmpty(events);
        Assert.All(events, e => Assert.Equal(expected, e.Action));
    }

    [Theory]
    [InlineData(90)]
    [InlineData(-90)]
    [InlineData(60)]
    [InlineData(-125)]
    public void Two_fingers_pointing_sideways_do_not_scroll(double pointing) =>
        Assert.Empty(Run(new TouchpadGestures(Config), _ => Hand(TwoUp, 300, 200, pointing: pointing), 0, 2000));

    [Fact]
    public void Folding_the_fingers_stops_the_scroll_at_once_and_turning_them_turns_it()
    {
        var pad = new TouchpadGestures(Config);
        var up = Timed(pad, _ => Hand(TwoUp, 300, 200, pointing: 0), 0, 1500);
        Assert.NotEmpty(up);
        Assert.Empty(Run(pad, _ => Hand(Fist, 300, 200), 1500, 1000)); // nothing after the fist
        var down = Timed(pad, _ => Hand(TwoUp, 300, 200, pointing: 180), 2500, 1500);
        Assert.NotEmpty(down);
        Assert.All(down, e => Assert.Equal(TouchpadAction.ScrollDown, e.E.Action));
        // Turned straight from up to down: down after scroll_start_ms, none up in between.
        var turned = new TouchpadGestures(Config);
        var both = Timed(turned, t => Hand(TwoUp, 300, 200, pointing: t < 1500 ? 0 : 180), 0, 2500);
        Assert.DoesNotContain(both, e => e.T >= 1500 && e.E.Action == TouchpadAction.ScrollUp);
        Assert.True(both.First(e => e.E.Action == TouchpadAction.ScrollDown).T >= 1500 + Config.ScrollStartMs);
    }

    [Fact]
    public void A_finger_misread_for_two_frames_does_not_stop_the_scroll()
    {
        var pad = new TouchpadGestures(Config);
        // The ring finger read as up for two frames (as in the 21 Dec recording, in a move): the pose holds.
        var events = Timed(pad, t => Hand(t is >= 1000 and < 1066 ? ThreeUp : TwoUp, 300, 200, pointing: 0), 0, 2000);
        Assert.Contains(events, e => e.T is > 1066 and < 1300);
        Assert.All(events, e => Assert.Equal(TouchpadAction.ScrollUp, e.E.Action));
    }

    [Fact]
    public void A_held_back_scroll_is_said_once()
    {
        var held = Assert.Single(Run(new TouchpadGestures(Config), _ => Hand(TwoUp, 300, 200, pointing: 0), 0, 2000, GestureSuppressed.UserInput));
        Assert.Equal((GestureOutcome.Suppressed, GestureSuppressed.UserInput), (held.Outcome, held.Reason));
    }

    // ---- Three- and four-finger swipes ------------------------------------------------------------------------

    [Theory]
    [InlineData(-60, 0, TouchpadAction.NextTab)]      // the image's left is the user's right
    [InlineData(60, 0, TouchpadAction.PreviousTab)]
    [InlineData(-45, 15, TouchpadAction.NextTab)]     // mostly sideways
    public void Three_fingers_rested_then_swiped_sideways_switch_tabs(double dx, double dy, TouchpadAction expected)
    {
        var swipe = Assert.Single(Swipe(ThreeUp, dx, dy));
        Assert.Equal((expected, GestureOutcome.Fired, "three_finger_swipe"), (swipe.Action, swipe.Outcome, swipe.Gesture));
        Assert.True(swipe.Distance >= Config.SwipeDistance);
    }

    [Theory]
    [InlineData(0, -60, TouchpadAction.TaskView)]
    [InlineData(0, 60, TouchpadAction.ShowDesktop)]
    [InlineData(-60, 0, TouchpadAction.NextTab)]      // four fingers sideways: the tabs too
    public void Four_fingers_swiped_up_or_down_are_task_view_and_the_desktop(double dx, double dy, TouchpadAction expected)
    {
        var swipe = Assert.Single(Swipe(FourUp, dx, dy));
        Assert.Equal(expected, swipe.Action);
        Assert.Equal(expected is TouchpadAction.NextTab ? "three_finger_swipe" : "four_finger_swipe", swipe.Gesture);
    }

    [Theory]
    [InlineData(-40, -40)] // diagonal
    [InlineData(-25, 0)]  // 0.25 palm: short
    public void A_diagonal_or_short_move_does_nothing(double dx, double dy) => Assert.Empty(Swipe(ThreeUp, dx, dy));

    [Fact]
    public void Up_and_down_take_three_fingers_too_unless_four_are_set()
    {
        // The user's third run: a raised little finger read 1.10-1.25, so four fingers mostly read as three.
        Assert.Equal(TouchpadAction.TaskView, Assert.Single(Swipe(ThreeUp, 0, -60)).Action);
        Assert.Equal(TouchpadAction.ShowDesktop, Assert.Single(Swipe(ThreeUp, 0, 60)).Action);
        var four = new TouchpadGestures(Config with { SwipeUpDownFingers = 4 });
        Assert.Empty(Swipe(ThreeUp, 0, -60, four));
        Assert.Equal(TouchpadAction.TaskView, Assert.Single(Swipe(FourUp, 0, -60, new TouchpadGestures(Config with { SwipeUpDownFingers = 4 }))).Action);
    }

    [Fact]
    public void The_return_stroke_never_swipes_back()
    {
        // Out to the user's right and straight back: one swipe.
        var pad = new TouchpadGestures(Config);
        HandObservation OutAndBack(long t) => t < 400 ? Hand(ThreeUp, 300, 200)
            : t < 700 ? Hand(ThreeUp, 300 - (t - 400) * 0.2, 200)
            : t < 1000 ? Hand(ThreeUp, 240 + (t - 700) * 0.2, 200)
            : Hand(ThreeUp, 300, 200);
        var events = Run(pad, OutAndBack, 0, 1600);
        Assert.Equal(TouchpadAction.NextTab, Assert.Single(events).Action);
        // Resting at the far end before coming back (rests are 200 ms): the return is held back, said as refractory.
        var rested = new TouchpadGestures(Config);
        HandObservation OutRestBack(long t) => t < 400 ? Hand(ThreeUp, 300, 200)
            : t < 700 ? Hand(ThreeUp, 300 - (t - 400) * 0.2, 200)
            : t < 1000 ? Hand(ThreeUp, 240, 200)
            : t < 1300 ? Hand(ThreeUp, 240 + (t - 1000) * 0.2, 200)
            : Hand(ThreeUp, 300, 200);
        var two = Run(rested, OutRestBack, 0, 1600);
        Assert.Equal(2, two.Count);
        Assert.Equal((TouchpadAction.NextTab, GestureOutcome.Fired), (two[0].Action, two[0].Outcome));
        Assert.Equal((TouchpadAction.PreviousTab, GestureOutcome.Suppressed, GestureSuppressed.Refractory), (two[1].Action, two[1].Outcome, two[1].Reason));
        // swipe_reverse_ms for the opposite: after it, back is back.
        var later = Run(rested, t => SwipeAt(t, ThreeUp, 60, 0, start: 2400), 2400, 1100);
        Assert.Equal((TouchpadAction.PreviousTab, GestureOutcome.Fired), (Assert.Single(later).Action, later[0].Outcome));
    }

    [Fact]
    public void Swipes_the_same_way_repeat_after_a_rest()
    {
        var pad = new TouchpadGestures(Config);
        var first = Run(pad, t => SwipeAt(t, ThreeUp, -60, 0), 0, 1100);
        // From where the first ended (240), rested, then on to the right again.
        var second = Run(pad, t => Hand(ThreeUp, 240 - 60 * Math.Clamp((t - 1100 - 400) / 300.0, 0, 1), 200), 1100, 1100);
        Assert.Equal(TouchpadAction.NextTab, Assert.Single(first).Action);
        Assert.Equal((TouchpadAction.NextTab, GestureOutcome.Fired), (Assert.Single(second).Action, second[0].Outcome));
    }

    [Fact]
    public void A_finger_misread_mid_swipe_does_not_break_it()
    {
        // The 21 Dec recording: in a fast move the ring finger read as bent for one or two frames.
        HandObservation Glitchy(long t) => SwipeAt(t, ThreeUp, -60, 0) is var h && t is >= 500 and < 566 ? Hand(TwoUp, h.Rect.Cx, h.Rect.Cy) : h;
        Assert.Equal(TouchpadAction.NextTab, Assert.Single(Run(new TouchpadGestures(Config), Glitchy, 0, 1100)).Action);
    }

    [Fact]
    public void A_hand_moving_all_along_or_drifting_slowly_does_not_swipe()
    {
        // Never still (raised and swept in one go): no rest, no swipe.
        Assert.Empty(Run(new TouchpadGestures(Config), t => Hand(ThreeUp, 400 - t * 0.12, 200), 0, 1500));
        // A slow drift: 0.6 palm over 3 s (still by the rest test at every step).
        Assert.Empty(Run(new TouchpadGestures(Config), t => Hand(ThreeUp, 300 - t * 0.02, 200), 0, 3000));
        // The hand coming closer (or blurring): the palm doubles where it is.
        Assert.Empty(Run(new TouchpadGestures(Config), t => Hand(ThreeUp, 300, 200, palm: t < 400 ? 100 : Math.Min(200, 100 + (t - 400) * 0.3)), 0, 1500));
    }

    /// <summary>Resting 400 ms, then three frames of a quick move, then no hand: the camera lost the blurred hand.</summary>
    private static List<TouchpadEvent> Vanish(double dx, double dy, bool[] fingers)
    {
        var pad = new TouchpadGestures(Config);
        var events = Run(pad, _ => Hand(fingers, 300, 200), 0, 400);
        events.AddRange(Run(pad, t => Hand(fingers, 300 + dx * (t - 400) / 66.0, 200 + dy * (t - 400) / 66.0), 400, 99));
        events.AddRange(Run(pad, _ => null, 500, 400));
        return events;
    }

    [Fact]
    public void A_swipe_too_quick_for_the_camera_counts_from_the_rest_point()
    {
        Assert.Equal(TouchpadAction.NextTab, Assert.Single(Vanish(-30, 0, ThreeUp)).Action);    // 0.3 palm in 66 ms, then gone
        Assert.Equal(TouchpadAction.PreviousTab, Assert.Single(Vanish(30, 0, ThreeUp)).Action);
        Assert.Equal(TouchpadAction.TaskView, Assert.Single(Vanish(0, -30, FourUp)).Action);
        Assert.Empty(Vanish(0, 30, FourUp));   // vanishing going down: a hand put down, not the desktop
        Assert.Empty(Vanish(-6, 0, ThreeUp));  // 0.06 palm: not a move
    }

    [Fact]
    public void A_mirrored_camera_swaps_left_and_right()
    {
        var mirrored = Config with { CameraMirrored = true };
        Assert.Equal(TouchpadAction.PreviousTab, Assert.Single(Swipe(ThreeUp, -60, 0, new TouchpadGestures(mirrored))).Action);
    }

    [Fact]
    public void Held_back_swipes_are_said_and_do_nothing()
    {
        var held = Assert.Single(Swipe(ThreeUp, -60, 0, whyNot: GestureSuppressed.UserInput));
        Assert.Equal((GestureOutcome.Suppressed, GestureSuppressed.UserInput), (held.Outcome, held.Reason));
    }

    [Fact]
    public void With_gesture_hands_the_open_palm_is_no_stop()
    {
        // An open hand is the four-finger pose there: held still before a swipe up it would stop what runs.
        HandGestureEvent[] Held(HandGestures hands)
        {
            var events = new List<HandGestureEvent>();
            for (var t = 0L; t < 1500; t += 33) events.AddRange(hands.Update(Hand(FourUp, 300, 200, gesture: "Open_Palm"), null, t));
            return [.. events];
        }
        Assert.Empty(Held(new HandGestures(Config) { StopOn = false }));
        Assert.Equal(HandAction.Stop, Assert.Single(Held(new HandGestures(Config))).Action);
    }

    // ---- Recorded runs -----------------------------------------------------------------------------------------

    [Fact]
    public void A_recorded_stream_replays_as_it_ran()
    {
        HandObservation? At(long t) => t < 1100 ? SwipeAt(t, ThreeUp, -60, 0) : t < 1300 ? null : Hand(TwoUp, 300, 200, pointing: t < 2500 ? 0 : 180);
        var live = new TouchpadGestures(Config);
        var frames = new List<VisionFrame>();
        var liveEvents = new List<TouchpadEvent>();
        for (var t = 0L; t < 4000; t += 33)
        {
            liveEvents.AddRange(live.Update(At(t), null, t));
            frames.Add(VisionStream.Frame("s1", frames.Count + 1, t, null, At(t), false, true, false, false, null, null, facesSeen: 1));
        }
        var replayed = VisionReplay.Touchpad(frames, GestureConfig.Default);
        Assert.Contains(liveEvents, e => e.Action == TouchpadAction.NextTab);
        Assert.Contains(liveEvents, e => e.Action == TouchpadAction.ScrollUp);
        Assert.Contains(liveEvents, e => e.Action == TouchpadAction.ScrollDown);
        Assert.Equal(liveEvents.Select(e => (e.Action, e.Outcome)), replayed.Select(r => (r.Event.Action, r.Event.Outcome)));
    }

    [Fact]
    public void A_stream_cut_off_at_the_end_still_reads()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cut-{Guid.NewGuid():N}-stream.jsonl");
        try
        {
            var frame = ContractJson.Serialize(VisionStream.Frame("s1", 1, 0, null, Hand(ThreeUp, 300, 200), false, true, false, false, null, null, facesSeen: 1));
            File.WriteAllText(path, frame + "\n" + frame + "\n" + frame[..40]);
            Assert.Equal(2, VisionStream.Read(path).Count);
            File.WriteAllText(path, frame[..40] + "\n" + frame + "\n");
            Assert.ThrowsAny<System.Text.Json.JsonException>(() => VisionStream.Read(path)); // broken in the middle: an error
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void With_gesture_hands_no_face_is_needed_unless_need_face_is_set()
    {
        var frames = new List<VisionFrame>();
        for (var t = 0L; t < 1100; t += 33)
            frames.Add(VisionStream.Frame("s1", frames.Count + 1, t, null, SwipeAt(t, ThreeUp, -60, 0), false, true, false, false, null, null, facesSeen: 0));
        Assert.False(GestureConfig.Load().Hands.NeedFace); // 21 Dec: sitting back, the face detector lost the face for 60 s of 65
        Assert.Equal(GestureOutcome.Fired, Assert.Single(VisionReplay.Touchpad(frames, GestureConfig.Default)).Event.Outcome);
        var strict = GestureConfig.Default with { Hands = GestureConfig.Default.Hands with { NeedFace = true } };
        Assert.Equal(GestureSuppressed.NoFace, Assert.Single(VisionReplay.Touchpad(frames, strict)).Event.Reason);
    }

    // ---- What they do ---------------------------------------------------------------------------------------

    [Fact]
    public void Each_touchpad_gesture_makes_a_valid_intent_at_the_mouse_pointer()
    {
        var scroll = GestureIntents.ForTouchpad(new("two_finger_scroll", TouchpadAction.ScrollDown, 3, GestureOutcome.Fired, null, 500, 0), (640, 400), 10_000);
        Schema.AssertValid(scroll with { IntentId = 1 }); // the voice session gives the id when it publishes
        Assert.Equal((IntentAction.ScrollPoint, IntentSource.VisionGesture), (scroll.Action, scroll.Source));
        Assert.Equal("{\"x\":640,\"y\":400,\"direction\":\"down\",\"amount\":3,\"gesture\":\"two_finger_scroll\"}", scroll.Args.ToJsonString());
        foreach (var (action, keys, gesture) in new[]
        {
            (TouchpadAction.NextTab, "ctrl,tab", "three_finger_swipe"), (TouchpadAction.PreviousTab, "ctrl,shift,tab", "three_finger_swipe"),
            (TouchpadAction.TaskView, "win,tab", "four_finger_swipe"), (TouchpadAction.ShowDesktop, "win,d", "four_finger_swipe"),
        })
        {
            Assert.Equal(gesture, TouchpadEvent.GestureOf(action));
            var intent = GestureIntents.ForTouchpad(new(gesture, action, 1, GestureOutcome.Fired, null, 600, 0.5), (0, 0), 10_000);
            Schema.AssertValid(intent with { IntentId = 1 });
            Assert.Equal(IntentAction.PressKeys, intent.Action);
            Assert.Equal(keys, string.Join(',', ((JsonArray)intent.Args["keys"]!).Select(k => (string)k!)));
            Assert.All(TouchpadEvent.Keys(action), k => Assert.True(KeyWireNames.IsKnown(k), k));
            Assert.True(intent.Confidence >= 0.85); // runs without asking (and none of these chords is risky)
            Assert.Equal(action, TouchpadEvent.Opposite(TouchpadEvent.Opposite(action)));
        }
    }

    [Theory]
    [InlineData(new[] { true, true, false, false }, FingerPose.Two, HandSeen.TwoFingers)]
    [InlineData(new[] { true, true, true, false }, FingerPose.Three, HandSeen.ThreeFingers)]
    [InlineData(new[] { true, true, true, true }, FingerPose.Four, HandSeen.FourFingers)]
    public void The_console_names_the_finger_pose(bool[] fingers, FingerPose pose, string expected)
    {
        var seen = new HandSeen(0.6, 300);
        string? said = null;
        for (var t = 0L; t < 400; t += 33) said = seen.Update(Hand(fingers, 0, 0), t, pose) ?? said;
        Assert.Equal(expected, said);
    }

    [Fact]
    public void The_stream_records_the_finger_ratios_the_palm_and_the_pointing()
    {
        var frame = VisionStream.Frame("s1", 1, 1000, null, Hand(TwoUp, 300, 200, pointing: 180), false, true, false, false, (1, 2), null, facesSeen: 1);
        Schema.AssertValid(frame);
        var fingers = frame.Hand!.Fingers!;
        Assert.True(fingers[0] > 1.3 && fingers[1] > 1.3 && fingers[2] < 1.0 && fingers[3] < 1.0, string.Join(", ", fingers));
        Assert.Equal(new[] { 300.0, 200.0 }, frame.Hand.Palm!.Take(2));
        Assert.Equal(180, Math.Abs(frame.Hand.Angle!.Value), 1);
        Assert.Equal(3000, GestureConfig.Load().Hands.FaceGraceMs);
    }

    [Fact]
    public void Understand_yaml_has_the_touchpad_settings()
    {
        var hands = GestureConfig.Load().Hands;
        Assert.Equal((1.2, 100, 120, false), (hands.FingerUpRatio, hands.PoseConfirmMs, hands.EngageMs, hands.CameraMirrored));
        Assert.Equal((35.0, 250, 180, 70, 1500), (hands.ScrollAngle, hands.ScrollStartMs, hands.ScrollEveryMs, hands.ScrollFastEveryMs, hands.ScrollFastAfterMs));
        Assert.Equal((0.1, 200, 0.4, 800, 1.5, 2000, 3), (hands.SwipeStillRange, hands.SwipeStillMs, hands.SwipeDistance, hands.SwipeMs, hands.SwipeDominance, hands.SwipeReverseMs, hands.SwipeUpDownFingers));
        Assert.Equal((0.2, 1.2), (hands.FlickMin, hands.FlickSpeed));
    }
}
