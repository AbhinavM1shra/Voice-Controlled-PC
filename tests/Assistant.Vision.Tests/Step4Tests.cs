using Assistant.Contracts;
using Assistant.Vision;

namespace Assistant.Vision.Tests;

/// <summary>Step 4: the head pointer's pure parts (filter, mapping, snapping, dwell, calibration). Synthetic poses only.</summary>
public class Step4Tests
{
    private static readonly GestureConfig Config = GestureConfig.Default;
    private static readonly ScreenArea Screen = new(0, 0, 2000, 1000);

    // ---- The 1€ filter ------------------------------------------------------------------------------------

    [Fact]
    public void A_still_value_stays_still_and_a_step_is_smoothed()
    {
        var filter = new OneEuroFilter(1.0, 0.01, 1.0);
        for (var t = 0; t <= 1000; t += 33) Assert.Equal(5.0, filter.Filter(5.0, t), 9);
        var first = filter.Filter(15.0, 1033);
        Assert.InRange(first, 5.5, 8); // a jump of 10 moves it only part of the way at first
        double last = first;
        for (var t = 1066; t <= 4000; t += 33) last = filter.Filter(15.0, t);
        Assert.Equal(15.0, last, 2);   // and all the way in the end
    }

    [Fact]
    public void A_fast_turn_is_followed_more_closely_than_a_slow_drift()
    {
        double Lag(double speedDegPerS)
        {
            var filter = new OneEuroFilter(1.0, 0.05, 1.0);
            double value = 0, output = 0;
            for (var t = 0; t <= 1000; t += 33)
            {
                value = speedDegPerS * t / 1000.0;
                output = filter.Filter(value, t);
            }
            return (value - output) / speedDegPerS; // lag in seconds
        }
        Assert.True(Lag(100) < Lag(5), "the cutoff rises with speed");
    }

    [Fact]
    public void Steadiness_scales_the_written_cutoff_and_beta()
    {
        var written = Config.Pointer with { MinCutoffHz = 1.0, Beta = 0.01 };
        Assert.Equal((1.0, 0.01), OneEuroFilter.Steadied(written));
        var steady = OneEuroFilter.Steadied(written with { Steadiness = 1 });
        Assert.Equal(0.1, steady.MinCutoffHz, 6);
        Assert.Equal(0.001, steady.Beta, 6);
        Assert.Equal(10.0, OneEuroFilter.Steadied(written with { Steadiness = 0 }).MinCutoffHz, 6);
    }

    // ---- 22 Dec 2026: the Kalman filter ahead of the 1€ filter ---------------------------------------------

    private static List<double> Smooth(PointerConfig config, Func<long, double> angle, long ms)
    {
        var smoother = new HeadSmoother(config);
        var angles = new List<double>();
        for (var t = 0L; t < ms; t += 33) angles.Add(smoother.Filter(angle(t), t));
        return angles;
    }

    [Fact]
    public void A_resting_head_shakes_less_than_with_the_old_filter()
    {
        // The camera's noise on the recordings: about 0.15 degrees, new in every frame.
        // Shake: the mean move from one frame to the next. Drift: how far it wanders in all.
        (double Shake, double Drift) Rest(PointerConfig config)
        {
            var random = new Random(7);
            var angles = Smooth(config, _ => 3 + (random.NextDouble() + random.NextDouble() + random.NextDouble() - 1.5) * 0.3, 20_000).Skip(100).ToList();
            var mean = angles.Average();
            return (angles.Zip(angles.Skip(1), (a, b) => Math.Abs(b - a)).Average(), Math.Sqrt(angles.Average(a => (a - mean) * (a - mean))));
        }
        var old = Rest(Config.Pointer with { MinCutoffHz = 1.0, Beta = 0.01, KalmanNoiseDeg = 0 });
        var now = Rest(Config.Pointer);
        var euroAlone = Rest(Config.Pointer with { KalmanNoiseDeg = 0 });
        Assert.True(now.Shake < 0.5 * old.Shake, $"shake {now.Shake} against {old.Shake}");
        Assert.True(now.Drift < 0.75 * old.Drift, $"drift {now.Drift} against {old.Drift}");
        Assert.True(now.Shake < euroAlone.Shake, $"the Kalman filter helps the 1€ filter: {now.Shake} against {euroAlone.Shake}");
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(2)]
    [InlineData(8)]
    public void A_turn_ends_where_the_head_does_and_never_goes_past_it(double degrees)
    {
        // Turned in 0.3 s from 1 s on.
        var angles = Smooth(Config.Pointer, t => degrees * Math.Clamp((t - 1000) / 300.0, 0, 1), 6000);
        Assert.True(angles.Max() <= degrees + 1e-9, $"went to {angles.Max()}");
        Assert.InRange(angles[^1], degrees * 0.97, degrees);
        Assert.True(angles[(int)(1500 / 33)] > degrees * 0.6, "most of the way 0.2 s after the turn");
    }

