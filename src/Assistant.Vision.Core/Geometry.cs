namespace Assistant.Vision;

/// <summary>
/// A rotated rectangle on the camera image, in pixels (Step 3): MediaPipe's NormalizedRect, kept in pixels so the
/// image's aspect ratio never needs undoing. <paramref name="Rotation"/> is radians, clockwise on screen (y down),
/// as MediaPipe's.
/// </summary>
public readonly record struct RotatedRect(float Cx, float Cy, float W, float H, float Rotation)
{
    /// <summary>A point of the rectangle given in its own unit square (0..1 each way) to image pixels.</summary>
    public (float X, float Y) ToImage(float u, float v)
    {
        var dx = (u - 0.5f) * W;
        var dy = (v - 0.5f) * H;
        var cos = MathF.Cos(Rotation);
        var sin = MathF.Sin(Rotation);
        return (Cx + dx * cos - dy * sin, Cy + dx * sin + dy * cos);
    }

    public bool IsEmpty => W <= 0 || H <= 0;
}

/// <summary>MediaPipe's rectangle calculators (DetectionsToRects, RectTransformation, HandLandmarksToRect), in pixels.</summary>
public static class Rects
{
    /// <summary>An angle in [-pi, pi).</summary>
    public static float NormalizeRadians(float angle) =>
        angle - 2 * MathF.PI * MathF.Floor((angle - (-MathF.PI)) / (2 * MathF.PI));

    /// <summary>The rotation that turns the vector start → end to the target angle (DetectionsToRectsCalculator).</summary>
    public static float Rotation(float x0, float y0, float x1, float y1, float targetRadians) =>
        NormalizeRadians(targetRadians - MathF.Atan2(-(y1 - y0), x1 - x0));

    /// <summary>
    /// RectTransformationCalculator: scaled, shifted along its own axes, and made square on its long side when asked.
    /// </summary>
    public static RotatedRect Transform(RotatedRect rect, float scaleX, float scaleY, float shiftX = 0, float shiftY = 0, bool squareLong = false)
    {
        var (cx, cy, w, h, r) = rect;
        if (shiftX != 0 || shiftY != 0)
        {
            var cos = MathF.Cos(r);
            var sin = MathF.Sin(r);
            cx += w * shiftX * cos - h * shiftY * sin;
            cy += w * shiftX * sin + h * shiftY * cos;
        }
        if (squareLong)
        {
            var side = MathF.Max(w, h);
            w = side;
            h = side;
        }
        return new RotatedRect(cx, cy, w * scaleX, h * scaleY, r);
    }

    /// <summary>A detection's box with its rotation from two keypoints (pixels).</summary>
    public static RotatedRect FromBox(float xMin, float yMin, float width, float height, (float X, float Y) start, (float X, float Y) end, float targetRadians) =>
        new(xMin + width / 2, yMin + height / 2, width, height, Rotation(start.X, start.Y, end.X, end.Y, targetRadians));

    /// <summary>
    /// The face's rectangle for the next frame (FaceLandmarksDetectorGraph): the axis-aligned box of all landmarks,
    /// turned by the line from landmark 33 to 263 (the eyes' outer corners), 1.5 times, square.
    /// </summary>
    public static RotatedRect FaceFromLandmarks(ReadOnlySpan<float> xyz, int count)
    {
        var (minX, minY, maxX, maxY) = Bounds(xyz, count);
        var rotation = Rotation(xyz[33 * 3], xyz[33 * 3 + 1], xyz[263 * 3], xyz[263 * 3 + 1], 0);
        var rect = new RotatedRect((minX + maxX) / 2, (minY + maxY) / 2, maxX - minX, maxY - minY, rotation);
        return Transform(rect, 1.5f, 1.5f, squareLong: true);
    }

    /// <summary>The palm and the finger bases (wrist, thumb 1-3, and the first two joints of each finger): what the hand's next rectangle is made from.</summary>
    private static readonly int[] PalmLandmarks = [0, 1, 2, 3, 5, 6, 9, 10, 13, 14, 17, 18];

