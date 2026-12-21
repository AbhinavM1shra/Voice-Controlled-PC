using Assistant.Contracts;
using Assistant.Vision;

namespace Assistant.Vision.Tests;

/// <summary>
/// 21 Dec 2026: the index finger wagged scrolls, up with the fingertip up, down with it pointing down. The way is where
/// the finger points at its straightest (bent, both lean toward horizontal).
/// </summary>
public class FingerWagTests
{
    private static readonly HandsConfig Config = GestureConfig.Default.Hands;

    /// <summary>
    /// Frames at 30 a second: a wag of +-amplitude degrees around centre, wagsPerSecond, for ms; the finger straightest
    /// (1.3 +- swing) at the +amplitude end (straightEnd 1) or the -amplitude end (-1).
    /// </summary>
    private static IEnumerable<(long T, double Angle, double Straight)> Wag(double centre, double amplitude, double wagsPerSecond, long fromMs, long ms,
        int straightEnd = 1, double swing = 0.15)
    {
        for (long t = fromMs; t < fromMs + ms; t += 33)
        {
            var phase = Math.Sin(2 * Math.PI * wagsPerSecond * (t - fromMs) / 1000.0);
            var a = centre + amplitude * phase;
            a -= 360 * Math.Round(a / 360);
            yield return (t, a, 1.3 + swing * phase * straightEnd);
        }
    }

    private static List<TouchpadAction> Run(IEnumerable<(long T, double Angle, double Straight)> frames, double[]? ratios = null)
    {
        var wag = new FingerWag(Config);
        return frames.Select(f => wag.Update(ratios ?? [f.Straight, 0.65, 0.6, 0.6], f.Angle, f.T)).OfType<TouchpadAction>().ToList();
    }

    [Fact]
    public void Wagging_with_the_fingertip_up_scrolls_up_a_notch_a_stroke()
    {
        // The user's first recording: 3 wags a second, about 50 degrees, straight at 40 from up, bent at 90.
        var actions = Run(Wag(-65, 25, 3, 0, 2000));
        Assert.All(actions, a => Assert.Equal(TouchpadAction.ScrollUp, a));
        // 2 s = 12 strokes: the first sets the way, the next wag_turns - 1 only start it.
        Assert.InRange(actions.Count, 6, 10);
    }

    [Fact]
    public void Wagging_with_the_fingertip_down_scrolls_down()
    {
        // The live run: straight at 155 from up, bent toward 105.
        var sideways = Run(Wag(-130, 25, 3, 0, 2000, straightEnd: -1));
        Assert.NotEmpty(sideways);
        Assert.All(sideways, a => Assert.Equal(TouchpadAction.ScrollDown, a));
        // Straight down, across the bottom.
        var down = Run(Wag(175, 25, 3, 0, 2000));
        Assert.NotEmpty(down);
        Assert.All(down, a => Assert.Equal(TouchpadAction.ScrollDown, a));
    }

    [Fact]
    public void A_wag_seen_only_as_bending_counts_too()
    {
        // Fingertip down toward the camera: the angle moves 5 degrees, the straightness 1.15-1.45.
        var actions = Run(Wag(-140, 5, 3, 0, 2000, straightEnd: -1));
        Assert.NotEmpty(actions);
        Assert.All(actions, a => Assert.Equal(TouchpadAction.ScrollDown, a));
    }

    [Fact]
    public void A_wag_straight_at_the_horizontal_scrolls_neither_way()
    {
        Assert.Empty(Run(Wag(-110, 20, 3, 0, 2000)));
    }

    [Fact]
    public void A_still_finger_small_tremors_and_slow_moves_do_not_wag()
    {
        Assert.Empty(Run(Wag(-60, 5, 6, 0, 3000, swing: 0.03))); // tremor
        Assert.Empty(Run(Wag(-60, 40, 0.3, 0, 3000)));            // a slow turn there and back
    }

