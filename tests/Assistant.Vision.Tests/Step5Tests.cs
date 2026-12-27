using Assistant.Contracts;
using Assistant.Vision;

namespace Assistant.Vision.Tests;

/// <summary>Step 5: face gestures. Synthetic blendshape scores and poses only: no face images anywhere.</summary>
public class Step5Tests
{
    private static readonly GestureConfig Config = GestureConfig.Default;
    private static readonly IReadOnlyList<FaceGestureDef> Defs = FaceGestureSet.Load(Config.Face, Path.Combine(AppContext.BaseDirectory, "data", "gestures.yaml"));

    private static FaceGestureDef Def(string id) => Defs.Single(d => d.Id == id);

    /// <summary>A face with these blendshape scores (the rest 0) and this roll.</summary>
    private static FaceObservation Face(double roll = 0, int faces = 1, float presence = 0.95f, float turned = 5, params (string Name, double Score)[] scores)
    {
        var blendshapes = new float[FaceModel.BlendshapeNames.Length];
        foreach (var (name, score) in scores) blendshapes[Array.IndexOf(FaceModel.BlendshapeNames, name)] = (float)score;
        return new FaceObservation(presence, new float[FaceModel.Landmarks * 3], blendshapes, new HeadPose(0, 0, (float)roll) { Turned = turned },
            new RotatedRect(0, 0, 1, 1, 0), faces, false);
    }

    private static FaceObservation Brows(double score) =>
        Face(scores: [("browInnerUp", score), ("browOuterUpLeft", score), ("browOuterUpRight", score)]);

    private static FaceGestures Machine() => new(Defs, Config.Face, Config.Calibration);

    /// <summary>Runs frames every 33 ms from <paramref name="fromMs"/> for <paramref name="ms"/>; all the events.</summary>
    private static List<FaceGestureEvent> Run(FaceGestures machine, Func<long, FaceObservation?> face, long fromMs, long ms, GestureSuppressed? whyNot = null)
    {
        var events = new List<FaceGestureEvent>();
        for (var t = fromMs; t < fromMs + ms; t += 33) events.AddRange(machine.Update(face(t), whyNot, t));
        return events;
    }

    // ---- Definitions --------------------------------------------------------------------------------------

    [Fact]
    public void Gestures_yaml_has_the_brief_s_seven_face_gestures_with_their_holds()
    {
        Assert.Equal(["raise_eyebrows", "mouth_left", "mouth_right", "open_mouth", "smile", "tilt_right", "tilt_left"], Defs.Select(d => d.Id));
        Assert.Equal((400, FaceAction.Click), (Def("raise_eyebrows").HoldMs, Def("raise_eyebrows").Action));
        Assert.Equal((500, FaceAction.RightClick), (Def("mouth_left").HoldMs, Def("mouth_left").Action));
        Assert.Equal((500, FaceAction.DoubleClick), (Def("mouth_right").HoldMs, Def("mouth_right").Action));
        Assert.Equal((600, FaceAction.TogglePointer), (Def("open_mouth").HoldMs, Def("open_mouth").Action));
        Assert.Equal((700, FaceAction.Listen), (Def("smile").HoldMs, Def("smile").Action));
        Assert.Equal((500, FaceAction.ScrollDown), (Def("tilt_right").HoldMs, Def("tilt_right").Action));
        Assert.Equal((500, FaceAction.ScrollUp), (Def("tilt_left").HoldMs, Def("tilt_left").Action));
        Assert.True(Def("tilt_right").IsRoll && Def("tilt_right").Repeats && !Def("tilt_right").Clicks);
        Assert.True(Def("mouth_right").Clicks && !Def("smile").Clicks);
    }

