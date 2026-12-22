using Assistant.Contracts;
using Assistant.Vision;

namespace Assistant.Vision.Tests;

/// <summary>
/// 22 Dec 2026: every gesture held back as "user_input" with nobody at the keyboard. The input watch says why it
/// fired (which key, for how long, how often; the mouse), for the live window. The key was Next Track (0xB0), read as
/// down for good: a key down longer than gesture.stuck_key_ms no longer counts. Made-up times, codes and cursor.
/// </summary>
public class UserInputTests
{
    private const int RightShift = 0xA1, Shift = 0x10, A = 0x41, NextTrack = 0xB0;
    private const int Quiet = 1500;

    /// <summary>Frames every 33 ms from <paramref name="from"/> to <paramref name="to"/> with these codes down, the cursor still.</summary>
    private static void Run(UserInput input, long from, long to, params int[] down)
    {
        for (var t = from; t <= to; t += 33) input.Update(t, down, (100, 100), null, acting: false);
    }

    private static UserInput Watch(int stuckKeyMs = 3000) => new(stuckKeyMs);

    /// <summary>What a hand gesture would be held back for at <paramref name="t"/>, with the settings as shipped.</summary>
    private static bool Blocked(UserInput input, long t) =>
        HandGestures.WhyNot(gesturesOn: true, face: true, GestureConfig.Default.Hands, input.Since(t)) == GestureSuppressed.UserInput;

    [Fact]
    public void Nothing_touched_is_no_input()
    {
        var input = Watch();
        Run(input, 0, 5000);
        Assert.Null(input.Since(5000));
        Assert.Null(input.Why(5000, Quiet));
    }

    [Fact]
    public void A_key_held_down_is_named_with_how_long()
    {
        var input = Watch(60_000);
        Run(input, 0, 990);
        Run(input, 1000, 13000, Shift, RightShift); // Windows reports both; the side is said, once
        input.Update(13000, [Shift, RightShift], (100, 100), null, acting: false);
        Assert.Equal(0, input.Since(13000));
        Assert.Equal("key 0xA1 (Right Shift) down for 12 s", input.Why(13000, Quiet));
    }

    [Fact]
    public void A_key_down_from_the_start_and_one_from_the_apps_own_keys_say_so()
    {
        var input = Watch(60_000);
        Run(input, 0, 5000, 0xE8);
        Assert.Equal("key 0xE8 down for 5 s, since the start", input.Why(5000, Quiet));

        input = Watch(60_000);
        input.Update(0, [], (100, 100), null, acting: false);
        input.Update(33, [0x11, 0xA2], (100, 100), null, acting: true);
        Assert.Null(input.Since(33)); // Block 10's own keys are not the user's
        input.Update(4033, [0x11, 0xA2], (100, 100), null, acting: false);
        Assert.Equal("key 0xA2 (Left Ctrl) down for 4 s, since the app acted", input.Why(4033, Quiet));
    }

    [Fact]
    public void A_key_that_goes_down_and_up_is_counted_over_ten_seconds()
    {
        var input = Watch();
        input.Update(0, [], (100, 100), null, acting: false);
        for (var t = 1000; t <= 20000; t += 1000)
        {
            input.Update(t, [A], (100, 100), null, acting: false);
            input.Update(t + 100, [], (100, 100), null, acting: false);
        }
        input.Update(20500, [], (100, 100), null, acting: false);
        // 11 s to 20 s: ten presses.
        Assert.Equal("key 0x41 (A) pressed 0.4 s ago, 10 times in 10 s", input.Why(20500, Quiet));
        Assert.Null(input.Why(22000, Quiet));
    }

    [Fact]
    public void The_mouse_is_said_too_but_not_the_head_pointers_moves()
    {
        var input = Watch();
        input.Update(0, [], (100, 100), null, acting: false);
        input.Update(33, [], (200, 100), (201, 100), acting: false); // the head pointer put it there
        Assert.Null(input.Since(33));
        input.Update(66, [RightShift], (300, 100), (201, 100), acting: false);
        Assert.Equal("key 0xA1 (Right Shift) down for 1 s; mouse moved 1.0 s ago", input.Why(1066, Quiet));
        Assert.Equal(1000, input.Since(1066));
    }

    [Fact]
    public void Many_keys_down_stay_short()
    {
        var input = Watch(60_000);
        input.Update(0, [], (100, 100), null, acting: false);
        input.Update(33, [0x5B], (100, 100), null, acting: false);
        input.Update(66, [0x5B, A, 0x42, 0x70], (100, 100), null, acting: false);
        Assert.Equal("key 0x5B (Left Windows) down for 3 s; key 0x41 (A) down for 3 s; 2 more down", input.Why(3033, Quiet));
    }

    // ---- A stuck key ---------------------------------------------------------------------------------------

    /// <summary>One frame, the cursor still unless said; the keys found stuck in it.</summary>
    private static IReadOnlyList<int> Frame(UserInput input, long t, int[] down, int x = 100, bool acting = false) =>
        input.Update(t, down, (x, 100), null, acting);

