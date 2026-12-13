using VoicePc.Feedback;
using VoicePc.Routing;
using VoicePc.Routing.Grammar;

namespace VoicePc.Bar;

/// <summary>
/// "What can I say" (architecture doc, Layer 9 "Help: lists the commands for the current app and
/// mode, generated from the registry"): the phrases that work in the current mode, grouped, read
/// straight from the grammar so the list never drifts from what is recognised.
/// </summary>
internal static class HelpContent
{
    /// <summary>Command-mode sections, by each command's contract action (commands.yaml <c>action</c>); the rest go under "More".</summary>
    private static readonly (string Title, string[] Actions)[] CommandGroups =
    [
        ("Apps and windows", ["open_app", "switch_app", "close_window", "minimize_window", "maximize_window", "restore_window", "go_back"]),
        ("Click, scroll and move around", ["invoke", "toggle", "expand", "collapse", "focus", "scroll", "click_number", "show_numbers", "press_keys"]),
        ("Edit", ["select", "cut", "copy", "paste", "undo", "redo", "delete", "type_text"]),
    ];

    public static IReadOnlyList<HelpSection> For(PhraseGrammar grammar, RecognitionMode mode, string talkKey, bool pushToTalk)
    {
        var entries = grammar.Entries.Where(e => e.Modes is null || e.Modes.Contains(mode)).ToList();
        var sections = new List<HelpSection>();
        switch (mode)
        {
            case RecognitionMode.Command:
                foreach (var (title, actions) in CommandGroups)
                {
                    AddSection(sections, title, entries.Where(e => e.Target == PhraseTarget.Command && actions.Contains(e.CommandAction)));
                }
                AddSection(sections, "More", entries.Where(e => e.Target == PhraseTarget.Command && !CommandGroups.Any(g => g.Actions.Contains(e.CommandAction))));
                break;
            case RecognitionMode.Dictation:
                AddSection(sections, "Dictation commands: pause before and after each", entries.Where(e => e.Target == PhraseTarget.Dictation));
                AddSection(sections, "Commands that also work while dictating", entries.Where(e => e.Target == PhraseTarget.Command));
                break;
            case RecognitionMode.Spelling:
                sections.Add(new HelpSection("Spelling",
                [
                    new HelpItem("a b c  ·  alpha bravo charlie", "letters, or the NATO alphabet"),
                    new HelpItem("cap <letter>", "a capital letter"),
                    new HelpItem("one two three", "digits"),
                    new HelpItem("dash  ·  dot  ·  at sign  ·  space", "symbols"),
                ]));
                AddSection(sections, "Finish or correct", entries.Where(e => e.Target == PhraseTarget.Dictation));
                break;
            case RecognitionMode.Sleep:
                break;
        }
        AddSection(sections, mode == RecognitionMode.Sleep ? "While asleep" : "Modes and listening", entries.Where(e => e.Target == PhraseTarget.Control));

        var tips = new List<HelpItem>();
        if (pushToTalk)
        {
            tips.Add(new HelpItem($"Hold {talkKey} and speak", "release when you are done"));
            tips.Add(new HelpItem($"Double-tap {talkKey}", "hands-free listening on or off"));
        }
        if (mode is RecognitionMode.Command or RecognitionMode.Dictation)
        {
            tips.Add(new HelpItem("type <words>", "types the words, even if they are a command"));
            tips.Add(new HelpItem("command <words>", "runs the words as a command, even while dictating"));
            tips.Add(new HelpItem("Open Chrome, close Edge", "several commands in one breath run one after another"));
        }
        tips.Add(new HelpItem("stop", "cancels what is running"));
        sections.Add(new HelpSection("Tips", tips));
        return sections;
    }

    private static void AddSection(List<HelpSection> sections, string title, IEnumerable<PhraseEntry> entries)
    {
        var items = entries
            .Select(e => new HelpItem(Phrases(e), e.Description.Length > 0 ? e.Description : e.Action is { } a ? CommandText.Title(a) : null))
            .Where(i => i.Phrase.Length > 0)
            .DistinctBy(i => i.Phrase)
            .ToList();
        if (items.Count > 0)
        {
            sections.Add(new HelpSection(title, items));
        }
    }

    /// <summary>The first two ways to say an entry: "open &lt;app&gt;  ·  launch &lt;app&gt;".</summary>
    private static string Phrases(PhraseEntry entry) =>
        string.Join("  ·  ", entry.Phrases.Select(PhraseDisplay.Format).Where(p => p.Length > 0).Distinct().Take(2));
}
