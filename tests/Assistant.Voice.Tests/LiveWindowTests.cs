using System.Drawing;
using System.Drawing.Imaging;
using Assistant.Vision;

namespace Assistant.Voice.Tests;

/// <summary>
/// --gesture-window (21 Dec 2026): the live view's drawing, with made-up frames (no camera): the picture mirrored as
/// a mirror, the hand's points on the hand, fingers read as up drawn green.
/// </summary>
public class LiveWindowTests
{
    private const int W = 640, H = 360;

    /// <summary>A made-up frame: one colour left of image x = <paramref name="split"/>, another right of it.</summary>
    private static VideoFrame Frame(Color left, Color right, int split = W / 2)
    {
        var bgra = new byte[W * 4 * H];
        for (var y = 0; y < H; y++)
            for (var x = 0; x < W; x++)
            {
                var c = x < split ? left : right;
                var i = (y * W + x) * 4;
                (bgra[i], bgra[i + 1], bgra[i + 2], bgra[i + 3]) = (c.B, c.G, c.R, 255);
            }
        return new VideoFrame(bgra, W, H, W * 4, 0);
    }

    /// <summary>An open hand, wrist at (300, 300) in image pixels, fingers pointing up.</summary>
    private static float[] Hand(float dx = 0)
    {
        var points = new float[63];
        void Set(int i, float x, float y) => (points[i * 3], points[i * 3 + 1]) = (x + dx, y);
        Set(0, 300, 300);
        for (var j = 1; j <= 4; j++) Set(j, 300 - 20 * j, 290 - 12 * j); // thumb, to the image's left
        float[] baseX = [285, 300, 315, 330];
        for (var f = 0; f < 4; f++)
            for (var j = 0; j < 4; j++) Set(5 + f * 4 + j, baseX[f], 240 - 25 * j);
        return points;
    }

    private static bool Near(Color c, int r, int g, int b, int tolerance = 40) =>
        Math.Abs(c.R - r) <= tolerance && Math.Abs(c.G - g) <= tolerance && Math.Abs(c.B - b) <= tolerance;

    [Fact]
    public void The_picture_is_mirrored()
    {
        using var bitmap = new Bitmap(W, H, PixelFormat.Format32bppRgb);
        LiveWindow.Paint(bitmap, Frame(Color.Red, Color.Blue), null, null, 0);
        // The image's left (the user's right) shows on the right, as in a mirror.
        // The image's left half (red) shows on the right, its right half (blue) on the left.
        Assert.True(Near(bitmap.GetPixel(540, 200), 255, 0, 0), bitmap.GetPixel(540, 200).ToString());
        Assert.True(Near(bitmap.GetPixel(100, 200), 0, 0, 255), bitmap.GetPixel(100, 200).ToString());
    }

    [Fact]
    public void The_hands_points_are_drawn_on_the_mirrored_hand()
    {
        using var bitmap = new Bitmap(W, H, PixelFormat.Format32bppRgb);
        var grey = Color.FromArgb(128, 128, 128);
        LiveWindow.Paint(bitmap, Frame(grey, grey), Hand(), new LiveInfo("Open palm", false, [1.4, 1.4, 1.4, 1.4], 1.2, null, null, 0), 0);
        // The wrist at image x 300 shows at 640 - 300 = 340: a red point.
        Assert.True(Near(bitmap.GetPixel(340, 300), 230, 40, 40), bitmap.GetPixel(340, 300).ToString());
        Assert.True(Near(bitmap.GetPixel(300, 300), 128, 128, 128, 10)); // not at the unmirrored place
    }

    [Fact]
    public void Fingers_read_as_up_are_green_and_the_others_grey()
    {
        using var bitmap = new Bitmap(W, H, PixelFormat.Format32bppRgb);
        var dark = Color.FromArgb(20, 20, 60);
        // Index and middle up, ring and little down.
        var info = new LiveInfo("Two fingers up", true, [1.35, 1.40, 0.86, 0.89], 1.2, null, "Scroll down 4", 0);
        LiveWindow.Paint(bitmap, Frame(dark, dark), Hand(), info, 0);
        // Between the index finger's middle joints (image x 285, y 202): mirrored x 355. The ring finger: image x 315, mirrored 325.
        Assert.True(Near(bitmap.GetPixel(355, 202), 60, 220, 90, 60), bitmap.GetPixel(355, 202).ToString());
        Assert.True(Near(bitmap.GetPixel(325, 202), 170, 170, 170, 60), bitmap.GetPixel(325, 202).ToString());
        if (Environment.GetEnvironmentVariable("LIVE_WINDOW_PNG") is { Length: > 0 } path) bitmap.Save(path, ImageFormat.Png); // made-up frame only
    }

    [Fact]
    public void A_long_reason_wraps_inside_the_window()
    {
        using var bitmap = new Bitmap(W, H, PixelFormat.Format32bppRgb);
        var grey = Color.FromArgb(128, 128, 128);
        var why = "key 0xA1 (Right Shift) down for 125 s, since the start; key 0x5B (Left Windows) down for 125 s, since the start; 2 more down; mouse moved 0.1 s ago";
        LiveWindow.Paint(bitmap, Frame(grey, grey), null, new LiveInfo("No hand in view", false, null, 1.2, why, null, 0), 0);
        // The words' shade: under a second line, and not out to the window's right edge.
        Assert.False(Near(bitmap.GetPixel(10, 95), 128, 128, 128, 10));
        Assert.True(Near(bitmap.GetPixel(637, 75), 128, 128, 128, 10), bitmap.GetPixel(637, 75).ToString());
        if (Environment.GetEnvironmentVariable("LIVE_WINDOW_WHY_PNG") is { Length: > 0 } path) bitmap.Save(path, ImageFormat.Png); // made-up frame only
    }

    [Fact]
    public void No_frame_draws_the_camera_off_screen()
    {
        using var bitmap = new Bitmap(W, H, PixelFormat.Format32bppRgb);
        LiveWindow.Paint(bitmap, null, Hand(), new LiveInfo("No hand in view", false, null, 1.2, "gestures are off", null, 0), 0);
        Assert.True(Near(bitmap.GetPixel(320, 200), 24, 24, 24, 4)); // dark: no picture and no hand
    }
}
