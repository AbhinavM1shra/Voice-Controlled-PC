using Assistant.Contracts;

namespace Assistant.Understand.Assist.V2;

/// <summary>Where a step that goes to a window got it from, when the words do not plainly name it.</summary>
public enum GuessedFrom
{
    /// <summary>No guess: named, or not a step to a window.</summary>
    None,
    /// <summary>The model wrote "the window before".</summary>
    Before,
    /// <summary>The model named an open window itself.</summary>
    Model,
}

/// <summary>
/// "Go back to my emails" says which window; "bring back what i was working on" does not, and the model then names
/// whichever open window sounds like work (19 Dec 2026, goal bench: Visual Studio Code, 3 of 3, reported as done).
/// Only for such a step the model is asked one more word: do the words say what is in the window? If they do not,
/// the window is the one used before, never the model's; if they do and no open window fits, the person is asked.
/// </summary>
public static class WindowGuess
{
    /// <summary>How sure a "yes" must be.</summary>
    public const double Sure = 0.55;

    public const string System = "Someone asks their PC to show them a window. Answer yes when their words say what is in it: an app, a file, a site, or a kind of thing such as messages or photos. Answer no when they only point back at a window from before, or at what they were doing, without saying what it is. One word.";

    public static readonly IReadOnlyList<(string User, string Assistant)> Turns =
    [
        ("go back to the letter", "yes"), ("take me to the window i had a minute ago", "no"),
        ("show me the football scores again", "yes"), ("where is that thing i was doing", "no"),
        ("i need to see my messages", "yes"), ("put it back how it was before", "no"),
        ("let me do some sums", "yes"), ("the other one please", "no"),
    ];

    public static SlmRequest Request(string heard) => new(System, heard, 1, heard, "", [], SlmAsk.NamesWindow) { Turns = Turns };

    public static async Task<IReadOnlyList<SlmToolCall>> SettleAsync(ILanguageAssist assist, IReadOnlyList<SlmToolCall> calls, string heard, ScreenSnapshot? screen, CancellationToken ct)
    {
        if (calls.All(c => c.Guess == GuessedFrom.None)) return calls;
        var named = false;
        try
        {
            var reply = await assist.CompleteAsync(Request(heard), ct).ConfigureAwait(false);
            named = reply is not null && reply.Text.Trim().TrimEnd('.').Equals("yes", StringComparison.OrdinalIgnoreCase) && (reply.Probability ?? 1) >= Sure;
        }
        catch (Exception e) when (e is TimeoutException or HttpRequestException)
        {
            // No answer: as if they had not named it.
        }
        return [.. calls.Select(c => (c.Guess, named) switch
        {
            (GuessedFrom.Before, true) => Hit("short planner: a window was named that is not open, so ask", ShortPlanner.AskWhich(screen)),
            (GuessedFrom.Model, false) => Hit("short planner: no window was named, so the one before", ShortPlanner.BackTo(screen)),
            _ => c,
        })];
    }

    private static SlmToolCall Hit(string rule, SlmToolCall call)
    {
        SlmRepairs.Hit(rule);
        return call;
    }
}
