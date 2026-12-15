namespace Assistant.Understand.Feedback;

/// <summary>One change between two readings of a document: <see cref="OldLength"/> characters at <see cref="Start"/> became <see cref="NewText"/>.</summary>
public sealed record TextEdit(int Start, int OldLength, string NewText)
{
    public int OldEnd => Start + OldLength;

    public int Delta => NewText.Length - OldLength;
}

/// <summary>Where a tracked word is in the document: <see cref="Text"/> at <see cref="Start"/>.</summary>
public sealed record WordSpan(int Start, string Text)
{
    public int End => Start + Text.Length;
}

/// <summary>What one edit did to one tracked word.</summary>
public enum WordFate { Unchanged, Deleted, Replaced, Moved }

/// <param name="Now">Where the word (or what replaced it) is now; null when deleted.</param>
public sealed record WordOutcome(WordFate Fate, WordSpan? Now);

/// <summary>
/// Feedback experiment 1, step 3 (15 Dec 2026): following tracked words through changes to a
/// document, from one reading of its text to the next (every 300 ms). Pure: no Windows. A word
/// before the change keeps its place, a word after it moves by what the change added or removed,
/// and the words the change touches are lined up against the text that is there now: the same
/// text is unchanged, nothing in its place is deleted, other text in its place replaced it. Text
/// typed straight onto a word ("cat" + "s") counts as replacing it ("cats").
/// </summary>
public static class TrackedText
{
    /// <summary>The one region that differs (common start and end trimmed); null when the texts are the same.</summary>
    public static TextEdit? Diff(string before, string after)
    {
        if (before == after) return null;
        var start = 0;
        var max = Math.Min(before.Length, after.Length);
        while (start < max && before[start] == after[start]) start++;
        var end = 0;
        while (end < max - start && before[before.Length - 1 - end] == after[after.Length - 1 - end]) end++;
        return new TextEdit(start, before.Length - start - end, after.Substring(start, after.Length - start - end));
    }

    /// <summary>
    /// What typing at the caret (<paramref name="caretStart"/>, over a selection of
    /// <paramref name="selected"/> characters) did: the text before and after the caret is the same,
    /// and what is between is what was typed. Typing the same word twice ("the" after "the ") is
    /// placed at the caret, where <see cref="Diff"/> could only guess. Falls back to <see cref="Diff"/>
    /// when the caret is unknown or the text around it changed too.
    /// </summary>
    public static TextEdit? Insertion(string before, string after, int? caretStart, int selected = 0)
    {
        if (caretStart is { } start && start >= 0 && selected >= 0 && start + selected <= before.Length)
        {
            var typed = after.Length - before.Length + selected;
            if (typed >= 0 && start + typed <= after.Length
                && after.AsSpan(0, start).SequenceEqual(before.AsSpan(0, start))
                && after.AsSpan(start + typed).SequenceEqual(before.AsSpan(start + selected)))
                return typed == 0 && selected == 0 ? null : new TextEdit(start, selected, after.Substring(start, typed));
        }
        return Diff(before, after);
    }

    /// <summary>
    /// Each tracked word after <paramref name="edit"/> turned <paramref name="before"/> into
    /// <paramref name="after"/>. <paramref name="words"/> point into <paramref name="before"/>, in order, not overlapping.
    /// </summary>
    /// <param name="glue">False for Block 10's own typing: text it adds next to a word never changes that word.</param>
    public static List<WordOutcome> Apply(string before, string after, TextEdit edit, IReadOnlyList<WordSpan> words, bool glue = true)
    {
        var outcomes = new WordOutcome[words.Count];
        var touched = new List<int>();
        for (var i = 0; i < words.Count; i++)
        {
            var word = words[i];
            if (word.End < edit.Start || word.End == edit.Start && !(glue && GluesAfter(edit.NewText))) outcomes[i] = new(WordFate.Unchanged, word);
            else if (word.Start > edit.OldEnd || word.Start == edit.OldEnd && !(glue && GluesBefore(edit.NewText))) outcomes[i] = new(WordFate.Unchanged, word with { Start = word.Start + edit.Delta });
            else touched.Add(i);
        }
        if (touched.Count == 0) return [.. outcomes];

        // The stretch the change and the words it touches cover, widened to whole tokens.
        var from = Math.Min(edit.Start, words[touched[0]].Start);
        var to = Math.Max(edit.OldEnd, words[touched[^1]].End);
        (from, to) = Widen(before, from, to);
        var (newFrom, newTo) = Widen(after, from, to + edit.Delta);
        var oldTokens = Tokens(before, from, to);
        var newTokens = Tokens(after, newFrom, newTo);

        var pairs = Lcs.Pairs(oldTokens.Select(t => t.Text).ToList(), newTokens.Select(t => t.Text).ToList());
        var matched = pairs.ToDictionary(p => p.A, p => p.B);
        var claimed = new HashSet<int>(pairs.Select(p => p.B)); // new tokens already accounted for
        var bounds = new List<(int A, int B)> { (-1, -1) };
        bounds.AddRange(pairs);
        bounds.Add((oldTokens.Count, newTokens.Count));
        var given = new HashSet<int>(); // old tokens whose replacement a tracked word already took

        foreach (var i in touched)
        {
            var word = words[i];
            // The token the word is (or, glued to other text, is part of).
            var at = oldTokens.FindIndex(t => t.Start <= word.Start && word.Start < t.End);
            if (at < 0)
            {
                outcomes[i] = new(WordFate.Deleted, null);
                continue;
            }
            var offset = word.Start - oldTokens[at].Start;
            if (matched.TryGetValue(at, out var same))
            {
                outcomes[i] = new(WordFate.Unchanged, new WordSpan(newTokens[same].Start + offset, word.Text));
                continue;
            }
            // The gap between the anchors around it: what stands there now.
            var gap = bounds.FindIndex(b => b.A > at) - 1;
            var (a0, b0) = bounds[gap];
            var (a1, b1) = bounds[gap + 1];
            var oldInGap = a1 - a0 - 1;
            var newInGap = Enumerable.Range(b0 + 1, b1 - b0 - 1).ToList();
            var place = at - a0 - 1;
            if (newInGap.Count == 0 || !given.Add(at))
            {
                outcomes[i] = new(WordFate.Deleted, null);
                continue;
            }
            // As many tokens now as before: each its own replacement. Else the gap's first token takes them all.
            WordSpan now;
            if (newInGap.Count == oldInGap)
            {
                now = newTokens[newInGap[place]];
                claimed.Add(newInGap[place]);
            }
            else if (place == 0)
            {
                now = new WordSpan(newTokens[newInGap[0]].Start, after[newTokens[newInGap[0]].Start..newTokens[newInGap[^1]].End]);
                claimed.UnionWith(newInGap);
            }
            else
            {
                outcomes[i] = new(WordFate.Deleted, null);
                continue;
            }
            outcomes[i] = Glued(word, oldTokens[at], offset, now) is { } kept ? new(WordFate.Unchanged, kept) : new(WordFate.Replaced, now);
        }

        // Moved: a word that left its place while the same text turned up elsewhere in the change (cut and paste).
        for (var i = 0; i < outcomes.Length; i++)
        {
            if (outcomes[i].Fate != WordFate.Deleted) continue;
            var landed = Enumerable.Range(0, newTokens.Count).FirstOrDefault(j => !claimed.Contains(j) && newTokens[j].Text == words[i].Text, -1);
            if (landed < 0) continue;
            claimed.Add(landed);
            outcomes[i] = new(WordFate.Moved, newTokens[landed]);
        }
        return [.. outcomes];
    }

