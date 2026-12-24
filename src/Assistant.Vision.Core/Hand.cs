namespace Assistant.Vision;

/// <summary>One frame's hand, numbers only (Step 3, used from Step 6 with --gesture=all).</summary>
/// <param name="Presence">The landmark model's hand presence, 0-1.</param>
/// <param name="RightHand">The model's score that it is a right hand (MediaPipe assumes a mirrored image).</param>
/// <param name="Landmarks">21 points, (x, y, z) each, image pixels.</param>
/// <param name="World">21 points, metres, centred on the hand.</param>
/// <param name="Gesture">The canned classifier's best label (<see cref="HandModel.GestureLabels"/>), "" without it.</param>
/// <param name="Scores">The classifier's 8 scores, in label order; empty without it.</param>
/// <param name="Pinch">Thumb tip to index tip over wrist to middle finger base, in metres (0: touching, about 0.9: open).</param>
public sealed record HandObservation(float Presence, float RightHand, float[] Landmarks, float[] World, string Gesture, float GestureScore,
    float[] Scores, float Pinch, RotatedRect Rect, bool Detected);

/// <summary>MediaPipe Hand Landmarker's and Gesture Recognizer's fixed numbers.</summary>
public static class HandModel
{
    public const int Landmarks = 21;
    public const int LandmarksInput = 224;

    /// <summary>The landmark model's z is divided by this (hand_landmarks_detector_graph.cc kLandmarksNormalizeZ).</summary>
    public const float NormalizeZ = 0.4f;

    public static readonly string[] GestureLabels = ["None", "Closed_Fist", "Open_Palm", "Pointing_Up", "Thumb_Down", "Thumb_Up", "Victory", "ILoveYou"];

    /// <summary>Thumb tip (4) to index tip (8), over wrist (0) to middle finger base (9); world landmarks.</summary>
    public static float PinchRatio(ReadOnlySpan<float> world)
    {
        static float Distance(ReadOnlySpan<float> p, int a, int b)
        {
            var dx = p[a * 3] - p[b * 3];
            var dy = p[a * 3 + 1] - p[b * 3 + 1];
            var dz = p[a * 3 + 2] - p[b * 3 + 2];
            return MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        }
        var size = Distance(world, 0, 9);
        return size <= 1e-6f ? 1 : Distance(world, 4, 8) / size;
    }

    /// <summary>
    /// LandmarksToMatrixCalculator with object normalisation, for the gesture embedder: landmarks normalised by the
    /// image's size (<paramref name="width"/> 0 for world landmarks, which are already metric) are corrected for its
    /// aspect ratio, moved so the wrist is the origin, and divided by the larger of their x and y extents.
    /// </summary>
    public static void EmbedderInput(ReadOnlySpan<float> xyz, int width, int height, Span<float> dest)
    {
        Span<float> p = stackalloc float[Landmarks * 3];
        if (width > 0)
        {
            var max = (float)Math.Max(width, height);
            for (var i = 0; i < Landmarks; i++)
            {
                p[i * 3] = (xyz[i * 3] / width - 0.5f) * (width / max) + 0.5f;
                p[i * 3 + 1] = (xyz[i * 3 + 1] / height - 0.5f) * (height / max) + 0.5f;
                p[i * 3 + 2] = xyz[i * 3 + 2] / width;
            }
        }
        else
        {
            xyz[..(Landmarks * 3)].CopyTo(p);
        }
        float ox = p[0], oy = p[1], oz = p[2];
        float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
        for (var i = 0; i < Landmarks; i++)
        {
            p[i * 3] -= ox;
            p[i * 3 + 1] -= oy;
            p[i * 3 + 2] -= oz;
            minX = MathF.Min(minX, p[i * 3]);
            maxX = MathF.Max(maxX, p[i * 3]);
            minY = MathF.Min(minY, p[i * 3 + 1]);
            maxY = MathF.Max(maxY, p[i * 3 + 1]);
        }
        var scale = MathF.Max(maxX - minX, maxY - minY) + 1e-5f;
        for (var i = 0; i < Landmarks * 3; i++) dest[i] = p[i] / scale;
    }
}

/// <summary>
/// One hand, followed as MediaPipe's Hand Landmarker does in video mode (Step 3): the palm detector finds it, the
/// landmark model follows it in a rectangle grown from its own landmarks, and the detector runs again when the
/// hand's presence falls below hands.min_presence. With the embedder and classifier, its gesture too. One frame at a time.
/// <para>MediaPipe holds on to its one hand for as long as it is in the picture. On 24 Dec 2026 that was a hand at rest, for 90 seconds, and nothing the
/// other hand did was seen. So while the hand it follows does nothing (<see cref="InUse"/>), it looks for another one now and then, and goes over to it.</para>
/// </summary>
public sealed class HandTracker(IVisionModel detector, IVisionModel landmarks, IVisionModel? embedder, IVisionModel? classifier, HandsConfig config)
{
    private const float MinDetection = 0.5f;
    private const float NmsThreshold = 0.3f;
    private static readonly Ssd.Anchor[] Anchors = Ssd.Anchors(SsdOptions.Palm);
    private readonly float[] _detectorInput = new float[SsdOptions.Palm.InputSize * SsdOptions.Palm.InputSize * 3];
    private readonly float[] _input = new float[HandModel.LandmarksInput * HandModel.LandmarksInput * 3];
    private readonly float[] _hand = new float[HandModel.Landmarks * 3];
    private readonly float[] _world = new float[HandModel.Landmarks * 3];
    private RotatedRect? _rect;
    private long _usedTMs, _lookedTMs;

