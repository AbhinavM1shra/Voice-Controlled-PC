namespace Assistant.Voice.Tests;

/// <summary>
/// Idea from Opensky (16 Dec 2026): while an utterance is handled, the user taking the physical
/// mouse or keyboard back stops it. Injected input (this app's typing and clicks, eye trackers,
/// on-screen keyboards) never counts.
/// </summary>
public class TakeoverWatchTests
{
    private static (TakeoverWatch Watch, List<string> Fired) Watch(int pixels = 10, Func<bool>? movesCount = null)
    {
        var watch = new TakeoverWatch(pixels, movesCount);
        var fired = new List<string>();
        watch.TookOver += fired.Add;
        return (watch, fired);
    }

    [Fact]
    public void Nothing_counts_while_not_armed()
    {
        var (watch, fired) = Watch();
        watch.OnMouseMove(500, 0, injected: false);
        watch.OnMouseButton(injected: false);
        watch.OnKey(injected: false);
        Assert.Empty(fired);
        Assert.False(watch.Armed);
    }

    [Fact]
    public void Small_drift_is_tolerated_and_a_real_move_fires_once()
    {
        var (watch, fired) = Watch(10);
        using (watch.Arm())
        {
            watch.OnMouseMove(3, 4, injected: false);  // 5 px
            watch.OnMouseMove(-3, -4, injected: false); // back where it was: jitter cancels out
            watch.OnMouseMove(6, 0, injected: false);
            Assert.Empty(fired);
            watch.OnMouseMove(5, 0, injected: false);  // 11 px from the start
            watch.OnMouseMove(50, 0, injected: false);
            watch.OnKey(injected: false);
        }
        Assert.Equal(new[] { "mouse moved" }, fired);
    }

    [Fact]
    public void Injected_input_never_counts()
    {
        var (watch, fired) = Watch(10);
        using (watch.Arm())
        {
            watch.OnMouseMove(800, 600, injected: true);
            watch.OnMouseButton(injected: true);
            watch.OnKey(injected: true);
        }
        Assert.Empty(fired);
    }

    [Fact]
    public void A_click_or_a_key_fires_at_once()
    {
        var (watch, fired) = Watch();
        using (watch.Arm()) watch.OnMouseButton(injected: false);
        using (watch.Arm()) watch.OnKey(injected: false);
        Assert.Equal(new[] { "mouse clicked", "key pressed" }, fired);
    }

    [Fact]
    public void While_the_words_are_worked_out_a_move_or_the_wheel_stops_nothing()
    {
        var acting = false;
        var (watch, fired) = Watch(10, () => acting);
        using (watch.Arm())
        {
            watch.OnMouseMove(900, 0, injected: false);
            watch.OnMouseWheel(injected: false);
            Assert.Empty(fired);
            acting = true;
            watch.OnMouseMove(8, 0, injected: false); // measured from where the mouse was when the action began
            Assert.Empty(fired);
            watch.OnMouseMove(8, 0, injected: false);
        }
        Assert.Equal(new[] { "mouse moved" }, fired);
    }

    [Fact]
    public void While_the_words_are_worked_out_a_click_or_a_key_still_stops_them()
    {
        var (watch, fired) = Watch(10, () => false);
        using (watch.Arm()) watch.OnMouseButton(injected: false);
        using (watch.Arm()) watch.OnKey(injected: false);
        Assert.Equal(new[] { "mouse clicked", "key pressed" }, fired);
    }

    [Fact]
    public void The_wheel_stops_an_action()
    {
        var (watch, fired) = Watch(10, () => true);
        using (watch.Arm())
        {
            watch.OnMouseWheel(injected: true);
            Assert.Empty(fired);
            watch.OnMouseWheel(injected: false);
        }
        Assert.Equal(new[] { "mouse wheel turned" }, fired);
    }

    [Theory]
    [InlineData("mouse moved", "you moved the mouse")]
    [InlineData("mouse clicked", "you clicked")]
    [InlineData("mouse wheel turned", "you scrolled")]
    [InlineData("key pressed", "you pressed a key")]
    public void The_bar_says_what_stopped_it(string what, string said) =>
        Assert.Equal($"Stopped, because {said}. Say it again if you still want it.", BarFeed.StoppedByYou(what));

    [Fact]
    public void Each_arming_starts_from_zero()
    {
        var (watch, fired) = Watch(10);
        using (watch.Arm()) watch.OnMouseMove(8, 0, injected: false);
        using (watch.Arm()) watch.OnMouseMove(8, 0, injected: false); // 8 px this time, not 16
        Assert.Empty(fired);
    }

    [Fact]
    public void Nested_arms_share_one_watch_until_the_last_ends()
    {
        var (watch, fired) = Watch(10);
        var outer = watch.Arm();
        using (watch.Arm()) watch.OnMouseMove(8, 0, injected: false);
        Assert.True(watch.Armed);
        watch.OnMouseMove(8, 0, injected: false); // 16 px since the outer arm
        outer.Dispose();
        outer.Dispose(); // twice is harmless
        Assert.False(watch.Armed);
        Assert.Equal(new[] { "mouse moved" }, fired);
    }

    [Fact]
    public void Busy_count_leaves_once_per_handle()
    {
        var busy = new BusyCount();
        var a = busy.Enter();
        var b = busy.Enter();
        a.Dispose();
        a.Dispose();
        Assert.True(busy.IsBusy);
        b.Dispose();
        Assert.False(busy.IsBusy);
    }

    [Fact]
    public void Options_set_the_takeover_distance_and_early_decode()
    {
        Assert.Equal(100, VoiceOptions.Parse([]).TakeoverPixels);
        Assert.True(VoiceOptions.Parse([]).EarlyDecode);
        Assert.Equal(25, VoiceOptions.Parse(["--takeover-px", "25"]).TakeoverPixels);
        Assert.Equal(0, VoiceOptions.Parse(["--takeover-px", "0"]).TakeoverPixels);
        Assert.False(VoiceOptions.Parse(["--no-early-decode"]).EarlyDecode);
        Assert.Throws<ArgumentException>(() => VoiceOptions.Parse(["--takeover-px", "-1"]));
        Assert.Throws<ArgumentException>(() => VoiceOptions.Parse(["--takeover-px", "lots"]));
    }
}
