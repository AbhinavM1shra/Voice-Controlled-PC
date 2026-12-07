using System.Diagnostics;

namespace Assistant.Act.Platform;

/// <summary>Polling helpers (real time).</summary>
public static class Waits
{
    /// <summary>Polls until <paramref name="read"/> gives a non-null value or the timeout passes. Always reads at least once.</summary>
    public static async Task<T?> UntilAsync<T>(Func<T?> read, TimeSpan timeout, TimeSpan poll, CancellationToken cancel) where T : class
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            if (read() is { } value) return value;
            if (clock.Elapsed >= timeout) return null;
            await Task.Delay(Min(poll, timeout - clock.Elapsed), cancel).ConfigureAwait(false);
        }
    }

    /// <summary>Polls until <paramref name="done"/> is true or the timeout passes. Always checks at least once.</summary>
    public static async Task<bool> UntilAsync(Func<bool> done, TimeSpan timeout, TimeSpan poll, CancellationToken cancel)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            if (done()) return true;
            if (clock.Elapsed >= timeout) return false;
            await Task.Delay(Min(poll, timeout - clock.Elapsed), cancel).ConfigureAwait(false);
        }
    }

    /// <summary>The poll interval, or what is left of the timeout if that is shorter (never negative).</summary>
    private static TimeSpan Min(TimeSpan poll, TimeSpan left)
    {
        var delay = poll < left ? poll : left;
        return delay < TimeSpan.Zero ? TimeSpan.Zero : delay;
    }
}
