using Assistant.Contracts;
using Assistant.Understand.Config;
using Assistant.Understand.Text;

namespace Assistant.Understand.Routing;

/// <param name="From">First word of the phrase (index into the utterance's words).</param>
/// <param name="To">One past its last word.</param>
public sealed record InlineMatch(int From, int To, CommandDef Command, CommandPattern Pattern);

/// <summary>
/// Formatting commands said inside a dictation with no pause (13 Dec 2026): "dear john new line
/// thanks for the update" types, breaks the line, types. The phrases are commands.yaml's
/// <c>inline</c> patterns; one with "type" or "literal" (escape_words) right before it is text,
/// and Block 7 drops the escape word. A phrase must also be valid in the list state at that point,
/// following the list commands before it ("next item" only inside a list), and stand where its
/// <c>inline_at</c> allows. Matching ignores case and the recogniser's punctuation ("New line.").
/// </summary>
public sealed class InlineCommands
{
    private sealed record Phrase(string[] Tokens, CommandDef Command, CommandPattern Pattern);

    private readonly List<Phrase> _phrases;
    private readonly IReadOnlySet<string> _escapeWords;

    public InlineCommands(CommandCatalog commands, UnderstandConfig config)
    {
        _escapeWords = config.EscapeWords;
        _phrases = commands.LiveIn(RouterMode.Normal)
            .SelectMany(c => c.InlinePatterns.Select(p => new Phrase([.. p.Prefix], c, p)))
            .Where(p => p.Tokens.Length > 0)
            .OrderByDescending(p => p.Tokens.Length)
            .ToList();
    }

    /// <summary>True when there is at least one inline phrase.</summary>
    public bool Any => _phrases.Count > 0;

    /// <summary>
    /// The number of words an inline phrase takes starting at word <paramref name="i"/>, or 0.
    /// <paramref name="keys"/> are the words simplified (<see cref="TextNorm.Simplify"/>).
    /// Used by Block 7 to see "type new line": the escape word is dropped and the phrase typed.
    /// </summary>
    public int PhraseAt(IReadOnlyList<string> keys, int i) => Longest(keys, i)?.Words ?? 0;

    /// <summary>The inline commands in <paramref name="words"/>, in order, not overlapping.</summary>
    /// <param name="list">The list state before the first word.</param>
    public IReadOnlyList<InlineMatch> Find(IReadOnlyList<string> words, ListState list)
    {
        if (_phrases.Count == 0 || words.Count == 0) return [];
        var keys = words.Select(TextNorm.Simplify).ToList();

        // Every candidate, longest first at each word, not overlapping.
        var candidates = new List<InlineMatch>();
        for (var i = 0; i < keys.Count;)
        {
            var found = Longest(keys, i);
            var escaped = i > 0 && _escapeWords.Contains(keys[i - 1]);
            if (found is { } f && !escaped)
            {
                candidates.Add(new InlineMatch(i, i + f.Words, f.Phrase.Command, f.Phrase.Pattern));
                i += f.Words;
            }
            else
            {
                i += found?.Words ?? 1; // an escaped phrase is text as a whole
            }
        }
        if (candidates.Count == 0) return [];

        // inline_at end: last words, or right before the next candidate that stays. Checked from the right.
        var kept = new bool[candidates.Count];
        var nextFrom = words.Count;
        for (var k = candidates.Count - 1; k >= 0; k--)
        {
            var c = candidates[k];
            kept[k] = c.Command.InlineAt != InlineAt.End || c.To == nextFrom;
            if (kept[k]) nextFrom = c.From;
        }

        // inline_at start, and the list state, from the left.
        var result = new List<InlineMatch>();
        var prevTo = 0;
        foreach (var (c, k) in candidates.Select((c, k) => (c, k)))
        {
            if (!kept[k]) continue;
            if (c.Command.InlineAt == InlineAt.Start && c.From != prevTo) continue;
            if (!c.Command.IsValidIn(list)) continue;
            result.Add(c);
            prevTo = c.To;
            list = After(c.Command, list);
        }
        return result;
    }

    /// <summary>The list state after a command: list_start starts its list, list_end ends it.</summary>
    public static ListState After(CommandDef command, ListState list) => command.Action switch
    {
        IntentAction.ListStart when command.Args["list_type"]?.GetValue<string>() is { } type
            && ContractEnum.TryParse<ListState>(type, out var started) => started,
        IntentAction.ListEnd => ListState.None,
        _ => list,
    };

    /// <summary>The longest phrase whose tokens are exactly words i, i+1, ... (each word's parts, in order).</summary>
    private (Phrase Phrase, int Words)? Longest(IReadOnlyList<string> keys, int i)
    {
        if (i >= keys.Count || keys[i].Length == 0) return null;
        foreach (var phrase in _phrases)
        {
            if (Covers(keys, i, phrase.Tokens) is int n) return (phrase, n);
        }
        return null;
    }

    /// <summary>How many whole words from i spell exactly <paramref name="tokens"/>, or null.</summary>
    private static int? Covers(IReadOnlyList<string> keys, int i, string[] tokens)
    {
        var t = 0;
        var w = i;
        while (t < tokens.Length && w < keys.Count)
        {
            var parts = keys[w].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return null;
            if (t + parts.Length > tokens.Length) return null;
            for (var p = 0; p < parts.Length; p++)
            {
                if (parts[p] != tokens[t + p]) return null;
            }
            t += parts.Length;
            w++;
        }
        return t == tokens.Length ? w - i : null;
    }
}