    [Fact]
    public void Without_noise_given_the_kalman_filter_is_off_and_reset_starts_afresh()
    {
        var off = new KalmanFilter(1, 0);
        Assert.Equal([1.0, 9.0, -4.0], new[] { off.Filter(1, 0), off.Filter(9, 33), off.Filter(-4, 66) });
        var smoother = new HeadSmoother(Config.Pointer);
        smoother.Filter(10, 0);
        smoother.Filter(10, 33);
        smoother.Reset();
        Assert.Equal(-20, smoother.Filter(-20, 66)); // the face came back elsewhere: no slide across the screen
    }

    // ---- Mapping --------------------------------------------------------------------------------------------

    [Fact]
    public void Before_calibration_left_is_positive_yaw_and_up_is_positive_pitch()
    {
        var profile = HeadProfile.Default(Config.Calibration, yaw: 2, pitch: -3);
        Assert.Equal(new HeadProfile(2, -3, 17, -13, 7, -13), profile);
        Assert.Equal((1000.0, 500.0), HeadMapper.Absolute(profile, 2, -3, Screen, Config.Pointer.Margin));
        var (x, _) = HeadMapper.Absolute(profile, 17, -3, Screen, Config.Pointer.Margin);
        Assert.Equal(1000 - 1200, x, 6); // the full calibrated range reaches past the edge by the margin (10% of 2000)
        var (_, y) = HeadMapper.Absolute(profile, 2, -13, Screen, Config.Pointer.Margin);
        Assert.Equal(500 + 600, y, 6);
    }

    [Fact]
    public void The_edge_is_reached_before_the_end_of_the_range()
    {
        var profile = HeadProfile.Default(Config.Calibration);
        // 0.5 / 0.6 of the range to the right reaches the right edge with a 10% margin.
        var (x, _) = HeadMapper.Absolute(profile, -15 * 0.5 / 0.6, 0, Screen, 0.10);
        Assert.Equal(2000, x, 6);
        Assert.Equal((1999, 999), Screen.Clamp(5000, 5000));
    }

    [Fact]
    public void Uneven_ranges_map_each_side_on_its_own()
    {
        var profile = new HeadProfile(0, 0, LeftYaw: 20, RightYaw: -10, UpPitch: 8, DownPitch: -16);
        Assert.Equal(HeadMapper.Absolute(profile, 20, 0, Screen, 0).X - 1000, -(HeadMapper.Absolute(profile, -10, 0, Screen, 0).X - 1000), 6);
        Assert.Equal(1000 - 500, HeadMapper.Absolute(profile, 10, 0, Screen, 0).X, 6);
    }

    [Fact]
    public void Recentring_keeps_the_ranges()
    {
        var centred = new HeadProfile(0, 0, 20, -10, 8, -16).CentredOn(5, 1);
        Assert.Equal(new HeadProfile(5, 1, 25, -5, 9, -15), centred);
    }

    [Fact]
    public void Joystick_moves_only_outside_the_dead_zone_at_the_set_speed()
    {
        var profile = HeadProfile.Default(Config.Calibration);
        var still = HeadMapper.Joystick(profile, 2, 0, (1000, 500), 1000, Screen, 3, 60);
        Assert.Equal((1000.0, 500.0), still);
        // 8 degrees to the right: 5 past the dead zone, 60 px/s each, for half a second.
        var moved = HeadMapper.Joystick(profile, -8, 0, (1000, 500), 500, Screen, 3, 60);
        Assert.Equal(1150, moved.X, 6);
        Assert.Equal(500, moved.Y, 6);
    }

