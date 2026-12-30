using Assistant.Contracts;

namespace Assistant.Voice;

/// <summary>
/// 29 Dec 2026: a window that a plan opened may be there long before what it was opened for (SlmEscalation.StillToCome):
/// Outlook and WhatsApp draw their lists seconds after their window. The screen is read again until the next step can go on,
/// the time is up, or the plan is stopped.
/// </summary>
public static class LateWindow
{
    /// <summary>How long between two looks.</summary>
    public static readonly TimeSpan LookAgain = TimeSpan.FromMilliseconds(400);

    /// <summary>After how long the bar says what is waited for.</summary>
    public static readonly TimeSpan SayWaiting = TimeSpan.FromMilliseconds(1200);

    /// <param name="look">Reads the screen.</param>
    /// <param name="stillToCome">How long to wait at most, from the first look on, for a screen that looks like this one; zero when the next step can go on.</param>
    /// <param name="waiting">Called once, when it takes longer than <see cref="SayWaiting"/>.</param>
    /// <param name="since">The time since the first look.</param>
    /// <returns>The screen as it was last seen, and how often it was read.</returns>
    public static async Task<(ScreenSnapshot Screen, int Looks)> LookAsync(Func<ScreenSnapshot> look, Func<ScreenSnapshot, TimeSpan> stillToCome,
        Func<bool> stopped, Action<ScreenSnapshot> waiting, Func<TimeSpan> since, Func<TimeSpan, Task> wait)
    {
        var (screen, looks, said) = (look(), 1, false);
        while (!stopped() && since() < stillToCome(screen))
        {
            if (!said && since() > SayWaiting)
            {
                said = true;
                waiting(screen);
            }
            await wait(LookAgain).ConfigureAwait(false);
            screen = look();
            looks++;
        }
        return (screen, looks);
    }
}
