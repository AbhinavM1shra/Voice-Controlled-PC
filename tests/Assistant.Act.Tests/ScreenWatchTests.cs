using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>23 Dec 2026: the small picture of the window. Did the click change anything, and has the screen come to rest.</summary>
public class ScreenWatchTests
{
    private static readonly SettleRule Short = new(TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(500));

    /// <summary>A picture in one grey, with the first <paramref name="cells"/> cells in another.</summary>
    private static ScreenThumbnail Picture(byte grey = 200, int cells = 0, byte other = 0)
    {
        var all = new byte[ScreenThumbnail.Across * ScreenThumbnail.Down];
        Array.Fill(all, grey);
        Array.Fill(all, other, 0, cells);
        return new ScreenThumbnail(all);
    }

    private sealed class Pictures(Func<int, ScreenThumbnail?> take) : IWindowPicture
    {
        private int _taken;
        public int Taken => _taken;
        public ScreenThumbnail? Take() => take(Interlocked.Increment(ref _taken));
    }

    // ---- The picture ---------------------------------------------------------------------------

    /// <summary>A white 1280 x 800 window with one black block on it.</summary>
    private static ScreenThumbnail Window(int x = 0, int y = 0, int width = 0, int height = 0)
    {
        const int stride = (1280 * 4) + 16; // rows are not always packed
        var pixels = new byte[stride * 800];
        Array.Fill(pixels, (byte)255);
        for (var row = y; row < y + height; row++) Array.Clear(pixels, (row * stride) + (x * 4), width * 4);
        return ScreenThumbnail.Of(pixels, 1280, 800, stride);
    }

    [Fact]
    public void A_button_that_changed_is_seen_and_a_blinking_caret_is_not()
    {
        Assert.Equal(0, Window().Changed(Window()));
        Assert.False(Window(300, 300, 80, 30).SameAs(Window()));
        Assert.True(Window(300, 300, 1, 18).SameAs(Window()));
    }

    [Fact]
    public void A_spinner_is_a_change_but_not_a_screen_that_moves()
    {
        Assert.False(Window(300, 300, 32, 32).MovedSince(Window()));
        Assert.True(Window(300, 300, 32, 32).Changed(Window()) > 0);
        Assert.True(Window(300, 300, 400, 200).MovedSince(Window()));
    }

    [Fact]
    public void What_is_under_our_own_bar_is_not_compared()
    {
        var before = Window();
        before.Hide(15, 15); // cells are 20 x 20 here
        Assert.True(Window(300, 300, 20, 20).SameAs(before));
        Assert.False(Window(400, 300, 20, 20).SameAs(before));
    }

    [Fact]
    public void A_window_smaller_than_the_grid_can_still_be_pictured()
    {
        var pixels = new byte[30 * 20 * 4];
        Assert.True(ScreenThumbnail.Of(pixels, 30, 20, 30 * 4).SameAs(ScreenThumbnail.Of(pixels, 30, 20, 30 * 4)));
    }

    // ---- Waiting until it is still ---------------------------------------------------------------

    [Fact]
    public async Task A_still_screen_ends_the_wait_early()
    {
        var settled = await new ScreenWatch(new Pictures(_ => Picture())).SettleAsync(Short);
        Assert.Equal(SettleEnd.Still, settled.End);
        Assert.True(settled.Ms >= 100, $"{settled.Ms} ms");
    }

    [Fact]
    public async Task A_screen_that_moves_is_waited_for_until_it_rests()
    {
        var settled = await new ScreenWatch(new Pictures(n => Picture(cells: Math.Min(n, 4) * 100))).SettleAsync(Short with { AtMost = TimeSpan.FromSeconds(5) });
        Assert.Equal(SettleEnd.Still, settled.End);
        Assert.True(settled.Pictures > 4, $"{settled.Pictures} pictures");
    }

    [Fact]
    public async Task A_screen_that_never_rests_is_not_waited_for_longer_than_the_rule_says()
    {
        var settled = await new ScreenWatch(new Pictures(n => Picture((byte)(n % 2 * 200)))).SettleAsync(Short);
        Assert.Equal(SettleEnd.Moving, settled.End);
        Assert.True(settled.Ms >= 499, $"{settled.Ms} ms");
    }

    [Fact]
    public async Task Without_a_picture_the_wait_is_the_one_of_before()
    {
        var settled = await new ScreenWatch(new Pictures(_ => null)).SettleAsync(Short);
        Assert.Equal((SettleEnd.NoPicture, 0), (settled.End, settled.Pictures));
        Assert.True(settled.Ms >= 349, $"{settled.Ms} ms");
    }

    [Fact]
    public async Task Stop_ends_the_wait()
    {
        var pictures = new Pictures(_ => Picture());
        Assert.Equal(SettleEnd.Stopped, (await new ScreenWatch(pictures).SettleAsync(SettleRule.Slow, () => true)).End);
        Assert.Equal(0, pictures.Taken);
    }

