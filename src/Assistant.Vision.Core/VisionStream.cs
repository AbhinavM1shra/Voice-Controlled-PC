using System.Collections.Concurrent;
using Assistant.Contracts;

namespace Assistant.Vision;

/// <summary>
/// Step 8: the numbers-only gesture stream (--gesture-record). One vision.frame line per camera frame (with
/// --gesture=mouse, per pointer sample) in demo/output/vision/&lt;session&gt;-stream.jsonl, written on a thread of its
/// own so the frame thread never waits for the disk. Never an image, never landmarks.
/// </summary>
public sealed class VisionStreamWriter : IDisposable
{
    private readonly BlockingCollection<VisionFrame> _queue = new(boundedCapacity: 2000);
    private readonly Thread _thread;
    private readonly StreamWriter _writer;
    private int _frames;
    private int _dropped;

    public VisionStreamWriter(string path)
    {
        Path = path;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        _writer = new StreamWriter(path, append: false);
        _thread = new Thread(Loop) { IsBackground = true, Name = "Vision stream", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    public string Path { get; }

    /// <summary>Frames given so far (the next frame's number is this plus one).</summary>
    public int Frames => _frames;

    /// <summary>Frames left out because the disk fell behind (2000 waiting).</summary>
    public int Dropped => _dropped;

    /// <summary>The next frame number.</summary>
    public int Next() => Interlocked.Increment(ref _frames);

    public void Write(VisionFrame frame)
    {
        if (!_queue.TryAdd(frame)) Interlocked.Increment(ref _dropped);
    }

    private void Loop()
    {
        foreach (var frame in _queue.GetConsumingEnumerable())
        {
            try
            {
                _writer.WriteLine(ContractJson.Serialize(frame));
            }
            catch (IOException)
            {
                Interlocked.Increment(ref _dropped);
            }
        }
        _writer.Flush();
    }

    public void Dispose()
    {
        _queue.CompleteAdding();
        _thread.Join(TimeSpan.FromSeconds(5));
        _writer.Dispose();
        _queue.Dispose();
    }

    public static string DefaultPath(string root, string session) =>
        System.IO.Path.Combine(root, "demo", "output", "vision", session + "-stream.jsonl");
}

/// <summary>Step 8: vision.frame lines to and from what the gesture logic reads.</summary>
public static class VisionStream
{
    /// <summary>A frame's numbers (rounded to 4 places).</summary>
    public static VisionFrame Frame(string session, int number, long tMs, FaceObservation? face, HandObservation? hand, bool speaking, bool gesturesOn,
        bool pointerOn, bool calibrating, (int X, int Y)? cursor, IReadOnlyDictionary<string, GestureRange>? ranges) => new()
    {
        TMs = tMs,
        Session = session,
        Frame = number,
        Face = face is null ? null : new VisionFrameFace(R(face.Presence), face.Faces, R(face.Pose.Yaw), R(face.Pose.Pitch), R(face.Pose.Roll), R(face.Pose.Turned),
            [.. face.Blendshapes.Select(b => R(b))]),
        Hand = hand is null ? null : new VisionFrameHand(R(hand.Presence), R(hand.RightHand), Math.Max(0, Array.IndexOf(HandModel.GestureLabels, hand.Gesture)),
            R(hand.GestureScore), [.. hand.Scores.Select(x => R(x))], R(hand.Pinch)),
        Speaking = speaking,
        GesturesOn = gesturesOn,
        PointerOn = pointerOn,
        Calibrating = calibrating,
        Cursor = cursor is { } c ? [c.X, c.Y] : null,
        Ranges = ranges?.ToDictionary(r => r.Key, r => (IReadOnlyList<double>)[r.Value.Neutral, r.Value.Max], StringComparer.Ordinal),
    };

    public static IReadOnlyList<VisionFrame> Read(string path) =>
        [.. File.ReadLines(path).Where(l => l.Length > 0).Select(l => ContractJson.Deserialize(l)).OfType<VisionFrame>()];

    public static FaceObservation? Face(VisionFrame frame) => frame.Face is not { } f ? null : new FaceObservation((float)f.Presence, [],
        [.. f.Blendshapes.Select(b => (float)b)], new HeadPose((float)f.Yaw, (float)f.Pitch, (float)f.Roll) { Turned = (float)f.Turned },
        new RotatedRect(0, 0, 0, 0, 0), f.Faces, false);

    public static HandObservation? Hand(VisionFrame frame) => frame.Hand is not { } h ? null : new HandObservation((float)h.Presence, (float)h.Right, [], [],
        HandModel.GestureLabels[Math.Clamp(h.Gesture, 0, HandModel.GestureLabels.Length - 1)], (float)h.Score, [.. h.Scores.Select(x => (float)x)], (float)h.Pinch,
        new RotatedRect(0, 0, 0, 0, 0), false);

    private static double R(double value) => Math.Round(value, 4);
}

/// <summary>One gesture event as replay gives it and an expected-events file holds it.</summary>
public sealed record ReplayEvent(long TMs, string Gesture, GestureOutcome Outcome, GestureSuppressed? Reason, string Action);

/// <summary>
/// Step 8: a recorded stream through the gesture state machines (face, and hand when the stream has hands), with the
/// settings given, as the lane runs them: frames while calibrating reset the face machines and skip the hands. It
/// gives the machines' events (fired or suppressed), not what the lane then did with them (a click with no target,
/// the pointer paused, Block 9's answer): those need the screen.
/// </summary>
public static class VisionReplay
{
    public static List<ReplayEvent> Run(IEnumerable<VisionFrame> frames, GestureConfig config, IReadOnlyList<FaceGestureDef> faceGestures)
    {
        var faces = new FaceGestures(faceGestures, config.Face, config.Calibration);
        var hands = new HandGestures(config.Hands);
        var events = new List<ReplayEvent>();
        foreach (var frame in frames)
        {
            if (frame.Ranges is { } ranges)
                faces.Ranges = ranges.ToDictionary(r => r.Key, r => new GestureRange(r.Value[0], r.Value[1]), StringComparer.Ordinal);
            if (frame.Calibrating)
            {
                faces.Reset();
                continue;
            }
            var face = VisionStream.Face(frame);
            var whyNot = FaceGestures.WhyNot(face, config.Face, frame.GesturesOn, frame.Speaking);
            foreach (var e in faces.Update(face, whyNot, frame.TMs))
                events.Add(new ReplayEvent(frame.TMs, e.Gesture.Id, e.Outcome, e.Reason, FaceGestureDef.Wire(e.Gesture.Action)));
            foreach (var e in hands.Update(VisionStream.Hand(frame), HandGestures.WhyNot(frame.GesturesOn, face is not null), frame.TMs))
                events.Add(new ReplayEvent(frame.TMs, e.Gesture, e.Outcome, e.Reason, e.ActionWire));
        }
        return events;
    }

    /// <summary>
    /// tests/vision-fixtures/expected-events.jsonl: one JSON object per line, {"stream", "t_ms", "gesture", "outcome",
    /// "reason", "action"}, the stream being a fixture's file name. Empty until streams are recorded into the folder.
    /// </summary>
    public static ILookup<string, ReplayEvent> ReadExpected(string path) =>
        File.ReadLines(path).Where(l => l.Trim().Length > 0)
            .Select(l => System.Text.Json.JsonSerializer.Deserialize<ExpectedEvent>(l, Json)!)
            .ToLookup(e => e.Stream, e => new ReplayEvent(e.TMs, e.Gesture, e.Outcome, e.Reason, e.Action), StringComparer.Ordinal);

    public static string ExpectedLine(string stream, ReplayEvent e) =>
        System.Text.Json.JsonSerializer.Serialize(new ExpectedEvent(stream, e.TMs, e.Gesture, e.Outcome, e.Reason, e.Action), Json);

    private sealed record ExpectedEvent(string Stream, long TMs, string Gesture, GestureOutcome Outcome, GestureSuppressed? Reason, string Action);

    private static readonly System.Text.Json.JsonSerializerOptions Json = new(ContractJson.Options) { WriteIndented = false };
}
