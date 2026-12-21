using Assistant.Contracts;
using Assistant.Vision;

namespace Assistant.Vision.Tests;

/// <summary>21 Dec 2026: the L (index up, thumb out) held, then opened / closed, zooms; only in hands.zoom_apps.</summary>
public class PinchZoomTests
{
    private static readonly HandsConfig Config = GestureConfig.Default.Hands;
    private static readonly double[] IndexOnly = [1.35, 0.65, 0.6, 0.6];

    private static List<TouchpadAction> Run(PinchZoom zoom, double thumbOut, Func<long, double> pinch, long fromMs, long ms) =>
        Enumerable.Range(0, (int)(ms / 33)).Select(i => fromMs + i * 33L)
            .Select(t => zoom.Update(IndexOnly, thumbOut, pinch(t), t)).OfType<TouchpadAction>().ToList();

    [Fact]
    public void Held_then_opened_zooms_in_a_notch_a_step()
    {
        var zoom = new PinchZoom(Config);
        Assert.Empty(Run(zoom, 1.2, _ => 0.8, 0, 800));
        Assert.True(zoom.Armed);
        // Opened from 0.8 to 1.3: 3 steps of 0.15.
        var opened = Run(zoom, 1.2, t => 0.8 + 0.5 * (t - 800) / 600.0, 800, 600);
        Assert.Equal([TouchpadAction.ZoomIn, TouchpadAction.ZoomIn, TouchpadAction.ZoomIn], opened);
    }

    [Fact]
    public void Opening_and_closing_again_and_again_zooms_one_way_only()
    {
        // The user's live run: 1.5 to 0.6 and back, every 1.5 s. Opened first: in, the closing strokes nothing.
        var zoom = new PinchZoom(Config);
        Run(zoom, 1.2, _ => 0.6, 0, 800);
        var pinches = Run(zoom, 1.0, t => 1.05 - 0.45 * Math.Cos(2 * Math.PI * (t - 800) / 1500.0), 800, 6000);
        Assert.True(pinches.Count >= 10);
        Assert.All(pinches, a => Assert.Equal(TouchpadAction.ZoomIn, a));
        // Closed first: out all the way.
        var other = new PinchZoom(Config);
        Run(other, 1.2, _ => 1.5, 0, 800);
        var closing = Run(other, 1.0, t => 1.05 + 0.45 * Math.Cos(2 * Math.PI * (t - 800) / 1500.0), 800, 6000);
        Assert.True(closing.Count >= 10);
        Assert.All(closing, a => Assert.Equal(TouchpadAction.ZoomOut, a));
    }

    [Fact]
    public void Held_still_a_moment_then_closed_zooms_out()
    {
        var zoom = new PinchZoom(Config);
        Run(zoom, 1.2, _ => 0.8, 0, 800);
        Run(zoom, 1.2, t => 0.8 + 0.5 * (t - 800) / 600.0, 800, 600);
        Assert.Empty(Run(zoom, 1.2, _ => 1.3, 1400, 700));
        var closed = Run(zoom, 0.6, t => 1.3 - 1.0 * (t - 2100) / 600.0, 2100, 600);
        Assert.True(closed.Count >= 5);
        Assert.All(closed, a => Assert.Equal(TouchpadAction.ZoomOut, a));
    }

    [Fact]
    public void Not_held_long_enough_or_the_thumb_in_is_no_zoom()
    {
        var quick = new PinchZoom(Config);
        Assert.Empty(Run(quick, 1.2, t => 0.8 + t / 500.0, 0, 600));
        Assert.False(quick.Armed);
        var tucked = new PinchZoom(Config);
        Assert.Empty(Run(tucked, 0.6, t => 0.5 + t / 2000.0, 0, 3000));
        Assert.False(tucked.Busy);
    }

