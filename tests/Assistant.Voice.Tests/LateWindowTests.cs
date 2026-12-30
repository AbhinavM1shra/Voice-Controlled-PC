using Assistant.Contracts;

namespace Assistant.Voice.Tests;

/// <summary>29 Dec 2026: the screen is read again until what a plan opened its window for is on it.</summary>
public class LateWindowTests
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(10);

    /// <summary>Screens by their number; what the next step needs is there from <paramref name="from"/> on.</summary>
    private static async Task<(int Screen, int Looks, int Said, TimeSpan Took)> Look(int from, TimeSpan atMost, int stopAfter = int.MaxValue)
    {
        var (now, seen, said) = (TimeSpan.Zero, 0, 0);
        var (screen, looks) = await LateWindow.LookAsync(
            () => new ScreenSnapshot { TMs = 1, SnapshotId = ++seen, FocusedApp = new FocusedApp("WhatsApp.exe", "WhatsApp", "WhatsApp"), FocusedField = null, ListState = ListState.None, Controls = [] },
            screen => screen.SnapshotId >= from ? TimeSpan.Zero : atMost, () => seen >= stopAfter, _ => said++, () => now, wait =>
            {
                now += wait;
                return Task.CompletedTask;
            });
        return (screen.SnapshotId, looks, said, now);
    }

    [Fact]
    public async Task What_is_there_already_is_not_waited_for() => Assert.Equal((1, 1, 0, TimeSpan.Zero), await Look(1, Long));

    [Fact]
    public async Task It_goes_on_with_the_screen_that_has_it() => Assert.Equal((3, 3, 0, TimeSpan.FromMilliseconds(800)), await Look(3, Long));

    [Fact]
    public async Task A_longer_wait_is_said_once()
    {
        var (screen, looks, said, took) = await Look(12, Long);
        Assert.Equal((12, 12, 1, TimeSpan.FromMilliseconds(4400)), (screen, looks, said, took));
        Assert.Equal("Waiting for WhatsApp to finish opening.", BarFeed.StillOpening("WhatsApp"));
    }

    [Fact]
    public async Task It_ends_when_the_time_is_up() => Assert.Equal(Long, (await Look(int.MaxValue, Long)).Took);

    [Fact]
    public async Task It_ends_when_the_plan_is_stopped() => Assert.Equal((4, 4), (await Look(int.MaxValue, Long, stopAfter: 4)) is var (screen, looks, _, _) ? (screen, looks) : default);
}
