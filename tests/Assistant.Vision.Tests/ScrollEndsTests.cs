using Assistant.Vision;

namespace Assistant.Vision.Tests;

/// <summary>27 Dec 2026, 15:08:34 to 15:08:54: 199 steps up while the pointer did not move. A resting hand doesn't scroll, and scrolling has an end.</summary>
public class ScrollEndsTests
{
    /// <summary>A hand with its palm there, and the tip of its index finger so far above.</summary>
    private static HandObservation Hand(double x, double y, double tipX, double tipY)
    {
        var points = new float[63];
        void P(int i, double px, double py) => (points[i * 3], points[i * 3 + 1]) = ((float)px, (float)py);
        P(0, x, y + 50);
        P(5, x - 20, y - 40);
        P(9, x, y - 50);
        P(13, x + 15, y - 45);
        P(17, x + 30, y - 35);
        P(8, tipX, tipY);
        return new HandObservation(0.9f, 0.9f, points, new float[63], "None", 0.9f, new float[8], 0.5f, new RotatedRect(0, 0, 1, 1, 0), false);
    }

    /// <summary>A face from 200 to 300, and from 80 to 220 from above.</summary>
    private static FaceObservation Face()
    {
        var points = new float[FaceModel.Landmarks * 3];
        for (var i = 0; i < FaceModel.Landmarks; i++) (points[i * 3], points[i * 3 + 1]) = (200 + i % 101, 80 + i % 141);
        return new FaceObservation(0.99f, points, [], new HeadPose(0, 0, 0), new RotatedRect(0, 0, 1, 1, 0), 1, false);
    }

    private static bool Rests(RestingHand resting, Func<long, HandObservation?> hand, long from, long to, FaceObservation? face = null)
    {
        for (var t = from; t < to; t += 33) resting.Update(hand(t), face, t);
        return resting.Rests;
    }

    [Fact]
    public void A_hand_that_was_there_when_the_camera_opened_rests_until_it_moves()
    {
        var resting = new RestingHand();
        Assert.True(Rests(resting, t => t < 200 ? null : Hand(400, 300, 400, 200), 0, 20_000));
        Assert.Equal("there from the start", resting.Why);
        // It moves: from now on it means something, also where it stays then.
        Assert.False(Rests(resting, _ => Hand(480, 300, 480, 200), 20_000, 21_000));
        Assert.False(Rests(resting, _ => Hand(400, 300, 400, 200), 21_000, 22_000));
        // One that comes later was raised.
        Assert.False(Rests(resting, t => t < 24_000 ? null : Hand(400, 300, 400, 200), 22_000, 25_000));
        // The camera was off meanwhile.
        Assert.True(Rests(resting, _ => Hand(400, 300, 400, 200), 60_000, 62_000));
    }

    [Theory]
    [InlineData(290, 200, true)]  // along the cheek
    [InlineData(306, 226, true)]  // at the chin
    [InlineData(340, 150, false)] // next to the head
    [InlineData(250, 40, false)]  // above it
    public void A_finger_at_the_face_rests(double x, double y, bool rests)
    {
        var resting = new RestingHand();
        Rests(resting, _ => null, 0, 3000, Face());
        Assert.Equal(rests, Rests(resting, _ => Hand(x, y + 120, x, y), 3000, 4000, Face()));
        if (rests) Assert.Equal("at the face", resting.Why);
    }

    private static byte[] Page(int line) => [.. Enumerable.Range(0, 16_000).Select(i => (byte)((i / 160 + line) % 7 == 0 ? 0 : 255))];

    [Fact]
    public void It_ends_when_the_page_no_longer_moves()
    {
        var ends = new ScrollEnds(12_000);
        long t = 0, over = 0;
        for (; t < 10_000 && over == 0; t += 70)
        {
            if (!ends.Step(up: true, t)) over = t;
            // The page is at its top after two seconds. A caret goes on blinking there.
            var page = Page((int)Math.Min(t, 2000) / 70);
            if (t / 500 % 2 == 0) page[5] = page[6] = 128;
            if (t % 350 == 0) ends.Look(page, t);
        }
        Assert.Equal("at its end", ends.Over);
        Assert.InRange(over, 3000, 4200);
        Assert.False(ends.Step(true, t));
        // The finger comes down and up again, or points the other way.
        Assert.True(ends.Step(false, t + 70));
        Assert.True(ends.Step(false, t + 2000));
    }

    [Fact]
    public void It_ends_after_a_while_on_a_page_without_an_end()
    {
        var ends = new ScrollEnds(12_000);
        long t = 0;
        for (; ends.Step(false, t); t += 70) if (t % 350 == 0) ends.Look(Page((int)t / 70), t);
        Assert.Equal("too long", ends.Over);
        Assert.InRange(t, 12_000, 12_200);
    }

    /// <summary>When the window can't be seen, only the time counts.</summary>
    [Fact]
    public void Without_a_picture_it_goes_on()
    {
        var ends = new ScrollEnds(12_000);
        for (var t = 0L; t < 11_000; t += 70)
        {
            Assert.True(ends.Step(false, t));
            ends.Look(null, t);
        }
    }
}
