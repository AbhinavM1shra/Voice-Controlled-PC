using Assistant.Contracts;
using Assistant.Vision;

namespace Assistant.Vision.Tests;

/// <summary>Step 8: the numbers-only gesture stream and its replay. Synthetic frames and the recorded fixtures.</summary>
public class Step8Tests : IDisposable
{
    private static readonly GestureConfig Config = GestureConfig.Default;
    private static readonly IReadOnlyList<FaceGestureDef> Defs = FaceGestureSet.Load(Config.Face, Path.Combine(AppContext.BaseDirectory, "data", "gestures.yaml"));
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "vision-stream-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static FaceObservation Face(double brows = 0.02, double roll = 0) =>
        new(0.97f, new float[FaceModel.Landmarks * 3], [.. FaceModel.BlendshapeNames.Select(n => n.StartsWith("brow", StringComparison.Ordinal) && n.Contains("Up") ? (float)brows : 0.01f)],
            new HeadPose(3, -2, (float)roll) { Turned = 4 }, new RotatedRect(320, 180, 200, 200, 0), 1, false);

    private static HandObservation Hand(string gesture, double pinch = 0.9) =>
        new(0.9f, 0.8f, new float[63], new float[63], gesture, 0.9f, new float[8], (float)pinch, new RotatedRect(400, 200, 100, 100, 0), false);

    /// <summary>A scripted session: rest, raise the eyebrows, a thumbs up, a pinch click, a tilt while speaking, a calibration.</summary>
    private static List<(long T, FaceObservation? Face, HandObservation? Hand, bool Speaking, bool Calibrating)> Script()
    {
        var frames = new List<(long, FaceObservation?, HandObservation?, bool, bool)>();
        for (long t = 1000; t < 9000; t += 33)
        {
            var face = t is >= 1500 and < 2200 ? Face(brows: 0.6) : t is >= 6000 and < 7000 ? Face(roll: -16) : Face();
            var hand = t is >= 3000 and < 3800 ? Hand("Thumb_Up") : t is >= 4500 and < 4800 ? Hand("None", pinch: 0.1) : t is >= 4800 and < 5200 ? Hand("None") : null;
            frames.Add((t, t is >= 8200 and < 8400 ? null : face, hand, t is >= 5900 and < 7100, t is >= 7500 and < 8000));
        }
        return frames;
    }

    [Fact]
    public void A_stream_written_and_read_back_replays_to_the_same_events_as_live()
    {
        var script = Script();
        // Live: the machines on the observations themselves.
        var faces = new FaceGestures(Defs, Config.Face, Config.Calibration);
        var hands = new HandGestures(Config.Hands);
        var live = new List<ReplayEvent>();
        foreach (var (t, face, hand, speaking, calibrating) in script)
        {
            if (calibrating)
            {
                faces.Reset();
                continue;
            }
            foreach (var e in faces.Update(face, FaceGestures.WhyNot(face, Config.Face, true, speaking), t))
                live.Add(new ReplayEvent(t, e.Gesture.Id, e.Outcome, e.Reason, FaceGestureDef.Wire(e.Gesture.Action)));
            foreach (var e in hands.Update(hand, HandGestures.WhyNot(true, face is not null), t))
                live.Add(new ReplayEvent(t, e.Gesture, e.Outcome, e.Reason, e.ActionWire));
        }
        Assert.Contains(live, e => e is { Gesture: "raise_eyebrows", Outcome: GestureOutcome.Fired });
        Assert.Contains(live, e => e is { Gesture: "thumbs_up", Outcome: GestureOutcome.Fired });
        Assert.Contains(live, e => e is { Gesture: "pinch", Action: "click", Outcome: GestureOutcome.Fired });
        Assert.Contains(live, e => e is { Gesture: "tilt_right", Reason: GestureSuppressed.Speaking });

        // Recorded, written, read back, replayed.
        var path = Path.Combine(_folder, "script-stream.jsonl");
        using (var writer = new VisionStreamWriter(path))
        {
            var first = true;
            foreach (var (t, face, hand, speaking, calibrating) in script)
            {
                writer.Write(VisionStream.Frame("20261218-120000-test", writer.Next(), t, face, hand, speaking, gesturesOn: true, pointerOn: true, calibrating,
                    (640, 400), first ? new Dictionary<string, GestureRange>() : null));
                first = false;
            }
        }
        var frames = VisionStream.Read(path);
        Assert.Equal(script.Count, frames.Count);
        Assert.Equal(Enumerable.Range(1, script.Count), frames.Select(f => f.Frame));
        Assert.Equal(live, VisionReplay.Run(frames, Config, Defs));
    }

