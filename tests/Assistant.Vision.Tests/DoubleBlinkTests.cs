using Assistant.Contracts;
using Assistant.Vision;

namespace Assistant.Vision.Tests;

/// <summary>21 Dec 2026: two quick blinks click at the pointer. Synthetic blendshape scores only.</summary>
public class DoubleBlinkTests
{
    private static readonly GestureConfig Config = GestureConfig.Default;

    private static FaceObservation Eyes(double score)
    {
        var blendshapes = new float[FaceModel.BlendshapeNames.Length];
        blendshapes[Array.IndexOf(FaceModel.BlendshapeNames, "eyeBlinkLeft")] = (float)score;
        blendshapes[Array.IndexOf(FaceModel.BlendshapeNames, "eyeBlinkRight")] = (float)score;
        return new FaceObservation(0.95f, new float[FaceModel.Landmarks * 3], blendshapes, new HeadPose(0, 0, 0) { Turned = 5 }, new RotatedRect(0, 0, 1, 1, 0), 1, false);
    }

    /// <summary>
    /// Frames every 33 ms: the eyes at <paramref name="rest"/>, closed to <paramref name="closed"/> for each (start, length)
    /// in ms. All the events.
    /// </summary>
    private static List<(long TMs, FaceGestureEvent Event)> Run(double rest, double closed, (int At, int Ms)[] blinks, int totalMs = 4000,
        GestureSuppressed? whyNot = null, DoubleBlink? machine = null)
    {
        machine ??= new DoubleBlink(Config.Face.DoubleBlink, Config.Face);
        var events = new List<(long, FaceGestureEvent)>();
        for (long t = 0; t < totalMs; t += 33)
        {
            var shut = blinks.Any(b => t >= b.At && t < b.At + b.Ms);
            if (machine.Update(Eyes(shut ? closed : rest), whyNot, t) is { } e) events.Add((t, e));
        }
        return events;
    }

    [Fact]
    public void Two_quick_blinks_click_once_as_the_eyes_open()
    {
        var events = Run(0.08, 0.8, [(2000, 150), (2400, 150)]);

        var (at, e) = Assert.Single(events);
        Assert.Equal((DoubleBlink.Id, FaceAction.Click, GestureOutcome.Fired), (e.Gesture.Id, e.Gesture.Action, e.Outcome));
        Assert.InRange(at, 2550, 2600);
        Assert.True(e.Gesture.Clicks);
        Assert.Equal(DoubleBlink.Confidence, e.Confidence);
    }

    [Theory]
    [InlineData(new[] { 2000, 150 })]                       // one blink
    [InlineData(new[] { 1500, 150, 2400, 150 })]            // two, too far apart (750 ms between them)
    [InlineData(new[] { 2000, 700, 2900, 150 })]            // eyes closed for a while, then a blink
    [InlineData(new[] { 2000, 150, 2400, 150, 2600, 700 })] // the second blink goes on: the eyes rest
    public void Anything_else_is_no_click(int[] blinks)
    {
        var pairs = blinks.Chunk(2).Select(b => (b[0], b[1])).ToArray();
        var events = Run(0.08, 0.8, pairs);
        if (blinks.Length == 6) Assert.Equal(GestureOutcome.Fired, Assert.Single(events).Event.Outcome); // the double blink before it
        else Assert.Empty(events);
    }

    [Fact]
    public void Ordinary_blinks_do_not_count()
    {
        // 18 Dec 2026 recording: ordinary blinks peaked at 0.2-0.6 over eyes at rest of 0.05-0.15; two came 180 ms apart.
        Assert.Empty(Run(0.08, 0.34, [(2000, 64), (2240, 96)]));
        Assert.Empty(Run(0.12, 0.38, [(2000, 100), (2400, 100)]));
    }

    [Fact]
    public void It_goes_by_the_eyes_at_rest()
    {
        // Looking down, the lids rest at 0.45: 0.65 is not closed, 0.85 is.
        Assert.Empty(Run(0.45, 0.65, [(2000, 150), (2400, 150)]));
        Assert.Single(Run(0.45, 0.85, [(2000, 150), (2400, 150)]));
    }

    [Fact]
    public void Held_back_while_gestures_wait_and_right_after_a_click()
    {
        var held = Assert.Single(Run(0.08, 0.8, [(2000, 150), (2400, 150)], whyNot: GestureSuppressed.Speaking)).Event;
        Assert.Equal((GestureOutcome.Suppressed, GestureSuppressed.Speaking), (held.Outcome, held.Reason));

        // Four blinks: a click, then a second pair within face.refractory_ms (800 ms).
        var four = Run(0.08, 0.8, [(2000, 150), (2300, 150), (2600, 150), (2900, 150)]);
        Assert.Equal([GestureOutcome.Fired, GestureOutcome.Suppressed], four.Select(e => e.Event.Outcome));
        Assert.Equal(GestureSuppressed.Refractory, four[1].Event.Reason);
    }

    [Fact]
    public void No_face_starts_it_over()
    {
        var machine = new DoubleBlink(Config.Face.DoubleBlink, Config.Face);
        Run(0.08, 0.8, [(2000, 150)], totalMs: 2300, machine: machine);
        Assert.Null(machine.Update(null, null, 2300));
        var events = new List<FaceGestureEvent>();
        for (long t = 2333; t < 4000; t += 33)
        {
            if (machine.Update(Eyes(t is >= 2400 and < 2550 ? 0.8 : 0.08), null, t) is { } e) events.Add(e);
        }
        Assert.Empty(events); // the blink before the face was lost is forgotten
    }

    [Fact]
    public void It_can_be_turned_off_and_its_settings_are_checked()
    {
        var off = new DoubleBlink(Config.Face.DoubleBlink with { Enabled = false }, Config.Face);
        Assert.Empty(Run(0.08, 0.8, [(2000, 150), (2400, 150)], machine: off));
        var yaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", "understand.yaml"));
        Assert.Equal(new DoubleBlinkConfig(), GestureConfig.FromUnderstandYaml(yaml).Face.DoubleBlink);
        Assert.Throws<InvalidDataException>(() => GestureConfig.FromUnderstandYaml("gesture:\n  face:\n    double_blink:\n      open_rise: 0.5\n"));
    }

    [Fact]
    public void Replay_gives_the_double_blink_too()
    {
        var frames = Enumerable.Range(0, 120).Select(i => (long)i * 33).Select(t => new VisionFrame
        {
            TMs = t,
            Session = "s",
            Frame = (int)(t / 33),
            Face = new VisionFrameFace(0.95, 1, 0, 0, 0, 5, [.. Eyes(t is >= 2000 and < 2150 or >= 2400 and < 2550 ? 0.8 : 0.08).Blendshapes.Select(b => (double)b)]),
            Hand = null,
            Speaking = false,
            GesturesOn = true,
            PointerOn = true,
            Calibrating = false,
            Cursor = null,
        }).ToList();

        var events = VisionReplay.Run(frames, Config, []);

        Assert.Equal(("double_blink", GestureOutcome.Fired, "click"), (Assert.Single(events).Gesture, events[0].Outcome, events[0].Action));
    }
}
