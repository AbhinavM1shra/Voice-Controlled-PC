using Assistant.Contracts;
using Assistant.Understand.Dictation;
using Assistant.Understand.Tests.Support;
using Assistant.Understand.Text;

namespace Assistant.Understand.Tests;

/// <summary>
/// Block 7 may only delete words. Thousands of random utterances, built from the words the
/// rules care about (fillers, markers, weekdays, numbers, names, negations) and sprinkled
/// with repeats, must all satisfy the invariants below. Seeded, so failures reproduce.
/// </summary>
public class DictationPropertyTests
{
    private static readonly string[] Vocabulary =
    [
        "um", "uh", "er", "hmm", "mm", "Um,", "na",
        "no", "sorry", "i", "mean", "I", "not", "never", "don't",
        "Tuesday", "Wednesday", "monday", "March", "April",
        "3", "4", "3:30pm", "twenty", "two",
        "John", "Paris",
        "we", "should", "move", "the", "review", "to", "meet", "at", "is", "it", "a", "report", "ready.", "fine,", "idea", "have",
    ];

    private static readonly DictationEngine Engine = new(Run.Data.Config);

    public static TheoryData<int> Seeds => [1, 2, 3, 4, 5, 6, 7, 8];

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Clean_text_is_always_a_subsequence_of_the_verbatim_words(int seed)
    {
        var random = new Random(seed);
        for (var n = 0; n < 500; n++)
        {
            var words = RandomUtterance(random);
            foreach (var style in new[] { DictationStyle.Clean, DictationStyle.Verbatim })
            {
                var result = Engine.Clean(words, style);
                var context = $"seed {seed} case {n} {style}: \"{string.Join(' ', words)}\" -> \"{result.Text}\"";

                var verbatim = words.SelectMany(TextNorm.Parts).ToList();
                var clean = TextNorm.Parts(result.Text);
                Assert.True(IsSubsequence(clean, verbatim), $"not a subsequence: {context}");

                // The text is exactly the kept words: nothing added, reordered or substituted.
                Assert.Equal(result.Kept.SelectMany(i => TextNorm.Parts(words[i])), clean);

                // Every deleted word is accounted for by exactly the removed spans.
                var deleted = Enumerable.Range(0, words.Count).Except(result.Kept).ToHashSet();
                foreach (var span in result.Removed)
                {
                    for (var i = span.WordIndex[0]; i <= span.WordIndex[1]; i++)
                    {
                        Assert.True(deleted.Contains(i), $"span {span.Text} covers kept word {i}: {context}");
                    }
                }
                Assert.True(deleted.All(i => result.Removed.Any(s => s.WordIndex[0] <= i && i <= s.WordIndex[1])), $"unaccounted deletion: {context}");

                // Numbers and negations only ever go in a sure self-correction.
                foreach (var span in result.Removed.Where(s => s.Kind != RemovalKind.SelfCorrection))
                {
                    var spanWords = span.Text.Split(' ');
                    Assert.False(spanWords.Any(w => w.Any(char.IsDigit) || Run.Data.Config.Negations.Contains(TextNorm.Simplify(w))),
                        $"protected word removed as {span.Kind}: {context}");
                }

                if (style == DictationStyle.Verbatim) Assert.Empty(result.Removed);
            }
        }
    }

    private static List<string> RandomUtterance(Random random)
    {
        var words = new List<string>();
        var length = random.Next(1, 16);
        while (words.Count < length)
        {
            var word = Vocabulary[random.Next(Vocabulary.Length)];
            words.Add(word);
            switch (random.Next(6))
            {
                case 0: words.Add(word); break;                                     // "the the"
                case 1 when words.Count >= 2: words.AddRange(words[^2..]); break;   // "we should we should"
            }
        }
        return words;
    }

    private static bool IsSubsequence(IReadOnlyList<string> small, IReadOnlyList<string> big)
    {
        var j = 0;
        foreach (var word in big)
        {
            if (j < small.Count && small[j] == word) j++;
        }
        return j == small.Count;
    }
}