    [Fact]
    public void A_frame_is_numbers_only_and_valid_against_the_contract()
    {
        var frame = VisionStream.Frame("20261218-120000-test", 7, 1234, Face(brows: 0.3), Hand("Thumb_Up"), speaking: false, gesturesOn: true, pointerOn: true,
            calibrating: false, (12, 34), new Dictionary<string, GestureRange> { ["smile"] = new(0.05, 0.62) });
        Schema.AssertValid(frame);
        Schema.AssertValid(frame with { Face = null, Hand = null, Cursor = null, Ranges = null });
        var json = ContractJson.Serialize(frame);
        Assert.DoesNotContain("landmark", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Thumb_Up", json);                      // the class is its number
        Assert.Equal(5, frame.Hand!.Gesture);
        Assert.Equal(52, frame.Face!.Blendshapes.Count);
        // Only numbers, booleans, the session id and the field names: no text from the screen or from speech.
        var strings = System.Text.RegularExpressions.Regex.Matches(json, "\"([^\"]*)\"").Select(m => m.Groups[1].Value).ToHashSet();
        Assert.Subset(new HashSet<string> { "type", "vision.frame", "v", "t_ms", "session", "20261218-120000-test", "frame", "face", "presence", "faces", "yaw",
            "pitch", "roll", "turned", "blendshapes", "hand", "right", "gesture", "score", "scores", "pinch", "speaking", "gestures_on", "pointer_on",
            "calibrating", "cursor", "ranges", "smile", "fingers", "palm", "angle", "thumb", "index_angle" }, strings); // fingers, palm, angles, thumb: numbers (21 Dec 2026)
    }

    [Fact]
    public void Calibrated_ranges_in_the_stream_are_used_from_their_frame_on()
    {
        // At brows 0.3, gestures.yaml's range (0.05-0.65) gives 0.42: nothing; the user's (0.02-0.35) gives 0.85: a click.
        var frames = new List<VisionFrame>();
        for (var i = 0; i < 40; i++)
        {
            frames.Add(VisionStream.Frame("s", i + 1, 1000 + i * 33, Face(brows: 0.3), null, false, true, true, false, null,
                i == 0 ? new Dictionary<string, GestureRange>() : i == 20 ? new Dictionary<string, GestureRange> { ["raise_eyebrows"] = new(0.02, 0.35) } : null));
        }
        var events = VisionReplay.Run(frames, Config, Defs);
        var fired = Assert.Single(events);
        Assert.Equal("raise_eyebrows", fired.Gesture);
        Assert.True(fired.TMs >= 1000 + 20 * 33 + 400);
    }

    /// <summary>tests/vision-fixtures, found from the test's folder.</summary>
    private static string Fixtures()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "tests", "vision-fixtures");
            if (Directory.Exists(candidate)) return candidate;
        }
        throw new DirectoryNotFoundException("tests/vision-fixtures was not found above " + AppContext.BaseDirectory);
    }

    [Fact]
    public void Every_recorded_stream_replays_to_its_expected_events()
    {
        var folder = Fixtures();
        var expectedPath = Path.Combine(folder, "expected-events.jsonl");
        Assert.True(File.Exists(expectedPath), "tests/vision-fixtures/expected-events.jsonl is missing");
        var streams = Directory.GetFiles(folder, "*-stream.jsonl").Order(StringComparer.Ordinal).ToList();
        var accept = Environment.GetEnvironmentVariable("VISION_ACCEPT") == "1";
        var actual = streams.ToDictionary(s => Path.GetFileName(s), s => VisionReplay.Run(VisionStream.Read(s), Config, Defs), StringComparer.Ordinal);
        if (accept)
        {
            File.WriteAllLines(expectedPath, actual.SelectMany(a => a.Value.Select(e => VisionReplay.ExpectedLine(a.Key, e))));
            return;
        }
        var expected = VisionReplay.ReadExpected(expectedPath);
        foreach (var name in expected.Select(g => g.Key)) Assert.True(actual.ContainsKey(name), $"expected-events.jsonl names {name}, which is not in tests/vision-fixtures");
        foreach (var (name, events) in actual) Assert.Equal(expected[name].ToList(), events);
    }
}