    private static ActionResult Result(IntentAction action, ActionStatus status = ActionStatus.Done, bool? verified = null, string? keys = null, int id = 7) => new()
    {
        TMs = 1, IntentId = id, UtteranceId = 1, SnapshotId = 900, Action = action, Target = null, Status = status, Verified = verified,
        Method = ExecMethod.UiAutomation, StateBefore = null, StateAfter = null, Error = null, Sensitive = false,
        Say = keys is null ? null : new SayMessage(SayKeys.KeysPressed, new JsonObject { ["keys"] = keys }), Undo = null, ExecMs = 1, VerifyMs = 0,
    };

    [Fact]
    public void The_wait_follows_what_the_step_did()
    {
        Assert.Same(SettleRule.Quick, SettleRule.For(Result(IntentAction.TypeText), "notepad"));
        Assert.Same(SettleRule.Slow, SettleRule.For(Result(IntentAction.OpenApp), "notepad"));
        Assert.Same(SettleRule.Quick, SettleRule.For(Result(IntentAction.OpenApp, ActionStatus.Already), "notepad"));
        Assert.Same(SettleRule.Usual, SettleRule.For(Result(IntentAction.Invoke), "notepad"));
        Assert.Same(SettleRule.Slow, SettleRule.For(Result(IntentAction.Invoke), "msedge"));
        Assert.Same(SettleRule.Slow, SettleRule.For(Result(IntentAction.PressKeys, keys: "Enter"), "chrome"));
        Assert.Same(SettleRule.Usual, SettleRule.For(Result(IntentAction.PressKeys, keys: "Enter"), "notepad"));
        Assert.Same(SettleRule.Usual, SettleRule.For(Result(IntentAction.PressKeys, keys: "Ctrl+B"), "chrome"));
    }

    // ---- Did the click do anything ---------------------------------------------------------------

    private static async Task<(ActOutcome Outcome, ActContext Context)> Click(FakePlatform fake, Action? onInvoke = null)
    {
        var send = fake.AddControl("Send", "Button", "SendButton");
        send.CanInvoke = true;
        send.OnInvoke = onInvoke;
        var context = fake.Context(Intents.Command(IntentAction.Invoke, target: Intents.Send));
        return (await new InvokeHandler(fake.Platform).ExecuteAsync(context, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)), context);
    }

    [Fact]
    public async Task A_click_whose_effect_is_only_drawn_counts_as_a_change()
    {
        var clicked = false;
        var fake = new FakePlatform { Watch = new ScreenWatch(new Pictures(_ => Picture(cells: clicked ? 3 : 0))) };

        var (outcome, _) = await Click(fake, () => clicked = true);

        Assert.Equal((ActionStatus.Done, true), (outcome.Status, outcome.Verified));
    }

    [Fact]
    public async Task A_click_that_changed_nothing_is_done_and_not_verified()
    {
        var fake = new FakePlatform { Watch = new ScreenWatch(new Pictures(_ => Picture())) };

        var (outcome, context) = await Click(fake);

        Assert.Equal((ActionStatus.Done, false), (outcome.Status, outcome.Verified)); // not a failure
        Assert.Contains(context.Notes, n => n.Contains("nothing changed", StringComparison.Ordinal));
    }

    [Fact]
    public void After_a_click_a_late_change_counts_and_no_change_is_told()
    {
        var now = Picture();
        var watch = new ScreenWatch(new Pictures(_ => now));
        var click = Result(IntentAction.Invoke, verified: false);
        watch.Before(click.IntentId);

        Assert.Equal((click, true), watch.After(click));
        now = Picture(cells: 5); // the page came
        Assert.Equal((click with { Verified = true }, false), watch.After(click));

        var other = Result(IntentAction.Invoke, verified: false, id: 8);
        Assert.Equal((other, false), watch.After(other)); // no picture from before that click: not known, so not claimed
        var failed = Result(IntentAction.Invoke, ActionStatus.Failed, verified: false);
        Assert.Equal((failed, false), watch.After(failed));
    }

    [Fact]
    public async Task Staying_unchanged_ends_as_soon_as_something_changes()
    {
        var watch = new ScreenWatch(new Pictures(n => Picture(cells: n < 4 ? 0 : 5)));
        watch.Before(7);
        Assert.False(await watch.StaysUnchangedAsync(7, TimeSpan.FromSeconds(10)).WaitAsync(TimeSpan.FromSeconds(5)));

        var still = new ScreenWatch(new Pictures(_ => Picture()));
        still.Before(7);
        Assert.True(await still.StaysUnchangedAsync(7, TimeSpan.FromMilliseconds(50)));
        Assert.False(await still.StaysUnchangedAsync(8, TimeSpan.FromMilliseconds(50))); // not known
    }
}
