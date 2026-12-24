using Assistant.Contracts;
using Assistant.Understand;

namespace Assistant.Voice;

/// <summary>
/// The parts the user has turned off on the page Features (24 Dec 2026). Nothing is written to data/: this changes the loaded
/// settings and commands.
/// </summary>
/// <param name="Dictation">False: nothing is typed by voice, however it is asked for.</param>
/// <param name="ListsByVoice">False: "start a numbered list", "bold that" and the like are no commands, and a list that is only spoken stays a sentence.</param>
public sealed record FeatureChoices(bool Dictation = true, bool ListsByVoice = true)
{
    private static readonly IntentAction[] Layout =
        [IntentAction.ListStart, IntentAction.ListNext, IntentAction.ListEnd, IntentAction.Indent, IntentAction.Outdent, IntentAction.Format];

    public UnderstandData In(UnderstandData data)
    {
        // Nothing is typed, so a text box must not begin it either: there, short commands would only be answered with "Dictation is off."
        if (!Dictation) data = data with { Config = data.Config with { Dictation = data.Config.Dictation with { IsOff = true }, Routing = data.Config.Routing with { ModeFollowsFocus = false } } };
        if (!ListsByVoice) data = data with { Commands = data.Commands.Without(c => Layout.Contains(c.Action)), Formatting = data.Formatting with { ListsEnabled = false } };
        return data;
    }
}
