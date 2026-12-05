using Assistant.Contracts;
using Assistant.Understand.Config;
using Assistant.Understand.Text;

namespace Assistant.Understand.Routing;

/// <param name="Start">First token of the match (inclusive).</param>
/// <param name="End">Token after the match (exclusive).</param>
/// <param name="IsFull">The match covers the whole utterance: nothing left over.</param>
public sealed record PhraseMatch(
    CommandDef Command,
    CommandPattern Pattern,
    int Start,
    int End,
    IReadOnlyList<NormToken> SlotTokens,
    bool IsFull)
{
    public string SlotText => string.Join(' ', SlotTokens.Select(t => t.Text));
}

/// <summary>Finds command patterns in a normalised utterance.</summary>
public static class PhraseMatcher
{
    /// <summary>Every place any pattern matches, whole utterance or part of it.</summary>
    public static IReadOnlyList<PhraseMatch> FindAll(
        IReadOnlyList<NormToken> tokens, IEnumerable<CommandDef> commands, IReadOnlySet<string> deicticWords)
    {
        var matches = new List<PhraseMatch>();
        foreach (var command in commands)
        foreach (var pattern in command.Patterns)
        for (var start = 0; start < tokens.Count; start++)
        {
            if (TryMatchAt(tokens, start, pattern, deicticWords, out var end, out var slot))
            {
                matches.Add(new PhraseMatch(command, pattern, start, end, slot, start == 0 && end == tokens.Count));
            }
        }
        return matches;
    }

    /// <summary>
    /// The match the checks are judged on: a whole-utterance match if there is one, preferring
    /// more literal words ("select that" over "select &lt;control&gt;"), then one valid in the
    /// current list state.
    /// </summary>
    public static PhraseMatch? Best(IReadOnlyList<PhraseMatch> matches, ListState listState)
    {
        var pool = matches.Any(m => m.IsFull) ? matches.Where(m => m.IsFull) : matches;
        return pool
            .OrderByDescending(m => m.Pattern.LiteralCount)
            .ThenByDescending(m => m.Command.IsValidIn(listState))
            .ThenByDescending(m => m.End - m.Start)
            .FirstOrDefault();
    }

    private static bool TryMatchAt(
        IReadOnlyList<NormToken> tokens, int start, CommandPattern pattern, IReadOnlySet<string> deictic,
        out int end, out IReadOnlyList<NormToken> slot)
    {
        end = start;
        slot = [];
        if (!LiteralsAt(tokens, start, pattern.Prefix)) return false;
        var slotStart = start + pattern.Prefix.Count;

        switch (pattern.Slot)
        {
            case null:
                end = slotStart;
                return true;

            case SlotKind.This:
                if (slotStart >= tokens.Count || !deictic.Contains(tokens[slotStart].Text)) return false;
                if (!LiteralsAt(tokens, slotStart + 1, pattern.Suffix)) return false;
                slot = [tokens[slotStart]];
                end = slotStart + 1 + pattern.Suffix.Count;
                return true;

            default:
                // Free-text slot: one or more words, as many as possible, then the suffix.
                for (var slotEnd = tokens.Count - pattern.Suffix.Count; slotEnd > slotStart; slotEnd--)
                {
                    if (!LiteralsAt(tokens, slotEnd, pattern.Suffix)) continue;
                    var candidate = tokens.Skip(slotStart).Take(slotEnd - slotStart).ToList();
                    if (pattern.Slot == SlotKind.Number && NumberWords.TryParse(candidate.Select(t => t.Text).ToList()) is null) continue;
                    slot = candidate;
                    end = slotEnd + pattern.Suffix.Count;
                    return true;
                }
                return false;
        }
    }

    private static bool LiteralsAt(IReadOnlyList<NormToken> tokens, int at, IReadOnlyList<string> words)
    {
        if (at + words.Count > tokens.Count) return false;
        for (var i = 0; i < words.Count; i++)
        {
            if (tokens[at + i].Text != words[i]) return false;
        }
        return true;
    }
}