    /// <summary>
    /// The hand's rectangle for the next frame: HandLandmarksToRectCalculator (the box of the landmarks in the hand's
    /// own turned frame, the turn from the wrist to the mean of the index, middle and ring finger bases) then 2.0
    /// times, shifted 0.1 towards the fingers, square. It is given the 12 <see cref="PalmLandmarks"/>, as MediaPipe's
    /// hand_landmark_landmarks_to_roi graph does: with all 21 (as the tasks graph's code reads) the lane drifted from
    /// MediaPipe by 5-7% of the palm within 3 frames; with these 12 it stays within 1% (tools/vision-check, 18 Dec 2026).
    /// </summary>
    public static RotatedRect HandFromLandmarks(ReadOnlySpan<float> xyz)
    {
        float X(ReadOnlySpan<float> p, int k) => p[PalmLandmarks[k] * 3];
        float Y(ReadOnlySpan<float> p, int k) => p[PalmLandmarks[k] * 3 + 1];
        // Partial indices 4, 6 and 8 are landmarks 5, 9 and 13 (index, middle and ring finger bases).
        var x1 = ((X(xyz, 4) + X(xyz, 8)) / 2 + X(xyz, 6)) / 2;
        var y1 = ((Y(xyz, 4) + Y(xyz, 8)) / 2 + Y(xyz, 6)) / 2;
        var rotation = Rotation(X(xyz, 0), Y(xyz, 0), x1, y1, MathF.PI / 2);
        var reverse = NormalizeRadians(-rotation);
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        for (var k = 0; k < PalmLandmarks.Length; k++)
        {
            minX = MathF.Min(minX, X(xyz, k));
            maxX = MathF.Max(maxX, X(xyz, k));
            minY = MathF.Min(minY, Y(xyz, k));
            maxY = MathF.Max(maxY, Y(xyz, k));
        }
        var acx = (minX + maxX) / 2;
        var acy = (minY + maxY) / 2;
        float pMinX = float.MaxValue, pMinY = float.MaxValue, pMaxX = float.MinValue, pMaxY = float.MinValue;
        var cos = MathF.Cos(reverse);
        var sin = MathF.Sin(reverse);
        for (var k = 0; k < PalmLandmarks.Length; k++)
        {
            var ox = X(xyz, k) - acx;
            var oy = Y(xyz, k) - acy;
            var px = ox * cos - oy * sin;
            var py = ox * sin + oy * cos;
            pMinX = MathF.Min(pMinX, px);
            pMaxX = MathF.Max(pMaxX, px);
            pMinY = MathF.Min(pMinY, py);
            pMaxY = MathF.Max(pMaxY, py);
        }
        var pcx = (pMinX + pMaxX) / 2;
        var pcy = (pMinY + pMaxY) / 2;
        var c = MathF.Cos(rotation);
        var s = MathF.Sin(rotation);
        var rect = new RotatedRect(pcx * c - pcy * s + acx, pcx * s + pcy * c + acy, pMaxX - pMinX, pMaxY - pMinY, rotation);
        return Transform(rect, 2.0f, 2.0f, shiftY: -0.1f, squareLong: true);
    }

    private static (float MinX, float MinY, float MaxX, float MaxY) Bounds(ReadOnlySpan<float> xyz, int count)
    {
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        for (var i = 0; i < count; i++)
        {
            minX = MathF.Min(minX, xyz[i * 3]);
            maxX = MathF.Max(maxX, xyz[i * 3]);
            minY = MathF.Min(minY, xyz[i * 3 + 1]);
            maxY = MathF.Max(maxY, xyz[i * 3 + 1]);
        }
        return (minX, minY, maxX, maxY);
    }

    /// <summary>Intersection over union of two axis-aligned boxes.</summary>
    public static float Iou(float ax, float ay, float aw, float ah, float bx, float by, float bw, float bh)
    {
        var x1 = MathF.Max(ax, bx);
        var y1 = MathF.Max(ay, by);
        var x2 = MathF.Min(ax + aw, bx + bw);
        var y2 = MathF.Min(ay + ah, by + bh);
        if (x2 <= x1 || y2 <= y1) return 0;
        var inter = (x2 - x1) * (y2 - y1);
        var union = aw * ah + bw * bh - inter;
        return union <= 0 ? 0 : inter / union;
    }
}