    [Fact]
    public void Turning_the_hand_from_up_to_down_while_wagging_changes_the_way_without_a_wrong_notch()
    {
        var up = Wag(-65, 25, 3, 0, 2000).ToList();
        var turning = Enumerable.Range(0, 30).Select(i => (T: 2000 + i * 33L, Angle: -65 - 3.0 * i, Straight: 1.3)).ToList();
        var down = Wag(-130, 25, 3, 3000, 2000, straightEnd: -1).ToList();
        var wag = new FingerWag(Config);
        var all = up.Concat(turning).Concat(down).Select(f => (f.T, Action: wag.Update([f.Straight, 0.65, 0.6, 0.6], f.Angle, f.T))).Where(x => x.Action is not null).ToList();
        Assert.All(all.Where(x => x.T < 2400), x => Assert.Equal(TouchpadAction.ScrollUp, x.Action));
        Assert.All(all.Where(x => x.T >= 3000), x => Assert.Equal(TouchpadAction.ScrollDown, x.Action));
        Assert.Contains(all, x => x.Action == TouchpadAction.ScrollDown);
    }

    [Fact]
    public void Two_fingers_up_are_no_wag()
    {
        Assert.Empty(Run(Wag(-65, 25, 3, 0, 2000), [1.35, 1.3, 0.6, 0.6]));
    }

    [Fact]
    public void A_short_misread_keeps_the_wag_a_long_gap_ends_it()
    {
        var wag = new FingerWag(Config);
        var first = Wag(-65, 25, 3, 0, 1500).Select(f => wag.Update([f.Straight, 0.65, 0.6, 0.6], f.Angle, f.T)).OfType<TouchpadAction>().Count();
        Assert.True(first > 0);
        Assert.True(wag.Wagging);
        Assert.Null(wag.Update(null, null, 1600));
        Assert.Null(wag.Update(null, null, 2200));
        Assert.False(wag.Wagging);
    }

    [Fact]
    public void Off_does_nothing_and_the_settings_come_from_understand_yaml()
    {
        var off = new FingerWag(Config with { Wag = false });
        Assert.Empty(Wag(-65, 25, 3, 0, 2000).Select(f => off.Update([f.Straight, 0.65, 0.6, 0.6], f.Angle, f.T)).OfType<TouchpadAction>());
        var yaml = GestureConfig.FromUnderstandYaml(File.ReadAllText(Path.Combine(RepoRoot(), "data", "understand.yaml"))).Hands;
        Assert.Equal((Config.Wag, Config.WagMinDeg, Config.WagTurns, Config.WagWindowMs, Config.WagMinRatio, Config.WagMinSwing, Config.WagUpMaxDeg, Config.WagDownMinDeg),
            (yaml.Wag, yaml.WagMinDeg, yaml.WagTurns, yaml.WagWindowMs, yaml.WagMinRatio, yaml.WagMinSwing, yaml.WagUpMaxDeg, yaml.WagDownMinDeg));
        Assert.Throws<InvalidDataException>(() => (GestureConfig.Default with { Hands = Config with { WagUpMaxDeg = 140 } }).Check());
    }

    [Fact]
    public void The_touchpad_gives_finger_wag_events_and_says_held_back_once()
    {
        var pad = new TouchpadGestures(Config);
        var fired = Wag(-65, 25, 3, 0, 2000).SelectMany(f => pad.Update([f.Straight, 0.65, 0.6, 0.6], (300, 300, 60), f.Angle, null, f.T, (0.4, null), f.Angle)).ToList();
        Assert.Contains(fired, e => e.Gesture == FingerWag.Id && e.Action == TouchpadAction.ScrollUp && e.Outcome == GestureOutcome.Fired);
        Assert.DoesNotContain(fired, e => e.Action == TouchpadAction.ScrollDown);
        var held = new TouchpadGestures(Config);
        var suppressed = Wag(-65, 25, 3, 0, 2000).SelectMany(f => held.Update([f.Straight, 0.65, 0.6, 0.6], (300, 300, 60), f.Angle, GestureSuppressed.UserInput, f.T, (0.4, null), f.Angle))
            .Where(e => e.Gesture == FingerWag.Id).ToList();
        Assert.Single(suppressed);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Assistant.slnx"))) dir = dir.Parent;
        return dir!.FullName;
    }
}
