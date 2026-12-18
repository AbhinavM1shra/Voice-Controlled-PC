using Assistant.Vision;

namespace Assistant.Vision.Tests;

/// <summary>
/// Step 3: the MediaPipe glue, on synthetic numbers and fake models only (no images, no faces). How close the real
/// models come to MediaPipe is tools/vision-check's job (docs/models.md has its numbers).
/// </summary>
public class Step3Tests
{
    private sealed class FakeModel(string name, Func<float[][], float[][]> run) : IVisionModel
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

    private static void AssertRect(RotatedRect expected, RotatedRect actual)
    {
        Assert.Equal(expected.Cx, actual.Cx, 3);
        Assert.Equal(expected.Cy, actual.Cy, 3);
        Assert.Equal(expected.W, actual.W, 3);
        Assert.Equal(expected.H, actual.H, 3);
        Assert.Equal(expected.Rotation, actual.Rotation, 4);
    }

    private static VideoFrame Blank(int width = 320, int height = 240) => new(new byte[width * height * 4], width, height, width * 4, 0);

    // ---- Anchors, decoding, suppression ---------------------------------------------------------

    [Fact]
    public void Anchors_are_mediapipes()
    {
        var face = Ssd.Anchors(SsdOptions.Face);
        Assert.Equal(896, face.Length);
        Assert.Equal(new Ssd.Anchor(0.5f / 16, 0.5f / 16, 1, 1), face[0]);
        Assert.Equal(face[0], face[1]); // two per cell on the stride-8 layer
        Assert.Equal(new Ssd.Anchor(0.5f / 8, 0.5f / 8, 1, 1), face[512]); // then six per cell at stride 16
        Assert.Equal(face[512], face[517]);
        Assert.Equal(2016, Ssd.Anchors(SsdOptions.Palm).Length);
    }

    [Fact]
    public void The_letterbox_fits_the_image_in_the_square_and_maps_back()
    {
        var box = Letterbox.For(640, 480, 128);
        Assert.Equal(0.2f, box.Scale, 5);
        Assert.Equal(0f, box.PadX, 5);
        Assert.Equal(16f, box.PadY, 5);
        Assert.Equal((320f, 240f), box.ToImage(0.5f, 0.5f));
        Assert.Equal((0f, -80f), box.ToImage(0, 0)); // the padding is off the image
        Assert.Equal(new RotatedRect(320, 240, 640, 640, 0), box.Roi(640, 480));
    }

    private static (float[] Boxes, float[] Scores) OneFace(int anchor, float size, float score = 10)
    {
        var boxes = new float[896 * 16];
        var scores = Enumerable.Repeat(-10f, 896).ToArray();
        scores[anchor] = score;
        boxes[anchor * 16 + 2] = size;
        boxes[anchor * 16 + 3] = size;
        boxes[anchor * 16 + 4] = -10; // right eye 10 px left of the centre (detector pixels)
        boxes[anchor * 16 + 6] = 10;  // left eye 10 px right
        return (boxes, scores);
    }

    [Fact]
    public void A_detection_is_decoded_around_its_anchor_onto_the_image()
    {
        // Anchor 272: the stride-8 cell (8, 8), centre (0.53125, 0.53125) of the detector's input.
        var (boxes, scores) = OneFace(272, 40);
        var found = Ssd.Decode(boxes, scores, Ssd.Anchors(SsdOptions.Face), SsdOptions.Face, Letterbox.For(320, 240, 128), 0.5f);
        var face = Assert.Single(found);
        Assert.InRange(face.Score, 0.9999f, 1f);
        // Scale 0.4 (128 / 320), 16 px padding above: centre (68, 68) detector px -> (170, 130), 40 px -> 100 px.
        Assert.Equal(120f, face.XMin, 3);
        Assert.Equal(80f, face.YMin, 3);
        Assert.Equal(100f, face.Width, 3);
        Assert.Equal(100f, face.Height, 3);
        Assert.Equal(145f, face.Keypoint(0).X, 3);
        Assert.Equal(195f, face.Keypoint(1).X, 3);
        Assert.Empty(Ssd.Decode(boxes, OneFace(272, 40, score: -1).Scores, Ssd.Anchors(SsdOptions.Face), SsdOptions.Face, Letterbox.For(320, 240, 128), 0.5f));
    }

