using Assistant.Act.Platform.Windows;

namespace Assistant.Act.Tests;

/// <summary>Which window "go back" means (19 Dec 2026).</summary>
public class WindowHistoryTests
{
    private readonly WindowHistory _history = new();
    private long _now;

    /// <summary>A read of the screen: the windows in front-first order, a hidden one as a negative number.</summary>
    private void See(int front, params int[] windows) => See(front, 1_000, windows);

    private void See(int front, long later, int[] windows) =>
        _history.Update([.. windows.Select(w => ((nint)Math.Abs(w), w < 0))], front, _now += later);

    [Fact]
    public void Windows_that_are_only_there_are_not_in_it()
    {
        See(1, 1, 2, 3);
        Assert.Null(_history.Rank(2));
        Assert.Null(_history.Rank(1)); // the one in front is not one to go back to
    }

    [Fact]
    public void The_last_one_in_front_comes_first()
    {
        See(1, 1, 2, 3);
        See(2, 2, 1, 3);
        See(3, 3, 2, 1);
        Assert.Equal((1, 2), (_history.Rank(2), _history.Rank(1)));
        See(2, 2, 3, 1);
        Assert.Equal((1, 2), (_history.Rank(3), _history.Rank(1)));
    }

    [Fact]
    public void A_hidden_window_counts_and_the_one_that_came_up_instead_does_not()
    {
        See(1, 1, 2, 3);
        See(2, 2, 3, -1); // 2 came up only because 1 was hidden
        Assert.Equal(1, _history.Rank(1));
        See(3, 3, 2, -1);
        Assert.Equal(1, _history.Rank(1));
        Assert.Null(_history.Rank(2));
    }

    [Fact]
    public void One_that_came_up_by_chance_counts_after_it_stayed()
    {
        See(1, 1, 2, 3);
        See(2, 2, 3, -1);
        See(3, WindowHistory.StayedMs, [3, 2, -1]);
        Assert.Equal((1, 2), (_history.Rank(2), _history.Rank(1)));
    }

    [Fact]
    public void Showing_the_desktop_puts_the_window_that_was_in_front_first()
    {
        See(2, 2, 1, 3);
        See(9, -1, -2, -3);
        Assert.Equal(1, _history.Rank(2));
    }

    [Fact]
    public void A_window_hidden_before_the_first_read_is_not_known_and_a_closed_one_is_forgotten()
    {
        See(1, 1, 2, -3);
        Assert.Null(_history.Rank(3));
        See(2, 2, 1, -3);
        Assert.Equal(1, _history.Rank(1));
        See(2, 2, -3);
        Assert.Null(_history.Rank(1));
    }
}