    /// <summary>A hand that does nothing for this long may be at rest; and so often another one is looked for then.</summary>
    public const int RestMs = 1000, LookAgainMs = 600;

    /// <summary>Whether the hand that it follows does something now, or may be about to; null: it is never left for another one.</summary>
    public Func<HandObservation, long, bool>? InUse { get; init; }

    /// <summary>So many times it went over to another hand.</summary>
    public int Changes { get; private set; }

    public void Reset() => _rect = null;

    public HandObservation? Process(VideoFrame frame)
    {
        var seen = Follow(frame);
        if (InUse is not { } inUse || seen is null || seen.Detected || inUse(seen, frame.TMs))
        {
            _usedTMs = frame.TMs;
            return seen;
        }
        if (frame.TMs - _usedTMs < RestMs || frame.TMs - _lookedTMs < LookAgainMs) return seen;
        _lookedTMs = frame.TMs;
        var held = _rect;
        foreach (var palm in Detect(frame))
        {
            var rect = RectOf(palm);
            if (held is not { } at || IsSame(rect, at)) continue;
            if (Look(frame, rect, detected: true) is not { } other) continue;
            _usedTMs = frame.TMs;
            Changes++;
            return other;
        }
        _rect = held;
        return seen;
    }

    /// <summary>The same hand: the two rectangles have nearly the same middle.</summary>
    private static bool IsSame(RotatedRect one, RotatedRect other)
    {
        var (dx, dy) = (one.Cx - other.Cx, one.Cy - other.Cy);
        var near = 0.35f * MathF.Max(MathF.Max(one.W, one.H), MathF.Max(other.W, other.H));
        return dx * dx + dy * dy < near * near;
    }

    private HandObservation? Follow(VideoFrame frame)
    {
        var detected = false;
        if (_rect is null)
        {
            detected = true;
            var palms = Detect(frame);
            if (palms.Count == 0) return null;
            _rect = RectOf(palms[0]);
        }
        return Look(frame, _rect.Value, detected);
    }

    /// <summary>The hand in this rectangle, which it follows from now on; null: there is none.</summary>
    private HandObservation? Look(VideoFrame frame, RotatedRect rect, bool detected)
    {
        ImageSampler.Crop(frame, rect, HandModel.LandmarksInput, HandModel.LandmarksInput, _input, 0f, 1f, zeroBorder: false);
        var outputs = landmarks.Run(_input);
        var presence = outputs[1][0];
        if (presence < config.MinPresence)
        {
            _rect = null;
            return null;
        }
        var points = FaceTracker.Project(outputs[0], HandModel.Landmarks, HandModel.LandmarksInput, HandModel.NormalizeZ, rect);
        var world = new float[HandModel.Landmarks * 3];
        var cos = MathF.Cos(rect.Rotation);
        var sin = MathF.Sin(rect.Rotation);
        for (var i = 0; i < HandModel.Landmarks; i++)
        {
            var x = outputs[3][i * 3];
            var y = outputs[3][i * 3 + 1];
            world[i * 3] = x * cos - y * sin;
            world[i * 3 + 1] = x * sin + y * cos;
            world[i * 3 + 2] = outputs[3][i * 3 + 2];
        }
        _rect = Rects.HandFromLandmarks(points);
        var right = outputs[2][0];
        string gesture = "";
        var score = 0f;
        var scores = Array.Empty<float>();
        if (embedder is not null && classifier is not null)
        {
            HandModel.EmbedderInput(points, frame.Width, frame.Height, _hand);
            HandModel.EmbedderInput(world, 0, 0, _world);
            var embedding = embedder.Run(_hand, [right], _world)[0];
            scores = classifier.Run(embedding)[0];
            var best = 0;
            for (var i = 1; i < scores.Length; i++) if (scores[i] > scores[best]) best = i;
            gesture = HandModel.GestureLabels[best];
            score = scores[best];
        }
        return new HandObservation(presence, right, points, world, gesture, score, scores, HandModel.PinchRatio(world), rect, detected);
    }

    /// <summary>The palms the detector finds, best first.</summary>
    public List<Detection> Detect(VideoFrame frame)
    {
        var letterbox = Letterbox.For(frame.Width, frame.Height, SsdOptions.Palm.InputSize);
        ImageSampler.Crop(frame, letterbox.Roi(frame.Width, frame.Height), SsdOptions.Palm.InputSize, SsdOptions.Palm.InputSize, _detectorInput, 0f, 1f, zeroBorder: true);
        var outputs = detector.Run(_detectorInput);
        return Ssd.WeightedNms(Ssd.Decode(outputs[0], outputs[1], Anchors, SsdOptions.Palm, letterbox, MinDetection), NmsThreshold);
    }

    /// <summary>HandDetectorGraph's rectangle: the palm box turned so the wrist-to-middle-finger line points up, 2.6 times, shifted half towards the fingers, square.</summary>
    public static RotatedRect RectOf(Detection palm) =>
        Rects.Transform(Rects.FromBox(palm.XMin, palm.YMin, palm.Width, palm.Height, palm.Keypoint(0), palm.Keypoint(2), MathF.PI / 2), 2.6f, 2.6f, shiftY: -0.5f, squareLong: true);
}
