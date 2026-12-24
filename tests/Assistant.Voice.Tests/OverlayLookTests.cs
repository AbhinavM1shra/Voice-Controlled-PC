using System.Drawing;
using System.Drawing.Imaging;
using Assistant.Vision;

namespace Assistant.Voice.Tests;

/// <summary>Stage 6, step 4: what the lane draws over other apps in the design's look: design/ui-v8/face-and-hands/08 and 09.</summary>
public class OverlayLookTests
{
    private static readonly LaneColors Colors = new(0xFF394EDB, 0xFFBCC3FF, 0xFFFFFFFF);
    private static readonly int Line = Color.FromArgb(0x39, 0x4E, 0xDB).ToArgb(), Halo = Color.FromArgb(0xBC, 0xC3, 0xFF).ToArgb();

    private static Bitmap Draw(Action<Graphics> draw)
    {
        var picture = new Bitmap(320, 220, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(picture);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        draw(g);
        return picture;
    }

    /// <summary>A button at [216,136 64x32]: the halo is [208,128 80x48] and 4 wide, the line [212,132 72x40] and 3 wide.</summary>
    [Fact]
    public void The_line_around_what_the_head_points_at_is_the_designs()
    {
        using var picture = Draw(g => OverlayHost.DrawDesign(g, new RectangleF(216, 136, 64, 32), 1, Colors));
        int[] row = [.. Enumerable.Range(206, 12).Select(x => picture.GetPixel(x, 152).ToArgb())];
        Assert.Equal([0, 0, Halo, Halo, Halo, Halo, Line, Line, Line, 0, 0, 0], row.Select(p => Color.FromArgb(p).A < 20 ? 0 : p));
        Assert.Equal(0, picture.GetPixel(248, 152).A); // the button itself can be read
    }

    /// <summary>A ring of 28 px and 5 wide that fills clockwise: at 234 of 360 degrees the right and the lower side are full, the left one is not.</summary>
    [Fact]
    public void The_ring_for_holding_still_fills_clockwise_from_the_top()
    {
        using var picture = Draw(g => OverlayHost.DrawRing(g, new PointF(248, 112), 234 / 360.0, 1, Colors));
        Assert.Equal(Line, picture.GetPixel(259, 112).ToArgb());
        Assert.Equal(Line, picture.GetPixel(248, 123).ToArgb());
        Assert.Equal(Halo, picture.GetPixel(237, 110).ToArgb());
        Assert.Equal(0, picture.GetPixel(248, 112).A);
        Assert.Equal(0, picture.GetPixel(263, 112).A);
    }
}