    [Fact]
    public void Overlapping_detections_merge_weighted_by_score_and_others_stay()
    {
        var a = new Detection(0.9f, 0, 0, 10, 10, [0, 0]);
        var b = new Detection(0.6f, 1, 1, 10, 10, [1, 1]);
        var c = new Detection(0.8f, 50, 50, 10, 10, [55, 55]);
        var kept = Ssd.WeightedNms([b, c, a], 0.3f);
        Assert.Equal(2, kept.Count);
        Assert.Equal(0.9f, kept[0].Score);
        Assert.Equal(0.4f, kept[0].XMin, 4); // (0 x 0.9 + 1 x 0.6) / 1.5
        Assert.Equal(0.4f, kept[0].Keypoints[0], 4);
        Assert.Equal(10f, kept[0].Width, 4);
        Assert.Equal((0.8f, 50f, 55f), (kept[1].Score, kept[1].XMin, kept[1].Keypoints[0]));
    }

    // ---- Rectangles --------------------------------------------------------------------------------

    [Fact]
    public void Rotation_turns_the_line_to_the_target_angle()
    {
        Assert.Equal(0f, Rects.Rotation(0, 0, 10, 0, 0), 5);                          // eyes level
        Assert.Equal(MathF.PI / 4, Rects.Rotation(0, 0, 10, 10, 0), 5);              // the line drops to the right: turned clockwise
        Assert.Equal(0f, Rects.Rotation(100, 200, 100, 150, MathF.PI / 2), 5);       // wrist below the fingers: upright
        Assert.Equal(-MathF.PI, Rects.NormalizeRadians(MathF.PI), 5);
    }

    [Fact]
    public void Transform_shifts_along_the_rectangles_own_axes_then_squares_then_scales()
    {
        var rect = new RotatedRect(100, 100, 40, 20, 0);
        Assert.Equal(new RotatedRect(100, 100, 60, 60, 0), Rects.Transform(rect, 1.5f, 1.5f, squareLong: true));
        Assert.Equal(new RotatedRect(100, 90, 80, 40, 0), Rects.Transform(rect, 2, 2, shiftY: -0.5f));
        var turned = Rects.Transform(rect with { Rotation = MathF.PI / 2 }, 1, 1, shiftY: -0.5f);
        Assert.Equal(110f, turned.Cx, 3); // "up" in a quarter-turned rectangle is the image's +x
        Assert.Equal(100f, turned.Cy, 3);
    }

    [Fact]
    public void A_point_of_the_rectangle_maps_onto_the_image()
    {
        var rect = new RotatedRect(100, 50, 20, 10, MathF.PI / 2);
        var (x, y) = rect.ToImage(1, 0.5f); // the right edge's middle, turned a quarter clockwise: below the centre
        Assert.Equal(100f, x, 3);
        Assert.Equal(60f, y, 3);
    }

    [Fact]
    public void An_upright_hand_gets_an_upright_square_grown_towards_the_fingers()
    {
        var hand = new float[21 * 3];
        void Set(int i, float x, float y) { hand[i * 3] = x; hand[i * 3 + 1] = y; }
        for (var i = 0; i < 21; i++) Set(i, 100, 170);
        Set(0, 100, 200);
        Set(5, 90, 150);
        Set(9, 100, 150);
        Set(13, 110, 150);
        Set(17, 120, 155);
        Set(1, 85, 190);
        var rect = Rects.HandFromLandmarks(hand);
        Assert.Equal(0f, rect.Rotation, 4);
        Assert.Equal(rect.W, rect.H, 3);
        Assert.True(rect.Cy < 175, "shifted towards the fingers");
        // Fingertips (landmarks 4, 8, 12, 16, 20) are not part of it.
        Set(8, 400, -300);
        Assert.Equal(rect, Rects.HandFromLandmarks(hand));
    }

    // ---- Crops ----------------------------------------------------------------------------------------

