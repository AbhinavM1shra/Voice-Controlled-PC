using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Assistant.Act.Platform;

namespace Assistant.Perception;

/// <summary>A captured screen area as 32-bit BGRA pixels, top row first (stride = width * 4). Memory only.</summary>
/// <param name="Area">The screen area captured, [x, y, width, height] in physical pixels.</param>
/// <param name="Scale">How much the pixels were enlarged after capture (Width = Area width * Scale).</param>
public sealed record CapturedImage(byte[] Bgra, int Width, int Height, IReadOnlyList<int> Area, double Scale, long CaptureMs);

/// <summary>
/// Copies the visible part of a window from the screen (screen perception plan, Week 1). A screen
/// copy of the window in front is what the user sees, it is fast, and it needs no capture
/// permission prompt. Windows that ask to be left out of captures (our numbers overlay, DRM video)
/// come out empty, which is what OCR should see. The frame is the DWM extended frame (no invisible
/// resize borders), clipped to the monitors.
/// </summary>
public static class WindowCapture
{
    /// <summary>
    /// The window's visible frame on screen. Throws InvalidOperationException when the window is gone,
    /// minimised or zero-sized.
    /// </summary>
    public static int[] FrameOf(nint window)
    {
        if (window == 0 || !IsWindow(window)) throw new InvalidOperationException("no window to capture");
        if (IsIconic(window)) throw new InvalidOperationException("the window is minimised");
        if (DwmGetWindowAttribute(window, DwmwaExtendedFrameBounds, out var r, Marshal.SizeOf<RectStruct>()) != 0 && !GetWindowRect(window, out r))
        {
            throw new InvalidOperationException("the window's frame could not be read");
        }
        var rect = new[] { r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top };
        var screen = ScreenRect.Union(Act.Platform.Windows.Displays.All().Select(m => m.Bounds));
        if (screen is not null) rect = Intersect(rect, screen);
        if (rect[2] <= 0 || rect[3] <= 0) throw new InvalidOperationException("the window is off screen");
        return rect;
    }

    /// <summary>
    /// Copies <paramref name="area"/> of the screen, which <paramref name="window"/> is on, into <paramref name="shot"/>. What
    /// this process draws over it, the bar, is painted over with the colour beside it (28 Dec 2026).
    /// </summary>
    internal static void Copy(Bitmap shot, IReadOnlyList<int> area, nint window)
    {
        using var g = Graphics.FromImage(shot);
        // Asked before and after the copy: the bar grows and shrinks.
        var own = Act.Platform.Windows.OwnParts.Over(area, window);
        g.CopyFromScreen(area[0], area[1], 0, 0, new Size(area[2], area[3]), CopyPixelOperation.SourceCopy);
        foreach (var part in own.Concat(Act.Platform.Windows.OwnParts.Over(area, window)))
        {
            int x = part[0] - area[0], y = part[1] - area[1];
            var beside = x >= Act.Platform.Windows.OwnParts.Step ? x - Act.Platform.Windows.OwnParts.Step : x + part[2] + Act.Platform.Windows.OwnParts.Step;
            using var paint = new SolidBrush(beside < shot.Width ? shot.GetPixel(beside, y + (part[3] / 2)) : Color.Gray);
            g.FillRectangle(paint, x, y, part[2], part[3]);
        }
    }

    /// <summary>Captures <paramref name="area"/> of the screen, enlarged by <paramref name="scale"/> (1 = as is), capped at <paramref name="maxDimension"/> pixels a side.</summary>
    /// <param name="window">The window the area is of.</param>
    public static CapturedImage Capture(IReadOnlyList<int> area, nint window, double scale = 1, int maxDimension = 10000)
    {
        var started = Stopwatch.StartNew();
        scale = Math.Max(0.25, Math.Min(scale, Math.Min((double)maxDimension / area[2], (double)maxDimension / area[3])));
        using var shot = new Bitmap(area[2], area[3], PixelFormat.Format32bppArgb);
        Copy(shot, area, window);
        var image = shot;
        Bitmap? scaled = null;
        try
        {
            if (Math.Abs(scale - 1) > 0.01)
            {
                scaled = new Bitmap((int)Math.Round(area[2] * scale), (int)Math.Round(area[3] * scale), PixelFormat.Format32bppArgb);
                using var g = Graphics.FromImage(scaled);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(shot, 0, 0, scaled.Width, scaled.Height);
                image = scaled;
            }
            var data = image.LockBits(new Rectangle(0, 0, image.Width, image.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var bytes = new byte[image.Width * image.Height * 4];
                for (var y = 0; y < image.Height; y++)
                {
                    Marshal.Copy(data.Scan0 + (y * data.Stride), bytes, y * image.Width * 4, image.Width * 4);
                }
                return new CapturedImage(bytes, image.Width, image.Height, area, scale, started.ElapsedMilliseconds);
            }
            finally
            {
                image.UnlockBits(data);
            }
        }
        finally
        {
            scaled?.Dispose();
        }
    }

    private static int[] Intersect(int[] a, int[] b)
    {
        var left = Math.Max(a[0], b[0]);
        var top = Math.Max(a[1], b[1]);
        var right = Math.Min(a[0] + a[2], b[0] + b[2]);
        var bottom = Math.Min(a[1] + a[3], b[1] + b[3]);
        return [left, top, Math.Max(0, right - left), Math.Max(0, bottom - top)];
    }

    private const int DwmwaExtendedFrameBounds = 9;

    [StructLayout(LayoutKind.Sequential)]
    private struct RectStruct
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out RectStruct value, int size);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint hwnd, out RectStruct rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint hwnd);
}
