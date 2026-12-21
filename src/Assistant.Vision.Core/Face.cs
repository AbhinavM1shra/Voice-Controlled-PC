namespace Assistant.Vision;

/// <summary>A model the lane runs (Step 3): float inputs in, float outputs out, in the model's own order.</summary>
public interface IVisionModel
{
    /// <summary>The model's file name without extension: face_detector, face_landmarks_detector ...</summary>
    string Name { get; }

    /// <summary>Where it runs: NPU, GPU or CPU (a fake in tests).</summary>
    string Device { get; }

    float[][] Run(params float[][] inputs);
}

/// <summary>The head's turn, degrees: yaw positive to the image's right, pitch positive up, roll positive to the image's right.</summary>
public readonly record struct HeadPose(float Yaw, float Pitch, float Roll)
{
    /// <summary>How far the face is turned from the camera, any direction, degrees.</summary>
    public float Turned { get; init; }

    /// <summary>
    /// From the landmarks (pixels, z on the same scale): x from the right eye's outer corner (33) to the left's
    /// (263), up from the chin (152) to the top of the forehead (10), the face's normal across them. Not MediaPipe's
    /// transformation matrix (that needs its canonical face mesh); the angles agree with it to a few degrees once
    /// the user's resting pose is calibrated out (tools/vision-check measures it).
    /// </summary>
    public static HeadPose FromLandmarks(ReadOnlySpan<float> xyz)
    {
        var (rx, ry, rz) = (xyz[33 * 3], xyz[33 * 3 + 1], xyz[33 * 3 + 2]);
        var (lx, ly, lz) = (xyz[263 * 3], xyz[263 * 3 + 1], xyz[263 * 3 + 2]);
        var (fx, fy, fz) = (xyz[10 * 3], xyz[10 * 3 + 1], xyz[10 * 3 + 2]);
        var (cx, cy, cz) = (xyz[152 * 3], xyz[152 * 3 + 1], xyz[152 * 3 + 2]);
        var x = Normalize(lx - rx, ly - ry, lz - rz);
        var up = (X: fx - cx, Y: fy - cy, Z: fz - cz);
        var along = up.X * x.X + up.Y * x.Y + up.Z * x.Z;
        var y = Normalize(up.X - along * x.X, up.Y - along * x.Y, up.Z - along * x.Z);
        // The face's normal, towards the camera when facing it (z grows away from the camera).
        var n = (X: x.Y * y.Z - x.Z * y.Y, Y: x.Z * y.X - x.X * y.Z, Z: x.X * y.Y - x.Y * y.X);
        const float deg = 180f / MathF.PI;
        var yaw = MathF.Atan2(n.X, -n.Z) * deg;
        var pitch = MathF.Atan2(-n.Y, MathF.Sqrt(n.X * n.X + n.Z * n.Z)) * deg;
        var roll = MathF.Atan2(x.Y, x.X) * deg;
        var turned = MathF.Acos(Math.Clamp(-n.Z, -1f, 1f)) * deg;
        return new HeadPose(yaw, pitch, roll) { Turned = turned };
    }

    private static (float X, float Y, float Z) Normalize(float x, float y, float z)
    {
        var length = MathF.Sqrt(x * x + y * y + z * z);
        return length <= 1e-6f ? (0, 0, 0) : (x / length, y / length, z / length);
    }
}

/// <summary>One frame's face, numbers only (Step 3).</summary>
/// <param name="Presence">The landmark model's face presence, 0-1.</param>
/// <param name="Landmarks">478 points, (x, y, z) each, image pixels.</param>
/// <param name="Blendshapes">The 52 scores, in <see cref="FaceModel.BlendshapeNames"/> order; empty without the model.</param>
/// <param name="Faces">Faces the detector saw the last time it ran (it runs when tracking is lost and every few frames).</param>
/// <param name="Detected">The detector ran this frame.</param>
public sealed record FaceObservation(float Presence, float[] Landmarks, float[] Blendshapes, HeadPose Pose, RotatedRect Rect, int Faces, bool Detected)
{
    public float Blendshape(string name) =>
        Blendshapes.Length == 0 ? 0 : Blendshapes[Array.IndexOf(FaceModel.BlendshapeNames, name)];
}

/// <summary>MediaPipe Face Landmarker's fixed numbers.</summary>
public static class FaceModel
{
    public const int Landmarks = 478;
    public const int MeshInput = 256;

