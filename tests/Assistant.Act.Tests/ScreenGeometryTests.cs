using Assistant.Act.Platform;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>
/// Screen perception, Week 1 (16 Dec 2026): rects lined up across UIA, captures and the numbers
/// overlay; where the numbers go; numbers kept while they are shown.
/// </summary>
public class ScreenGeometryTests
{
    // A 1920x1080 laptop screen at 150% and a 2560x1440 monitor at 100% to its right.
    private static readonly ScreenMonitor Laptop = new([0, 0, 1920, 1080], 1.5);
    private static readonly ScreenMonitor External = new([1920, 0, 2560, 1440], 1.0);
    private static readonly IReadOnlyList<ScreenMonitor> Monitors = [Laptop, External];

    [Theory]
    [InlineData(100, 100, 50, 20, 0)]
    [InlineData(2000, 500, 100, 30, 1)]
    [InlineData(1900, 10, 60, 20, 1)]   // centre (1930, 20) is on the external monitor
    [InlineData(-500, 10, 60, 20, -1)]  // off every monitor
    public void A_rect_belongs_to_the_monitor_holding_its_centre(int x, int y, int w, int h, int expected) =>
        Assert.Equal(expected, ScreenRect.MonitorOf([x, y, w, h], Monitors));

    [Fact]
    public void Clamp_keeps_a_box_inside_the_area()
    {
        Assert.Equal((1880, 1060), ScreenRect.Clamp(1900, 1070, 40, 20, Laptop.Bounds));
        Assert.Equal((0, 0), ScreenRect.Clamp(-10, -5, 40, 20, Laptop.Bounds));
        Assert.Equal((300, 400), ScreenRect.Clamp(300, 400, 40, 20, Laptop.Bounds));
    }

    [Fact]
    public void Image_rects_map_back_to_the_screen_through_origin_and_scale()
    {
        // A window at (200, 100) captured as is: a word at (10, 20, 30, 12) in the image.
        Assert.Equal([210, 120, 30, 12], ScreenRect.FromImage(10, 20, 30, 12, 200, 100));
        // The same window enlarged twice before OCR: image coordinates are halved.
        Assert.Equal([210, 120, 30, 12], ScreenRect.FromImage(20, 40, 60, 24, 200, 100, 2));
        // Fractions round outwards so the word stays covered.
        Assert.Equal([210, 120, 31, 13], ScreenRect.FromImage(20.5, 41, 60, 24, 200, 100, 2));
    }

    [Fact]
    public void Union_covers_every_rect()
    {
        Assert.Equal([10, 5, 110, 45], ScreenRect.Union([[10, 20, 30, 10], [100, 5, 20, 45]])!);
        Assert.Null(ScreenRect.Union([]));
    }

    [Fact]
    public void Only_the_parts_of_a_window_that_show_are_covered()
    {
        // 28 Dec 2026: the bar's window is much bigger than the bar. Here it hangs over the top of the area.
        IReadOnlyList<int> bar = [50, 0, 300, 60];
        Assert.Equal([[110, 30, 180, 12], [110, 42, 180, 12], [110, 54, 180, 6]], ScreenRect.Strips([0, 30, 400, 300], [bar], (x, _) => x is >= 110 and < 290, 12));
        Assert.Equal([[50, 30, 60, 12], [290, 30, 60, 12]], ScreenRect.Strips([0, 30, 400, 12], [bar], (x, _) => x is < 110 or >= 290, 12)); // clear in the middle
        Assert.Empty(ScreenRect.Strips([0, 30, 400, 300], [bar], (_, _) => false, 12));
        Assert.Empty(ScreenRect.Strips([0, 60, 400, 300], [bar], (_, _) => true, 12)); // below it
    }

    [Fact]
    public void Badges_grow_with_the_monitors_scale_and_the_number_of_digits()
    {
        Assert.Equal((16, 18), NumberBadges.Size(7, 1.0));
        Assert.Equal((24, 18), NumberBadges.Size(42, 1.0));
        Assert.Equal((36, 27), NumberBadges.Size(42, 1.5));
    }

    [Fact]
    public void A_badge_sits_inside_the_controls_left_edge_centred_on_its_height()
    {
        var badges = NumberBadges.Place([(5, [300, 200, 120, 40])], Monitors);
        var b = Assert.Single(badges);
        Assert.Equal(new Badge(5, 0, 300, 206, 24, 27), b); // 150%: 24x27, (40 - 27) / 2 = 6 below the top
    }

    [Fact]
    public void A_control_smaller_than_its_badge_gets_the_badge_on_its_top_left()
    {
        var b = Assert.Single(NumberBadges.Place([(12, [2100, 300, 10, 10])], Monitors));
        Assert.Equal(new Badge(12, 1, 2100, 300, 24, 18), b);
    }

    [Fact]
    public void Badges_stay_on_their_monitor_and_off_screen_controls_get_none()
    {
        var badges = NumberBadges.Place(
            [(3, [1910, 1075, 8, 4]), (4, [-300, 10, 50, 20]), (6, [10, 10, 0, 0])], Monitors);
        var b = Assert.Single(badges);
        Assert.Equal(3, b.Number);
        Assert.True(b.X + b.Width <= 1920 && b.Y + b.Height <= 1080);
    }

    private static ControlInfo C(string id, string name, int x, string type = "Button") =>
        new(id, name, type, "", [x, 10, 50, 20], [ControlPattern.Invoke], true);

    private static readonly ControlInfo Window = new("c1", "Document1 - Word", "Window", "", [0, 0, 1000, 800], [ControlPattern.Window], true);