    [Theory]
    [InlineData("face_gestures:\n  wink:\n    signal: [eyeBlinkLeft]\n    neutral: 0\n    max: 1\n    action: wink\n", true, "action")]
    [InlineData("face_gestures:\n  wink:\n    signal: [eyeWinkLeft]\n    neutral: 0\n    max: 1\n    action: click\n", true, "not a blendshape")]
    [InlineData("face_gestures:\n  wink:\n    signal: [eyeBlinkLeft]\n    neutral: 0\n    max: 1\n    action: click\n", false, "hold_ms has no wink")]
    [InlineData("face_gestures:\n  wink:\n    signal: [eyeBlinkLeft]\n    neutral: 0.5\n    max: 0.5\n    action: click\n", true, "max equals neutral")]
    public void A_wrong_face_gesture_is_an_error(string yaml, bool withHold, string message)
    {
        var face = Config.Face with { HoldMs = withHold ? new() { ["wink"] = 400 } : [] };
        Assert.Contains(message, Assert.Throws<InvalidDataException>(() => FaceGestureSet.Parse(yaml, face)).Message);
    }

    [Fact]
    public void A_hold_for_a_gesture_that_does_not_exist_is_an_error()
    {
        var e = Assert.Throws<InvalidDataException>(() => FaceGestureSet.Parse("face_gestures: {}\n", Config.Face));
        Assert.Contains("hold_ms.raise_eyebrows is not a gesture", e.Message);
        Assert.Contains("hold_ms.raise_eyebrows", Assert.Throws<InvalidDataException>(() =>
            GestureConfig.FromUnderstandYaml("gesture:\n  face:\n    hold_ms:\n      raise_eyebrows: 0\n")).Message);
    }

    [Fact]
    public void Values_run_from_rest_to_the_fullest_with_the_calibrated_range_when_usable()
    {
        var brows = Def("raise_eyebrows");
        Assert.Equal(0, brows.Value(0.05, null, 0.15), 6);
        Assert.Equal(1, brows.Value(0.65, null, 0.15), 6);
        Assert.Equal(1, brows.Value(0.4, new GestureRange(0.1, 0.4), 0.15), 6);
        Assert.Equal(brows.Value(0.4, null, 0.15), brows.Value(0.4, new GestureRange(0.1, 0.2), 0.15), 6); // too small: gestures.yaml's
        var right = Def("tilt_right");
        Assert.Equal(1, right.Value(-20, null, 0.15), 6);
        Assert.Equal(-0.5, right.Value(10, null, 0.15), 6);
        Assert.True(right.Usable(new GestureRange(1, -5), 0.15));    // 6 degrees: more than 4.5
        Assert.False(right.Usable(new GestureRange(1, -3), 0.15));   // 4 degrees
        Assert.False(right.Usable(new GestureRange(0, 12), 0.15));   // the wrong way
        Assert.Equal(0.25, brows.Raw(Face(scores: [("browInnerUp", 0.45), ("browOuterUpLeft", 0.15), ("browOuterUpRight", 0.15)])), 5);
        Assert.Equal(-12, right.Raw(Face(roll: -12)), 5);
    }

    // ---- The state machine ----------------------------------------------------------------------------------

    [Fact]
    public void A_gesture_fires_once_after_its_hold_and_again_only_after_falling_below_exit()
    {
        var m = Machine();
        // 0.5 of the range is below enter (0.6): nothing.
        Assert.Empty(Run(m, _ => Brows(0.05 + 0.6 * 0.5), 0, 1000));
        // 0.8 of the range: fires once, at 400 ms of holding, and not again while held.
        var events = Run(m, _ => Brows(0.05 + 0.6 * 0.8), 1000, 2000);
        var fired = Assert.Single(events);
        Assert.Equal(("raise_eyebrows", GestureOutcome.Fired), (fired.Gesture.Id, fired.Outcome));
        Assert.InRange(fired.HeldMs, 400, 433);
        Assert.Equal(0.8, fired.Peak, 3);
        Assert.Equal(0.85 + 0.15 * 0.5, fired.Confidence, 3);
        // 0.4 is above exit (0.35): still held, no second fire; at rest, then again: fires again.
        Assert.Empty(Run(m, _ => Brows(0.05 + 0.6 * 0.4), 3000, 500));
        Assert.Empty(Run(m, _ => Brows(0.05), 3500, 500));
        Assert.Single(Run(m, _ => Brows(0.05 + 0.6 * 0.9), 4000, 1000));
    }