    /// <summary>The 146 landmarks the blendshape model takes (face_blendshapes_graph.cc kLandmarksSubsetIdxs).</summary>
    public static readonly int[] BlendshapeSubset =
    [
        0, 1, 4, 5, 6, 7, 8, 10, 13, 14, 17, 21, 33, 37, 39,
        40, 46, 52, 53, 54, 55, 58, 61, 63, 65, 66, 67, 70, 78, 80,
        81, 82, 84, 87, 88, 91, 93, 95, 103, 105, 107, 109, 127, 132, 133,
        136, 144, 145, 146, 148, 149, 150, 152, 153, 154, 155, 157, 158, 159, 160,
        161, 162, 163, 168, 172, 173, 176, 178, 181, 185, 191, 195, 197, 234, 246,
        249, 251, 263, 267, 269, 270, 276, 282, 283, 284, 285, 288, 291, 293, 295,
        296, 297, 300, 308, 310, 311, 312, 314, 317, 318, 321, 323, 324, 332, 334,
        336, 338, 356, 361, 362, 365, 373, 374, 375, 377, 378, 379, 380, 381, 382,
        384, 385, 386, 387, 388, 389, 390, 397, 398, 400, 402, 405, 409, 415, 454,
        466, 468, 469, 470, 471, 472, 473, 474, 475, 476, 477,
    ];

    public static readonly string[] BlendshapeNames =
    [
        "_neutral", "browDownLeft", "browDownRight", "browInnerUp", "browOuterUpLeft", "browOuterUpRight", "cheekPuff",
        "cheekSquintLeft", "cheekSquintRight", "eyeBlinkLeft", "eyeBlinkRight", "eyeLookDownLeft", "eyeLookDownRight",
        "eyeLookInLeft", "eyeLookInRight", "eyeLookOutLeft", "eyeLookOutRight", "eyeLookUpLeft", "eyeLookUpRight",
        "eyeSquintLeft", "eyeSquintRight", "eyeWideLeft", "eyeWideRight", "jawForward", "jawLeft", "jawOpen", "jawRight",
        "mouthClose", "mouthDimpleLeft", "mouthDimpleRight", "mouthFrownLeft", "mouthFrownRight", "mouthFunnel",
        "mouthLeft", "mouthLowerDownLeft", "mouthLowerDownRight", "mouthPressLeft", "mouthPressRight", "mouthPucker",
        "mouthRight", "mouthRollLower", "mouthRollUpper", "mouthShrugLower", "mouthShrugUpper", "mouthSmileLeft",
        "mouthSmileRight", "mouthStretchLeft", "mouthStretchRight", "mouthUpperUpLeft", "mouthUpperUpRight",
        "noseSneerLeft", "noseSneerRight",
    ];
}

/// <summary>
/// One face, followed from frame to frame as MediaPipe's Face Landmarker does in video mode (Step 3): BlazeFace finds
/// it, the mesh model then follows it in a rectangle grown from its own landmarks, and the detector runs again only
/// when the face's presence falls below <see cref="ModelsConfig.FaceRedetectBelow"/> (and every
/// <see cref="ModelsConfig.FaceRecountFrames"/> frames, to count the faces in view). Not thread-safe: one frame at a time.
/// </summary>
/// <param name="countMinScore">
/// Faces counted (<see cref="FaceObservation.Faces"/>, "exactly one face" for gestures) need at least this detector
/// score: face.min_presence. A face is still followed from the detector's 0.5 up.
/// </param>
public sealed class FaceTracker(IVisionModel detector, IVisionModel mesh, IVisionModel? blendshapes, ModelsConfig config, double countMinScore = 0.5)
{
    private const float MinDetection = 0.5f;
    private const float NmsThreshold = 0.3f;
    private static readonly Ssd.Anchor[] Anchors = Ssd.Anchors(SsdOptions.Face);
    private readonly float[] _detectorInput = new float[SsdOptions.Face.InputSize * SsdOptions.Face.InputSize * 3];
    private readonly float[] _meshInput = new float[FaceModel.MeshInput * FaceModel.MeshInput * 3];
    private readonly float[] _blendInput = new float[FaceModel.BlendshapeSubset.Length * 2];
    private RotatedRect? _rect;
    private int _faces;
    private int _sinceCount;
    private float[] _lastScores = [];
    private int _blendTick;

    /// <summary>Blendshapes on every this many frames, the last scores kept between (Step 9's step-down 2: 2).</summary>
    public int BlendshapesEvery { get; set; } = 1;

    /// <summary>Forget the face (the camera went off): the next frame starts with the detector.</summary>
    public void Reset()
    {
        _rect = null;
        _faces = 0;
        _sinceCount = 0;
        _lastScores = [];
    }

