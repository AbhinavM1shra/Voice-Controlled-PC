using Assistant.Contracts;
using Assistant.Understand.Text;

namespace Assistant.Understand.Dictation.Formatting;

/// <summary>A spoken list found in one utterance.</summary>
/// <param name="LeadEnd">Words [0, LeadEnd) come before the list ("I need three things").</param>
/// <param name="Items">Each item: the enumerator's word range and the item's word range (To exclusive).</param>
/// <param name="FirstNumber">The first enumerator's value (1 for a new list; the next item's number when continuing one).</param>
/// <param name="Score">The evidence that it is a list (see <see cref="ImplicitLists"/>).</param>
/// <param name="Signals">Which signals scored, for the log.</param>
public sealed record SpokenList(int LeadEnd, IReadOnlyList<SpokenListItem> Items, int FirstNumber, int Score, IReadOnlyList<string> Signals);

public sealed record SpokenListItem(int EnumFrom, int EnumTo, int From, int To, int Number);

/// <summary>
/// Implicit lists (12 Dec 2026): "I need three things one milk two eggs three bread" said with
/// pauses becomes a numbered list without "start numbered list". Several signals must agree:
/// <list type="bullet">
/// <item>Required: enumerators in order from the start value (one, two, three / first, second /
/// number one, number two / 1, 2), each with words after it, in a field that takes several lines.</item>
/// <item>+3 a pause (lists.pause_ms) or punctuation before every enumerator after the first; -2 for each one without.</item>
/// <item>+1 the first enumerator starts the utterance or follows a pause; -3 when it sits mid-phrase.</item>
/// <item>+3 a cue before the list ("the following", "three things", "I need", a colon).</item>
/// <item>+2 the count in the cue matches the items ("three things", three items).</item>
/// <item>+2 every item is short (12 words or fewer); -3 when one runs past 20 words (prose).</item>
/// <item>+1 three or more items; -2 with only two items and no cue.</item>
/// <item>+2 the text before the caret is already a list.</item>
/// </list>
/// At lists.min_score (6) or more it is a list. Enumerators that read as prose are never
/// enumerators: "one of", "first of all", "no one", "the first".
/// </summary>
public static class ImplicitLists
{
    private static readonly HashSet<string> NotBefore = ["no", "the", "this", "that", "which", "every", "each", "any", "some", "a", "an", "only", "very", "my", "your", "our", "their", "his", "her", "its"];
    private static readonly HashSet<string> NotAfter = ["of", "another", "by", "or", "and", "more", "time", "thing", "thought", "hand", "guess", "nature", "place"];
    private static readonly HashSet<string> Labels = ["number", "item", "point", "step"];

    private enum Family { Cardinal, Ordinal, Labelled, Digits }

    private sealed record Enumerator(int From, int To, int Value, Family Family);

    /// <summary>Whether a list could make sense in this field: several lines, not a terminal, a password or a search box.</summary>
    public static bool FieldTakesLists(ScreenSnapshot screen, FormattingRules rules)
    {
        if (screen.FocusedField is not { } field) return false;
        if (field.IsPassword || field.Kind is FieldKind.Terminal) return false;
        var nameWords = TextNorm.Parts(field.Name);
        return !nameWords.Any(rules.SingleLineFields.Contains);
    }

