using Assistant.Contracts;
using Assistant.Understand.Config;
using Assistant.Understand.Text;

namespace Assistant.Understand.Feedback;

/// <summary>
/// Feedback experiment 1 (15 Dec 2026, dictation only): how unsure the model was of a word. Pure:
/// no Windows, no state. Red below feedback.red_below, yellow below feedback.yellow_below, else
/// none. A word the decode without hotwords heard differently is at least yellow. The last word of
/// an utterance is recorded (is_last_word) but never coloured by.
/// </summary>
public static class WordDoubt
{
    /// <summary>The level for one confidence; none when the confidence is unknown.</summary>
    public static Doubt Level(double? confidence, FeedbackConfig config) => confidence switch
    {
        null => Doubt.None,
        var c when c < config.RedBelow => Doubt.Red,
        var c when c < config.YellowBelow => Doubt.Yellow,
        _ => Doubt.None,
    };

    /// <summary>At least yellow: red stays red.</summary>
    public static Doubt AtLeastYellow(Doubt doubt) => doubt == Doubt.Red ? Doubt.Red : Doubt.Yellow;

    /// <summary>
    /// For each heard word (the decode with hotwords), whether the decode of the same audio without
    /// hotwords disagrees: the word is not in the longest run of words the two share, compared
    /// without case or punctuation ("Word" and "word" agree). A word with no letters or digits
    /// always agrees. Null when there was no second decode.
    /// Round 3, step 1c (17 Dec 2026): how a number is written does not count either. Parakeet writes the same
    /// number in figures in one decode and in words in the other, and "14th" was made yellow at 0.98 because the decode
    /// without hotwords said "fourteenth". So the two are also compared by what they say (<see cref="ScriptWords.Canon"/>:
    /// "14th", "5%", "3:30"); a word that agrees either way agrees.
    /// </summary>
    public static bool[]? Disagreements(IReadOnlyList<string> heard, IReadOnlyList<string>? unboosted)
    {
        if (unboosted is null) return null;
        var a = heard.Select(TextNorm.Simplify).ToArray();
        var b = unboosted.Select(TextNorm.Simplify).Where(k => k.Length > 0).ToArray();
        var inCommon = new bool[a.Length];
        foreach (var (i, _) in Lcs.Pairs(a, b, key => key.Length > 0)) inCommon[i] = true;

        var heardUnits = Units(heard);
        var plainUnits = Units(unboosted);
        var heardSays = ScriptWords.Canon(heardUnits.Select(u => u.Norm).ToList());
        var plainSays = ScriptWords.Canon(plainUnits.Select(u => u.Norm).ToList());
        var same = Lcs.Pairs(heardSays.Select(t => t.Token).ToList(), plainSays.Select(t => t.Token).ToList());
        // "9.30pm" says two things, the time and pm: it agrees only when both do.
        var differs = Enumerable.Range(0, heardSays.Count).Except(same.Select(p => p.A)).SelectMany(i => Enumerable.Range(heardSays[i].Start, heardSays[i].End - heardSays[i].Start)).ToHashSet();
        foreach (var (i, j) in same)
        {
            var rupees = plainUnits.Skip(plainSays[j].Start).Take(plainSays[j].End - plainSays[j].Start).Any(u => ScriptWords.IsCurrency(u.Norm));
            for (var k = heardSays[i].Start; k < heardSays[i].End; k++)
            {
                if (differs.Contains(k)) continue;
                // "5 rupees" and "5" are the same number, but "rupees" was only heard once.
                if (!rupees && ScriptWords.IsCurrency(heardUnits[k].Norm) && !heardUnits[k].Norm.StartsWith('₹')) continue;
                foreach (var word in heardUnits[k].Words) inCommon[word] = true;
            }
        }
        return a.Select((key, i) => key.Length > 0 && !inCommon[i]).ToArray();
    }

    /// <summary>
    /// The words as <see cref="ScriptWords"/> reads them, each with the places it came from: "twenty-three" is two,
    /// and Parakeet's "3: 30" (a space after the colon) is one.
    /// </summary>
    private static List<(string Norm, int[] Words)> Units(IReadOnlyList<string> words)
    {
        var units = new List<(string, int[])>();
        for (var i = 0; i < words.Count; i++)
        {
            if (i + 1 < words.Count && words[i].EndsWith(':') && words[i].Length is 2 or 3 && words[i][..^1].All(char.IsAsciiDigit)
                && ScriptWords.Norm(words[i + 1]) is { Length: 2 } minutes && minutes.All(char.IsAsciiDigit))
            {
                units.Add((words[i] + minutes, [i, i + 1]));
                i++;
                continue;
            }
            foreach (var part in words[i].Split('-', '–'))
                if (ScriptWords.Norm(part) is { Length: > 0 } norm) units.Add((norm, [i]));
        }
        return units;
    }
}

/// <summary>Longest common subsequence of two key lists: the matched index pairs, in order.</summary>
internal static class Lcs
{
    /// <summary>Above this many cells the table is not built (no pairs).</summary>
    public const int MaxCells = 1_000_000;

    public static List<(int A, int B)> Pairs(IReadOnlyList<string> a, IReadOnlyList<string> b, Func<string, bool>? counts = null)
    {
        var pairs = new List<(int, int)>();
        if (a.Count == 0 || b.Count == 0 || (long)a.Count * b.Count > MaxCells) return pairs;
        counts ??= _ => true;
        var table = new int[a.Count + 1, b.Count + 1];
        for (var i = a.Count - 1; i >= 0; i--)
        {
            for (var j = b.Count - 1; j >= 0; j--)
            {
                table[i, j] = counts(a[i]) && a[i] == b[j]
                    ? table[i + 1, j + 1] + 1
                    : Math.Max(table[i + 1, j], table[i, j + 1]);
            }
        }
        for (int i = 0, j = 0; i < a.Count && j < b.Count;)
        {
            if (counts(a[i]) && a[i] == b[j] && table[i, j] == table[i + 1, j + 1] + 1)
            {
                pairs.Add((i, j));
                i++;
                j++;
            }
            else if (table[i + 1, j] >= table[i, j + 1]) i++;
            else j++;
        }
        return pairs;
    }
}