    [Fact]
    public void A_hold_that_is_too_short_does_nothing_and_exit_has_hysteresis()
    {
        var m = Machine();
        Assert.Empty(Run(m, _ => Brows(0.05 + 0.6 * 0.8), 0, 300));           // 300 of 400 ms
        Assert.Empty(Run(m, _ => Brows(0.05 + 0.6 * 0.2), 300, 100));         // below exit: idle
        Assert.Empty(Run(m, _ => Brows(0.05 + 0.6 * 0.8), 400, 300));         // starts again from 0
        // Dipping to 0.4 (between exit and enter) keeps the hold.
        var events = Run(m, t => Brows(0.05 + 0.6 * (t < 900 ? 0.4 : 0.7)), 700, 400);
        Assert.Single(events);
    }

    [Fact]
    public void A_held_gesture_that_may_not_fire_is_suppressed_once_with_the_reason()
    {
        var m = Machine();
        var events = Run(m, _ => Brows(0.6), 0, 2000, GestureSuppressed.Speaking);
        var suppressed = Assert.Single(events);
        Assert.Equal((GestureOutcome.Suppressed, GestureSuppressed.Speaking), (suppressed.Outcome, suppressed.Reason));
        Assert.Equal(0, suppressed.Confidence);
    }

    [Fact]
    public void Within_the_refractory_time_another_gesture_is_suppressed()
    {
        var m = Machine();
        Assert.Single(Run(m, _ => Brows(0.6), 0, 500));                          // fires at ~400 ms
        var events = Run(m, _ => Face(scores: [("jawOpen", 0.5)]), 500, 650);     // open mouth: held 600 ms by ~1100, within 800 ms of 400
        var e = Assert.Single(events);
        Assert.Equal(("open_mouth", GestureSuppressed.Refractory), (e.Gesture.Id, e.Reason));
    }

    [Fact]
    public void One_expression_fires_one_gesture()
    {
        var m = Machine();
        // A big smile with the mouth open: both are held; the one whose hold ends first (open mouth, 600 ms) fires;
        // the smile waits for its own exit instead of being suppressed.
        var events = Run(m, _ => Face(scores: [("jawOpen", 0.5), ("mouthSmileLeft", 0.7), ("mouthSmileRight", 0.7)]), 0, 2000);
        var e = Assert.Single(events);
        Assert.Equal(("open_mouth", GestureOutcome.Fired), (e.Gesture.Id, e.Outcome));
    }

    [Fact]
    public void A_tilt_held_on_scrolls_again_every_scroll_every_ms()
    {
        var m = Machine();
        var events = Run(m, _ => Face(roll: -16), 0, 1900);
        Assert.All(events, e => Assert.Equal(("tilt_right", GestureOutcome.Fired), (e.Gesture.Id, e.Outcome)));
        Assert.Equal(4, events.Count);                                          // frames at 528, 957, 1386, 1815 ms
        Assert.False(events[0].Repeat);
        Assert.True(events[1].Repeat);
        // Speech stops the repeats, said once.
        var stopped = Run(m, _ => Face(roll: -16), 1900, 1000, GestureSuppressed.Speaking);
        Assert.Equal(GestureSuppressed.Speaking, Assert.Single(stopped).Reason);
        Assert.Equal("tilt_left", Assert.Single(Run(Machine(), _ => Face(roll: 15), 0, 700)).Gesture.Id);
    }

