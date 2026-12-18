using Assistant.Contracts;
using Assistant.Vision;

namespace Assistant.Vision.Tests;

/// <summary>Step 9: jitter at rest, Parakeet's slowdown, the step-downs, and gestures giving way to the keyboard and mouse.</summary>
public class Step9Tests
{
    private static readonly PerformanceConfig Performance = GestureConfig.Default.Performance;

    [Fact]
    public void Jitter_is_the_mean_move_in_still_seconds_only()
    {
        var meter = new JitterMeter(Performance);
        // A still second wobbling one pixel each frame.
        for (var i = 0; i <= 31; i++) meter.Add(i * 33, 500 + (i % 2), 300);
        // A second sweeping across: not at rest, left out.
        for (var i = 32; i <= 63; i++) meter.Add(i * 33, 500 + (i - 32) * 20, 300);
        Assert.Equal(1.0, meter.Take());
        Assert.Null(meter.Take());
    }

    private static VisionFrame Head(long tMs, double yaw, double pitch) => new()
    {
        TMs = tMs,
        Session = "test",
        Frame = (int)(tMs / 33),
        Face = new VisionFrameFace(0.99, 1, yaw, pitch, 0, 0, []),
        Hand = null,
        Speaking = false,
        GesturesOn = true,
        PointerOn = true,
        Calibrating = false,
        Cursor = null,
    };

    [Fact]
    public void A_recorded_streams_jitter_goes_through_the_pointers_own_filter_and_mapping()
    {
        var config = GestureConfig.Default;
        var screen = new ScreenArea(0, 0, 1920, 1080);
        // Five seconds of a still head with +-0.15 degrees of noise each frame, then three seconds turning.
        var random = new Random(7);
        var frames = Enumerable.Range(0, 150).Select(i => Head(i * 33L, (random.NextDouble() - 0.5) * 0.3, (random.NextDouble() - 0.5) * 0.3))
            .Concat(Enumerable.Range(150, 90).Select(i => Head(i * 33L, (i - 150) * 0.15, 0))).ToList();
        var (jitter, still, seconds) = VisionReplay.Jitter(frames, config, screen);
        Assert.Equal(7, seconds);
        Assert.InRange(still, 3, 5);                              // the turning seconds are not at rest
        Assert.InRange(jitter!.Value, 0.1, 2);                    // the brief's target
        // Without the filter's smoothing the same noise moves the pointer more.
        var raw = VisionReplay.Jitter(frames, config with { Pointer = config.Pointer with { Steadiness = 0 } }, screen);
        Assert.True(raw.JitterPx is null || raw.JitterPx > jitter, $"{raw.JitterPx} against {jitter}");
    }

    /// <summary>Set VISION_STREAM to a --gesture-record stream to print its jitter at rest (no file: nothing runs).</summary>
    [Fact]
    public void Jitter_of_a_recorded_stream_when_one_is_named()
    {
        if (Environment.GetEnvironmentVariable("VISION_STREAM") is not { Length: > 0 } path) return;
        var config = GestureConfig.Default;
        var (jitter, still, seconds) = VisionReplay.Jitter(VisionStream.Read(path), config, new ScreenArea(0, 0, 1920, 1080));
        var line = $"jitter at rest {jitter?.ToString("0.00") ?? "-"} px over {still} still seconds of {seconds} with a face (1920x1080, steadiness {config.Pointer.Steadiness})";
        File.WriteAllText(path + ".jitter.txt", line);
    }

    private static void Utterance(DecodeWatch watch, int id, int decodeMs, int audioMs, bool cameraOn, bool audioFirst = false)
    {
        if (audioFirst) watch.Audio(id, audioMs, cameraOn);
        watch.Decoded(id, decodeMs, cameraOn);
        if (!audioFirst) watch.Audio(id, audioMs, cameraOn);
    }

    [Fact]
    public void The_decode_slowdown_is_against_the_camera_off_line_and_needs_a_full_window()
    {
        var watch = new DecodeWatch(Performance);
        Assert.Equal(340, watch.Baseline(1000));                  // 240 + 100 x 1 s
        Assert.Equal(540, watch.Baseline(3000));
        for (var id = 1; id <= 7; id++) Utterance(watch, id, 440, 1000, cameraOn: true, audioFirst: id % 2 == 0);
        Assert.Null(watch.Slowdown());                            // seven: not yet
        Assert.False(watch.Slowed());
        Utterance(watch, 8, 440, 1000, cameraOn: true);
        Assert.Equal(100, watch.Slowdown());                      // 440 - 340
        // Not acted on: the stored line may just be a PC on battery (decodes 100 ms slower, camera or not).
        Assert.False(watch.Measured);
        Assert.False(watch.Slowed());
        watch.Restart();
        Assert.Null(watch.Slowdown());
    }

    [Fact]
    public void Camera_off_utterances_move_the_line_and_noise_is_not_a_slowdown()
    {
        var watch = new DecodeWatch(Performance);
        // This PC decodes 120 ms above the line with the camera off (on battery, say).
        for (var id = 1; id <= 7; id++) Utterance(watch, id, 460, 1000, cameraOn: false);
        Assert.False(watch.Measured);
        Utterance(watch, 8, 460, 1000, cameraOn: false);
        Assert.True(watch.Measured);
        Assert.Equal(460, watch.Baseline(1000));
        // With the camera on: the same, give or take 150 ms. The median is 40 ms up, but within the noise.
        int[] on = [350, 650, 440, 560, 390, 680, 340, 600];
        for (var i = 0; i < on.Length; i++) Utterance(watch, 100 + i, on[i], 1000, cameraOn: true);
        Assert.Equal(40, watch.Slowdown());
        Assert.False(watch.Slowed());
        // Consistently 80 ms slower: a slowdown.
        for (var i = 0; i < 8; i++) Utterance(watch, 200 + i, 540 + (i % 2 == 0 ? 10 : -10), 1000, cameraOn: true);
        Assert.Equal(80, watch.Slowdown());
        Assert.True(watch.Slowed());
    }

