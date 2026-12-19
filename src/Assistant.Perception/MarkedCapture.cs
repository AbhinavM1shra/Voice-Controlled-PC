using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using Assistant.Act.Platform;

namespace Assistant.Perception;

/// <summary>
/// Vision, Week 2 (17 Dec 2026): the window in front for the vision model. A screen copy of the
/// window's visible frame (as OCR takes it), scaled down to the configured width, with each
/// control's number in a small dark box at its top left and a thin outline round the control
/// (set-of-marks), encoded as JPEG. Memory only.
/// </summary>
public sealed class MarkedCapture : IScreenImager
{
    public Task<MarkedImage> CaptureAsync(nint window, IReadOnlyList<ImageMark> marks, int maxWidth, int jpegQuality, CancellationToken cancel) =>
        Task.Run(() => Capture(window, marks, maxWidth, jpegQuality, cancel), cancel);

    private static MarkedImage Capture(nint window, IReadOnlyList<ImageMark> marks, int maxWidth, int jpegQuality, CancellationToken cancel)
    {
        var watch = Stopwatch.StartNew();
        var area = WindowCapture.FrameOf(window);
        var scale = Math.Min(1.0, (double)maxWidth / area[2]);
        var width = Math.Max(1, (int)Math.Round(area[2] * scale));
        var height = Math.Max(1, (int)Math.Round(area[3] * scale));

        using var shot = new Bitmap(area[2], area[3], PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(shot))
        {
            g.CopyFromScreen(area[0], area[1], 0, 0, new Size(area[2], area[3]), CopyPixelOperation.SourceCopy);
        }
        cancel.ThrowIfCancellationRequested();

        using var image = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        var drawn = new List<int>();
        using (var g = Graphics.FromImage(image))
        {
            g.InterpolationMode = scale < 1 ? InterpolationMode.HighQualityBilinear : InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(shot, 0, 0, width, height);
            g.SmoothingMode = SmoothingMode.None;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var font = new Font("Segoe UI", 11f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var outline = new Pen(Color.FromArgb(200, 230, 40, 120), 1f);
            using var box = new SolidBrush(Color.FromArgb(225, 20, 20, 20));
            using var ink = new SolidBrush(Color.White);
            foreach (var mark in marks)
            {
                if (ImageMarks.OnImage(mark.Rect, area, scale, width, height) is not { } r) continue;
                g.DrawRectangle(outline, r.X, r.Y, Math.Max(1, r.W - 1), Math.Max(1, r.H - 1));
                var text = mark.Number.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var size = g.MeasureString(text, font, PointF.Empty, StringFormat.GenericTypographic);
                var bw = (int)Math.Ceiling(size.Width) + 4;
                var bh = (int)Math.Ceiling(size.Height) + 1;
                var bx = Math.Clamp(r.X, 0, Math.Max(0, width - bw));
                var by = Math.Clamp(r.Y, 0, Math.Max(0, height - bh));
                g.FillRectangle(box, bx, by, bw, bh);
                g.DrawString(text, font, ink, bx + 2, by, StringFormat.GenericTypographic);
                drawn.Add(mark.Number);
            }
        }
        var captured = watch.ElapsedMilliseconds;
        cancel.ThrowIfCancellationRequested();

        using var stream = new MemoryStream();
        var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(Encoder.Quality, (long)Math.Clamp(jpegQuality, 30, 95));
        image.Save(stream, codec, parameters);
        return new MarkedImage(stream.ToArray(), width, height, area, scale, drawn)
        {
            CaptureMs = captured,
            EncodeMs = watch.ElapsedMilliseconds - captured,
        };
    }
}