    /// <param name="words">The utterance's words with timings.</param>
    /// <param name="startNumber">1 for a new list; the next item's number to continue one.</param>
    /// <param name="textBefore">Text before the caret, if known.</param>
    /// <param name="utteranceStarts">Word indices where an utterance began (a list spread over two utterances): always a boundary.</param>
    public static SpokenList? Detect(IReadOnlyList<WordInfo> words, FormattingRules rules, int startNumber = 1, string? textBefore = null, bool continuing = false,
        IReadOnlySet<int>? utteranceStarts = null)
    {
        bool Boundary(IReadOnlyList<WordInfo> w, int k, FormattingRules r) => utteranceStarts?.Contains(k) == true || IsBoundary(w, k, r);
        if (!rules.Enabled || !rules.ListsEnabled || words.Count < 2) return null;
        var keys = words.Select(w => TextNorm.Simplify(w.W)).ToList();

        // The best run of enumerators: start, start+1, ... in one family, each followed by words.
        List<Enumerator>? best = null;
        for (var k = 0; k < keys.Count; k++)
        {
            if (At(keys, k) is not { } first || first.Value != startNumber) continue;
            if (!continuing && !Plausible(keys, first)) continue;
            var run = new List<Enumerator> { first };
            var from = first.To + 1; // at least one word of item before the next enumerator
            while (true)
            {
                Enumerator? next = null;
                for (var q = from; q < keys.Count; q++)
                {
                    if (At(keys, q) is { } e && e.Value == run[^1].Value + 1 && Same(e.Family, run[0].Family) && Plausible(keys, e) && Boundary(words, q, rules))
                    {
                        next = e;
                        break;
                    }
                }
                if (next is null) break;
                run.Add(next);
                from = next.To + 1;
            }
            if (run[^1].To >= keys.Count) continue; // last item empty
            if ((run.Count >= 2 || continuing) && (best is null || run.Count > best.Count)) best = run;
        }
        if (best is null) return null;

        var items = new List<SpokenListItem>();
        for (var n = 0; n < best.Count; n++)
        {
            var to = n + 1 < best.Count ? best[n + 1].From : keys.Count;
            items.Add(new SpokenListItem(best[n].From, best[n].To, best[n].To, to, best[n].Value));
        }
        if (items.Any(it => it.To <= it.From)) return null;

        var signals = new List<string>();
        var score = 0;
        var leadEnd = best[0].From;

        var pausesMissing = best.Skip(1).Count(e => !Boundary(words, e.From, rules));
        if (best.Count > 1)
        {
            if (pausesMissing == 0) { score += 3; signals.Add("pauses"); }
            else { score -= 2 * pausesMissing; signals.Add($"no_pause x{pausesMissing}"); }
        }
        if (leadEnd == 0 || Boundary(words, leadEnd, rules)) { score += 1; signals.Add("first_at_boundary"); }
        else { score -= 3; signals.Add("first_mid_phrase"); }

        var lead = keys.Take(leadEnd).ToList();
        var leadText = string.Join(' ', lead);
        var cue = rules.ListCues.Any(c => ContainsPhrase(lead, c)) || (leadEnd > 0 && words[leadEnd - 1].W.TrimEnd().EndsWith(':'));
        if (cue) { score += 3; signals.Add("cue"); }
        var announced = lead.Select(w => NumberWords.SmallValue(w)).LastOrDefault(v => v is >= 2 and <= 20);
        if (announced is int count && count == items.Count) { score += 2; signals.Add("count_matches"); }

        var lengths = items.Select(it => it.To - it.From).ToList();
        if (lengths.All(l => l <= 12)) { score += 2; signals.Add("short_items"); }
        if (lengths.Any(l => l > 20)) { score -= 3; signals.Add("long_items"); }
        if (items.Count >= 3) { score += 1; signals.Add("three_or_more"); }
        else if (!cue && !continuing) { score -= 2; signals.Add("two_items_no_cue"); }

        if (textBefore is { Length: > 0 } before && LooksLikeList(before)) { score += 2; signals.Add("list_before_caret"); }
        if (continuing) { score += 3; signals.Add("continues_list"); }
        if (utteranceStarts is { Count: > 0 } && best.All(e => e.From == 0 || utteranceStarts.Contains(e.From))) { score += 2; signals.Add("each_item_its_own_utterance"); }

        _ = leadText;
        return score >= rules.ListMinScore ? new SpokenList(leadEnd, items, startNumber, score, signals) : null;
    }

    /// <summary>The next item of a list already open: the utterance starts with its number ("three bread").</summary>
    public static int? StartsWithNumber(IReadOnlyList<WordInfo> words)
    {
        if (words.Count < 2) return null;
        var keys = words.Select(w => TextNorm.Simplify(w.W)).ToList();
        return At(keys, 0) is { } e && e.To < keys.Count ? e.Value : null;
    }

