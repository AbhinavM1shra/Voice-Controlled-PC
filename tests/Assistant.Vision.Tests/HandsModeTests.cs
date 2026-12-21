using Assistant.Contracts;
using Assistant.Vision;

namespace Assistant.Vision.Tests;

/// <summary>
/// 21 Dec 2026, --gesture=hands: the camera and hand gestures only. No head pointer, no calibration, no face gestures:
/// of the face models only the face detector runs, every hands.face_check_ms, to see that someone is there.
/// </summary>
public class HandsModeTests
{
    // ---- The flag ----------------------------------------------------------------------------------------

    [Fact]
    public void Gesture_hands_runs_the_camera_and_hands_without_the_head()
    {
        Assert.True(GestureFlag.TryApply("--gesture=hands", GestureFlag.None, out var flag));
        Assert.Equal(GestureMode.Hands, flag.Mode);
        Assert.True(flag.On);
        Assert.True(flag.Camera);
        Assert.True(flag.Hands);
        Assert.False(flag.Head);
        Assert.Equal("--gesture=hands", flag.Text);
        Assert.Equal("hands", flag.Wire);
        Assert.True(GestureFlag.TryApply("--gesture-record", flag, out var recorded));
        recorded.Check();
        Assert.True(recorded.Record);
    }

    [Fact]
    public void Gesture_window_needs_the_camera()
    {
        Assert.True(GestureFlag.TryApply("--gesture-window", GestureFlag.None, out var window));
        Assert.True(window.Window);
        Assert.Throws<ArgumentException>(window.Check); // no camera mode
        Assert.True(GestureFlag.TryApply("--gesture=hands", window, out var hands));
        hands.Check();
        Assert.True(hands.Window);
        Assert.True(GestureFlag.TryApply("--gesture=mouse", window, out var mouse));
        Assert.Throws<ArgumentException>(mouse.Check); // --gesture=mouse has no camera
        Assert.False(GestureFlag.None.Window);
    }

    [Theory]
    [InlineData("--gesture", true, true)]
    [InlineData("--gesture=face", true, false)]
    [InlineData("--gesture=all", true, true)]
    [InlineData("--gesture=mouse", false, false)]
    public void The_other_modes_are_as_before(string arg, bool head, bool hands)
    {
        Assert.True(GestureFlag.TryApply(arg, GestureFlag.None, out var flag));
        Assert.Equal(head, flag.Head);
        Assert.Equal(hands, flag.Hands);
        Assert.Equal(arg != "--gesture=mouse", flag.Camera);
    }

    [Theory]
    [InlineData("--gesture")]
    [InlineData("--gesture=face")]
    [InlineData("--gesture=all")]
    [InlineData("--gesture=mouse")]
    public void Hands_and_another_mode_together_throw(string other)
    {
        GestureFlag.TryApply("--gesture=hands", GestureFlag.None, out var hands);
        Assert.Throws<ArgumentException>(() => GestureFlag.TryApply(other, hands, out _));
    }

    // ---- The voice commands --------------------------------------------------------------------------------

    private static VisionState State()
    {
        GestureFlag.TryApply("--gesture=hands", GestureFlag.None, out var flag);
        return new VisionState(flag, GestureConfig.Default);
    }

    [Theory]
    [InlineData(VisionCommand.PointerOn)]
    [InlineData(VisionCommand.PointerOff)]
    [InlineData(VisionCommand.Recenter)]
    [InlineData(VisionCommand.Calibrate)]
    [InlineData(VisionCommand.DwellOn)]
    public void Head_commands_say_the_mouse_is_the_pointer_and_change_nothing(VisionCommand command)
    {
        var state = State();
        var reply = state.Apply(command);
        Assert.False(reply.Changed);
        Assert.True(reply.Warning);
        Assert.Contains("--gesture=hands", reply.Say, StringComparison.Ordinal);
        Assert.False(state.PointerOn);
        Assert.False(state.DwellOn);
    }

    [Fact]
    public void Camera_and_gestures_switch_as_in_the_other_modes()
    {
        var state = State();
        Assert.True(state.CameraOn);
        Assert.False(state.PointerOn); // no head pointer: vision.session says pointer_on false
        Assert.True(state.Apply(VisionCommand.GesturesOff).Changed);
        Assert.False(state.GesturesOn);
        Assert.True(state.Apply(VisionCommand.GesturesOn).Changed);
        Assert.True(state.Apply(VisionCommand.CameraOff).Changed);
        Assert.Equal(VisionState.CameraNotice, state.Apply(VisionCommand.CameraOn).Say);
    }