    [Fact]
    public void The_lane_steps_down_one_level_at_a_time_only_when_it_is_the_bottleneck()
    {
        var face = new StepDowns(Performance, statsEveryS: 5, hands: false);
        Assert.Null(face.Update(29.8, 0));
        Assert.Null(face.Update(15.0, 0));                        // the camera at 15 (dim light), nothing dropped: not ours
        var first = face.Update(29.8, 0, slowDecode: true, decodeSlowdownMs: 85)!.Value;
        Assert.Equal(1, first.Level);
        Assert.Equal("step down to 1 (fewer frames while speaking): Parakeet 85 ms slower than without the camera (more than 20)", first.Why);
        var second = face.Update(22.0, 12)!.Value;
        Assert.Equal(2, second.Level);
        Assert.Equal("step down to 2 (blendshapes every other frame): 22.0 frames a second (under 25), 12 dropped", second.Why);
        Assert.Null(face.Update(20, 30));                         // 2 is the last without hands
        var hands = new StepDowns(Performance, 5, hands: true);
        hands.Update(10, 50);
        hands.Update(10, 50);
        Assert.Equal((3, "step down to 3 (hand gestures off): 10.0 frames a second (under 25), 50 dropped"), hands.Update(10, 50));
        Assert.Null(new StepDowns(Performance, 5, false).Update(0, 0)); // the camera off: no frames is not slow
    }

    [Fact]
    public void A_step_down_is_undone_after_a_minute_of_good_periods()
    {
        var steps = new StepDowns(Performance, statsEveryS: 5, hands: false);
        steps.Update(10, 9);
        steps.Update(10, 9);
        Assert.Equal(2, steps.Level);
        for (var i = 0; i < 11; i++) Assert.Null(steps.Update(30, 0));
        Assert.Equal(1, steps.Update(30, 0)!.Value.Level);       // 12 x 5 s = 60 s
        steps.Update(10, 9);                                      // slow again: down, and the count starts over
        Assert.Equal(2, steps.Level);
        for (var i = 0; i < 11; i++) steps.Update(30, 0);
        Assert.Equal(1, steps.Update(30, 0)!.Value.Level);
        for (var i = 0; i < 11; i++) steps.Update(30, 0);
        Assert.Equal((0, "step up to 0 (full rate): 60 s without slow frames or decodes"), steps.Update(30, 0));
    }

    [Fact]
    public void Gestures_give_way_to_the_users_own_keyboard_and_mouse()
    {
        var config = GestureConfig.Default;
        var face = new FaceObservation(0.99f, new float[478 * 3], new float[52], new HeadPose(0, 0, 0), new RotatedRect(0, 0, 10, 10, 0), 1, false);
        Assert.Null(FaceGestures.WhyNot(face, config.Face, gesturesOn: true, speaking: false));
        Assert.Equal(GestureSuppressed.UserInput, FaceGestures.WhyNot(face, config.Face, true, false, sinceInputMs: 999));
        Assert.Null(FaceGestures.WhyNot(face, config.Face, true, false, sinceInputMs: 1000));
        Assert.Equal(GestureSuppressed.Speaking, FaceGestures.WhyNot(face, config.Face, true, speaking: true, sinceInputMs: 10));

        Assert.Equal(GestureSuppressed.UserInput, HandGestures.WhyNot(true, true, config.Hands, sinceInputMs: 1499));
        Assert.Null(HandGestures.WhyNot(true, true, config.Hands, sinceInputMs: 1500));
        Assert.Null(HandGestures.WhyNot(true, true, config.Hands));

        // A pinch made while typing does not click; a drag already held is still let go.
        var hands = new HandGestures(config.Hands);
        HandObservation Pinch(float pinch) => new(0.99f, 1f, new float[21 * 3], new float[21 * 3], "None", 0.9f, [], pinch, new RotatedRect(0, 0, 10, 10, 0), false);
        for (var t = 0; t <= 300; t += 33) hands.Update(Pinch(0.1f), GestureSuppressed.UserInput, t);
        var events = hands.Update(Pinch(0.5f), GestureSuppressed.UserInput, 333);
        var click = Assert.Single(events);
        Assert.Equal((HandAction.Click, GestureOutcome.Suppressed, GestureSuppressed.UserInput), (click.Action, click.Outcome, click.Reason));
        Assert.Equal("\"user_input\"", System.Text.Json.JsonSerializer.Serialize(GestureSuppressed.UserInput, ContractJson.Options));
    }

    [Fact]
    public void The_new_settings_are_checked()
    {
        Assert.Equal(240, Performance.DecodeBaseMs);
        Assert.Equal(100, Performance.DecodeMsPerAudioS);
        Assert.Equal(8, Performance.DecodeWindow);
        Assert.Equal(60, Performance.StepUpAfterS);
        Assert.Equal(25, Performance.JitterRestPx);
        Assert.Equal(1000, GestureConfig.Default.Face.QuietAfterInputMs);
        Assert.Equal(1500, GestureConfig.Default.Hands.QuietAfterInputMs);
        Assert.Contains("performance.step_up_after_s", Assert.Throws<InvalidDataException>(() =>
            GestureConfig.FromUnderstandYaml("gesture:\n  performance:\n    step_up_after_s: 0\n")).Message);
        Assert.Contains("decode_window", Assert.Throws<InvalidDataException>(() =>
            GestureConfig.FromUnderstandYaml("gesture:\n  performance:\n    decode_window: 2\n")).Message);
    }
}
