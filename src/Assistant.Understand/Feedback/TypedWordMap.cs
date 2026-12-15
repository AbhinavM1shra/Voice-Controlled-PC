using Assistant.Contracts;
using Assistant.Understand.Config;
using Assistant.Understand.Text;

namespace Assistant.Understand.Feedback;

/// <summary>
/// Feedback experiment 1 (15 Dec 2026): each token Block 7 typed, and the heard words it came from.
/// Block 7 drops words (fillers, repeats, self-corrections), turns "comma" into ",", "twenty three"
/// into "23" and changes capitals, so a typed token can come from several heard words, or none.
/// The heard words kept and the typed tokens are lined up by their letters and digits (no case, no
/// punctuation): tokens that match are anchors; whatever lies between two anchors on both sides
/// (a number written in digits, a date, an amount) comes from the heard words between them. A heard
/// word with nothing typed between its anchors ("comma", "full stop") belongs to the token its
/// symbol joined: the one before, or the one after at the start. A typed token's confidence is the
/// lowest of its heard words'. Pure: no Windows, no state.
/// </summary>
public static class TypedWordMap
{
    /// <param name="heard">speech.final's words (the whole utterance).</param>
    /// <param name="kept">Indices into <paramref name="heard"/> of the words Block 7 kept for this dictation, in order.</param>
    /// <param name="typed">What Block 7 gave Block 10 to type.</param>
    /// <param name="disagree">Per heard word: the decode without hotwords heard it differently (null: no second decode).</param>
    public static List<FeedbackTypedWord> Build(IReadOnlyList<WordInfo> heard, IReadOnlyList<int> kept, string typed,
        FeedbackConfig config, IReadOnlyList<bool>? disagree = null)
    {
        var tokens = typed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var sources = tokens.Select(_ => new SortedSet<int>()).ToArray();

        // Units: one per letters-and-digits part ("don't" -> dont, "3:30" -> 3, 30).
        var spoken = kept.Where(i => i >= 0 && i < heard.Count)
            .SelectMany(i => TextNorm.Parts(heard[i].W).Select(key => (Key: key, Heard: i))).ToList();
        var written = tokens.SelectMany((t, k) => TextNorm.Parts(t).Select(key => (Key: key, Token: k))).ToList();

        var anchors = Lcs.Pairs(spoken.Select(u => u.Key).ToList(), written.Select(u => u.Key).ToList());
        foreach (var (s, w) in anchors) sources[written[w].Token].Add(spoken[s].Heard);

        // The stretches between anchors (with the two ends as anchors too).
        var bounds = new List<(int S, int W)> { (-1, -1) };
        bounds.AddRange(anchors);
        bounds.Add((spoken.Count, written.Count));
        for (var b = 0; b + 1 < bounds.Count; b++)
        {
            var (s0, w0) = bounds[b];
            var (s1, w1) = bounds[b + 1];
            var fromHeard = spoken.Skip(s0 + 1).Take(s1 - s0 - 1).Select(u => u.Heard).Distinct().ToList();
            if (fromHeard.Count == 0) continue;
            var intoTokens = written.Skip(w0 + 1).Take(w1 - w0 - 1).Select(u => u.Token).Distinct().ToList();
            if (intoTokens.Count == 0)
            {
                // Nothing typed for them here: spoken punctuation, joined to the token before (or after, at the start).
                var token = w0 >= 0 ? written[w0].Token : w1 < written.Count ? written[w1].Token : -1;
                if (token >= 0) intoTokens.Add(token);
            }
            foreach (var token in intoTokens) sources[token].UnionWith(fromHeard);
        }

        var last = heard.Count - 1;
        return tokens.Select((text, k) =>
        {
            var from = sources[k].ToList();
            var confidence = from.Select(i => heard[i].Conf).Where(c => c is not null).Min();
            var doubt = WordDoubt.Level(confidence, config);
            if (disagree is not null && from.Any(i => i < disagree.Count && disagree[i])) doubt = WordDoubt.AtLeastYellow(doubt);
            return new FeedbackTypedWord(text, from, confidence, doubt, from.Contains(last));
        }).ToList();
    }

    /// <summary>
    /// Where a dictation's words start in the utterance: a dictation split out of a longer
    /// utterance ("hello there [pause] new line [pause] how are you") was built from part of it.
    /// <paramref name="verbatim"/> is the dictation's args.verbatim. Null when it is not found.
    /// </summary>
    public static int? PartStart(IReadOnlyList<WordInfo> heard, string verbatim)
    {
        var part = verbatim.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(TextNorm.Simplify).ToArray();
        if (part.Length == 0 || part.Length > heard.Count) return null;
        var keys = heard.Select(w => TextNorm.Simplify(w.W)).ToArray();
        for (var start = 0; start + part.Length <= keys.Length; start++)
        {
            if (part.Select((k, i) => keys[start + i] == k).All(same => same)) return start;
        }
        return null;
    }

    /// <summary>
    /// The heard words Block 7 kept for a dictation: its own words (from <paramref name="start"/>,
    /// <paramref name="count"/> of them) less every word args.removed covers.
    /// </summary>
    public static List<int> Kept(int start, int count, IEnumerable<int> removed)
    {
        var gone = removed.ToHashSet();
        return Enumerable.Range(start, Math.Max(0, count)).Where(i => !gone.Contains(i)).ToList();
    }
}
