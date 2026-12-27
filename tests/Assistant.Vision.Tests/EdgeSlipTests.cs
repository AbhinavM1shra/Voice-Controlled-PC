using Assistant.Vision;

namespace Assistant.Vision.Tests;

/// <summary>27 Dec 2026, 16:46:38 to 16:46:49: the pointer stood at y = 0, and the head had to come all the way back before it moved.</summary>
public class EdgeSlipTests
{
    private static readonly ScreenArea Screen = new(0, 0, 2880, 1800);

    /// <summary>10 degrees up and down for the screen and a tenth more on each side, as before calibration.</summary>
    private static readonly HeadProfile Profile = HeadProfile.Default(new CalibrationConfig());

    private static (int X, int Y) Point(EdgeSlip slip, double yaw, double pitch, long t)
    {
        var (x, y) = slip.Update(HeadMapper.Absolute(Profile, yaw, pitch, Screen, 0.1), Screen, t);
        return Screen.Clamp(x, y);
    }

    private static (int X, int Y) Hold(EdgeSlip slip, double yaw, double pitch, ref long t, int ms)
    {
        var at = (0, 0);
        for (var end = t + ms; t < end; t += 33) at = Point(slip, yaw, pitch, t);
        return at;
    }

    [Fact]
    public void It_comes_back_from_the_edge_with_the_first_movement_back()
    {
        var slip = new EdgeSlip();
        long t = 0;
        Assert.Equal((1440, 900), Hold(slip, 0, 0, ref t, 500));
        // The user sits differently and looks up: 13 degrees, where 8.3 are the edge.
        Assert.Equal(0, Hold(slip, 0, 13, ref t, 1000).Y);
        Assert.InRange(Hold(slip, 0, 12.5, ref t, 100).Y, 40, 70); // half a degree
        Assert.InRange(Hold(slip, 0, 10, ref t, 100).Y, 300, 340);
        // Without it nothing had moved until 8.3 degrees.
        Assert.Equal(0, Screen.Clamp(0, HeadMapper.Absolute(Profile, 0, 10, Screen, 0.1).Y).Y);
        // "Recenter".
        slip.Reset();
        Assert.Equal((1440, 900), Hold(slip, 0, 0, ref t, 100));
    }

    /// <summary>To another screen or to somebody in the room, and back: the middle is where it was.</summary>
    [Fact]
    public void A_look_away_moves_nothing()
    {
        var slip = new EdgeSlip();
        long t = 0;
        Hold(slip, 0, 0, ref t, 500);
        for (var yaw = 0.0; yaw > -40; yaw -= 4) Hold(slip, yaw, 0, ref t, 33);
        Hold(slip, -40, 0, ref t, 5000);
        Assert.Equal(0, slip.StuckMs(t));
        for (var yaw = -40.0; yaw < 0; yaw += 4) Hold(slip, yaw, 0, ref t, 33);
        Assert.Equal((1440, 900), Hold(slip, 0, 0, ref t, 100));
    }

    /// <summary>The middle never gets lost, and when it can't follow any more it says so.</summary>
    [Fact]
    public void It_goes_along_only_so_far()
    {
        var slip = new EdgeSlip();
        long t = 0;
        Assert.Equal(0, Hold(slip, 0, 14, ref t, 1000).Y); // 5.7 degrees further than the edge is more than 0.3 of the screen
        Assert.InRange(slip.StuckMs(t), 500, 1000);
        Hold(slip, 0, 14, ref t, 3000);
        Assert.True(slip.StuckMs(t) >= 3000);
        Assert.InRange(Hold(slip, 0, 0, ref t, 33).Y, 900, 900 + (int)(EdgeSlip.Most * 1800) + 1);
        Assert.Equal(0, slip.StuckMs(t));
        // The other edge brings it back.
        Hold(slip, 0, -13, ref t, 1000);
        Assert.InRange(Hold(slip, 0, 0, ref t, 33).Y, 900 - (int)(EdgeSlip.Most * 1800), 900);
    }
}
