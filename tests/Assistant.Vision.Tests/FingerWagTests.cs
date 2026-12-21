using Assistant.Contracts;
using Assistant.Vision;

namespace Assistant.Vision.Tests;

/// <summary>21 Dec 2026: the index finger wagged scrolls, up with the fingertip up, down with the hand turned over.</summary>
public class FingerWagTests
{
    private static readonly HandsConfig Config = GestureConfig.Default.Hands;
    private static readonly double[] OneFinger = [1.35, 0.65, 0.6, 0.6];

    /// <summary>Frames at 30 a second: a wag of +-amplitude around centre, wagsPerSecond, for ms.</summary>
    private static IEnumerable<(long T, double Angle)> Wag(double centre, double amplitude, double wagsPerSecond, long fromMs, long ms)
    {
        for (long t = fromMs; t < fromMs + ms; t += 33)
        {
            var a = centre + amplitude * Math.Sin(2 * Math.PI * wagsPerSecond * (t - fromMs) / 1000.0);
            a -= 360 * Math.Round(a / 360);
            yield return (t, a);
        }
    }

    private static List<TouchpadAction> Run(IEnumerable<(long T, double Angle)> frames, double[]? ratios = null)
    {
        var wag = new FingerWag(Config);
        return frames.Select(f => wag.Update(ratios ?? OneFinger, f.Angle, f.T)).OfType<TouchpadAction>().ToList();
    }

    [Fact]
    public void Wagging_with_the_fingertip_up_scrolls_up_a_notch_a_stroke()
    {
        // The user's: 3 wags a second, about 50 degrees, centred 65 degrees from up.
        var actions = Run(Wag(-65, 25, 3, 0, 2000));
        Assert.All(actions, a => Assert.Equal(TouchpadAction.ScrollUp, a));
        // 2 s = 12 strokes: the first sets the way, the next wag_turns - 1 only start it.
        Assert.InRange(actions.Count, 6, 9);
    }

    [Fact]
    public void Wagging_with_the_hand_turned_over_scrolls_down_across_the_bottom()
    {
        var actions = Run(Wag(175, 25, 3, 0, 2000));
        Assert.NotEmpty(actions);
        Assert.All(actions, a => Assert.Equal(TouchpadAction.ScrollDown, a));
    }

    [Fact]
    public void A_wag_pointing_sideways_scrolls_neither_way()
    {
        Assert.Empty(Run(Wag(-122, 25, 3, 0, 2000)));
    }

    [Fact]
    public void A_still_finger_small_tremors_and_slow_moves_do_not_wag()
    {
        Assert.Empty(Run(Wag(-60, 5, 6, 0, 3000)));   // tremor
        Assert.Empty(Run(Wag(-60, 40, 0.3, 0, 3000))); // a slow turn there and back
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
        var first = Wag(-65, 25, 3, 0, 1500).Select(f => wag.Update(OneFinger, f.Angle, f.T)).OfType<TouchpadAction>().Count();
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
        Assert.Empty(Wag(-65, 25, 3, 0, 2000).Select(f => off.Update(OneFinger, f.Angle, f.T)).OfType<TouchpadAction>());
        var yaml = GestureConfig.FromUnderstandYaml(File.ReadAllText(Path.Combine(RepoRoot(), "data", "understand.yaml"))).Hands;
        Assert.Equal((Config.Wag, Config.WagMinDeg, Config.WagTurns, Config.WagWindowMs, Config.WagMinRatio, Config.WagUpMaxDeg, Config.WagDownMinDeg),
            (yaml.Wag, yaml.WagMinDeg, yaml.WagTurns, yaml.WagWindowMs, yaml.WagMinRatio, yaml.WagUpMaxDeg, yaml.WagDownMinDeg));
        Assert.Throws<InvalidDataException>(() => (GestureConfig.Default with { Hands = Config with { WagUpMaxDeg = 140 } }).Check());
    }

    [Fact]
    public void The_touchpad_gives_finger_wag_events_and_says_held_back_once()
    {
        var pad = new TouchpadGestures(Config);
        var fired = Wag(-65, 25, 3, 0, 2000).SelectMany(f => pad.Update(OneFinger, (300, 300, 60), f.Angle, null, f.T, (0.4, null), f.Angle)).ToList();
        Assert.Contains(fired, e => e.Gesture == FingerWag.Id && e.Action == TouchpadAction.ScrollUp && e.Outcome == GestureOutcome.Fired);
        Assert.DoesNotContain(fired, e => e.Action == TouchpadAction.ScrollDown);
        var held = new TouchpadGestures(Config);
        var suppressed = Wag(-65, 25, 3, 0, 2000).SelectMany(f => held.Update(OneFinger, (300, 300, 60), f.Angle, GestureSuppressed.UserInput, f.T, (0.4, null), f.Angle))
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
