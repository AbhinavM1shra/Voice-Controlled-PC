using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Vision;

namespace Assistant.Vision.Tests;

/// <summary>21 Dec 2026, --gesture=hands: touchpad gestures with the hand in the air, on synthetic hands (no images).</summary>
public class TouchpadTests
{
    private static readonly HandsConfig Config = GestureConfig.Default.Hands;

    /// <summary>
    /// A hand with these fingers up (index, middle, ring, little), its palm centred at (cx, cy) image pixels, the
    /// palm (wrist to middle finger base) about <paramref name="palm"/> pixels.
    /// </summary>
    private static HandObservation Hand(bool[] up, double cx, double cy, double palm = 60, string gesture = "None")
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
        // The image: wrist below the four finger bases, so that their mean is (cx, cy).
        var image = new float[63];
        void I(int i, double x, double y) { image[i * 3] = (float)x; image[i * 3 + 1] = (float)y; }
        var b = palm / 5;
        I(0, cx, cy + 4 * b);
        double[] offsets = [-15, -5, 5, 15];
        for (var f = 0; f < 4; f++) I(5 + f * 4, cx + offsets[f], cy - b);
        return new HandObservation(0.95f, 0.9f, image, world, gesture, 0.9f, new float[8], 0.9f, new RotatedRect((float)cx, (float)cy, 100, 100, 0), false);
    }

    private static readonly bool[] TwoUp = [true, true, false, false];
    private static readonly bool[] ThreeUp = [true, true, true, false];

    /// <summary>Runs frames every 33 ms from <paramref name="from"/> for <paramref name="ms"/>; the hand at each time.</summary>
    private static List<TouchpadEvent> Run(TouchpadGestures pad, Func<long, HandObservation?> hand, long from, long ms, GestureSuppressed? whyNot = null)
    {
        var events = new List<TouchpadEvent>();
        for (var t = from; t < from + ms; t += 33) events.AddRange(pad.Update(hand(t), whyNot, t));
        return events;
    }

    // ---- Reading the fingers ------------------------------------------------------------------------------

    [Fact]
    public void Fingers_up_and_down_are_read_from_the_world_points()
    {
        Assert.Equal(TwoUp, Fingers.Up(Hand(TwoUp, 0, 0).World, Config.FingerUpRatio));
        Assert.Equal(FingerPose.Two, Fingers.Pose(Hand(TwoUp, 0, 0), Config.FingerUpRatio));
        Assert.Equal(FingerPose.Three, Fingers.Pose(Hand(ThreeUp, 0, 0), Config.FingerUpRatio));
        Assert.Equal(FingerPose.None, Fingers.Pose(Hand([true, true, true, true], 0, 0), Config.FingerUpRatio)); // open hand
        Assert.Equal(FingerPose.None, Fingers.Pose(Hand([true, false, false, false], 0, 0), Config.FingerUpRatio));
        Assert.Equal(FingerPose.None, Fingers.Pose(Hand([false, false, false, false], 0, 0), Config.FingerUpRatio)); // fist
        Assert.Equal(FingerPose.None, Fingers.Pose(null, Config.FingerUpRatio));
        var (x, y, size) = Fingers.Palm(Hand(TwoUp, 300, 200).Landmarks);
        Assert.Equal((300.0, 200.0), (Math.Round(x, 3), Math.Round(y, 3)));
        Assert.InRange(size, 59, 62);
    }

    // ---- Two-finger scroll ----------------------------------------------------------------------------------

    [Fact]
    public void Two_fingers_moved_up_scroll_down_the_page_a_notch_per_step()
    {
        var pad = new TouchpadGestures(Config);
        // Held still: engages after engage_ms, nothing scrolls.
        Assert.Empty(Run(pad, _ => Hand(TwoUp, 300, 250), 0, 400));
        Assert.Equal(FingerPose.Two, pad.Engaged);
        // Up 1.5 palm sizes (90 px) in 600 ms, then still while the smoothing catches up.
        var events = Run(pad, t => Hand(TwoUp, 300, 250 - Math.Min(90, (t - 400) * 90.0 / 600)), 400, 1200);
        Assert.NotEmpty(events);
        Assert.All(events, e => Assert.Equal(("two_finger_scroll", TouchpadAction.ScrollDown, GestureOutcome.Fired), (e.Gesture, e.Action, e.Outcome)));
        Assert.InRange(events.Sum(e => e.Amount), 9, 10); // 1.5 / 0.15
        Assert.True(events.Count >= 3, "sent in several goes, not at the end");
        // And down again: the page the other way.
        var back = Run(pad, t => Hand(TwoUp, 300, 160 + Math.Min(60, (t - 1600) * 60.0 / 400)), 1600, 900);
        Assert.All(back, e => Assert.Equal(TouchpadAction.ScrollUp, e.Action));
        Assert.InRange(back.Sum(e => e.Amount), 5, 7); // 1 palm: 6.7, less what is left of the last part-notch the other way
    }

    [Fact]
    public void Without_natural_scrolling_the_wheel_follows_the_hand()
    {
        var pad = new TouchpadGestures(Config with { ScrollNatural = false });
        Run(pad, _ => Hand(TwoUp, 300, 250), 0, 400);
        var events = Run(pad, t => Hand(TwoUp, 300, 250 - Math.Min(60, (t - 400) * 0.1)), 400, 1000);
        Assert.NotEmpty(events);
        Assert.All(events, e => Assert.Equal(TouchpadAction.ScrollUp, e.Action));
    }

    [Fact]
    public void A_shaking_hand_and_a_short_hold_do_not_scroll()
    {
        var pad = new TouchpadGestures(Config);
        Assert.Empty(Run(pad, t => Hand(TwoUp, 300, 250 + (t / 33 % 2 == 0 ? 3 : -3)), 0, 3000)); // +-0.05 palm every frame
        var brief = new TouchpadGestures(Config);
        // Moved at once, before engage_ms: nothing, and no jump when it engages.
        Assert.Empty(Run(brief, t => Hand(TwoUp, 300, 250 - (t - 5000) * 0.5), 5000, 150));
        Assert.Equal(FingerPose.None, brief.Engaged);
    }

    [Fact]
    public void A_blink_of_the_model_keeps_the_scroll_going_and_a_new_pose_ends_it()
    {
        var pad = new TouchpadGestures(Config);
        Run(pad, _ => Hand(TwoUp, 300, 250), 0, 400);
        var events = new List<TouchpadEvent>();
        for (var t = 400L; t < 1600; t += 33)
        {
            var blink = t is >= 700 and < 760; // two frames without a hand
            events.AddRange(pad.Update(blink ? null : Hand(TwoUp, 300, 250 - (t - 400) * 0.1), null, t));
        }
        Assert.InRange(events.Sum(e => e.Amount), 11, 14); // 120 px = 2 palms, the smoothing a little behind
        Assert.Equal(FingerPose.Two, pad.Engaged);
        Run(pad, _ => Hand([false, false, false, false], 300, 130), 1600, 200);
        Assert.Equal(FingerPose.None, pad.Engaged);
    }

    // ---- Three-finger swipes ---------------------------------------------------------------------------------

    private static List<TouchpadEvent> Swipe(TouchpadGestures pad, long from, double dx, double dy, int ms = 300)
    {
        var events = Run(pad, _ => Hand(ThreeUp, 300, 200), from, 300); // held: engages
        events.AddRange(Run(pad, t => Hand(ThreeUp, 300 + dx * Math.Min(1, (t - from - 300) / (double)ms), 200 + dy * Math.Min(1, (t - from - 300) / (double)ms)),
            from + 300, ms + 300));
        events.AddRange(Run(pad, _ => null, from + ms + 600, 300)); // the hand goes: the next swipe may come
        return events;
    }

    [Theory]
    [InlineData(-100, 0, TouchpadAction.NextApp)]       // image left = the user's right (the camera is not mirrored)
    [InlineData(100, 0, TouchpadAction.PreviousApp)]
    [InlineData(0, -100, TouchpadAction.TaskView)]      // up
    [InlineData(0, 100, TouchpadAction.ShowDesktop)]    // down
    public void A_quick_three_finger_swipe_fires_once_in_its_direction(double dx, double dy, TouchpadAction expected)
    {
        var pad = new TouchpadGestures(Config);
        var swipe = Assert.Single(Swipe(pad, 0, dx, dy));
        Assert.Equal(("three_finger_swipe", expected, GestureOutcome.Fired, 1), (swipe.Gesture, swipe.Action, swipe.Outcome, swipe.Amount));
        Assert.True(swipe.Distance >= Config.SwipeDistance);
        // The next swipe after the hand came back.
        Assert.Equal(expected, Assert.Single(Swipe(pad, 5000, dx, dy)).Action);
    }

    [Fact]
    public void A_mirrored_camera_swaps_left_and_right()
    {
        var pad = new TouchpadGestures(Config with { CameraMirrored = true });
        Assert.Equal(TouchpadAction.PreviousApp, Assert.Single(Swipe(pad, 0, -100, 0)).Action);
    }

    [Fact]
    public void One_swipe_per_pose_a_slow_drift_and_a_diagonal_are_none()
    {
        var pad = new TouchpadGestures(Config);
        Run(pad, _ => Hand(ThreeUp, 300, 200), 0, 300);
        // Right, then back left while still held: one swipe only.
        var events = Run(pad, t => Hand(ThreeUp, t < 700 ? 300 - (t - 300) * 0.25 : 200 + (t - 700) * 0.25, 200), 300, 800);
        Assert.Equal(TouchpadAction.NextApp, Assert.Single(events).Action);

        var slow = new TouchpadGestures(Config);
        Assert.Empty(Run(slow, t => Hand(ThreeUp, 300 - t * 0.03, 200), 0, 3000)); // 90 px over 3 s: 0.3 palm per 600 ms
        var diagonal = new TouchpadGestures(Config);
        Assert.Empty(Swipe(diagonal, 0, -80, -70));
    }

    [Fact]
    public void Held_back_swipes_and_scrolls_are_said_once_and_do_nothing()
    {
        var pad = new TouchpadGestures(Config);
        Run(pad, _ => Hand(ThreeUp, 300, 200), 0, 300, GestureSuppressed.UserInput);
        var events = Run(pad, t => Hand(ThreeUp, 300 - Math.Min(100, (t - 300) / 3.0), 200), 300, 900, GestureSuppressed.UserInput);
        var held = Assert.Single(events);
        Assert.Equal((GestureOutcome.Suppressed, GestureSuppressed.UserInput, TouchpadAction.NextApp), (held.Outcome, held.Reason, held.Action));

        var scroll = new TouchpadGestures(Config);
        Run(scroll, _ => Hand(TwoUp, 300, 250), 0, 400, GestureSuppressed.NoFace);
        var scrolls = Run(scroll, t => Hand(TwoUp, 300, 250 - (t - 400) * 0.15), 400, 1000, GestureSuppressed.NoFace);
        Assert.Equal(GestureSuppressed.NoFace, Assert.Single(scrolls).Reason);
    }

    // ---- What they do ---------------------------------------------------------------------------------------

    [Fact]
    public void Each_touchpad_gesture_makes_a_valid_intent_at_the_mouse_pointer()
    {
        var scroll = GestureIntents.ForTouchpad(new("two_finger_scroll", TouchpadAction.ScrollDown, 3, GestureOutcome.Fired, null, 500, 0.45), (640, 400), 10_000);
        Schema.AssertValid(scroll with { IntentId = 1 }); // the voice session gives the id when it publishes
        Assert.Equal((IntentAction.ScrollPoint, IntentSource.VisionGesture), (scroll.Action, scroll.Source));
        Assert.Equal("{\"x\":640,\"y\":400,\"direction\":\"down\",\"amount\":3,\"gesture\":\"two_finger_scroll\"}", scroll.Args.ToJsonString());
        foreach (var (action, keys) in new[]
        {
            (TouchpadAction.NextApp, "alt,tab"), (TouchpadAction.PreviousApp, "alt,shift,tab"),
            (TouchpadAction.TaskView, "win,tab"), (TouchpadAction.ShowDesktop, "win,d"),
        })
        {
            var intent = GestureIntents.ForTouchpad(new("three_finger_swipe", action, 1, GestureOutcome.Fired, null, 600, 1.2), (0, 0), 10_000);
            Schema.AssertValid(intent with { IntentId = 1 });
            Assert.Equal(IntentAction.PressKeys, intent.Action);
            Assert.Equal(keys, string.Join(',', ((JsonArray)intent.Args["keys"]!).Select(k => (string)k!)));
            Assert.All(TouchpadEvent.Keys(action), k => Assert.True(KeyWireNames.IsKnown(k), k));
            Assert.True(intent.Confidence >= 0.85); // runs without asking (and none of these chords is risky)
        }
    }

    [Fact]
    public void The_console_names_the_finger_pose()
    {
        var seen = new HandSeen(0.6, 300);
        string? said = null;
        for (var t = 0L; t < 400; t += 33) said = seen.Update(Hand(ThreeUp, 0, 0), t, FingerPose.Three) ?? said;
        Assert.Equal(HandSeen.ThreeFingers, said);
    }

    [Fact]
    public void The_stream_records_the_finger_ratios_and_the_palm()
    {
        var frame = VisionStream.Frame("s1", 1, 1000, null, Hand(TwoUp, 300, 200), false, true, false, false, (1, 2), null, facesSeen: 1);
        Schema.AssertValid(frame);
        var fingers = frame.Hand!.Fingers!;
        Assert.True(fingers[0] > 1.3 && fingers[1] > 1.3 && fingers[2] < 1.0 && fingers[3] < 1.0, string.Join(", ", fingers));
        Assert.Equal(new[] { 300.0, 200.0 }, frame.Hand.Palm!.Take(2));
        Assert.Equal(3000, GestureConfig.Load().Hands.FaceGraceMs);
    }

    [Fact]
    public void Understand_yaml_has_the_touchpad_settings()
    {
        var hands = GestureConfig.Load().Hands;
        Assert.Equal((1.2, 200, 0.15, 120, true, 0.8, 600, false),
            (hands.FingerUpRatio, hands.EngageMs, hands.ScrollStep, hands.ScrollEveryMs, hands.ScrollNatural, hands.SwipeDistance, hands.SwipeMs, hands.CameraMirrored));
    }
}
