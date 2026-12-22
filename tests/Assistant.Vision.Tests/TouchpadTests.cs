using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Vision;

namespace Assistant.Vision.Tests;

/// <summary>
/// 21 Dec 2026, --gesture=hands: touchpad gestures with the hand in the air, on synthetic hands (no images). Third
/// version, the user's layout: one finger pointing up / down scrolls; two fingers held up / down go to the top / end of the
/// page (22 Dec), right / left change tab; three fingers swiped
/// sideways change app (from where the hand rested, so the way back never counts); four fingers held straight up are
/// Task View, pointing down the desktop; the thumb pointing left is back, right forward.
/// </summary>
public class TouchpadTests
{
    private static readonly HandsConfig Config = GestureConfig.Default.Hands;

    /// <summary>
    /// A hand with these fingers up (index, middle, ring, little), its palm centred at (cx, cy) image pixels, the palm
    /// (wrist to middle finger base) about <paramref name="palm"/> pixels, index and middle finger pointing
    /// <paramref name="pointing"/> degrees (0 up, 90 the user's right, 180 down; the camera does not mirror). The thumb
    /// tucked in, or out pointing <paramref name="thumb"/> degrees.
    /// </summary>
    private static HandObservation Hand(bool[] up, double cx, double cy, double palm = 100, double pointing = 0, string gesture = "None", double? thumb = null)
    {
        var world = new float[63];
        void W(int i, double x, double y, double z) { world[i * 3] = (float)x; world[i * 3 + 1] = (float)y; world[i * 3 + 2] = (float)z; }
        W(0, 0, 0, 0);
        W(1, 0.03, -0.03, 0);
        W(2, 0.045, -0.045, 0);
        if (thumb is null)
        {
            W(3, 0.025, -0.065, 0.02);
            W(4, 0.0, -0.07, 0.02); // tucked: the tip by the middle finger's base (0.3 palm lengths)
        }
        else
        {
            W(3, 0.07, -0.05, 0);
            W(4, 0.095, -0.055, 0); // out to the side (1.2 palm lengths)
        }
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
        var thumbWay = thumb ?? -45;
        var (tx, ty) = (-Math.Sin(thumbWay * Math.PI / 180), -Math.Cos(thumbWay * Math.PI / 180));
        I(2, cx + 20, cy + 2 * b);
        I(4, cx + 20 + tx * palm * 0.6, cy + 2 * b + ty * palm * 0.6);
        return new HandObservation(0.95f, 0.9f, image, world, gesture, 0.9f, new float[8], 0.9f, new RotatedRect((float)cx, (float)cy, 100, 100, 0), false);
    }

    private static readonly bool[] OneUp = [true, false, false, false];
    private static readonly bool[] TwoUp = [true, true, false, false];
    private static readonly bool[] ThreeUp = [true, true, true, false];
    private static readonly bool[] FourUp = [true, true, true, true];
    private static readonly bool[] Fist = [false, false, false, false];

