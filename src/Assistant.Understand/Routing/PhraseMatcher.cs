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

    /// <summary>
    /// For an &lt;app&gt; slot whose words are no app name as heard: the app they stand for
    /// (<see cref="AppNames"/>), else null. <see cref="SlotScore"/> says how sure.
    /// </summary>
    public string? SoundsLikeApp { get; init; }

    /// <summary>1 for words matched as heard; the sounds-like score for <see cref="SoundsLikeApp"/> and for a window's title.</summary>
    public double SlotScore { get; init; } = 1.0;
}

/// <summary>Finds command patterns in a normalised utterance.</summary>
public static class PhraseMatcher
{
    /// <summary>Every place any pattern matches, whole utterance or part of it.</summary>
    /// <param name="knownApps">Names an &lt;app&gt; slot may hold (simplified, e.g. "visual studio code"); null: any words.</param>
    /// <param name="soundsLike">
    /// When given (command mode): an &lt;app&gt; slot whose words are no known app as heard may still
    /// hold the one app they sound like (<see cref="PhraseMatch.SoundsLikeApp"/>). Words that are an
    /// app as heard always win.
    /// </param>
    /// <param name="titled">How well words fit the title of something open (<see cref="SlotKind.Window"/>), or null when they fit none.</param>
    public static IReadOnlyList<PhraseMatch> FindAll(
        IReadOnlyList<NormToken> tokens, IEnumerable<CommandDef> commands, IReadOnlySet<string> deicticWords,
        IReadOnlySet<string>? knownApps = null, AppNames? soundsLike = null, Func<CommandPattern, string, double?>? titled = null)
    {
        var matches = new List<PhraseMatch>();
        foreach (var command in commands)
        foreach (var pattern in command.Patterns)
        for (var start = 0; start < tokens.Count; start++)
        {
            if (pattern.Slot == SlotKind.Window)
            {
                if (titled is not null && TitleAt(tokens, start, pattern, titled) is var (last, words, score)) matches.Add(new PhraseMatch(command, pattern, start, last, words, start == 0 && last == tokens.Count) { SlotScore = score });
                continue;
            }
            var exact = TryMatchAt(tokens, start, pattern, deicticWords, knownApps, null, out var end, out var slot, out _);
            if (exact)
            {
                matches.Add(new PhraseMatch(command, pattern, start, end, slot, start == 0 && end == tokens.Count));
            }
            // A sounds-like app only where the words as heard hold no app, or one that leaves words
            // over and the longer run sounds like another ("open visual studio coat": "visual studio"
            // is an app, but all three words sound like "visual studio code").
            if (pattern.Slot == SlotKind.App && knownApps is not null && soundsLike is not null && (!exact || end < tokens.Count)
                && TryMatchAt(tokens, start, pattern, deicticWords, knownApps, soundsLike, out var soundsEnd, out var soundsSlot, out var app)
                && (!exact || soundsEnd > end))
            {
                matches.Add(new PhraseMatch(command, pattern, start, soundsEnd, soundsSlot, start == 0 && soundsEnd == tokens.Count)
                {
                    SoundsLikeApp = app!.Value.App,
                    SlotScore = app.Value.Score,
                });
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

    /// <param name="soundsLike">Null: an &lt;app&gt; slot needs an app name as heard. Otherwise the words must sound like one (<paramref name="app"/>).</param>
    private static bool TryMatchAt(
        IReadOnlyList<NormToken> tokens, int start, CommandPattern pattern, IReadOnlySet<string> deictic,
        IReadOnlySet<string>? knownApps, AppNames? soundsLike, out int end, out IReadOnlyList<NormToken> slot, out (string App, double Score)? app)
    {
        end = start;
        slot = [];
        app = null;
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
                    if (pattern.Slot == SlotKind.Number && NumberWords.TryParseAfter(candidate.Select(t => t.Text).ToList(), pattern.Prefix.Count > 0) is null) continue;
                    // "press send" is no key: it stays "press <control>".
                    if (pattern.Slot == SlotKind.Keys && Commands.KeyNames.Parse(candidate.Select(t => t.Text).ToList()) is null) continue;
                    // "open your heart", "switch to word and make it bold": an app slot holds only an app name.
                    if (pattern.Slot == SlotKind.App && knownApps is not null)
                    {
                        var words = string.Join(' ', candidate.Select(t => t.Text));
                        if (soundsLike is null ? !knownApps.Contains(words) : (app = soundsLike.SoundsLike(words)) is null) continue;
                    }
                    slot = candidate;
                    end = slotEnd + pattern.Suffix.Count;
                    return true;
                }
                return false;
        }
    }

    /// <summary>A &lt;window&gt; slot: as many words as possible that fit a title, then the suffix.</summary>
    private static (int End, IReadOnlyList<NormToken> Slot, double Score)? TitleAt(IReadOnlyList<NormToken> tokens, int start, CommandPattern pattern, Func<CommandPattern, string, double?> titled)
    {
        if (!LiteralsAt(tokens, start, pattern.Prefix)) return null;
        var from = start + pattern.Prefix.Count;
        for (var to = tokens.Count - pattern.Suffix.Count; to > from; to--)
        {
            if (!LiteralsAt(tokens, to, pattern.Suffix)) continue;
            var words = tokens.Skip(from).Take(to - from).ToList();
            if (titled(pattern, string.Join(' ', words.Select(t => t.Text))) is { } score) return (to + pattern.Suffix.Count, words, score);
        }
        return null;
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
