using System.Text.Json.Nodes;
using Assistant.Contracts;
using Assistant.Understand.Assist;

namespace Assistant.Voice;

/// <summary>
/// Why nothing came of words that were heard clearly, when it is something else than "that is not a command" (28 Dec 2026: "yes" said after its question was
/// over, a button that is not on the screen, and a window that doesn't answer were all told as no command, or in the list as that). In words that hold
/// whatever the user did.
/// </summary>
internal static class NothingDone
{
    internal enum Reason
    {
        /// <summary>The app in front doesn't answer, so nobody knows what is in its window.</summary>
        WindowNotRead,

        /// <summary>"Yes" or "no", and nothing was asked.</summary>
        NoQuestion,

        /// <summary>What the words name is not on the screen.</summary>
        NotOnScreen,

        /// <summary>A command, and not one for the place where the user is.</summary>
        NotHere,

        /// <summary>The model gave no steps that can be used.</summary>
        NoSteps,

        /// <summary>The model didn't answer in time.</summary>
        NoAnswer,

        /// <summary>Asking the model failed.</summary>
        WentWrong,
    }

    /// <summary>The reason for one intent; null: there is a command, or nothing better to say than that it is none.</summary>
    /// <param name="answers">The words are a yes or a no, and no question is open.</param>
    /// <param name="windowRead">False: the app in front did not answer when the screen was read.</param>
    public static Reason? Of(Intent intent, bool answers, bool windowRead)
    {
        if (intent.Kind != IntentKind.None || Arg(intent, "reason") is not { } reason) return null;
        if (intent.Args[SlmEscalation.ThinkOfferedArg] is not null) return null; // that is said with its offer
        var kind = Arg(intent, SlmEscalation.RejectedKindArg);
        Reason? why = reason switch
        {
            "no_match" or "not_said_alone" or SlmEscalation.ReasonNotACommand when answers => Reason.NoQuestion,
            "no_control_match" => Reason.NotOnScreen,
            "not_valid_in_state" => Reason.NotHere,
            SlmEscalation.ReasonInvalid when kind is SlmEscalation.RejectedKind.NotOnScreen or SlmEscalation.RejectedKind.FoundNothing => Reason.NotOnScreen,
            SlmEscalation.ReasonInvalid => Reason.NoSteps,
            SlmEscalation.ReasonUnavailable when kind == SlmEscalation.RejectedKind.Error => Reason.WentWrong,
            SlmEscalation.ReasonUnavailable => Reason.NoAnswer,
            _ => null,
        };
        // What was looked for may be there all the same.
        return !windowRead && (why is Reason.NotOnScreen or Reason.NoSteps or Reason.NotHere || why is null && reason is "no_match" or SlmEscalation.ReasonNotACommand) ? Reason.WindowNotRead : why;
    }

    /// <summary>The two lines of the bar. The first one also stands in the list of what was heard.</summary>
    /// <param name="heard">Empty: it is not to be shown.</param>
    public static (string Words, string Why) Say(Reason reason, string heard)
    {
        heard = heard.Trim().TrimEnd('.', ',', ' ');
        var said = heard.Length == 0 ? "" : $"Heard “{BarFeed.Shorten(heard)}”. ";
        return reason switch
        {
            Reason.WindowNotRead => ("The window in front doesn’t answer", $"{said}Say it again in a moment"),
            Reason.NoQuestion => ("No question is open right now", heard.Length == 0 ? "Nothing was done" : $"So “{BarFeed.Shorten(heard)}” did nothing"),
            Reason.NotOnScreen => ("Couldn’t find that on the screen", $"{said}Try “show numbers”"),
            Reason.NotHere => ("That can’t be done here", $"{said}Nothing was done"),
            Reason.NoSteps => ("Couldn’t work out the steps for that", $"{said}Try saying it another way"),
            Reason.NoAnswer => ("The language model didn’t answer in time", $"{said}Say it again"),
            _ => ("Something went wrong working that out", $"{said}Say it again"),
        };
    }

    private static string? Arg(Intent intent, string name) => intent.Args[name] is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;
}