    [Fact]
    public void Shown_numbers_stay_put_when_the_screen_is_read_again_in_another_order()
    {
        IReadOnlyList<ControlInfo> shown = [Window, C("c2", "Bold", 100), C("c3", "Italic", 160), C("c4", "Underline", 220)];
        // The focus moved: the same controls come back nearest-first in another order.
        IReadOnlyList<ControlInfo> fresh = [Window with { Id = "c1" }, C("c2", "Underline", 220), C("c3", "Bold", 100), C("c4", "Italic", 160)];
        var kept = Numbering.Keep(fresh, shown);
        Assert.Equal(["c1", "c2", "c3", "c4"], kept.Select(c => c.Id));
        Assert.Equal(["Document1 - Word", "Bold", "Italic", "Underline"], kept.Select(c => c.Name));
    }

    [Fact]
    public void New_controls_get_the_next_free_numbers_and_gone_ones_leave_a_gap()
    {
        IReadOnlyList<ControlInfo> shown = [Window, C("c2", "Bold", 100), C("c3", "Italic", 160), C("c4", "Underline", 220)];
        IReadOnlyList<ControlInfo> fresh = [Window, C("c2", "Strikethrough", 280), C("c3", "Bold", 100), C("c4", "Underline", 220)];
        var kept = Numbering.Keep(fresh, shown);
        Assert.Equal(["c1:Document1 - Word", "c2:Bold", "c4:Underline", "c5:Strikethrough"], kept.Select(c => $"{c.Id}:{c.Name}"));
    }

    [Fact]
    public void A_control_that_moved_counts_as_new()
    {
        IReadOnlyList<ControlInfo> shown = [Window, C("c2", "Bold", 100)];
        IReadOnlyList<ControlInfo> fresh = [Window, C("c2", "Bold", 400)];
        Assert.Equal(["c1", "c3"], Numbering.Keep(fresh, shown).Select(c => c.Id));
    }

    [Fact]
    public void Two_identical_controls_keep_one_number_each()
    {
        IReadOnlyList<ControlInfo> shown = [Window, C("c2", "Reply", 100)];
        IReadOnlyList<ControlInfo> fresh = [Window, C("c2", "Reply", 100), C("c3", "Reply", 100)];
        Assert.Equal(["c1", "c2", "c3"], Numbering.Keep(fresh, shown).Select(c => c.Id));
    }

    [Fact]
    public void Nothing_shown_leaves_the_fresh_numbering_alone()
    {
        IReadOnlyList<ControlInfo> fresh = [Window, C("c2", "Bold", 100)];
        Assert.Same(fresh, Numbering.Keep(fresh, []));
    }

    // ---- The design's look (stage 6 of the new UI, 24 Dec 2026) ----------------------------------------------------

    /// <summary>design/ui-v8/commands/12: buttons of 64 x 32 and their labels.</summary>
    [Fact]
    public void In_the_design_a_label_hangs_in_the_middle_under_its_button()
    {
        var one = new ScreenMonitor([0, 0, 1440, 900], 1);
        var badges = NumberBadges.PlaceAsDesigned([.. Enumerable.Range(0, 7).Select(i => (i + 1, (IReadOnlyList<int>)[136 + 80 * i, 136, 64, 32]))], [one]);
        Assert.Equal([.. Enumerable.Range(0, 7).Select(i => (157 + 80 * i, 162))], badges.Select(b => (b.X, b.Y)));
        Assert.All(badges, b => Assert.Equal((21, 22), (b.Width, b.Height)));
        Assert.Equal((43, 33), NumberBadges.DesignSize(42, 1.5));
    }

    [Fact]
    public void It_never_covers_another_control_or_label()
    {
        var one = new ScreenMonitor([0, 0, 1440, 900], 1);
        // A menu: rows under each other, in a list that has a number, too. And a button at the lower edge of the screen.
        (int, IReadOnlyList<int>)[] numbers = [(1, [100, 100, 240, 144]), .. Enumerable.Range(0, 6).Select(i => (i + 2, (IReadOnlyList<int>)[100, 100 + 24 * i, 240, 24])), (9, [600, 870, 80, 30])];
        var badges = NumberBadges.PlaceAsDesigned(numbers, [one]);
        Assert.Equal(numbers.Length, badges.Count);
        Assert.All(badges.Where(b => b.Number is > 1 and < 9), b => Assert.Equal(100, b.X)); // all of a list at the same place
        foreach (var b in badges.Where(b => b.Number > 1))
        {
            Assert.True(b.Y + b.Height <= 900);
            // Of the rows only its own.
            Assert.DoesNotContain(numbers, n => n.Item1 > 1 && n.Item1 != b.Number && b.X < n.Item2[0] + n.Item2[2] && n.Item2[0] < b.X + b.Width && b.Y < n.Item2[1] + n.Item2[3] && n.Item2[1] < b.Y + b.Height);
        }
    }

    [Fact]
    public void A_label_is_drawn_in_the_colours_it_gets()
    {
        using var overlay = new Assistant.Act.Platform.Windows.NumberOverlay();
        var look = new Assistant.Act.Platform.Windows.NumbersLook(System.Drawing.Color.FromArgb(255, 57, 78, 219), System.Drawing.Color.White);
        using var picture = overlay.Picture([(8, [100, 40, 64, 32])], 300, 120, look);
        // The label is at [121, 66 21 x 22]: its middle row at the left is the fill, somewhere in it is the number, and beside it nothing.
        Assert.Equal(look.Fill.ToArgb(), picture.GetPixel(125, 77).ToArgb());
        Assert.Contains(Enumerable.Range(126, 12), x => Enumerable.Range(70, 14).Any(y => picture.GetPixel(x, y).GetBrightness() > 0.95));
        Assert.Equal(0, picture.GetPixel(60, 77).A);
        Assert.Equal(0, picture.GetPixel(121, 50).A);
    }
}