    /// <summary>The enumerator at k: "two", "second", "second item", "2", "number two", "item 2". Values 1 to 20.</summary>
    private static Enumerator? At(IReadOnlyList<string> keys, int k)
    {
        var key = keys[k];
        if (Labels.Contains(key) && k + 1 < keys.Count && Value(keys[k + 1], out var lv, out _)) return new(k, k + 2, lv, Family.Labelled);
        if (key is "firstly") return new(k, k + 1, 1, Family.Ordinal);
        if (key is "secondly") return new(k, k + 1, 2, Family.Ordinal);
        if (key is "thirdly") return new(k, k + 1, 3, Family.Ordinal);
        if (!Value(key, out var v, out var family)) return null;
        // "first item", "second point" (15 Dec 2026): the label word belongs to the enumerator, not the item.
        if (family == Family.Ordinal && k + 1 < keys.Count && (Labels.Contains(keys[k + 1]) || keys[k + 1] == "bullet")) return new(k, k + 2, v, family);
        return new(k, k + 1, v, family);
    }

    private static bool Value(string key, out int value, out Family family)
    {
        value = 0;
        family = Family.Cardinal;
        if (key.Length is 1 or 2 && key.All(char.IsAsciiDigit)) { value = int.Parse(key, System.Globalization.CultureInfo.InvariantCulture); family = Family.Digits; return value is >= 1 and <= 20; }
        if (NumberWords.TryOrdinalDigits(key, out var od) && od is >= 1 and <= 20) { value = (int)od; family = Family.Ordinal; return true; }
        if (NumberWords.SmallValue(key) is not int v || v is < 1 or > 20) return false;
        value = v;
        family = NumberWords.IsOrdinalWord(key) ? Family.Ordinal : Family.Cardinal;
        return true;
    }

    /// <summary>"one" and "1" are the same family: the recogniser writes either.</summary>
    private static bool Same(Family a, Family b) => a == b || (a is Family.Cardinal or Family.Digits && b is Family.Cardinal or Family.Digits);

    /// <summary>Prose readings are not enumerators: "no one", "one of", "the first", "first of all".</summary>
    private static bool Plausible(IReadOnlyList<string> keys, Enumerator e)
    {
        if (e.From > 0 && NotBefore.Contains(keys[e.From - 1])) return false;
        if (e.To < keys.Count && NotAfter.Contains(keys[e.To])) return false;
        return true;
    }

    /// <summary>A pause before word k (lists.pause_ms), or punctuation after word k - 1.</summary>
    private static bool IsBoundary(IReadOnlyList<WordInfo> words, int k, FormattingRules rules)
    {
        if (k == 0) return true;
        var before = words[k - 1];
        if (before.W.TrimEnd().Length > 0 && ".,;:!?".Contains(before.W.TrimEnd()[^1])) return true;
        return words[k].StartMs is int start && before.EndMs is int end && start - end >= rules.ListPauseMs;
    }

    private static bool ContainsPhrase(IReadOnlyList<string> words, IReadOnlyList<string> phrase)
    {
        for (var i = 0; i + phrase.Count <= words.Count; i++)
        {
            var ok = true;
            for (var q = 0; q < phrase.Count && ok; q++) ok = words[i + q] == phrase[q];
            if (ok) return true;
        }
        return false;
    }

    /// <summary>The last line before the caret starts like a list item: "1. ", "2) ", "- ", "* ", "• ".</summary>
    private static bool LooksLikeList(string before)
    {
        var lines = before.Replace("\r", "", StringComparison.Ordinal).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return false;
        var line = lines[^1].TrimStart();
        if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal) || line.StartsWith("• ", StringComparison.Ordinal)) return true;
        var digits = line.TakeWhile(char.IsAsciiDigit).Count();
        return digits is >= 1 and <= 2 && line.Length > digits + 1 && line[digits] is '.' or ')' && line[digits + 1] == ' ';
    }
}