    /// <summary>Next Track down from 1000 ms, and stuck by 4000 (said then).</summary>
    private static UserInput WithStuckKey()
    {
        var input = Watch();
        Frame(input, 0, []);
        for (var t = 1000; t < 4000; t += 100)
        {
            Assert.Empty(Frame(input, t, [NextTrack]));
            Assert.True(Blocked(input, t), $"at {t}");
        }
        Assert.Equal([NextTrack], Frame(input, 4000, [NextTrack]));
        return input;
    }

    [Fact]
    public void A_stuck_key_blocks_for_three_seconds_then_no_more()
    {
        var input = WithStuckKey();
        for (var t = 4000; t < 60000; t += 100)
        {
            if (t > 4000) Assert.Empty(Frame(input, t, [NextTrack])); // said once
            Assert.False(Blocked(input, t), $"at {t}");
            Assert.Null(input.Why(t, Quiet));
        }
    }

    [Fact]
    public void Another_key_still_blocks_beside_a_stuck_one()
    {
        var input = WithStuckKey();
        Frame(input, 5000, [NextTrack, A]);
        Assert.Equal("key 0x41 (A) down for 0 s", input.Why(5000, Quiet));
        Frame(input, 5100, [NextTrack]); // the A up again: last seen down at 5000
        Frame(input, 6499, [NextTrack]);
        Assert.True(Blocked(input, 6499));
        Frame(input, 6500, [NextTrack]);
        Assert.False(Blocked(input, 6500));
    }

    [Fact]
    public void The_mouse_still_blocks_beside_a_stuck_key()
    {
        var input = WithStuckKey();
        Frame(input, 5000, [NextTrack], x: 150);
        Assert.Equal("mouse moved 0.0 s ago", input.Why(5000, Quiet));
        Frame(input, 6499, [NextTrack], x: 150);
        Assert.True(Blocked(input, 6499));
        Frame(input, 6500, [NextTrack], x: 150);
        Assert.False(Blocked(input, 6500));
    }

    [Fact]
    public void A_key_down_at_the_start_follows_the_same_rule()
    {
        var input = Watch();
        for (var t = 500; t < 3500; t += 100)
        {
            Assert.Empty(Frame(input, t, [NextTrack]));
            Assert.True(Blocked(input, t), $"at {t}");
        }
        Assert.Equal([NextTrack], Frame(input, 3500, [NextTrack]));
        Assert.False(Blocked(input, 3500));
    }

    [Fact]
    public void A_stuck_key_released_and_pressed_again_counts_again()
    {
        var input = WithStuckKey();
        Frame(input, 5000, []);
        Assert.False(Blocked(input, 5000)); // the release is not input
        for (var t = 6000; t < 9000; t += 100)
        {
            Frame(input, t, [NextTrack]);
            Assert.True(Blocked(input, t), $"at {t}");
        }
        Assert.Empty(Frame(input, 9000, [NextTrack])); // stuck again, but said already
        Assert.False(Blocked(input, 9000));
    }

    [Fact]
    public void Typing_blocks_for_as_long_as_it_goes_on_and_the_quiet_time_after()
    {
        var input = Watch();
        Frame(input, 0, []);
        for (var t = 1000; t < 20000; t += 200)
        {
            Assert.Empty(Frame(input, t, [A + (t / 200 % 26)])); // a key down 100 ms, then up 100 ms
            Assert.True(Blocked(input, t), $"at {t}");
            Assert.Empty(Frame(input, t + 100, []));
            Assert.True(Blocked(input, t + 100), $"at {t + 100}");
        }
        Assert.True(Blocked(input, 19800 + 1499));
        Assert.False(Blocked(input, 19800 + 1500));
    }

    [Fact]
    public void Typing_with_shift_held_blocks_too()
    {
        var input = Watch();
        Frame(input, 0, []);
        for (var t = 1000; t < 10000; t += 200)
        {
            Frame(input, t, [Shift, 0xA0, A]);
            Frame(input, t + 100, [Shift, 0xA0]);
            Assert.True(Blocked(input, t + 100), $"at {t}");
        }
    }

    [Fact]
    public void A_stuck_shift_is_said_once_by_its_side()
    {
        var input = Watch();
        Frame(input, 0, [Shift, RightShift]);
        Assert.Equal([RightShift], Frame(input, 3000, [Shift, RightShift]));
        Assert.False(Blocked(input, 3000));
    }

    [Fact]
    public void Keys_the_app_holds_while_it_acts_are_neither_input_nor_stuck()
    {
        var input = Watch();
        Frame(input, 0, []);
        for (var t = 1000; t < 6000; t += 100) Assert.Empty(Frame(input, t, [Shift, 0xA0], acting: true)); // Shift+Left, many times
        Assert.Empty(Frame(input, 6000, []));
        Assert.Null(input.Since(6000));
    }

    [Fact]
    public void The_setting_is_three_seconds_and_must_be_more_than_zero()
    {
        Assert.Equal(3000, GestureConfig.Default.StuckKeyMs);
        Assert.Equal(3000, GestureConfig.Load().StuckKeyMs);
        Assert.Equal(1500, GestureConfig.Load().Hands.QuietAfterInputMs);
        Assert.Contains("stuck_key_ms", Assert.Throws<InvalidDataException>(() =>
            GestureConfig.FromUnderstandYaml("gesture:\n  stuck_key_ms: 0\n")).Message);
    }
}