    /// <summary>
    /// Where each typed token landed inside <paramref name="inserted"/> (what Block 10 added at
    /// <paramref name="start"/>), in order; null for a token not found.
    /// </summary>
    public static List<WordSpan?> Locate(string inserted, int start, IReadOnlyList<string> tokens)
    {
        var spans = new List<WordSpan?>();
        var from = 0;
        foreach (var token in tokens)
        {
            var at = token.Length == 0 ? -1 : inserted.IndexOf(token, from, StringComparison.Ordinal);
            if (at < 0)
            {
                spans.Add(null);
                continue;
            }
            spans.Add(new WordSpan(start + at, token));
            from = at + token.Length;
        }
        return spans;
    }

    /// <summary>
    /// A word that was part of a longer token (text typed onto it with no space) and is still at the
    /// same end of the token's new text: unchanged there. Null: the word itself changed.
    /// </summary>
    private static WordSpan? Glued(WordSpan word, WordSpan oldToken, int offset, WordSpan now)
    {
        if (word.Text == oldToken.Text) return null;
        if (offset == 0 && now.Text.StartsWith(word.Text, StringComparison.Ordinal)) return word with { Start = now.Start };
        if (offset + word.Text.Length == oldToken.Text.Length && now.Text.EndsWith(word.Text, StringComparison.Ordinal)) return word with { Start = now.End - word.Text.Length };
        return null;
    }

    /// <summary>
    /// A deleted word kept for a moment where it was (<paramref name="gap"/>), after
    /// <paramref name="edit"/>: text typed right there brings it back as what was typed (backspacing
    /// "there" away, then typing "cat", is one replacement). Else the gap moves with the text.
    /// </summary>
    public static (int Gap, WordSpan? Back) Gap(string after, TextEdit edit, int gap)
    {
        if (edit.OldEnd < gap) return (gap + edit.Delta, null);
        if (edit.Start > gap) return (gap, null);
        var end = edit.Start + edit.NewText.Length;
        var i = edit.Start;
        while (i < end && char.IsWhiteSpace(after[i])) i++;
        if (i == end) return (edit.Start, null);
        var from = i;
        while (from > 0 && !char.IsWhiteSpace(after[from - 1])) from--;
        var to = i;
        while (to < after.Length && !char.IsWhiteSpace(after[to])) to++;
        return (from, new WordSpan(from, after[from..to]));
    }

    // Typing that starts with a letter or digit right after a word joins it ("cat" + "s").
    private static bool GluesAfter(string inserted) => inserted.Length > 0 && !char.IsWhiteSpace(inserted[0]);

    // Typing that ends with a letter or digit right before a word joins it ("re" + "do").
    private static bool GluesBefore(string inserted) => inserted.Length > 0 && !char.IsWhiteSpace(inserted[^1]);

    private static (int From, int To) Widen(string text, int from, int to)
    {
        from = Math.Clamp(from, 0, text.Length);
        to = Math.Clamp(to, from, text.Length);
        while (from > 0 && !char.IsWhiteSpace(text[from - 1])) from--;
        while (to < text.Length && !char.IsWhiteSpace(text[to])) to++;
        return (from, to);
    }

    private static List<WordSpan> Tokens(string text, int from, int to)
    {
        var tokens = new List<WordSpan>();
        var i = from;
        while (i < to)
        {
            while (i < to && char.IsWhiteSpace(text[i])) i++;
            var start = i;
            while (i < to && !char.IsWhiteSpace(text[i])) i++;
            if (i > start) tokens.Add(new WordSpan(start, text[start..i]));
        }
        return tokens;
    }
}