    [Fact]
    public void Closing_on_the_index_finger_bends_it_and_the_zoom_goes_on()
    {
        // The user's second live run: the gap closed, the index reads 1.11-1.18, the hand blurs for a moment.
        var zoom = new PinchZoom(Config);
        Run(zoom, 1.2, _ => 1.35, 0, 800);
        var closing = Enumerable.Range(0, 20).Select(i => 800 + i * 33L)
            .Select(t => zoom.Update([1.13, 0.65, 0.57, 0.72], 0.8, 1.35 - 0.7 * Math.Min(1, (t - 800) / 300.0), t)).OfType<TouchpadAction>().ToList();
        Assert.NotEmpty(closing);
        Assert.All(closing, a => Assert.Equal(TouchpadAction.ZoomOut, a));
        Assert.Null(zoom.Update(null, null, null, 1700));
        Assert.True(zoom.Armed);
    }

    [Fact]
    public void Another_finger_up_ends_it()
    {
        var zoom = new PinchZoom(Config);
        Run(zoom, 1.2, _ => 0.8, 0, 800);
        Assert.True(zoom.Armed);
        for (long t = 800; t < 1200; t += 33) zoom.Update([1.35, 1.3, 0.6, 0.6], 1.2, 0.8, t);
        Assert.False(zoom.Armed);
    }

    [Fact]
    public void While_the_L_is_held_the_finger_does_not_scroll()
    {
        var pad = new TouchpadGestures(Config);
        var events = new List<TouchpadEvent>();
        // The index pointing straight up (it would scroll up), the thumb out: arming, then zooming in.
        for (long t = 0; t < 2000; t += 33)
            events.AddRange(pad.Update(IndexOnly, (300, 300, 60), 0, null, t, (1.2, 0), 0, t < 800 ? 0.8 : 0.8 + (t - 800) / 1000.0));
        Assert.DoesNotContain(events, e => e.Action is TouchpadAction.ScrollUp or TouchpadAction.ScrollDown);
        Assert.Contains(events, e => e.Gesture == PinchZoom.Id && e.Action == TouchpadAction.ZoomIn && e.Outcome == GestureOutcome.Fired);
    }

    [Fact]
    public void Its_intent_is_ctrl_wheel_at_the_pointer()
    {
        var intent = GestureIntents.ForTouchpad(new TouchpadEvent(PinchZoom.Id, TouchpadAction.ZoomIn, 1, GestureOutcome.Fired, null, 900, 0), (640, 480), 5000);
        Assert.Equal(IntentAction.ScrollPoint, intent.Action);
        Assert.Equal("ctrl", (string?)intent.Args["modifier"]);
        Assert.Equal("up", (string?)intent.Args["direction"]);
    }

    [Theory]
    [InlineData("Maps", "Maps", true)]
    [InlineData("chrome", "Google Maps - Google Chrome", true)]
    [InlineData("Photos", "IMG_2041.jpg - Photos", true)]
    [InlineData("msedge", "Wikipedia - Microsoft Edge", false)]
    [InlineData(null, null, false)]
    public void Zoom_only_where_the_list_allows(string? process, string? title, bool allowed) =>
        Assert.Equal(allowed, PinchZoom.Allowed(Config.ZoomApps, process, title));

    [Fact]
    public void Its_settings_come_from_understand_yaml()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "Assistant.slnx"))) dir = dir.Parent;
        var yaml = GestureConfig.FromUnderstandYaml(File.ReadAllText(Path.Combine(dir.FullName, "data", "understand.yaml"))).Hands;
        Assert.Equal((Config.Zoom, Config.ZoomThumbOut, Config.ZoomArmMs, Config.ZoomStep, Config.ZoomPauseMs), (yaml.Zoom, yaml.ZoomThumbOut, yaml.ZoomArmMs, yaml.ZoomStep, yaml.ZoomPauseMs));
        Assert.Equal(Config.ZoomApps, yaml.ZoomApps);
        Assert.Equal((Config.CopyPaste, Config.CopyHoldMs, Config.PasteHoldMs), (yaml.CopyPaste, yaml.CopyHoldMs, yaml.PasteHoldMs));
    }
}