    // ---- The face check ------------------------------------------------------------------------------------

    private sealed class FakeDetector(Func<int> faces) : IVisionModel
    {
        public string Name => "face_detector";
        public string Device => "fake";
        public int Calls { get; private set; }

        /// <summary>BlazeFace's two outputs with <c>faces()</c> clear faces far apart (logit 10), the rest nothing.</summary>
        public float[][] Run(params float[][] inputs)
        {
            Calls++;
            var boxes = new float[896 * 16];
            var scores = Enumerable.Repeat(-10f, 896).ToArray();
            for (var i = 0; i < faces(); i++)
            {
                var anchor = 100 + i * 300;
                scores[anchor] = 10;
                boxes[anchor * 16 + 2] = 30;
                boxes[anchor * 16 + 3] = 30;
            }
            return [boxes, scores];
        }
    }

    private static VideoFrame Frame(long tMs) => new(new byte[320 * 240 * 4], 320, 240, 320 * 4, tMs);

    [Fact]
    public void The_face_detector_runs_every_face_check_ms_and_its_count_holds_between()
    {
        var faces = 1;
        var detector = new FakeDetector(() => faces);
        var presence = new FacePresence(detector, 0.5, everyMs: 500);
        Assert.Equal(0, presence.Faces);
        Assert.Equal(1, presence.Update(Frame(1000)));
        faces = 0;
        Assert.Equal(1, presence.Update(Frame(1033))); // not checked again yet
        Assert.Equal(1, presence.Update(Frame(1466)));
        Assert.Equal(1, detector.Calls);
        Assert.Equal(0, presence.Update(Frame(1500)));
        Assert.Equal(2, detector.Calls);
        faces = 2;
        presence.Reset(); // the camera went off: the next frame is checked
        Assert.Equal(0, presence.Faces);
        Assert.Equal(2, presence.Update(Frame(1510)));
        Assert.Equal(3, detector.Calls);
    }

    [Fact]
    public void Thirty_frames_a_second_run_the_face_detector_twice_a_second()
    {
        var detector = new FakeDetector(() => 1);
        var presence = new FacePresence(detector, 0.5, GestureConfig.Default.Hands.FaceCheckMs);
        for (var t = 0L; t < 10_000; t += 33) presence.Update(Frame(t));
        Assert.InRange(detector.Calls, 19, 21);
    }

    [Fact]
    public void Understand_yaml_sets_the_face_check()
    {
        Assert.Equal(500, GestureConfig.Load().Hands.FaceCheckMs);
        Assert.Throws<InvalidDataException>(() => GestureConfig.FromUnderstandYaml("gesture:\n  hands:\n    face_check_ms: 0\n"));
    }

    // ---- Hand gestures without a face mesh -------------------------------------------------------------------

    private static HandObservation Palm() =>
        new(0.95f, 0.9f, new float[63], new float[63], "Open_Palm", 0.9f, new float[8], 0.9f, new RotatedRect(0, 0, 1, 1, 0), false);

    [Fact]
    public void A_face_the_detector_saw_lets_hand_gestures_fire_and_none_holds_them_back()
    {
        var withFace = new FrameResult(0, 0, null, Palm()) { FacesSeen = 1 };
        var noFace = new FrameResult(0, 0, null, Palm()) { FacesSeen = 0 };
        Assert.True(withFace.FacePresent);
        Assert.False(noFace.FacePresent);
        Assert.False(new FrameResult(0, 0, null, null).FacePresent);
        Assert.Null(HandGestures.WhyNot(true, withFace.FacePresent));
        Assert.Equal(GestureSuppressed.NoFace, HandGestures.WhyNot(true, noFace.FacePresent));
    }

    [Fact]
    public void Only_step_down_1_applies_without_the_head()
    {
        var steps = new StepDowns(GestureConfig.Default.Performance, 5, hands: true, head: false);
        Assert.Equal(1, steps.Max);
        Assert.Equal(3, new StepDowns(GestureConfig.Default.Performance, 5, hands: true).Max);
        Assert.Equal(2, new StepDowns(GestureConfig.Default.Performance, 5, hands: false).Max);
    }

    // ---- The first live run: no pinch, and what the camera sees -------------------------------------------------

