using Assistant.Contracts;
using Assistant.Understand.Config;

namespace Assistant.Understand.Commands;

/// <summary>
/// Hotwords for Block 4 (the diagram's Block 12 -> Block 4 arrow), from commands.yaml: the literal
/// runs of the patterns live in the mode, the way the partner's Block 4 builds its own ("switch to
/// &lt;app&gt;" gives "switch to"; "new line" stays whole). Command mode keeps runs of two words or
/// more and whole one-word patterns ("undo"); dictation mode keeps only runs of two words or more,
/// so prose is not pulled towards "open" or "click". One-word runs cut from a longer pattern
/// ("click") are never kept. Lowercase; Block 4 adds the capitalised forms.
/// </summary>
public static class CommandPhrases
{
    /// <summary>
    /// A control name that reads like text, not a label: it has a sentence end (a full stop,
    /// question or exclamation mark after a letter, then a space or the end). 15 Dec 2026 live run:
    /// Notepad names an unsaved tab after its first line ("Mm-hmm.. Modified."), so a stray
    /// "Mm-hmm." typed there became a hotword, and every unclear sound after it was decoded as
    /// "Mm-hmm." and typed. Chat messages and document previews read like this too. Labels such as
    /// "Save As...", "notes.txt" or "Version 2.5" do not.
    /// </summary>
    public static bool ReadsLikeText(string name)
    {
        for (var i = 1; i < name.Length; i++)
        {
            if (name[i] is '.' or '?' or '!' && char.IsLetter(name[i - 1]) && (i + 1 == name.Length || name[i + 1] is ' ' or '.'))
            {
                if (name[i] == '.' && i + 1 < name.Length && name[i + 1] == '.' && (i + 2 == name.Length || name[i + 2] == '.')) continue; // "Save As..."
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// 29 Dec 2026: what long commands are made of and commands.yaml does not have, and names that were misheard in them. "Search for"
    /// was heard as "such for", "lofi" as "loafy".
    /// </summary>
    public static IReadOnlyList<string> AlsoSaid { get; } =
    [
        "search for", "and search for", "then search for", "go to YouTube", "search YouTube for", "and type", "and play", "then play", "and press enter", "and open", "and close", "and go to", "in a new tab", "open a new tab", "on YouTube",
        "the first video", "the second video", "the first result", "the first link", "play some", "lofi", "lofi music", "lofi beats", "lofi hip hop", "full screen", "sort by price", "night light", "Gmail", "WhatsApp", "open WhatsApp", "Notepad", "open Notepad",
        "Netflix", "Spotify", "Amazon", "Wikipedia", "GitHub", "write an email to", "send a message to", "reply saying",
    ];

    public static IReadOnlyList<string> Hotwords(CommandCatalog catalog, Mode mode)
    {
        var routerMode = mode switch
        {
            Mode.Sleep => RouterMode.Sleep,
            Mode.Spelling => RouterMode.Spelling,
            _ => RouterMode.Normal,
        };
        var minWords = mode == Mode.Dictation ? 2 : 1;
        var phrases = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        // Short forms ("click that") are not commands while dictating, so not hotwords then either.
        foreach (var pattern in catalog.LiveIn(routerMode).Where(c => !c.Hidden && (mode != Mode.Dictation || !c.CommandModeOnly)).SelectMany(c => c.Patterns))
        {
            foreach (var run in new[] { pattern.Prefix, pattern.Suffix })
            {
                var words = run.Where(w => !w.All(char.IsAsciiDigit)).ToList();
                var wholeOneWord = pattern.Slot is null && words.Count == 1;
                if (words.Count >= Math.Max(2, minWords) || (wholeOneWord && minWords == 1))
                {
                    var phrase = string.Join(' ', words);
                    if (seen.Add(phrase)) phrases.Add(phrase);
                }
            }
        }
        if (mode == Mode.Command) phrases.AddRange(AlsoSaid.Where(p => seen.Add(p)));
        return phrases;
    }
}