    /// <summary>8 x 8, red = 30 x column, green = 30 x row.</summary>
    private static VideoFrame Gradient()
    {
        var bytes = new byte[8 * 8 * 4];
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                bytes[(y * 8 + x) * 4 + 1] = (byte)(y * 30);
                bytes[(y * 8 + x) * 4 + 2] = (byte)(x * 30);
            }
        }
        return new VideoFrame(bytes, 8, 8, 32, 0);
    }

    [Fact]
    public void A_crop_of_the_whole_frame_gives_its_pixels_as_rgb()
    {
        var dest = new float[8 * 8 * 3];
        ImageSampler.Crop(Gradient(), new RotatedRect(4, 4, 8, 8, 0), 8, 8, dest, 0, 1, zeroBorder: false);
        Assert.Equal(5 * 30 / 255f, dest[(2 * 8 + 5) * 3], 4);     // red: column 5
        Assert.Equal(2 * 30 / 255f, dest[(2 * 8 + 5) * 3 + 1], 4); // green: row 2
        Assert.Equal(0f, dest[(2 * 8 + 5) * 3 + 2], 4);            // blue
        ImageSampler.Crop(Gradient(), new RotatedRect(4, 4, 8, 8, 0), 8, 8, dest, -1, 1, zeroBorder: false);
        Assert.Equal(-1 + 2 * 5 * 30 / 255f, dest[(2 * 8 + 5) * 3], 4);
    }

    [Fact]
    public void A_turned_crop_turns_the_picture()
    {
        var dest = new float[8 * 8 * 3];
        ImageSampler.Crop(Gradient(), new RotatedRect(4, 4, 8, 8, MathF.PI / 2), 8, 8, dest, 0, 255, zeroBorder: false);
        // The crop's top-left is the frame's top-right corner: column 7, row 0.
        Assert.Equal(7 * 30f, dest[0], 2);
        Assert.Equal(0f, dest[1], 2);
    }

    [Fact]
    public void Outside_the_frame_is_black_for_detectors_and_the_edge_for_landmark_models()
    {
        var zero = new float[16 * 16 * 3];
        var edge = new float[16 * 16 * 3];
        var roi = new RotatedRect(4, 4, 16, 16, 0);
        ImageSampler.Crop(Gradient(), roi, 16, 16, zero, 0, 255, zeroBorder: true);
        ImageSampler.Crop(Gradient(), roi, 16, 16, edge, 0, 255, zeroBorder: false);
        var topRight = 15 * 3; // maps to (11.5, -3.5): right of and above the frame
        Assert.Equal(0f, zero[topRight], 2);
        Assert.Equal(7 * 30f, edge[topRight], 2);
    }

    // ---- The face ---------------------------------------------------------------------------------------

    /// <summary>A mesh model's output: every landmark at its input's centre, the eyes, forehead and chin around it.</summary>
    private static float[] Mesh()
    {
        var points = new float[478 * 3];
        for (var i = 0; i < 478; i++)
        {
            points[i * 3] = 128;
            points[i * 3 + 1] = 128;
        }
        void Set(int i, float x, float y) { points[i * 3] = x; points[i * 3 + 1] = y; }
        Set(33, 100, 120);
        Set(263, 156, 120);
        Set(10, 128, 60);
        Set(152, 128, 200);
        return points;
    }

    private static (FaceTracker Tracker, FakeModel Detector, FakeModel MeshModel, Func<float> Presence, Action<float> SetPresence) Face(int recount = 15)
    {
        var presence = 5f;
        var (boxes, scores) = OneFace(272, 40);
        var detector = new FakeModel("face_detector", _ => [boxes, scores]);
        var mesh = new FakeModel("face_landmarks_detector", _ => [Mesh(), [presence], [0]]);
        var blend = new FakeModel("face_blendshapes", inputs =>
        {
            Assert.Equal(292, inputs[0].Length); // 146 x (x, y), image pixels
            return [Enumerable.Range(0, 52).Select(i => i / 100f).ToArray()];
        });
        var tracker = new FaceTracker(detector, mesh, blend, new ModelsConfig { FaceRecountFrames = recount });
        return (tracker, detector, mesh, () => presence, p => presence = p);
    }

    [Fact]
    public void Step9_only_faces_at_the_presence_bar_count_and_blendshapes_can_run_every_other_frame()
    {
        // Two faces: a clear one (logit 10) and a doubtful one (logit 0.4, score 0.6) far from it.
        var (boxes, scores) = OneFace(272, 40);
        var (otherBoxes, otherScores) = OneFace(700, 20, score: 0.4f);
        for (var i = 700 * 16; i < 701 * 16; i++) boxes[i] = otherBoxes[i];
        scores[700] = otherScores[700];
        var detector = new FakeModel("face_detector", _ => [boxes, scores]);
        var mesh = new FakeModel("face_landmarks_detector", _ => [Mesh(), [5f], [0]]);
        var blend = new FakeModel("face_blendshapes", _ => [Enumerable.Range(0, 52).Select(i => i / 100f).ToArray()]);
        Assert.Equal(1, new FaceTracker(detector, mesh, blend, new ModelsConfig(), countMinScore: 0.7).Process(Blank())!.Faces);
        Assert.Equal(2, new FaceTracker(detector, mesh, blend, new ModelsConfig(), countMinScore: 0.5).Process(Blank())!.Faces);

        var tracker = new FaceTracker(detector, mesh, blend, new ModelsConfig()) { BlendshapesEvery = 2 };
        var calls = blend.Calls;
        var frames = Enumerable.Range(0, 4).Select(_ => tracker.Process(Blank())!).ToList();
        Assert.Equal(2, blend.Calls - calls);
        Assert.All(frames, f => Assert.Equal(0.25f, f.Blendshape("jawOpen"), 4)); // kept between
    }

    [Fact]
    public void The_face_is_found_once_then_followed_without_the_detector()
    {
        var (tracker, detector, mesh, _, _) = Face();
        var first = tracker.Process(Blank())!;
        Assert.True(first.Detected);
        Assert.Equal(1, first.Faces);
        AssertRect(new RotatedRect(170, 130, 150, 150, 0), first.Rect); // the detection, 1.5 times
        Assert.Equal(170f, first.Landmarks[0], 3);                         // the input's centre is the rectangle's
        Assert.Equal(130f, first.Landmarks[1], 3);
        Assert.Equal(0.25f, first.Blendshape("jawOpen"), 4);               // index 25
        Assert.InRange(first.Presence, 0.99f, 1f);

        var second = tracker.Process(Blank())!;
        Assert.False(second.Detected);
        Assert.Equal(1, detector.Calls);
        Assert.Equal(2, mesh.Calls);
        // Followed in a square from the landmarks: eye corners level, so no turn.
        Assert.Equal(0f, second.Rect.Rotation, 4);
        Assert.Equal(second.Rect.W, second.Rect.H, 3);
    }

    [Fact]
    public void The_detector_counts_faces_every_few_frames_and_finds_the_face_again_when_lost()
    {
        var (tracker, detector, _, _, setPresence) = Face(recount: 5);
        for (var i = 0; i < 6; i++) tracker.Process(Blank());
        Assert.Equal(2, detector.Calls); // frame 1, and frame 6 to count

        setPresence(-5);
        Assert.Null(tracker.Process(Blank()));
        setPresence(5);
        var again = tracker.Process(Blank())!;
        Assert.True(again.Detected);
    }

    [Fact]
    public void Landmarks_are_projected_from_the_models_input_through_the_rectangle()
    {
        var raw = new float[] { 256, 128, 25.6f };
        var points = FaceTracker.Project(raw, 1, 256, 1, new RotatedRect(100, 100, 50, 50, MathF.PI / 2));
        Assert.Equal(100f, points[0], 3); // the right edge of a quarter-turned square is below its centre
        Assert.Equal(125f, points[1], 3);
        Assert.Equal(5f, points[2], 3);   // z: 0.1 of the input, on the rectangle's width
    }

    [Fact]
    public void Blendshape_input_is_mediapipes_146_landmarks_and_52_names()
    {
        Assert.Equal(146, FaceModel.BlendshapeSubset.Length);
        Assert.Equal(146, FaceModel.BlendshapeSubset.Distinct().Count());
        Assert.Equal(52, FaceModel.BlendshapeNames.Length);
        Assert.Equal("browInnerUp", FaceModel.BlendshapeNames[3]);
        Assert.Equal("jawOpen", FaceModel.BlendshapeNames[25]);
        Assert.Equal("mouthSmileRight", FaceModel.BlendshapeNames[45]);
    }

    /// <summary>Eye corners, forehead and chin of a face looking straight at the camera, turned by yaw, pitch and roll.</summary>
    private static float[] Head(float yawDeg, float pitchDeg, float rollDeg)
    {
        var points = new float[478 * 3];
        void Put(int i, float x, float y, float z)
        {
            var (yaw, pitch, roll) = (yawDeg * MathF.PI / 180, pitchDeg * MathF.PI / 180, rollDeg * MathF.PI / 180);
            // Pitch about x (nose up: towards -y), then yaw about y (nose to +x), then roll in the image plane.
            (y, z) = (y * MathF.Cos(pitch) + z * MathF.Sin(pitch), -y * MathF.Sin(pitch) + z * MathF.Cos(pitch));
            (x, z) = (x * MathF.Cos(yaw) - z * MathF.Sin(yaw), x * MathF.Sin(yaw) + z * MathF.Cos(yaw));
            (x, y) = (x * MathF.Cos(roll) - y * MathF.Sin(roll), x * MathF.Sin(roll) + y * MathF.Cos(roll));
            points[i * 3] = 320 + x;
            points[i * 3 + 1] = 240 + y;
            points[i * 3 + 2] = z;
        }
        Put(33, -30, 0, 0);
        Put(263, 30, 0, 0);
        Put(10, 0, -50, 0);
        Put(152, 0, 50, 0);
        return points;
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(20, 0, 0)]
    [InlineData(-25, 0, 0)]
    [InlineData(0, 15, 0)]
    [InlineData(0, -10, 0)]
    [InlineData(0, 0, 12)]
    public void Head_pose_comes_back_from_turned_landmarks(float yaw, float pitch, float roll)
    {
        var pose = HeadPose.FromLandmarks(Head(yaw, pitch, roll));
        Assert.Equal(yaw, pose.Yaw, 2);
        Assert.Equal(pitch, pose.Pitch, 2);
        Assert.Equal(roll, pose.Roll, 2);
        Assert.Equal(MathF.Max(MathF.Abs(yaw), MathF.Abs(pitch)), pose.Turned, 1); // acos near 1: a few hundredths of a degree
    }

    // ---- The hand -----------------------------------------------------------------------------------------

    [Fact]
    public void Embedder_input_starts_at_the_wrist_and_spans_one()
    {
        var points = new float[21 * 3];
        for (var i = 0; i < 21; i++)
        {
            points[i * 3] = 300 + i * 5;
            points[i * 3 + 1] = 200 - i * 2;
            points[i * 3 + 2] = i;
        }
        var dest = new float[63];
        HandModel.EmbedderInput(points, 640, 480, dest);
        Assert.Equal(0f, dest[0]);
        Assert.Equal(0f, dest[1]);
        Assert.Equal(0f, dest[2]);
        Assert.Equal(1f, dest[20 * 3], 3); // the x extent (100 px) is the larger: last point at 1
        Assert.Equal(-0.4f, dest[20 * 3 + 1], 3);

        HandModel.EmbedderInput(points, 0, 0, dest); // world landmarks: no image size
        Assert.Equal(1f, dest[20 * 3], 3);
    }

    [Fact]
    public void Pinch_is_thumb_to_index_over_the_palm()
    {
        var world = new float[63];
        world[9 * 3 + 1] = -0.1f;      // middle finger base 10 cm above the wrist
        world[4 * 3] = 0.02f;          // thumb tip
        world[8 * 3] = 0.03f;          // index tip 1 cm away
        Assert.Equal(0.1f, HandModel.PinchRatio(world), 4);
        world[8 * 3] = 0.02f;
        Assert.Equal(0f, HandModel.PinchRatio(world), 4);
    }

    [Fact]
    public void Gesture_labels_are_the_canned_classifiers()
    {
        Assert.Equal(["None", "Closed_Fist", "Open_Palm", "Pointing_Up", "Thumb_Down", "Thumb_Up", "Victory", "ILoveYou"], HandModel.GestureLabels);
    }

    // ---- Settings, numbers, privacy -------------------------------------------------------------------------

    [Fact]
    public void The_face_recount_has_a_setting()
    {
        Assert.Equal(15, GestureConfig.Default.Models.FaceRecountFrames);
        Assert.Equal(30, GestureConfig.FromUnderstandYaml("gesture:\n  models:\n    face_recount_frames: 30\n").Models.FaceRecountFrames);
        Assert.Throws<InvalidDataException>(() => GestureConfig.FromUnderstandYaml("gesture:\n  models:\n    face_recount_frames: 0\n"));
    }

    [Fact]
    public void What_a_frame_leaves_behind_is_numbers_only()
    {
        // The frame's pixels go back to the camera's buffers; what is kept and handed on holds no bytes at all.
        foreach (var type in new[] { typeof(FaceObservation), typeof(HandObservation), typeof(HeadPose), typeof(RotatedRect), typeof(Detection) })
        {
            Assert.All(type.GetProperties(), p => Assert.False(p.PropertyType == typeof(byte[]) || p.PropertyType == typeof(VideoFrame),
                $"{type.Name}.{p.Name} would keep image data"));
        }
    }
}