    public FaceObservation? Process(VideoFrame frame)
    {
        var detected = false;
        if (_rect is null || ++_sinceCount >= config.FaceRecountFrames)
        {
            _sinceCount = 0;
            detected = true;
            var faces = Detect(frame);
            _faces = faces.Count(f => f.Score >= countMinScore);
            if (_rect is null)
            {
                if (faces.Count == 0) return null;
                _rect = RectOf(faces[0]);
            }
        }
        var rect = _rect.Value;
        ImageSampler.Crop(frame, rect, FaceModel.MeshInput, FaceModel.MeshInput, _meshInput, 0f, 1f, zeroBorder: false);
        var outputs = mesh.Run(_meshInput);
        var presence = Ssd.Sigmoid(outputs[1][0]);
        if (presence < config.FaceRedetectBelow)
        {
            _rect = null;
            return null;
        }
        var landmarks = Project(outputs[0], FaceModel.Landmarks, FaceModel.MeshInput, 1f, rect);
        _rect = Rects.FaceFromLandmarks(landmarks, FaceModel.Landmarks);
        var scores = Array.Empty<float>();
        if (blendshapes is not null && (_blendTick++ % Math.Max(1, BlendshapesEvery) != 0) && _lastScores.Length > 0)
        {
            scores = _lastScores;
        }
        else if (blendshapes is not null)
        {
            for (var i = 0; i < FaceModel.BlendshapeSubset.Length; i++)
            {
                _blendInput[i * 2] = landmarks[FaceModel.BlendshapeSubset[i] * 3];
                _blendInput[i * 2 + 1] = landmarks[FaceModel.BlendshapeSubset[i] * 3 + 1];
            }
            scores = blendshapes.Run(_blendInput)[0];
            _lastScores = scores;
        }
        return new FaceObservation(presence, landmarks, scores, HeadPose.FromLandmarks(landmarks), rect, Math.Max(_faces, 1), detected);
    }

    /// <summary>The faces BlazeFace finds, best first.</summary>
    public List<Detection> Detect(VideoFrame frame) => DetectFaces(detector, frame, _detectorInput);

    /// <summary>BlazeFace on one frame (<paramref name="input"/>: its 128 x 128 x 3 buffer): the faces, best first.</summary>
    internal static List<Detection> DetectFaces(IVisionModel detector, VideoFrame frame, float[] input)
    {
        var letterbox = Letterbox.For(frame.Width, frame.Height, SsdOptions.Face.InputSize);
        ImageSampler.Crop(frame, letterbox.Roi(frame.Width, frame.Height), SsdOptions.Face.InputSize, SsdOptions.Face.InputSize, input, -1f, 1f, zeroBorder: true);
        var outputs = detector.Run(input);
        var found = Ssd.Decode(outputs[0], outputs[1], Anchors, SsdOptions.Face, letterbox, MinDetection);
        return Ssd.WeightedNms(found, NmsThreshold);
    }

    /// <summary>FaceDetectorGraph's rectangle: the box turned by the line between the eyes, 1.5 times.</summary>
    public static RotatedRect RectOf(Detection face) =>
        Rects.Transform(Rects.FromBox(face.XMin, face.YMin, face.Width, face.Height, face.Keypoint(0), face.Keypoint(1), 0), 1.5f, 1.5f);

    /// <summary>
    /// TensorsToLandmarks then LandmarkProjection: a model's landmarks (its input's pixels) onto the image, z on the
    /// x scale (divided by <paramref name="normalizeZ"/> as MediaPipe does).
    /// </summary>
    public static float[] Project(ReadOnlySpan<float> raw, int count, int inputSize, float normalizeZ, RotatedRect rect)
    {
        var landmarks = new float[count * 3];
        for (var i = 0; i < count; i++)
        {
            var (x, y) = rect.ToImage(raw[i * 3] / inputSize, raw[i * 3 + 1] / inputSize);
            landmarks[i * 3] = x;
            landmarks[i * 3 + 1] = y;
            landmarks[i * 3 + 2] = raw[i * 3 + 2] / inputSize / normalizeZ * rect.W;
        }
        return landmarks;
    }
}

/// <summary>
/// --gesture=hands (21 Dec 2026): is anyone there? The face detector alone, every <paramref name="everyMs"/> (no face
/// mesh, no blendshapes): how many faces at <paramref name="countMinScore"/> or more. Hand gestures need one; none
/// for camera.idle_off_minutes turns the camera off.
/// </summary>
public sealed class FacePresence(IVisionModel detector, double countMinScore, int everyMs)
{
    private readonly float[] _input = new float[SsdOptions.Face.InputSize * SsdOptions.Face.InputSize * 3];
    private long _checkedTMs = long.MinValue / 4;

    /// <summary>Faces seen at the last check (0 before the first).</summary>
    public int Faces { get; private set; }

    /// <summary>Checks this frame when the last check is <paramref name="everyMs"/> old; the count either way.</summary>
    public int Update(VideoFrame frame)
    {
        if (frame.TMs - _checkedTMs < everyMs) return Faces;
        _checkedTMs = frame.TMs;
        Faces = FaceTracker.DetectFaces(detector, frame, _input).Count(f => f.Score >= countMinScore);
        return Faces;
    }

    /// <summary>The camera went off: the next frame is checked.</summary>
    public void Reset()
    {
        _checkedTMs = long.MinValue / 4;
        Faces = 0;
    }
}