    /// <summary>The thumb out, the four fingers folded, pointing <paramref name="way"/> degrees.</summary>
    private static HandObservation ThumbOut(double way, double cx = 300, double cy = 200) => Hand(Fist, cx, cy, thumb: way);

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
        Assert.Equal(FingerPose.One, Fingers.Pose(Hand([true, false, false, false], 0, 0), Config.FingerUpRatio)); // one finger
        Assert.Equal(FingerPose.None, Fingers.Pose(Hand([false, true, false, false], 0, 0), Config.FingerUpRatio)); // the middle alone
        Assert.Equal(FingerPose.None, Fingers.Pose(Hand(Fist, 0, 0), Config.FingerUpRatio)); // the thumb tucked in
        Assert.Equal(FingerPose.Thumb, Fingers.Pose(ThumbOut(-90), Config.FingerUpRatio, Config.ThumbOutRatio));
        Assert.Equal(FingerPose.Two, Fingers.Pose(Hand(TwoUp, 0, 0, thumb: -90), Config.FingerUpRatio)); // the thumb only counts with a fist
        Assert.InRange(Fingers.ThumbOut(Hand(Fist, 0, 0).World), 0.2, 0.5);
        Assert.InRange(Fingers.ThumbOut(ThumbOut(-90).World), 1.0, 1.4);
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
        // The thumb the same way round.
        var thumb = Fingers.ThumbPointing(ThumbOut(pointing).Landmarks, mirrored: false)!.Value;
        Assert.True(Math.Abs(((thumb - pointing) % 360 + 540) % 360 - 180) < 1, $"thumb {thumb} for {pointing}");
    }

    // ---- Two-finger scroll: pointing up or down ----------------------------------------------------------------

    [Fact]
    public void One_finger_pointing_up_keeps_scrolling_up_faster_after_a_while()
    {
        var events = Timed(new TouchpadGestures(Config), _ => Hand(OneUp, 300, 200, pointing: 0), 0, 3000);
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
        var events = Run(new TouchpadGestures(Config), _ => Hand(OneUp, 300, 200, pointing: pointing), 0, 1500);
        Assert.NotEmpty(events);
        Assert.All(events, e => Assert.Equal(expected, e.Action));
    }

    [Theory]
    [InlineData(45)]
    [InlineData(-45)]
    [InlineData(135)]
    [InlineData(-140)]
    public void Two_fingers_pointing_at_an_angle_do_nothing(double pointing) =>
        Assert.Empty(Run(new TouchpadGestures(Config), _ => Hand(TwoUp, 300, 200, pointing: pointing), 0, 2500));

    [Theory]
    [InlineData(90, TouchpadAction.NextTab)]
    [InlineData(70, TouchpadAction.NextTab)]
    [InlineData(-90, TouchpadAction.PreviousTab)]
    [InlineData(-110, TouchpadAction.PreviousTab)]
    public void Two_fingers_pointing_right_or_left_change_tab_and_again_while_held(double pointing, TouchpadAction expected)
    {
        var events = Timed(new TouchpadGestures(Config), _ => Hand(TwoUp, 300, 200, pointing: pointing), 0, 3200);
        Assert.All(events, e => Assert.Equal((expected, GestureOutcome.Fired, "two_finger_point"), (e.E.Action, e.E.Outcome, e.E.Gesture)));
        Assert.InRange(events[0].T, Config.EngageMs + Config.TabHoldMs, Config.EngageMs + Config.TabHoldMs + 70);
        Assert.InRange(events[1].T - events[0].T, Config.TabRepeatMs - 5, Config.TabRepeatMs + 33);
        Assert.Equal(3, events.Count); // at 0.9, 1.9 and 2.9 s
        // tab_repeat_ms 0: once a point.
        Assert.Single(Run(new TouchpadGestures(Config with { TabRepeatMs = 0 }), _ => Hand(TwoUp, 300, 200, pointing: pointing), 0, 3200));
        // Turned through sideways on the way from up to down (under tab_hold_ms): no tab.
        var turned = Run(new TouchpadGestures(Config), t => Hand(TwoUp, 300, 200, pointing: t < 1000 ? 0 : t < 1300 ? 90 : 180), 0, 2500);
        Assert.DoesNotContain(turned, e => e.Action is TouchpadAction.NextTab or TouchpadAction.PreviousTab);
    }

    [Fact]
    public void Folding_the_fingers_stops_the_scroll_at_once_and_turning_them_turns_it()
    {
        var pad = new TouchpadGestures(Config);
        var up = Timed(pad, _ => Hand(OneUp, 300, 200, pointing: 0), 0, 1500);
        Assert.NotEmpty(up);
        Assert.Empty(Run(pad, _ => Hand(Fist, 300, 200), 1500, 1000)); // nothing after the fist
        var down = Timed(pad, _ => Hand(OneUp, 300, 200, pointing: 180), 2500, 1500);
        Assert.NotEmpty(down);
        Assert.All(down, e => Assert.Equal(TouchpadAction.ScrollDown, e.E.Action));
        // Turned from up to down: down after scroll_start_ms, none up in between.
        var turned = new TouchpadGestures(Config);
        var both = Timed(turned, t => Hand(OneUp, 300, 200, pointing: t < 1500 ? 0 : 180), 0, 2500);
        Assert.DoesNotContain(both, e => e.T >= 1500 && e.E.Action == TouchpadAction.ScrollUp);
        Assert.True(both.First(e => e.E.Action == TouchpadAction.ScrollDown).T >= 1500 + Config.ScrollStartMs);
    }

    [Fact]
    public void A_finger_misread_for_two_frames_does_not_stop_the_scroll()
    {
        var pad = new TouchpadGestures(Config);
        // The middle finger read as up for two frames (as in the 21 Dec recording, in a move): the pose holds.
        var events = Timed(pad, t => Hand(t is >= 1000 and < 1066 ? TwoUp : OneUp, 300, 200, pointing: 0), 0, 2000);
        Assert.Contains(events, e => e.T is > 1066 and < 1300);
        Assert.All(events, e => Assert.Equal(TouchpadAction.ScrollUp, e.E.Action));
    }

    [Fact]
    public void A_held_back_scroll_is_said_once()
    {
        var held = Assert.Single(Run(new TouchpadGestures(Config), _ => Hand(OneUp, 300, 200, pointing: 0), 0, 2000, GestureSuppressed.UserInput));
        Assert.Equal((GestureOutcome.Suppressed, GestureSuppressed.UserInput), (held.Outcome, held.Reason));
    }

    // ---- Three-finger swipes: apps ------------------------------------------------------------------------------

    [Theory]
    [InlineData(-60, 0, TouchpadAction.NextApp)]      // the image's left is the user's right
    [InlineData(60, 0, TouchpadAction.PreviousApp)]
    [InlineData(-45, 15, TouchpadAction.NextApp)]     // mostly sideways
    public void Three_fingers_rested_then_swiped_sideways_change_app(double dx, double dy, TouchpadAction expected)
    {
        var swipe = Assert.Single(Swipe(ThreeUp, dx, dy));
        Assert.Equal((expected, GestureOutcome.Fired, "three_finger_swipe"), (swipe.Action, swipe.Outcome, swipe.Gesture));
        Assert.True(swipe.Distance >= Config.SwipeDistance);
        // Four fingers swiped sideways: nothing (a hand holding four up for Task View that drifts, the user's fifth run).
        Assert.Empty(Swipe(FourUp, dx, dy));
        // Three fingers with the little finger read up in some frames: still a swipe.
        Assert.Equal(expected, Assert.Single(Run(new TouchpadGestures(Config), t => SwipeAt(t, t / 33 % 4 == 0 ? FourUp : ThreeUp, dx, dy), 0, 1100)).Action);
    }

    [Theory]
    [InlineData(0, -60)]   // up or down: nothing
    [InlineData(0, 60)]
    [InlineData(-40, -40)] // diagonal
    [InlineData(-25, 0)]   // 0.25 palm: short
    public void Three_fingers_up_down_diagonal_or_short_do_nothing(double dx, double dy) => Assert.Empty(Swipe(ThreeUp, dx, dy));

    // ---- Four fingers held: Task View, the desktop -----------------------------------------------------------------

    [Theory]
    [InlineData(0, TouchpadAction.TaskView)]
    [InlineData(20, TouchpadAction.TaskView)]
    [InlineData(180, TouchpadAction.ShowDesktop)]
    [InlineData(-160, TouchpadAction.ShowDesktop)]
    public void Four_fingers_held_straight_up_or_pointing_down_fire_once(double pointing, TouchpadAction expected)
    {
        var events = Timed(new TouchpadGestures(Config), _ => Hand(FourUp, 300, 200, pointing: pointing), 0, 3000);
        var held = Assert.Single(events);
        Assert.Equal((expected, GestureOutcome.Fired, "four_finger_point"), (held.E.Action, held.E.Outcome, held.E.Gesture));
        Assert.InRange(held.T, Config.EngageMs + Config.FourHoldMs, Config.EngageMs + Config.FourHoldMs + 70);
    }

    [Fact]
    public void Four_fingers_need_the_little_finger_up_and_the_hand_still()
    {
        Assert.Empty(Run(new TouchpadGestures(Config), _ => Hand(ThreeUp, 300, 200, pointing: 0), 0, 3000));   // three: nothing
        Assert.Empty(Run(new TouchpadGestures(Config), _ => Hand(FourUp, 300, 200, pointing: 90), 0, 3000));   // sideways: nothing
        // Moving all along (an app swipe with four fingers, a hand drifting): no Task View.
        Assert.DoesNotContain(Run(new TouchpadGestures(Config), t => Hand(FourUp, 300 + 60 * Math.Sin(t / 300.0), 200, pointing: 0), 0, 3000),
            e => e.Action == TouchpadAction.TaskView);
        // The little finger read as down in 1 frame of 5: still four.
        Assert.Equal(TouchpadAction.TaskView, Assert.Single(Run(new TouchpadGestures(Config), t => Hand(t / 33 % 5 == 0 ? ThreeUp : FourUp, 300, 200), 0, 2000)).Action);
        // Lowered and raised again: again.
        var pad = new TouchpadGestures(Config);
        Run(pad, _ => Hand(FourUp, 300, 200), 0, 1500);
        Run(pad, _ => null, 1500, 500);
        Assert.Single(Run(pad, _ => Hand(FourUp, 300, 200), 2000, 1500));
    }

    [Fact]
    public void After_task_view_three_fingers_for_a_while_then_four_again_is_task_view_again()
    {
        // The user's fourth run: Task View, 26 s of three-finger swipes (the fingers still up), four again: nothing,
        // the hold had never ended.
        var pad = new TouchpadGestures(Config);
        Assert.Equal(TouchpadAction.TaskView, Assert.Single(Run(pad, _ => Hand(FourUp, 300, 200), 0, 1500)).Action);
        Assert.Empty(Run(pad, _ => Hand(ThreeUp, 300, 200), 1500, 3000));
        Assert.Equal(TouchpadAction.TaskView, Assert.Single(Run(pad, _ => Hand(FourUp, 300, 200), 4500, 1500)).Action);
        // A long hold with the little finger read down for under hold_again_ms now and then: once (twice would close it).
        var held = new TouchpadGestures(Config);
        Assert.Single(Run(held, t => Hand(t % 1500 < 300 ? ThreeUp : FourUp, 300, 200), 0, 6000));
    }

    [Fact]
    public void Four_fingers_pointing_down_count_at_the_lower_line()
    {
        // The user's fourth run: four fingers pointing down read 1.05-1.25 a finger (10 s before all four crossed 1.2).
        var pad = new TouchpadGestures(Config);
        var events = new List<TouchpadEvent>();
        for (var t = 0L; t < 1500; t += 33) events.AddRange(pad.Update([1.13, 1.22, 1.24, 1.26], (300, 200, 65), 174, null, t));
        Assert.Equal(TouchpadAction.ShowDesktop, Assert.Single(events).Action);
        Assert.True(TouchpadGestures.FourDown([1.13, 1.22, 1.24, 1.26], -172, Config));
        Assert.False(TouchpadGestures.FourDown([1.13, 1.22, 1.24, 1.26], 0, Config));      // pointing up: the usual line
        Assert.False(TouchpadGestures.FourDown([1.35, 1.38, 0.85, 0.80], 178, Config));    // two fingers pointing down: scroll
        Assert.False(TouchpadGestures.FourDown([1.0, 1.02, 0.98, 1.04], 178, Config));     // a loose hand hanging down
        // Two fingers pointing down are the end of the page, not the desktop.
        var scroll = new TouchpadGestures(Config);
        var down = new List<TouchpadEvent>();
        for (var t = 0L; t < 1500; t += 33) down.AddRange(scroll.Update([1.35, 1.38, 0.85, 0.80], (300, 200, 65), 178, null, t));
        Assert.Equal(TouchpadAction.PageEnd, Assert.Single(down).Action);
    }

    [Fact]
    public void A_hand_turning_over_is_no_swipe_but_a_wrist_swing_is()
    {
        // The user's fourth run: three-four fingers up turned to pointing down; the palm moved 0.46 palm sideways
        // (the app before). A swipe pivots at the wrist instead: the fingers swing up to 70 degrees either way.
        List<TouchpadEvent> Move(Func<double, double> angle)
        {
            var pad = new TouchpadGestures(Config);
            var events = new List<TouchpadEvent>();
            for (var t = 0L; t < 1100; t += 33)
            {
                var f = Math.Clamp((t - 400) / 300.0, 0, 1);
                events.AddRange(pad.Update([1.3, 1.35, 1.35, 0.9], (300 + 50 * f, 200, 100), angle(f), null, t));
            }
            return events;
        }
        Assert.Empty(Move(f => f < 0.5 ? -30 : 170));                                       // over: down
        Assert.Equal(TouchpadAction.PreviousApp, Assert.Single(Move(f => 60 - 130 * f)).Action); // a swing, +60 to -70
    }

    [Fact]
    public void Four_fingers_leaning_like_the_end_of_a_swipe_are_no_task_view()
    {
        // The user's fourth run: at the end of a pivoting swipe a right hand rested at -51 degrees, its little finger up.
        Assert.Empty(Run(new TouchpadGestures(Config), _ => Hand(FourUp, 300, 200, pointing: -51), 0, 3000));
        Assert.Equal(TouchpadAction.TaskView, Assert.Single(Run(new TouchpadGestures(Config), _ => Hand(FourUp, 300, 200, pointing: -35), 0, 3000)).Action);
    }

    [Fact]
    public void Four_fingers_held_then_dropped_away_folding_are_no_app_swipe()
    {
        // The user's fifth run: Task View held, then the hand dropped away to the left, folding to three fingers.
        var events = Run(new TouchpadGestures(Config), t => t < 1500 ? Hand(FourUp, 300, 200) : Hand(ThreeUp, 300 + (t - 1500) * 0.4, 200 + (t - 1500) * 0.15), 0, 1900);
        Assert.Equal(TouchpadAction.TaskView, Assert.Single(events).Action);
    }

    // ---- One finger: scroll ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0, TouchpadAction.ScrollUp)]
    [InlineData(-25, TouchpadAction.ScrollUp)]
    [InlineData(180, TouchpadAction.ScrollDown)]
    public void One_finger_pointing_up_or_down_scrolls(double pointing, TouchpadAction expected)
    {
        var events = Run(new TouchpadGestures(Config), _ => Hand([true, false, false, false], 300, 200, pointing: pointing), 0, 2000);
        Assert.NotEmpty(events);
        Assert.All(events, e => Assert.Equal((expected, "two_finger_scroll"), (e.Action, e.Gesture)));
        Assert.Empty(Run(new TouchpadGestures(Config with { OneFinger = false }), _ => Hand([true, false, false, false], 300, 200, pointing: pointing), 0, 2000));
    }

    [Fact]
    public void One_finger_goes_by_the_index_alone_and_sideways_does_nothing()
    {
        // The index up, the folded middle finger pulling the two-finger way to 60 degrees: up, by the index.
        var pad = new TouchpadGestures(Config);
        var events = new List<TouchpadEvent>();
        for (var t = 0L; t < 1500; t += 33) events.AddRange(pad.Update([1.35, 0.8, 0.8, 0.8], (300, 200, 100), 60, null, t, null, 2));
        Assert.NotEmpty(events);
        Assert.All(events, e => Assert.Equal(TouchpadAction.ScrollUp, e.Action));
        // Sideways: no tab, even with a two-finger frame now and then (a hand turning down as one finger).
        Assert.Empty(Run(new TouchpadGestures(Config), _ => Hand([true, false, false, false], 300, 200, pointing: -90), 0, 3000));
        Assert.Empty(Run(new TouchpadGestures(Config), t => Hand(t / 33 % 8 == 0 ? TwoUp : [true, false, false, false], 300, 200, pointing: -90), 0, 3000));
    }

    [Fact]
    public void A_middle_finger_flickering_up_keeps_one_finger_scrolling()
    {
        var events = Timed(new TouchpadGestures(Config), t => Hand(t / 33 % 3 == 0 ? TwoUp : OneUp, 300, 200, pointing: 0), 0, 2500);
        Assert.True(events.Count >= 8, $"{events.Count} notches");
        Assert.All(events, e => Assert.Equal(TouchpadAction.ScrollUp, e.E.Action));
    }

    // ---- Two fingers held up or down: the top or the end of the page (22 Dec 2026) -----------------------------------

    [Theory]
    [InlineData(0, TouchpadAction.PageTop)]
    [InlineData(-30, TouchpadAction.PageTop)]
    [InlineData(180, TouchpadAction.PageEnd)]
    [InlineData(150, TouchpadAction.PageEnd)]
    public void Two_fingers_held_up_or_down_go_to_the_top_or_end_once_and_never_scroll(double pointing, TouchpadAction expected)
    {
        var pad = new TouchpadGestures(Config);
        var (at, e) = Assert.Single(Timed(pad, _ => Hand(TwoUp, 300, 200, pointing: pointing), 0, 4000));
        Assert.Equal((expected, GestureOutcome.Fired, "two_finger_point"), (e.Action, e.Outcome, e.Gesture));
        Assert.InRange(at, Config.EngageMs + Config.PageHoldMs, Config.EngageMs + Config.PageHoldMs + 70);
        // Again after the hand has been away.
        Assert.Empty(Run(pad, _ => null, 4000, 700));
        Assert.Equal(expected, Assert.Single(Run(pad, _ => Hand(TwoUp, 300, 200, pointing: pointing), 4700, 1500)).Action);
        // Under the hold time: nothing.
        Assert.Empty(Run(new TouchpadGestures(Config), t => t < 700 ? Hand(TwoUp, 300, 200, pointing: pointing) : null, 0, 1500));
    }

    [Fact]
    public void A_middle_finger_misread_now_and_then_neither_stops_the_hold_nor_scrolls()
    {
        var events = Run(new TouchpadGestures(Config), t => Hand(t / 33 % 5 == 0 ? OneUp : TwoUp, 300, 200, pointing: 180), 0, 2000);
        Assert.Equal(TouchpadAction.PageEnd, Assert.Single(events).Action);
    }

    [Fact]
    public void One_finger_after_two_scrolls_from_the_slow_start()
    {
        var pad = new TouchpadGestures(Config);
        var events = Timed(pad, t => Hand(t < 3000 ? TwoUp : OneUp, 300, 200, pointing: 180), 0, 4500);
        Assert.Equal(TouchpadAction.PageEnd, events[0].E.Action);
        var scrolls = events.Skip(1).ToList();
        Assert.NotEmpty(scrolls);
        Assert.All(scrolls, e => Assert.Equal(TouchpadAction.ScrollDown, e.E.Action));
        Assert.InRange(scrolls[0].T, 3000 + Config.ScrollStartMs, 3000 + 2 * Config.ScrollStartMs + 70);
        Assert.InRange(scrolls[1].T - scrolls[0].T, Config.ScrollEveryMs - 5, Config.ScrollEveryMs + 33);
    }

    [Fact]
    public void With_page_hold_0_two_fingers_scroll_as_before()
    {
        var events = Run(new TouchpadGestures(Config with { PageHoldMs = 0 }), _ => Hand(TwoUp, 300, 200, pointing: 0), 0, 1500);
        Assert.True(events.Count >= 4, $"{events.Count} notches");
        Assert.All(events, e => Assert.Equal(TouchpadAction.ScrollUp, e.Action));
    }

    // ---- The thumb: back, forward -------------------------------------------------------------------------------

    [Theory]
    [InlineData(-90, TouchpadAction.Back)]
    [InlineData(-70, TouchpadAction.Back)]
    [InlineData(90, TouchpadAction.Forward)]
    [InlineData(110, TouchpadAction.Forward)]
    public void The_thumb_pointing_left_or_right_for_its_hold_goes_back_or_forward_once(double way, TouchpadAction expected)
    {
        var events = Timed(new TouchpadGestures(Config), _ => ThumbOut(way), 0, 3000);
        var held = Assert.Single(events);
        Assert.Equal((expected, GestureOutcome.Fired, "thumb_point"), (held.E.Action, held.E.Outcome, held.E.Gesture));
        Assert.InRange(held.T, Config.EngageMs + Config.ThumbHoldMs, Config.EngageMs + Config.ThumbHoldMs + 70);
    }

    [Fact]
    public void A_thumb_up_down_short_or_tucked_does_nothing()
    {
        // Diagonal counts from thumb_angle (the user's fifth run: sideways at 45-72, thumbs up at 17-39).
        Assert.Equal(TouchpadAction.Back, Assert.Single(Run(new TouchpadGestures(Config), _ => ThumbOut(-50), 0, 2000)).Action);
        Assert.Empty(Run(new TouchpadGestures(Config), _ => ThumbOut(35), 0, 3000));
        // Out in only half the frames (a thumb half out as the hand turns, the user's fourth run): nothing.
        Assert.Empty(Run(new TouchpadGestures(Config), t => t / 33 % 2 == 0 ? ThumbOut(50) : Hand(Fist, 300, 200), 0, 3000));
        Assert.Empty(Run(new TouchpadGestures(Config), _ => ThumbOut(0), 0, 3000));      // up: the classifier's thumbs up (yes)
        Assert.Empty(Run(new TouchpadGestures(Config), _ => ThumbOut(180), 0, 3000));    // down: no
        Assert.Empty(Run(new TouchpadGestures(Config), _ => ThumbOut(-90), 0, Config.EngageMs + Config.ThumbHoldMs - 100)); // not long enough
        Assert.Empty(Run(new TouchpadGestures(Config), _ => Hand(Fist, 300, 200), 0, 3000)); // a fist
        // Pointing sideways, the classifier's thumbs up / down (yes / no) do not count; up, they do.
        var pad = new TouchpadGestures(Config);
        Run(pad, _ => ThumbOut(-90), 0, 400);
        Assert.True(pad.ThumbSideways);
        Run(pad, _ => ThumbOut(0), 400, 400);
        Assert.False(pad.ThumbSideways);
        // Read out of its zone for 0.3 s (the user's fourth run, a thumb at -55 to -62): once. Folded for 0.6 s: again.
        Assert.Single(Run(new TouchpadGestures(Config), t => ThumbOut(t is >= 1500 and < 1800 ? -30 : -60), 0, 3500));
        Assert.Equal(2, Run(new TouchpadGestures(Config), t => t is >= 1500 and < 2100 ? Hand(Fist, 300, 200) : ThumbOut(-90), 0, 3500).Count);
        // Left, then right after the first fired: each once.
        var both = Run(new TouchpadGestures(Config), t => ThumbOut(t < 1500 ? -90 : 90), 0, 3000);
        Assert.Equal(new[] { TouchpadAction.Back, TouchpadAction.Forward }, both.Select(e => e.Action));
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
        Assert.Equal(TouchpadAction.NextApp, Assert.Single(events).Action);
        // Resting at the far end before coming back (rests are 200 ms): the return is held back, said as refractory.
        var rested = new TouchpadGestures(Config);
        HandObservation OutRestBack(long t) => t < 400 ? Hand(ThreeUp, 300, 200)
            : t < 700 ? Hand(ThreeUp, 300 - (t - 400) * 0.2, 200)
            : t < 1000 ? Hand(ThreeUp, 240, 200)
            : t < 1300 ? Hand(ThreeUp, 240 + (t - 1000) * 0.2, 200)
            : Hand(ThreeUp, 300, 200);
        var two = Run(rested, OutRestBack, 0, 1600);
        Assert.Equal(2, two.Count);
        Assert.Equal((TouchpadAction.NextApp, GestureOutcome.Fired), (two[0].Action, two[0].Outcome));
        Assert.Equal((TouchpadAction.PreviousApp, GestureOutcome.Suppressed, GestureSuppressed.Refractory), (two[1].Action, two[1].Outcome, two[1].Reason));
        // swipe_reverse_ms for the opposite: after it, back is back.
        var later = Run(rested, t => SwipeAt(t, ThreeUp, 60, 0, start: 2400), 2400, 1100);
        Assert.Equal((TouchpadAction.PreviousApp, GestureOutcome.Fired), (Assert.Single(later).Action, later[0].Outcome));
    }

    [Fact]
    public void Swipes_the_same_way_repeat_after_a_rest()
    {
        var pad = new TouchpadGestures(Config);
        var first = Run(pad, t => SwipeAt(t, ThreeUp, -60, 0), 0, 1100);
        // From where the first ended (240), rested, then on to the right again.
        var second = Run(pad, t => Hand(ThreeUp, 240 - 60 * Math.Clamp((t - 1100 - 400) / 300.0, 0, 1), 200), 1100, 1100);
        Assert.Equal(TouchpadAction.NextApp, Assert.Single(first).Action);
        Assert.Equal((TouchpadAction.NextApp, GestureOutcome.Fired), (Assert.Single(second).Action, second[0].Outcome));
    }

    [Fact]
    public void A_finger_misread_mid_swipe_does_not_break_it()
    {
        // The 21 Dec recording: in a fast move the ring finger read as bent for one or two frames.
        HandObservation Glitchy(long t) => SwipeAt(t, ThreeUp, -60, 0) is var h && t is >= 500 and < 566 ? Hand(TwoUp, h.Rect.Cx, h.Rect.Cy) : h;
        Assert.Equal(TouchpadAction.NextApp, Assert.Single(Run(new TouchpadGestures(Config), Glitchy, 0, 1100)).Action);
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
        Assert.Equal(TouchpadAction.NextApp, Assert.Single(Vanish(-30, 0, ThreeUp)).Action);    // 0.3 palm in 66 ms, then gone
        Assert.Equal(TouchpadAction.PreviousApp, Assert.Single(Vanish(30, 0, ThreeUp)).Action);
        Assert.Empty(Vanish(0, 30, ThreeUp));  // vanishing going down: a hand put down
        Assert.Empty(Vanish(0, -30, FourUp));  // up: no swipe
        Assert.Empty(Vanish(-6, 0, ThreeUp));  // 0.06 palm: not a move
    }

    [Fact]
    public void A_mirrored_camera_swaps_left_and_right()
    {
        var mirrored = Config with { CameraMirrored = true };
        Assert.Equal(TouchpadAction.PreviousApp, Assert.Single(Swipe(ThreeUp, -60, 0, new TouchpadGestures(mirrored))).Action);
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
        HandObservation? At(long t) => t < 1100 ? SwipeAt(t, ThreeUp, -60, 0) : t < 1300 ? null
            : t < 3200 ? Hand(OneUp, 300, 200, pointing: t < 2500 ? 0 : 180)
            : t < 4500 ? Hand(TwoUp, 300, 200, pointing: 90)
            : t < 5700 ? Hand(TwoUp, 300, 200, pointing: 180)
            : t < 6000 ? null : ThumbOut(-90);
        var live = new TouchpadGestures(Config);
        var frames = new List<VisionFrame>();
        var liveEvents = new List<TouchpadEvent>();
        for (var t = 0L; t < 7500; t += 33)
        {
            liveEvents.AddRange(live.Update(At(t), null, t));
            frames.Add(VisionStream.Frame("s1", frames.Count + 1, t, null, At(t), false, true, false, false, null, null, facesSeen: 1));
        }
        var replayed = VisionReplay.Touchpad(frames, GestureConfig.Default);
        foreach (var action in new[] { TouchpadAction.NextApp, TouchpadAction.ScrollUp, TouchpadAction.ScrollDown, TouchpadAction.NextTab, TouchpadAction.PageEnd, TouchpadAction.Back })
            Assert.Contains(liveEvents, e => e.Action == action);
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
            (TouchpadAction.NextTab, "ctrl,tab", "two_finger_point"), (TouchpadAction.PreviousTab, "ctrl,shift,tab", "two_finger_point"),
            (TouchpadAction.NextApp, "alt,tab", "three_finger_swipe"), (TouchpadAction.PreviousApp, "alt,shift,tab", "three_finger_swipe"),
            (TouchpadAction.TaskView, "win,tab", "four_finger_point"), (TouchpadAction.ShowDesktop, "win,d", "four_finger_point"),
            (TouchpadAction.Back, "alt,left", "thumb_point"), (TouchpadAction.Forward, "alt,right", "thumb_point"),
            (TouchpadAction.PageTop, "ctrl,home", "two_finger_point"), (TouchpadAction.PageEnd, "ctrl,end", "two_finger_point"),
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
    [InlineData(new[] { true, false, false, false }, FingerPose.One, HandSeen.OneFinger)]
    [InlineData(new[] { false, false, false, false }, FingerPose.Thumb, HandSeen.ThumbOut)]
    public void The_console_names_the_finger_pose(bool[] fingers, FingerPose pose, string expected)
    {
        var seen = new HandSeen(0.6, 300);
        string? said = null;
        for (var t = 0L; t < 400; t += 33) said = seen.Update(Hand(fingers, 0, 0, thumb: pose == FingerPose.Thumb ? -90 : null), t, pose) ?? said;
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
        Assert.Equal(180, Math.Abs(frame.Hand.IndexAngle!.Value), 1);
        var thumb = VisionStream.Frame("s1", 2, 1033, null, ThumbOut(-90), false, true, false, false, null, null, facesSeen: 1).Hand!.Thumb!;
        Assert.InRange(thumb[0], 1.0, 1.4);
        Assert.Equal(-90, thumb[1], 1);
        Assert.Equal(3000, GestureConfig.Load().Hands.FaceGraceMs);
    }

    [Fact]
    public void Understand_yaml_has_the_touchpad_settings()
    {
        var hands = GestureConfig.Load().Hands;
        Assert.Equal((1.2, 100, 120, false), (hands.FingerUpRatio, hands.PoseConfirmMs, hands.EngageMs, hands.CameraMirrored));
        Assert.Equal((35.0, 250, 180, 70, 1500), (hands.PointAngle, hands.ScrollStartMs, hands.ScrollEveryMs, hands.ScrollFastEveryMs, hands.ScrollFastAfterMs));
        Assert.Equal((800, 800, 1000, 800, 800, 0.8), (hands.PageHoldMs, hands.TabHoldMs, hands.TabRepeatMs, hands.FourHoldMs, hands.ThumbHoldMs, hands.ThumbOutRatio));
        Assert.Equal((500, 1.05, 1.15, 110.0), (hands.HoldAgainMs, hands.FourDownMinRatio, hands.FourDownMeanRatio, hands.SwipeMaxAngle));
        Assert.Equal((45.0, 40.0, true), (hands.ThumbAngle, hands.FourAngle, hands.OneFinger));
        Assert.Equal((0.1, 200, 0.35, 800, 1.5, 2000), (hands.SwipeStillRange, hands.SwipeStillMs, hands.SwipeDistance, hands.SwipeMs, hands.SwipeDominance, hands.SwipeReverseMs));
        Assert.Equal((0.2, 1.2), (hands.FlickMin, hands.FlickSpeed));
        Assert.Equal((true, 500, 150, 2, 2000, 1000), (hands.Volume, hands.VolumeStartMs, hands.VolumeEveryMs, hands.VolumeStep, hands.VolumeAfterQuestionMs, hands.MuteHoldMs));
    }
}
