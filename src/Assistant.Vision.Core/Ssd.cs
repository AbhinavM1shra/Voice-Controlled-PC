namespace Assistant.Vision;

/// <summary>SsdAnchorsCalculatorOptions, as MediaPipe sets them for BlazeFace short range and the palm detector.</summary>
public sealed record SsdOptions(int InputSize, int NumLayers, float MinScale, float MaxScale, IReadOnlyList<int> Strides,
    float InterpolatedScaleAspectRatio, int NumCoords, int NumKeypoints)
{
    /// <summary>BlazeFace short range: 128 px, 896 anchors, a box and 6 keypoints (eyes, nose tip, mouth, ears).</summary>
    public static SsdOptions Face { get; } = new(128, 4, 0.1484375f, 0.75f, [8, 16, 16, 16], 1.0f, 16, 6);

    /// <summary>The palm detector: 192 px, 2016 anchors, a box and 7 keypoints (wrist first, middle finger base third).</summary>
    public static SsdOptions Palm { get; } = new(192, 4, 0.1484375f, 0.75f, [8, 16, 16, 16], 1.0f, 18, 7);
}

/// <summary>One detection on the image, in pixels: its box, keypoints and score.</summary>
public sealed record Detection(float Score, float XMin, float YMin, float Width, float Height, float[] Keypoints)
{
    public (float X, float Y) Keypoint(int i) => (Keypoints[i * 2], Keypoints[i * 2 + 1]);
}

/// <summary>
/// The square the whole image is fitted into for a detector (ImageToTensor with keep_aspect_ratio, BORDER_ZERO):
/// scaled to <see cref="Size"/> on its long side and centred, the rest padded.
/// </summary>
public readonly record struct Letterbox(int Size, float Scale, float PadX, float PadY)
{
    public static Letterbox For(int imageWidth, int imageHeight, int size)
    {
        var scale = MathF.Min((float)size / imageWidth, (float)size / imageHeight);
        return new Letterbox(size, scale, (size - imageWidth * scale) / 2, (size - imageHeight * scale) / 2);
    }

    /// <summary>A point given in the detector's input (0..1 each way) to image pixels.</summary>
    public (float X, float Y) ToImage(float u, float v) => ((u * Size - PadX) / Scale, (v * Size - PadY) / Scale);

    /// <summary>The rectangle on the image that fills the detector's input square, padding included.</summary>
    public RotatedRect Roi(int imageWidth, int imageHeight) => new(imageWidth / 2f, imageHeight / 2f, Size / Scale, Size / Scale, 0);
}

/// <summary>MediaPipe's SSD anchors, box decoding and weighted non-maximum suppression (Step 3).</summary>
public static class Ssd
{
    public readonly record struct Anchor(float X, float Y, float W, float H);

    /// <summary>SsdAnchorsCalculator::GenerateAnchors with fixed_anchor_size (every anchor 1 x 1).</summary>
    public static Anchor[] Anchors(SsdOptions options)
    {
        var anchors = new List<Anchor>();
        var strides = options.Strides;
        var layer = 0;
        while (layer < options.NumLayers)
        {
            var perCell = 0;
            var last = layer;
            while (last < strides.Count && strides[last] == strides[layer])
            {
                perCell++; // aspect ratio 1.0
                if (options.InterpolatedScaleAspectRatio > 0) perCell++;
                last++;
            }
            var stride = strides[layer];
            var rows = (int)Math.Ceiling((double)options.InputSize / stride);
            var cols = (int)Math.Ceiling((double)options.InputSize / stride);
            for (var y = 0; y < rows; y++)
            {
                for (var x = 0; x < cols; x++)
                {
                    for (var k = 0; k < perCell; k++) anchors.Add(new Anchor((x + 0.5f) / cols, (y + 0.5f) / rows, 1, 1));
                }
            }
            layer = last;
        }
        return [.. anchors];
    }

    /// <summary>
    /// TensorsToDetectionsCalculator (reverse_output_order, sigmoid scores clipped at 100): every anchor scoring at
    /// least <paramref name="minScore"/>, mapped from the detector's input to image pixels through the letterbox.
    /// </summary>
    public static List<Detection> Decode(ReadOnlySpan<float> boxes, ReadOnlySpan<float> scores, Anchor[] anchors, SsdOptions options,
        Letterbox letterbox, float minScore)
    {
        var found = new List<Detection>();
        float scale = options.InputSize;
        for (var i = 0; i < anchors.Length; i++)
        {
            var score = Sigmoid(Math.Clamp(scores[i], -100f, 100f));
            if (score < minScore) continue;
            var a = anchors[i];
            var raw = boxes.Slice(i * options.NumCoords, options.NumCoords);
            var cx = raw[0] / scale * a.W + a.X;
            var cy = raw[1] / scale * a.H + a.Y;
            var w = raw[2] / scale * a.W;
            var h = raw[3] / scale * a.H;
            var (x0, y0) = letterbox.ToImage(cx - w / 2, cy - h / 2);
            var (x1, y1) = letterbox.ToImage(cx + w / 2, cy + h / 2);
            var keypoints = new float[options.NumKeypoints * 2];
            for (var k = 0; k < options.NumKeypoints; k++)
            {
                var (kx, ky) = letterbox.ToImage(raw[4 + k * 2] / scale * a.W + a.X, raw[4 + k * 2 + 1] / scale * a.H + a.Y);
                keypoints[k * 2] = kx;
                keypoints[k * 2 + 1] = ky;
            }
            found.Add(new Detection(score, x0, y0, x1 - x0, y1 - y0, keypoints));
        }
        return found;
    }

    /// <summary>
    /// NonMaxSuppressionCalculator, WEIGHTED, intersection over union: each cluster (the best remaining detection
    /// and every one overlapping it by more than <paramref name="threshold"/>) becomes one detection, its box and
    /// keypoints the score-weighted mean of the cluster's, its score the best.
    /// </summary>
    public static List<Detection> WeightedNms(List<Detection> detections, float threshold)
    {
        var remaining = detections.OrderByDescending(d => d.Score).ToList();
        var kept = new List<Detection>();
        while (remaining.Count > 0)
        {
            var top = remaining[0];
            var cluster = new List<Detection>();
            var rest = new List<Detection>();
            foreach (var d in remaining)
            {
                if (Rects.Iou(top.XMin, top.YMin, top.Width, top.Height, d.XMin, d.YMin, d.Width, d.Height) > threshold) cluster.Add(d);
                else rest.Add(d);
            }
            if (!cluster.Contains(top)) cluster.Add(top);
            float total = 0, xMin = 0, yMin = 0, xMax = 0, yMax = 0;
            var keypoints = new float[top.Keypoints.Length];
            foreach (var d in cluster)
            {
                total += d.Score;
                xMin += d.XMin * d.Score;
                yMin += d.YMin * d.Score;
                xMax += (d.XMin + d.Width) * d.Score;
                yMax += (d.YMin + d.Height) * d.Score;
                for (var k = 0; k < keypoints.Length; k++) keypoints[k] += d.Keypoints[k] * d.Score;
            }
            for (var k = 0; k < keypoints.Length; k++) keypoints[k] /= total;
            kept.Add(new Detection(top.Score, xMin / total, yMin / total, (xMax - xMin) / total, (yMax - yMin) / total, keypoints));
            remaining = rest;
        }
        return kept;
    }

    public static float Sigmoid(float x) => 1f / (1f + MathF.Exp(-x));
}
