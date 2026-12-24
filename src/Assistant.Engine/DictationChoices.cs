using Assistant.Contracts;
using Assistant.Understand;

namespace Assistant.Voice;

/// <summary>
/// How the user wants dictation typed (stage 4 of the new UI, 24 Dec 2026), in place of what data/ says. Nothing is written
/// there: this changes the loaded settings.
/// </summary>
/// <param name="TidyDocuments">Emails, documents and the web, and everything else that data/ calls clean. False: word for word.</param>
/// <param name="TidyEditors">Code editors and terminals, which data/ calls verbatim. True: they are tidied, too.</param>
/// <param name="IndianNumbers">10,00,000 and not 1,000,000.</param>
/// <param name="LearnCorrections">Names the user corrects twice become words of theirs.</param>
public sealed record DictationChoices(bool TidyDocuments, bool TidyEditors, bool IndianNumbers, bool LearnCorrections)
{
    /// <summary>
    /// What is said in a text box is typed, without "dictation mode" (routing.mode_follows_focus). False: only after "dictation mode".
    /// </summary>
    public bool StartsInTextBoxes { get; init; }

    public UnderstandData In(UnderstandData data)
    {
        var styles = data.Config.DictationStyle with { CleanIs = Style(TidyDocuments), VerbatimIs = Style(TidyEditors) };
        return data with
        {
            Config = data.Config with
            {
                DictationStyle = styles, Dictation = data.Config.Dictation with { LearnCorrections = LearnCorrections },
                Routing = data.Config.Routing with { ModeFollowsFocus = StartsInTextBoxes },
            },
            // A terminal's mode also leaves out the full stop and the capital: that stays, however it is typed.
            Formatting = data.Formatting with { IndianGrouping = IndianNumbers, Modes = [.. data.Formatting.Modes.Select(m => m.Style is { } style ? m with { Style = styles.Now(style) } : m)] },
        };

        static DictationStyle Style(bool tidy) => tidy ? DictationStyle.Clean : DictationStyle.Verbatim;
    }
}
