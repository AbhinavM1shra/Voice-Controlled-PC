using Assistant.Understand.Commands;
using Assistant.Understand.Config;

namespace Assistant.Understand.Routing;

/// <summary>
/// Block 5's near-command match, for command mode (14 Dec 2026, recorded test of 74 lines): words
/// that match no phrase as heard stand for the one valid phrase they are spelled closest to.
/// Parakeet wrote "he stored the window", "make that world", "we go back" and "open loadpad" for
/// restore window, make that bold, go back and open notepad, and each was dropped. Only the
/// command words were wrong, so comparing the letters (spaces and punctuation left out, Levenshtein
/// similarity) with every phrase finds them, while room talk ("they do", "okay", "and so") stays
/// below the bar.
/// <para>
/// The phrases are every pattern of the live commands with its slot filled in: &lt;app&gt; with each
/// app name, &lt;this&gt; with the deictic words, &lt;keys&gt; with each key that is no modifier.
/// &lt;control&gt; and &lt;number&gt; patterns are left out (controls have their own fuzzy match), and so are
/// the one-word command_mode_only short forms and phrases under four letters: too little to go on.
/// A phrase is taken only if it scores at least <see cref="Thresholds.NearPhraseAccept"/> and leads
/// every phrase of another command (or another app or key) by <see cref="Thresholds.NearPhraseLead"/>
/// (by two thirds of that when the other one is below the bar):
/// two commands that close ("undo", "redo") give no guess.
/// </para>
/// </summary>
public sealed class NearPhrases(IReadOnlySet<string> appNames, IReadOnlySet<string> deicticWords, double accept, double lead)
{
    private const int MinLetters = 4;

    /// <summary>The part of the lead that is needed over a command that is below the bar itself.</summary>
    private const double FarRival = 2.0 / 3;

    private readonly Dictionary<CommandDef, IReadOnlyList<(string Phrase, string Squashed, string Group)>> _phrases = [];

    /// <summary>The phrase <paramref name="heard"/> (normalised words) stands for, its command and score; null when none is close enough and clearly ahead.</summary>
    public (CommandDef Command, string Phrase, double Score)? Find(string heard, IEnumerable<CommandDef> live)
    {
        if (accept <= 0) return null;
        var squashed = Squash(heard);
        if (squashed.Length < MinLetters) return null;

        // The best phrase of each group (one command, or one command with one app or key).
        var groups = new Dictionary<string, (CommandDef Command, string Phrase, double Score)>(StringComparer.Ordinal);
        foreach (var command in live)
        foreach (var (phrase, letters, group) in PhrasesOf(command))
        {
            var score = LevenshteinControlMatcher.Similarity(squashed, letters);
            if (!groups.TryGetValue(group, out var held) || score > held.Score) groups[group] = (command, phrase, score);
        }
        var ranked = groups.Values.OrderByDescending(g => g.Score).Take(2).ToList();
        if (ranked.Count == 0) return null;
        var found = ranked[0];
        var runnerUp = ranked.Count > 1 ? ranked[1].Score : 0;
        // 28 Dec 2026: "paste tag" is "paste that" (0.78), and "paste it again" (0.67) kept it from being taken. One that isn't close enough itself is no
        // rival, so a smaller lead over it will do.
        var needed = runnerUp < accept ? lead * FarRival : lead;
        if (!Score.AtLeast(found.Score, accept) || !Score.AtLeast(found.Score - runnerUp, needed)) return null;
        return (found.Command, found.Phrase, Score.Round(found.Score));
    }

    private IReadOnlyList<(string Phrase, string Squashed, string Group)> PhrasesOf(CommandDef command)
    {
        if (_phrases.TryGetValue(command, out var known)) return known;
        var list = new List<(string, string, string)>();
        if (!command.CommandModeOnly)
        {
            foreach (var pattern in command.Patterns)
            {
                IEnumerable<(string Fill, string Group)> fills = pattern.Slot switch
                {
                    null => [("", command.Id)],
                    SlotKind.This => deicticWords.Select(d => (d, command.Id)),
                    SlotKind.App => appNames.Select(a => (a, $"{command.Id}:{a}")),
                    SlotKind.Keys => KeyNames.SpokenKeys.Select(k => (k, $"{command.Id}:{k}")),
                    _ => [],
                };
                foreach (var (fill, group) in fills)
                {
                    var words = pattern.Prefix.Concat(fill.Length > 0 ? [fill] : []).Concat(pattern.Suffix);
                    var phrase = string.Join(' ', words);
                    var letters = Squash(phrase);
                    if (letters.Length >= MinLetters) list.Add((phrase, letters, group));
                }
            }
        }
        _phrases[command] = list;
        return list;
    }

    private static string Squash(string text) => string.Concat(text.Where(char.IsLetterOrDigit));
}