    // ---- Snapping -------------------------------------------------------------------------------------------

    private static ControlRef Button(string name, int x, int y, int w = 40, int h = 30) => new(name, "Button", [x, y, w, h], [ControlPattern.Invoke], true);

    [Fact]
    public void The_nearest_control_within_the_radius_is_the_target()
    {
        var snapper = new Snapper(Config.Pointer);
        var a = Button("A", 100, 100);
        var b = Button("B", 300, 100);
        Assert.Same(a, snapper.Update(160, 115, [a, b]));  // 20 px right of A
        Assert.Null(snapper.Update(220, 300, [a, b]));     // nothing within 48 px
        var pane = new ControlRef("Body", "Pane", [0, 0, 2000, 1000], [], true);
        Assert.Null(new Snapper(Config.Pointer).Update(1500, 800, [pane])); // a container is never a target
    }

    [Fact]
    public void The_target_holds_until_another_is_a_quarter_closer()
    {
        var snapper = new Snapper(Config.Pointer);
        var a = Button("A", 100, 100);
        var b = Button("B", 200, 100);                      // a 60 px gap between them
        Assert.Same(a, snapper.Update(150, 115, [a, b]));   // 10 px from A, 50 from B
        Assert.Same(a, snapper.Update(171, 115, [a, b]));   // 31 from A, 29 from B: not 25% closer
        Assert.Same(b, snapper.Update(180, 115, [a, b]));   // 40 from A, 20 from B
        Assert.Same(b, snapper.Update(168, 115, [a, b]));   // 28 from A, 32 from B: B holds
        Assert.Same(a, snapper.Update(150, 115, [a, b]));   // 10 from A, 50 from B: A again
    }

    [Fact]
    public void A_held_target_is_let_go_beyond_the_grown_radius()
    {
        var snapper = new Snapper(Config.Pointer);
        var a = Button("A", 100, 100);
        Assert.Same(a, snapper.Update(180, 115, [a]));      // 40 px: in
        Assert.Same(a, snapper.Update(195, 115, [a]));      // 55 px: within 48 x 1.25
        Assert.Null(snapper.Update(205, 115, [a]));         // 65 px: out
    }

    [Fact]
    public void Inside_nested_controls_the_smaller_is_the_target()
    {
        var item = new ControlRef("Report.docx", "ListItem", [0, 0, 400, 30], [ControlPattern.SelectionItem], true);
        var check = new ControlRef("Select", "CheckBox", [5, 5, 20, 20], [ControlPattern.Toggle], true);
        Assert.Same(check, new Snapper(Config.Pointer).Update(10, 10, [item, check]));
    }

    // ---- Dwell ------------------------------------------------------------------------------------------------

    [Fact]
    public void Dwell_clicks_once_after_holding_still_on_a_target()
    {
        var dwell = new Dwell(Config.Dwell);
        var a = Button("A", 100, 100);
        Assert.False(dwell.Update(110, 110, a, 0));
        Assert.False(dwell.Update(115, 112, a, 500));
        Assert.Equal(0.5, dwell.Progress, 6);
        Assert.True(dwell.Update(112, 110, a, 1000));
        Assert.False(dwell.Update(112, 110, a, 2500));     // once
        Assert.False(dwell.Update(140, 110, a, 2600));     // moved away: re-armed
        Assert.True(dwell.Update(141, 111, a, 3600));
    }

    [Fact]
    public void Dwell_starts_again_when_the_pointer_moves_or_the_target_changes_and_needs_a_target()
    {
        var dwell = new Dwell(Config.Dwell);
        var a = Button("A", 100, 100);
        var b = Button("B", 300, 100);
        dwell.Update(110, 110, a, 0);
        dwell.Update(130, 110, a, 900);                   // 20 px: moved
        Assert.False(dwell.Update(130, 110, a, 1000));
        dwell.Update(130, 110, b, 1800);                  // another target
        Assert.False(dwell.Update(130, 110, b, 2000));
        Assert.False(dwell.Update(130, 110, null, 5000));
        Assert.Equal(0, dwell.Progress);
    }

