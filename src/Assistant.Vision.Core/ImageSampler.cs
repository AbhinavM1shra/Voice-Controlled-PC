namespace Assistant.Vision;

/// <summary>
/// One camera frame in memory: 8-bit BGRA rows (Step 3). Frames are never written anywhere and never leave the
/// process; only numbers taken from them are kept.
/// </summary>
/// <param name="TMs">When the camera took it, on the app clock.</param>
public sealed record VideoFrame(byte[] Bgra, int Width, int Height, int Stride, long TMs)
{
    /// <summary>When the frame reached the lane (the app clock); TMs is when the camera took it. Step 9: the camera's own delay.</summary>
    public long ArrivedTMs { get; init; } = TMs;

    /// <summary>How light the picture is on average, from 0 (black) to 1, from a few hundred of its pixels.</summary>
    public double Light()
    {
        const int across = 24, down = 16;
        if (Width <= 0 || Height <= 0) return 0;
        var sum = 0L;
        for (var i = 0; i < down; i++)
            for (var j = 0; j < across; j++)
            {
                var at = (Height * (2 * i + 1) / (2 * down)) * Stride + (Width * (2 * j + 1) / (2 * across)) * 4;
                sum += Bgra[at] + 2 * Bgra[at + 1] + Bgra[at + 2]; // green counts most, as for the eye
            }
        return sum / (across * down * 4 * 255.0);
    }
}

/// <summary>
/// The crop each model is given (ImageToTensorCalculator): a rotated rectangle of the frame, resized to the model's
/// input, as RGB floats from <c>min</c> (black) to <c>max</c> (white), rows first (NHWC). Bilinear.
/// </summary>
public static class ImageSampler
{
    /// <param name="zeroBorder">Outside the frame is black (detectors' letterbox); otherwise the nearest edge pixel.</param>
    public static void Crop(VideoFrame frame, RotatedRect roi, int outWidth, int outHeight, Span<float> dest, float min, float max, bool zeroBorder)
    {
        if (dest.Length < outWidth * outHeight * 3) throw new ArgumentException("The destination is smaller than the crop.", nameof(dest));
        var scale = (max - min) / 255f;
        var cos = MathF.Cos(roi.Rotation);
        var sin = MathF.Sin(roi.Rotation);
        // Image position of the output pixel (j, i)'s centre, as a start and two steps (the map is affine).
        var stepXu = roi.W / outWidth * cos;
        var stepYu = roi.W / outWidth * sin;
        var stepXv = -roi.H / outHeight * sin;
        var stepYv = roi.H / outHeight * cos;
        var (x00, y00) = roi.ToImage(0.5f / outWidth, 0.5f / outHeight);
        var bgra = frame.Bgra;
        var stride = frame.Stride;
        var w = frame.Width;
        var h = frame.Height;
        var o = 0;
        for (var i = 0; i < outHeight; i++)
        {
            var rowX = x00 + stepXv * i;
            var rowY = y00 + stepYv * i;
            for (var j = 0; j < outWidth; j++)
            {
                // Pixel centres are at +0.5.
                var x = rowX + stepXu * j - 0.5f;
                var y = rowY + stepYu * j - 0.5f;
                var x0 = (int)MathF.Floor(x);
                var y0 = (int)MathF.Floor(y);
                var fx = x - x0;
                var fy = y - y0;
                float r = 0, g = 0, b = 0;
                for (var t = 0; t < 4; t++)
                {
                    var sx = x0 + (t & 1);
                    var sy = y0 + (t >> 1);
                    var weight = ((t & 1) == 0 ? 1 - fx : fx) * ((t >> 1) == 0 ? 1 - fy : fy);
                    if (weight == 0) continue;
                    if (sx < 0 || sy < 0 || sx >= w || sy >= h)
                    {
                        if (zeroBorder) continue;
                        sx = Math.Clamp(sx, 0, w - 1);
                        sy = Math.Clamp(sy, 0, h - 1);
                    }
                    var p = sy * stride + sx * 4;
                    b += bgra[p] * weight;
                    g += bgra[p + 1] * weight;
                    r += bgra[p + 2] * weight;
                }
                dest[o++] = min + r * scale;
                dest[o++] = min + g * scale;
                dest[o++] = min + b * scale;
            }
        }
    }
}
