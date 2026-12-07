using System.Diagnostics;

namespace VoicePc;

/// <summary>
/// The one clock every layer uses: QueryPerformanceCounter time expressed as a <see cref="TimeSpan"/>
/// (100-ns ticks). WASAPI reports each captured packet's time in the same unit on the same counter
/// (IAudioCaptureClient::GetBuffer's qpcPosition), and <see cref="Stopwatch"/> reads that counter on
/// Windows, so key presses, audio samples and later pipeline events can be compared directly.
/// </summary>
public static class MonoClock
{
    /// <summary>Current time on the QPC timeline.</summary>
    public static TimeSpan Now => FromStopwatchTicks(Stopwatch.GetTimestamp());

    /// <summary>Converts a <see cref="Stopwatch.GetTimestamp"/> value to the QPC timeline.</summary>
    public static TimeSpan FromStopwatchTicks(long stopwatchTicks)
    {
        long frequency = Stopwatch.Frequency;
        if (frequency == TimeSpan.TicksPerSecond)
        {
            return new TimeSpan(stopwatchTicks);
        }
        return new TimeSpan((long)((Int128)stopwatchTicks * TimeSpan.TicksPerSecond / frequency));
    }

    /// <summary>Converts a WASAPI qpcPosition (already in 100-ns units) to the QPC timeline.</summary>
    public static TimeSpan FromQpc100ns(long qpcPosition) => new(qpcPosition);
}
