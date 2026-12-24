using Assistant.Vision;

namespace Assistant.Vision.Tests;

/// <summary>
/// Fixes 1, step 1 (24 Dec 2026): a hand at rest in the picture must not hide the other one. The models are stand-ins: a hand is a bright square, and its
/// brightness says which one it is.
/// </summary>
public sealed class OtherHandTests
{
    private const int Width = 320, Height = 240;

    private sealed class Model(string name, Func<float[][], float[][]> run) : IVisionModel
    {
        public string Name => name;
        public string Device => "fake";
        public int Calls { get; private set; }

        public float[][] Run(params float[][] inputs)
        {
            Calls++;
            return run(inputs);
        }
    }

    /// <summary>Resting at the left, raised at the right; each with the brightness it is painted with.</summary>
    private const byte Resting = 100, Raised = 200;

    private readonly Dictionary<byte, (int X, int Y)> _hands = [];
    private readonly Model _detector, _landmarks;

    public OtherHandTests()
    {
        _detector = new Model("hand_detector", _ => Palms());
        _landmarks = new Model("hand_landmarks_detector", inputs => Points(inputs[0]));
    }

    private HandTracker Tracker(Func<HandObservation, long, bool>? inUse) => new(_detector, _landmarks, null, null, GestureConfig.Default.Hands) { InUse = inUse };

    private VideoFrame Frame(long tMs)
    {
        var pixels = new byte[Width * Height * 4];
        foreach (var (light, (cx, cy)) in _hands)
        {
            for (var y = Math.Max(0, cy - 45); y < Math.Min(Height, cy + 45); y++)
                for (var x = Math.Max(0, cx - 45); x < Math.Min(Width, cx + 45); x++) pixels.AsSpan((y * Width + x) * 4, 3).Fill(light);
        }
        return new VideoFrame(pixels, Width, Height, Width * 4, tMs);
    }

    /// <summary>The detector's numbers for a palm in the middle of each hand; the resting one is the clearer one.</summary>
    private float[][] Palms()
    {
        var anchors = Ssd.Anchors(SsdOptions.Palm);
        var (boxes, scores) = (new float[anchors.Length * 18], Enumerable.Repeat(-10f, anchors.Length).ToArray());
        foreach (var (light, (x, y)) in _hands)
        {
            // The picture's 320 x 240 lie in the middle of the model's 192 x 192.
            var (u, v) = (x / (float)Width, (y + (Width - Height) / 2f) / Width);
            var a = Enumerable.Range(0, anchors.Length).MinBy(i => MathF.Abs(anchors[i].X - u) + MathF.Abs(anchors[i].Y - v));
            scores[a] = light == Resting ? 10 : 8;
            (boxes[a * 18], boxes[a * 18 + 1], boxes[a * 18 + 2], boxes[a * 18 + 3]) = ((u - anchors[a].X) * 192, (v - anchors[a].Y) * 192, 20, 20);
            for (var k = 0; k < 7; k++) (boxes[a * 18 + 4 + k * 2], boxes[a * 18 + 5 + k * 2]) = (boxes[a * 18], boxes[a * 18 + 1]);
            boxes[a * 18 + 5] += 10; // the wrist is below, the middle finger's base above
            boxes[a * 18 + 9] -= 10;
        }
        return [boxes, scores];
    }

    /// <summary>A hand that fills half of its rectangle, so that the next rectangle is the same one.</summary>
    private static float[][] Points(float[] input)
    {
        var points = new float[63];
        for (var i = 0; i < 21; i++) (points[i * 3], points[i * 3 + 1]) = (0.5f * 224, 0.55f * 224);
        void P(int i, float x, float y) => (points[i * 3], points[i * 3 + 1]) = (x * 224, y * 224);
        P(0, 0.5f, 0.8f);
        P(5, 0.35f, 0.3f);
        P(9, 0.5f, 0.3f);
        P(13, 0.65f, 0.3f);
        var middle = (112 * 224 + 112) * 3;
        return [points, [input[middle] > 0.2f ? 0.9f : 0.1f], [0.9f], new float[63]];
    }

    private byte? Which(HandObservation? seen) => seen is null ? null : _hands.MinBy(h => MathF.Abs(h.Value.X - seen.Rect.Cx) + MathF.Abs(h.Value.Y - seen.Rect.Cy)).Key;

    /// <summary>A frame every 33 ms; how long until it follows this hand, or null.</summary>
    private long? Until(HandTracker tracker, byte hand, ref long at, int longest = 3000)
    {
        var from = at;
        for (; at < from + longest; at += 33) if (Which(tracker.Process(Frame(at))) == hand) return at - from;
        return null;
    }

    [Fact]
    public void A_raised_hand_is_seen_although_another_one_rests_in_the_picture()
    {
        var used = false;
        var tracker = Tracker((_, _) => used);
        long at = 1000;
        _hands[Resting] = (80, 150);
        Assert.Equal(0, Until(tracker, Resting, ref at));
        for (var end = at + 5000; at < end; at += 33) Assert.Equal(Resting, Which(tracker.Process(Frame(at))));

        _hands[Raised] = (240, 90);
        var waited = Until(tracker, Raised, ref at);
        Assert.InRange(waited ?? 99999, 0, 700);
        // It does something now, and stays the one that counts.
        used = true;
        for (var end = at + 5000; at < end; at += 33) Assert.Equal(Raised, Which(tracker.Process(Frame(at))));
        Assert.Equal(1, tracker.Changes);

        // Down again: the one that is left is followed.
        _hands.Remove(Raised);
        used = false;
        Assert.InRange(Until(tracker, Resting, ref at) ?? 99999, 0, 100);
    }

    /// <summary>As it was until then, and still is in MediaPipe: this is what happened that morning.</summary>
    [Fact]
    public void Without_that_the_resting_hand_hides_the_other_one_for_as_long_as_it_is_there()
    {
        var tracker = Tracker(null);
        long at = 1000;
        _hands[Resting] = (80, 150);
        Until(tracker, Resting, ref at);
        _hands[Raised] = (240, 90);
        var before = _detector.Calls;
        Assert.Null(Until(tracker, Raised, ref at, 90_000));
        Assert.Equal(before, _detector.Calls); // it never looks: as in the log, where the detector did not run for 90 s
    }

    [Fact]
    public void A_hand_that_does_something_is_never_left_for_another()
    {
        var tracker = Tracker((_, _) => true);
        long at = 1000;
        _hands[Resting] = (80, 150);
        Until(tracker, Resting, ref at);
        _hands[Raised] = (240, 90);
        Assert.Null(Until(tracker, Raised, ref at, 5000));
        Assert.Equal(1, _detector.Calls);
    }

    [Fact]
    public void Alone_in_the_picture_a_resting_hand_is_not_lost_by_the_looking()
    {
        var tracker = Tracker((_, _) => false);
        long at = 1000;
        _hands[Resting] = (80, 150);
        Until(tracker, Resting, ref at);
        for (var end = at + 10_000; at < end; at += 33) Assert.Equal(Resting, Which(tracker.Process(Frame(at))));
        Assert.Equal(0, tracker.Changes);
        Assert.InRange(_detector.Calls, 10, 18); // a look every 0.6 s, and not at every picture
    }
}