    [Fact]
    public void A_gesture_left_out_at_calibration_is_suppressed_as_not_calibrated()
    {
        var m = Machine();
        // The face at rest looks like it already.
        m.Ranges = new Dictionary<string, GestureRange> { ["raise_eyebrows"] = new(0.4, 0.45) };
        Assert.Equal(GestureSuppressed.NotCalibrated, Assert.Single(Run(m, _ => Brows(0.6), 0, 600)).Reason);
        // 27 Dec 2026: the measuring went wrong, and then neither eyebrows nor a smile did anything any more. Who can make it, can make it.
        m = Machine();
        m.Ranges = new Dictionary<string, GestureRange> { ["raise_eyebrows"] = new(0.05, 0.1) };
        Assert.Equal((GestureOutcome.Fired, null), Assert.Single(Run(m, _ => Brows(0.6), 0, 600)) is var made ? (made.Outcome, made.Reason) : default);
    }

    [Fact]
    public void Arming_needs_gestures_on_one_face_facing_the_camera_and_quiet()
    {
        var face = Config.Face;
        Assert.Equal(GestureSuppressed.GesturesOff, FaceGestures.WhyNot(Brows(0), face, gesturesOn: false, speaking: false));
        Assert.Equal(GestureSuppressed.NoFace, FaceGestures.WhyNot(null, face, true, false));
        Assert.Equal(GestureSuppressed.TwoFaces, FaceGestures.WhyNot(Face(faces: 2), face, true, false));
        Assert.Equal(GestureSuppressed.FaceTurnedAway, FaceGestures.WhyNot(Face(presence: 0.6f), face, true, false));
        Assert.Equal(GestureSuppressed.FaceTurnedAway, FaceGestures.WhyNot(Face(turned: 31), face, true, false));
        Assert.Equal(GestureSuppressed.Speaking, FaceGestures.WhyNot(Face(), face, true, true));
        Assert.Null(FaceGestures.WhyNot(Face(), face, true, false));
    }

    [Fact]
    public void Confidence_runs_from_low_at_enter_to_high_at_the_fullest()
    {
        var m = Machine();
        Assert.Equal(0.85, m.Confidence(0.6), 6);
        Assert.Equal(1.0, m.Confidence(1.0), 6);
        Assert.Equal(1.0, m.Confidence(1.7), 6);
        Assert.Equal(0.85, m.Confidence(0.3), 6);
    }

    // ---- Calibration -----------------------------------------------------------------------------------------

    /// <summary>Calibrates with a face that rests at 0.1 and makes each gesture to its <paramref name="fullest"/>.</summary>
    private static GestureCalibration Calibrate(Func<FaceGestureDef, double> fullest, bool face = true)
    {
        var calibration = new GestureCalibration(Defs, Config.Calibration, 0);
        for (long t = 0; t < 200_000 && !calibration.Done; t += 33)
        {
            if (!face)
            {
                calibration.Add(null, t);
                continue;
            }
            var prompt = calibration.Prompt;
            var making = !prompt.StartsWith("Relax", StringComparison.Ordinal);
            var g = Defs.First(d => prompt.Contains(d.Prompt, StringComparison.OrdinalIgnoreCase));
            var value = making ? fullest(g) : 0.1;
            calibration.Add(g.IsRoll ? Face(roll: making ? value : 1) : Face(scores: [.. g.Signal.Select(s => (s, value))]), t);
        }
        return calibration;
    }

    [Fact]
    public void Calibration_measures_each_gesture_twice_and_keeps_the_user_s_range()
    {
        var c = Calibrate(g => g.IsRoll ? (g.Max > 0 ? 14 : -14) : 0.5);
        Assert.True(c.Done);
        Assert.Null(c.Failed);
        Assert.Empty(c.Skipped);
        Assert.Equal(new GestureRange(0.1, 0.5), c.Ranges["raise_eyebrows"]);
        Assert.Equal(new GestureRange(1, -14), c.Ranges["tilt_right"]);
        Assert.Equal(new GestureRange(1, 14), c.Ranges["tilt_left"]);
        Assert.Equal(7, c.Ranges.Count);
    }