    private static HandObservation Pose(string gesture, double score, double pinch = 0.9) =>
        new(0.95f, 0.9f, new float[63], new float[63], gesture, (float)score, new float[8], (float)pinch, new RotatedRect(0, 0, 1, 1, 0), false);

    [Fact]
    public void With_the_pinch_off_a_pinch_does_nothing_but_the_palm_still_stops()
    {
        var hands = new HandGestures(GestureConfig.Default.Hands) { PinchOn = false };
        var events = new List<HandGestureEvent>();
        for (var t = 0L; t < 2000; t += 33) events.AddRange(hands.Update(Pose("None", 0.9, pinch: 0.1), null, t)); // held: would be a drag
        for (var t = 2000L; t < 2300; t += 33) events.AddRange(hands.Update(Pose("None", 0.9, pinch: 0.9), null, t));
        Assert.Empty(events);
        Assert.False(hands.Dragging);
        for (var t = 3000L; t < 3600; t += 33) events.AddRange(hands.Update(Pose("Open_Palm", 0.9), null, t));
        Assert.Equal("open_palm", Assert.Single(events).Gesture);
        Assert.False(GestureConfig.Load().Hands.PinchWithMouse);
    }

    [Fact]
    public void The_console_says_what_the_camera_sees_once_it_holds()
    {
        var seen = new HandSeen(0.6, holdMs: 300);
        var said = new List<string>();
        void Run(HandObservation? hand, long from, long ms)
        {
            for (var t = from; t < from + ms; t += 33)
                if (seen.Update(hand, t) is { } line) said.Add(line);
        }
        Run(null, 0, 500);
        Run(Pose("Open_Palm", 0.93), 500, 200);    // too short
        Run(Pose("None", 0.9), 700, 500);
        Run(Pose("Open_Palm", 0.93), 1200, 500);
        Run(Pose("Thumb_Up", 0.5), 1700, 500);     // under min_score: no pose
        Run(Pose("Victory", 0.88), 2200, 500);
        Assert.Equal(new[] { HandSeen.NoHand, HandSeen.NoPose, "open palm (0.93)", HandSeen.NoPose, "two fingers up (victory) (0.88)" }, said);
        Assert.Equal(300, GestureConfig.Load().Hands.SeenHoldMs);
    }

    // ---- The contract ---------------------------------------------------------------------------------------

    [Fact]
    public void A_hands_frame_carries_faces_seen_and_replays_its_palm()
    {
        var hand = Palm();
        var frames = new List<VisionFrame>();
        for (var i = 0; i < 30; i++)
        {
            var frame = VisionStream.Frame("s1", i + 1, 1000 + i * 33, null, hand, false, true, false, false, (10, 20), i == 0 ? new Dictionary<string, GestureRange>() : null, facesSeen: 1);
            Schema.AssertValid(frame);
            frames.Add(frame);
        }
        var line = ContractJson.Serialize(frames[0]);
        Assert.Contains("\"faces_seen\":1", line, StringComparison.Ordinal);
        Assert.Contains("\"face\":null", line, StringComparison.Ordinal);
        var other = ContractJson.Serialize(VisionStream.Frame("s1", 1, 1000, null, null, false, true, true, false, null, null));
        Assert.DoesNotContain("faces_seen", other, StringComparison.Ordinal);

        var events = VisionReplay.Run(frames, GestureConfig.Default, []);
        var stop = Assert.Single(events);
        Assert.Equal(("open_palm", GestureOutcome.Fired, "stop"), (stop.Gesture, stop.Outcome, stop.Action));

        // The same frames with no face seen: held back.
        var alone = frames.Select(f => f with { FacesSeen = 0 }).ToList();
        Assert.All(VisionReplay.Run(alone, GestureConfig.Default, []), e => Assert.Equal(GestureSuppressed.NoFace, e.Reason));
    }

    [Fact]
    public void The_session_line_may_say_hands()
    {
        Schema.AssertValid(new VisionSession
        {
            TMs = 1,
            Session = "s1",
            Event = VisionEvent.Start,
            Time = "2026-12-21T10:00:00.000+05:30",
            Flag = "hands",
            Record = false,
            CameraOn = true,
            GesturesOn = true,
            PointerOn = false,
            DwellOn = false,
            Camera = null,
            Devices = new Dictionary<string, string> { ["face_detector"] = "GPU", ["hand_detector"] = "GPU" },
            Settings = VisionLog.Settings(GestureConfig.Default),
            ClockOffsetMs = 0,
            Why = null,
        });
    }
}