    [Fact]
    public void A_dwell_click_is_a_vision_gesture_click_point_valid_against_the_contract()
    {
        var a = Button("Save", 100, 100);
        var intent = GestureIntents.Click("dwell", a.Centre, a, "left", 1, 0.95, 4000, 5000);
        Assert.Equal(IntentSource.VisionGesture, intent.Source);
        Assert.Equal(IntentAction.ClickPoint, intent.Action);
        Assert.Equal(120, (int)intent.Args["x"]!);
        Assert.Equal("dwell", (string)intent.Args["gesture"]!);
        Assert.Equal("Save", intent.Target!.Name);
        // As Block 8 sees it: numbered, with the app filled in by the session.
        Schema.AssertValid(intent with { IntentId = 7, Target = intent.Target with { App = "Notepad" } });
        Schema.AssertValid(GestureIntents.Click("mouth_right", (5, 6), null, "left", 2, 1.2, 9000, 5000) with { IntentId = 8 });
    }

    // ---- Calibration -----------------------------------------------------------------------------------------

    /// <summary>Calibrates with the head at each point's pose, a frame every 33 ms.</summary>
    private static HeadCalibration Run(Func<CalibrationPoint, (double Yaw, double Pitch)?> poseAt)
    {
        var calibration = new HeadCalibration(Config.Calibration, 0);
        for (long t = 0; t < 20_000 && !calibration.Done; t += 33)
        {
            var pose = poseAt(calibration.Point);
            calibration.Add(pose is { } p ? new HeadPose((float)p.Yaw, (float)p.Pitch, 0) : null, t);
        }
        return calibration;
    }

    [Fact]
    public void Calibration_takes_the_centre_and_corners_and_stretches_them_to_the_edges()
    {
        var calibration = Run(point => point switch
        {
            CalibrationPoint.Centre => (1, -2),
            CalibrationPoint.TopLeft => (19, 7),
            CalibrationPoint.TopRight => (-17, 7),
            CalibrationPoint.BottomRight => (-17, -11),
            _ => (19, -11),
        });
        Assert.True(calibration.Done);
        Assert.Null(calibration.Failed);
        var profile = calibration.Profile!;
        Assert.Equal(1, profile.NeutralYaw, 6);
        Assert.Equal(-2, profile.NeutralPitch, 6);
        Assert.Equal(1 + 18 / 0.9, profile.LeftYaw, 6);   // corners are 5% in from the edges
        Assert.Equal(1 - 18 / 0.9, profile.RightYaw, 6);
        Assert.Equal(-2 + 9 / 0.9, profile.UpPitch, 6);
        Assert.Equal(-2 - 9 / 0.9, profile.DownPitch, 6);
    }

    [Fact]
    public void Calibration_fails_when_the_head_did_not_turn_or_no_face_was_seen()
    {
        var still = Run(_ => (0, 0));
        Assert.True(still.Done);
        Assert.Null(still.Profile);
        Assert.Contains("less than 4 degrees", still.Failed);
        var nobody = Run(_ => null);
        Assert.Equal("no face was seen", nobody.Failed);
    }

    [Fact]
    public void Calibration_points_and_settings()
    {
        Assert.Equal((0.5, 0.5), HeadCalibration.Where(CalibrationPoint.Centre));
        Assert.Equal((0.95, 0.95), HeadCalibration.Where(CalibrationPoint.BottomRight));
        Assert.Equal(800, Config.Calibration.SettleMs);
        Assert.Equal(1000, Config.Pointer.MouseYieldMs);
        Assert.Equal(600, Config.Pointer.LabelMs);
        Assert.Throws<InvalidDataException>(() => GestureConfig.FromUnderstandYaml("gesture:\n  calibration:\n    min_range_deg: 0\n"));
        Assert.Equal(2.5, HeadCalibration.Median([1, 2, 3, 4]));
    }
}