    [Fact]
    public void A_gesture_the_user_cannot_make_is_left_out_and_no_face_stops_calibration()
    {
        var c = Calibrate(g => g.Id == "mouth_left" ? 0.15 : g.IsRoll ? (g.Max > 0 ? 14 : -14) : 0.5);
        Assert.Equal(["mouth_left"], c.Skipped);
        Assert.Equal("no face was seen", Calibrate(_ => 0.5, face: false).Failed);
        var first = new GestureCalibration(Defs, Config.Calibration, 0);
        Assert.Equal("Relax your face. Next: raise your eyebrows.", first.Prompt);
    }

    // ---- Intents ------------------------------------------------------------------------------------------------

    private static FaceGestureEvent Fired(string id) => new(Def(id), GestureOutcome.Fired, null, 0.8, 450, 0.925, false);

    private static readonly ControlRef Save = new("Save", "Button", [100, 100, 40, 30], [ControlPattern.Invoke], true);

    [Fact]
    public void Each_face_action_makes_its_intent_valid_against_the_contract()
    {
        var click = GestureIntents.ForFace(Fired("raise_eyebrows"), (500, 400), Save, 2, 10_000)!;
        Assert.Equal((IntentAction.ClickPoint, 120, "left", 1), (click.Action, (int)click.Args["x"]!, (string)click.Args["button"]!, (int)click.Args["clicks"]!));
        Assert.Equal((IntentSource.VisionGesture, 0.925, 9550L), (click.Source, click.Confidence, click.TStartMs));
        var right = GestureIntents.ForFace(Fired("mouth_left"), (500, 400), null, 2, 10_000)!;
        Assert.Equal((500, "right", 1), ((int)right.Args["x"]!, (string)right.Args["button"]!, (int)right.Args["clicks"]!));
        var twice = GestureIntents.ForFace(Fired("mouth_right"), (500, 400), Save, 2, 10_000)!;
        Assert.Equal(2, (int)twice.Args["clicks"]!);
        var down = GestureIntents.ForFace(Fired("tilt_right"), (500, 400), Save, 2, 10_000)!;
        Assert.Equal((IntentAction.ScrollPoint, 500, "down", 2), (down.Action, (int)down.Args["x"]!, (string)down.Args["direction"]!, (int)down.Args["amount"]!));
        Assert.Equal("up", (string)GestureIntents.ForFace(Fired("tilt_left"), (5, 6), null, 2, 10_000)!.Args["direction"]!);
        var listen = GestureIntents.ForFace(Fired("smile"), (5, 6), Save, 2, 10_000)!;
        Assert.Equal((IntentAction.SetMode, "listening", null), (listen.Action, (string)listen.Args["mode"]!, listen.Target));
        Assert.Null(GestureIntents.ForFace(Fired("open_mouth"), (5, 6), null, 2, 10_000));
        var id = 1;
        foreach (var intent in new[] { click, right, twice, down, listen })
            Schema.AssertValid(intent with { IntentId = id++, Target = intent.Target is { } t ? t with { App = "Notepad" } : null });
    }

    [Fact]
    public void A_face_click_needs_the_pointer_on_and_a_target_or_a_still_pointer()
    {
        var face = Config.Face;
        Assert.Equal(GestureSuppressed.PointerPaused, GestureIntents.ClickBlocked(Save, 1000, pointerOn: false, face));
        Assert.Equal(GestureSuppressed.NoTarget, GestureIntents.ClickBlocked(null, 200, true, face));
        Assert.Null(GestureIntents.ClickBlocked(null, 300, true, face));
        Assert.Null(GestureIntents.ClickBlocked(Save, 0, true, face));
    }

    [Fact]
    public void A_suppressed_gesture_line_is_valid_and_numbers_only()
    {
        var line = new VisionGesture
        {
            TMs = 5000, Session = "20261218-120000-abcd", Gesture = "smile", Peak = 0.72, HeldMs = 700,
            Outcome = GestureOutcome.Suppressed, Reason = GestureSuppressed.Speaking, Action = "listen", IntentId = null,
        };
        Schema.AssertValid(line);
    }
}
