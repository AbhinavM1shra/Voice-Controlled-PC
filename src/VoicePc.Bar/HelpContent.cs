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
    public sealed record Item(string Phrase, string? Note = null);

    public sealed record Section(string Title, IReadOnlyList<Item> Items);

    private static readonly (string Title, string[] Prefixes)[] CommandGroups =
    [
        ("Apps and windows", ["app.", "window.", "desktop.", "task."]),
        ("Click, scroll and move around", ["element.", "overlay.", "scroll", "nav.", "keys."]),
        ("Edit and search", ["edit.", "search."]),
        ("System", ["volume.", "dark_mode.", "settings.", "help."]),
    ];

    public static IReadOnlyList<Section> For(PhraseGrammar grammar, RecognitionMode mode, string talkKey, bool pushToTalk)
    {
        var entries = grammar.Entries.Where(e => e.Modes is null || e.Modes.Contains(mode)).ToList();
        var sections = new List<Section>();
        switch (mode)
        {
            case RecognitionMode.Command:
                foreach (var (title, prefixes) in CommandGroups)
                {
                    AddSection(sections, title, entries.Where(e => e.Target == PhraseTarget.Command && prefixes.Any(p => e.Id.StartsWith(p, StringComparison.Ordinal))));
                }
                break;
            case RecognitionMode.Dictation:
                AddSection(sections, "Dictation commands: pause before and after each", entries.Where(e => e.Target == PhraseTarget.Dictation));
                AddSection(sections, "Commands that also work while dictating", entries.Where(e => e.Target == PhraseTarget.Command));
                break;
            case RecognitionMode.Spelling:
                sections.Add(new Section("Spelling",
                [
                    new Item("a b c  ·  alpha bravo charlie", "letters, or the NATO alphabet"),
                    new Item("cap <letter>", "a capital letter"),
                    new Item("one two three", "digits"),
                    new Item("dash  ·  dot  ·  at sign  ·  space", "symbols"),
                ]));
                AddSection(sections, "Finish or correct", entries.Where(e => e.Id.StartsWith("spelling.", StringComparison.Ordinal)));
                break;
            case RecognitionMode.Sleep:
                break;
        }
        AddSection(sections, mode == RecognitionMode.Sleep ? "While asleep" : "Modes and listening", entries.Where(e => e.Target == PhraseTarget.Control));

        var tips = new List<Item>();
        if (pushToTalk)
        {
            tips.Add(new Item($"Hold {talkKey} and speak", "release when you are done"));
            tips.Add(new Item($"Double-tap {talkKey}", "hands-free listening on or off"));
        }
        if (mode is RecognitionMode.Command or RecognitionMode.Dictation)
        {
            tips.Add(new Item("type <words>", "types the words, even if they are a command"));
            tips.Add(new Item("command <words>", "runs the words as a command, even while dictating"));
            tips.Add(new Item("Open Chrome, close Edge", "several commands in one breath run one after another"));
        }
        tips.Add(new Item("stop", "cancels what is running"));
        sections.Add(new Section("Tips", tips));
        return sections;
    }

    private static void AddSection(List<Section> sections, string title, IEnumerable<PhraseEntry> entries)
    {
        var items = entries
            .Select(e => new Item(Phrases(e), e.Description.Length > 0 ? e.Description : e.Action is { } a ? CommandText.Title(a) : null))
            .Where(i => i.Phrase.Length > 0)
            .DistinctBy(i => i.Phrase)
            .ToList();
        if (items.Count > 0)
        {
            sections.Add(new Section(title, items));
        }
    }

    /// <summary>The first two ways to say an entry: "open &lt;app&gt;  ·  launch &lt;app&gt;".</summary>
    private static string Phrases(PhraseEntry entry) =>
        string.Join("  ·  ", entry.Phrases.Select(PhraseDisplay.Format).Where(p => p.Length > 0).Distinct().Take(2));
}
