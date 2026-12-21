using Assistant.Vision;

namespace Assistant.Vision.Tests;

/// <summary>21 Dec 2026: the head pointer gives way to the mouse for mouse_yield_ms after it stops, then points again.</summary>
public class MouseYieldTests
{
    [Fact]
    public void The_head_points_while_nothing_else_moves_the_cursor()
    {
        var y = new MouseYield(1000);
        Assert.False(y.Waiting(0, (100, 100), frozen: false));
        y.Put((100, 100));
        Assert.False(y.Waiting(40, (100, 100), frozen: false));
        y.Put((120, 100));
        Assert.False(y.Waiting(80, (121, 101), frozen: false));
    }

    [Fact]
    public void After_a_move_by_hand_the_head_waits_then_points_again()
    {
        var y = new MouseYield(1000);
        y.Put((100, 100));
        Assert.True(y.Waiting(0, (500, 300), frozen: false));
        Assert.True(y.Waiting(900, (500, 300), frozen: false));
        // The mouse has been still for 1 s: the head takes over again (the bug: it never did).
        Assert.False(y.Waiting(1000, (500, 300), frozen: false));
        Assert.False(y.Waiting(5000, (500, 300), frozen: false));
    }

    [Fact]
    public void A_mouse_that_keeps_moving_keeps_the_head_waiting()
    {
        var y = new MouseYield(1000);
        y.Put((100, 100));
        Assert.True(y.Waiting(0, (200, 100), frozen: false));
        Assert.True(y.Waiting(800, (300, 100), frozen: false));
        Assert.True(y.Waiting(1700, (300, 100), frozen: false));
        Assert.False(y.Waiting(1800, (300, 100), frozen: false));
    }

    [Fact]
    public void Block_10s_move_counts_once_it_is_done()
    {
        var y = new MouseYield(1000);
        y.Put((100, 100));
        Assert.False(y.Waiting(0, (700, 400), frozen: true));
        Assert.True(y.Waiting(500, (700, 400), frozen: false));
        Assert.False(y.Waiting(1500, (700, 400), frozen: false));
    }
}
