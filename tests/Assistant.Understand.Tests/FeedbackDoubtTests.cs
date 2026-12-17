using Assistant.Contracts;
using Assistant.Understand.Config;
using Assistant.Understand.Feedback;

namespace Assistant.Understand.Tests;

/// <summary>Feedback experiment 1, step 2 (15 Dec 2026): doubt levels and the typed-token map. Pure.</summary>
public class FeedbackDoubtTests
{
    private static readonly FeedbackConfig Config = new(); // red below 0.30, yellow below 0.60

    private static List<WordInfo> Words(params (string W, double? Conf)[] words) =>
        words.Select((w, i) => new WordInfo(w.W, i * 300, i * 300 + 250, w.Conf)).ToList();

    private static List<int> All(IReadOnlyList<WordInfo> heard) => Enumerable.Range(0, heard.Count).ToList();

    [Theory]
    [InlineData(0.00, Doubt.Red)]
    [InlineData(0.29, Doubt.Red)]
    [InlineData(0.30, Doubt.Yellow)]   // red is strictly below red_below
    [InlineData(0.59, Doubt.Yellow)]
    [InlineData(0.60, Doubt.None)]     // yellow is strictly below yellow_below
    [InlineData(1.00, Doubt.None)]
    public void Thresholds(double confidence, Doubt doubt) => Assert.Equal(doubt, WordDoubt.Level(confidence, Config));

    [Fact]
    public void An_unknown_confidence_is_not_coloured() => Assert.Equal(Doubt.None, WordDoubt.Level(null, Config));

    [Fact]
    public void The_thresholds_come_from_the_config()
    {
        var strict = new FeedbackConfig { RedBelow = 0.5, YellowBelow = 0.9 };
        Assert.Equal(Doubt.Red, WordDoubt.Level(0.45, strict));
        Assert.Equal(Doubt.Yellow, WordDoubt.Level(0.85, strict));
    }

    [Fact]
    public void A_number_merge_takes_the_lowest_confidence()
    {
        // The brief's example: "twenty" 0.9 + "three" 0.4 -> "23" at 0.4.
        var heard = Words(("twenty", 0.9), ("three", 0.4));

        var typed = TypedWordMap.Build(heard, All(heard), "23", Config);

        var token = Assert.Single(typed);
        Assert.Equal(("23", 0.4, Doubt.Yellow), (token.Text, token.Conf, token.Doubt));
        Assert.Equal([0, 1], token.Heard);
        Assert.True(token.IsLastWord);
    }

    [Fact]
    public void A_merge_in_the_middle_keeps_its_neighbours_apart()
    {
        var heard = Words(("i", 0.95), ("owe", 0.9), ("you", 0.95), ("five", 0.25), ("hundred", 0.8), ("rupees", 0.7), ("today", 0.99));

        var typed = TypedWordMap.Build(heard, All(heard), "I owe you ₹500 today.", Config);

        Assert.Equal(["I", "owe", "you", "₹500", "today."], typed.Select(t => t.Text));
        Assert.Equal([[0], [1], [2], [3, 4, 5], [6]], typed.Select(t => t.Heard.ToArray()));
        Assert.Equal([Doubt.None, Doubt.None, Doubt.None, Doubt.Red, Doubt.None], typed.Select(t => t.Doubt));
    }

    [Fact]
    public void Fillers_are_not_typed_so_they_colour_nothing()
    {
        // "um" (0.1) was dropped by Block 7: it is not among the kept words, and colours no token.
        var heard = Words(("um", 0.1), ("call", 0.9), ("rahul", 0.5));

        var typed = TypedWordMap.Build(heard, kept: [1, 2], "Call Rahul.", Config);

        Assert.Equal(["Call", "Rahul."], typed.Select(t => t.Text));
        Assert.Equal([[1], [2]], typed.Select(t => t.Heard.ToArray()));
        Assert.Equal([Doubt.None, Doubt.Yellow], typed.Select(t => t.Doubt));
        Assert.DoesNotContain(typed, t => t.Heard.Contains(0));
    }

    [Fact]
    public void Kept_is_the_part_less_what_was_removed()
    {
        Assert.Equal([1, 2, 4], TypedWordMap.Kept(0, 5, removed: [0, 3]));
        Assert.Equal([5, 6], TypedWordMap.Kept(4, 3, removed: [4]));
    }

    [Fact]
    public void Spoken_punctuation_joins_the_token_it_typed_into()
    {
        var heard = Words(("dear", 0.9), ("john", 0.8), ("comma", 0.2), ("thanks", 0.9));

        var typed = TypedWordMap.Build(heard, All(heard), "Dear John, thanks", Config);

        Assert.Equal(["Dear", "John,", "thanks"], typed.Select(t => t.Text));
        Assert.Equal([[0], [1, 2], [3]], typed.Select(t => t.Heard.ToArray()));
        Assert.Equal(Doubt.Red, typed[1].Doubt); // the comma itself was unsure
    }

    [Fact]
    public void Spoken_punctuation_said_first_joins_the_token_after()
    {
        var heard = Words(("open", 0.9), ("quote", 0.9), ("hello", 0.5), ("close", 0.9), ("quote", 0.9));

        var typed = TypedWordMap.Build(heard, All(heard), "\"Hello\"", Config);

        var token = Assert.Single(typed);
        Assert.Equal([0, 1, 2, 3, 4], token.Heard);
    }

    [Fact]
    public void The_last_word_is_recorded_not_coloured()
    {
        var heard = Words(("see", 0.95), ("you", 0.95), ("friday", 0.95));

        var typed = TypedWordMap.Build(heard, All(heard), "See you Friday.", Config);

        Assert.Equal([false, false, true], typed.Select(t => t.IsLastWord));
        Assert.All(typed, t => Assert.Equal(Doubt.None, t.Doubt));
    }

    [Fact]
    public void Empty_input_gives_no_tokens()
    {
        Assert.Empty(TypedWordMap.Build([], [], "", Config));
        Assert.Empty(TypedWordMap.Build(Words(("um", 0.5)), [], "", Config));
    }

    [Fact]
    public void Typed_words_with_no_heard_words_have_no_confidence()
    {
        var typed = TypedWordMap.Build([], [], "Hello", Config);

        var token = Assert.Single(typed);
        Assert.Equal((null, Doubt.None), (token.Conf, token.Doubt));
        Assert.Empty(token.Heard);
    }

    [Fact]
    public void Disagreement_with_the_decode_without_hotwords_makes_a_word_at_least_yellow()
    {
        var heard = Words(("open", 0.95), ("word", 0.95), ("now", 0.2));
        var disagree = WordDoubt.Disagreements(heard.Select(w => w.W).ToList(), ["open", "world", "now"]);

        Assert.NotNull(disagree);
        Assert.Equal([false, true, false], disagree);
        var typed = TypedWordMap.Build(heard, All(heard), "Open word now.", Config, disagree);
        Assert.Equal([Doubt.None, Doubt.Yellow, Doubt.Red], typed.Select(t => t.Doubt)); // red stays red
    }

    [Fact]
    public void Case_and_punctuation_are_not_disagreements()
    {
        Assert.Equal([false, false, false], WordDoubt.Disagreements(["Open", "Word,", "now."], ["open", "word", "now"])!);
        Assert.Null(WordDoubt.Disagreements(["open"], null));
        Assert.Equal([true, false], WordDoubt.Disagreements(["extra", "word"], ["word"])!);
    }

    [Theory]
    // Round 3, step 1c (17 Dec 2026). The first is session 20261217-155507-f6b9, utterance 4: "14th" was yellow at 0.98.
    [InlineData("The Review meet is on the 14th of December.", "The review meet is on the fourteenth of December.", "")]
    [InlineData("Sales grew by 5% this year", "sales grew by five percent this year", "")]
    [InlineData("Sales grew by five percent", "Sales grew by 5%.", "")]
    [InlineData("Let's meet at 3:30 today", "Let's meet at three thirty today", "")]
    [InlineData("The train leaves at 9.30pm today", "The train leaves at nine thirty PM today", "")]
    [InlineData("The train leaves at 9.30pm today", "The train leaves at nine fifteen PM today", "9.30pm")]
    [InlineData("Let's meet at three: thirty today", "Let's meet at 3: 30 today", "")]
    [InlineData("It costs 1,29,990 rupees", "it costs one lakh twenty nine thousand nine hundred ninety rupees", "")]
    [InlineData("We ordered twenty three chairs", "We ordered 23 chairs", "")]
    [InlineData("We ordered twenty-three chairs", "We ordered 23 chairs", "")]
    [InlineData("in twenty twenty six", "in 2026", "")]
    [InlineData("flat B four zero two", "flat B402", "")]
    // Still different: another number, another word, a word only one of them heard.
    [InlineData("on the 14th of December", "on the fourth of December", "14th")]
    [InlineData("Each laptop costs 1,290 rupees", "Each laptop cost 1,299", "costs 1,290 rupees")]
    [InlineData("pay 5 rupees now", "pay five now", "rupees")]
    [InlineData("twenty three chairs", "twenty tree chairs", "three")]
    [InlineData("at 3:30 with Riya", "at three thirty with Priya", "Riya")]
    public void How_a_number_is_written_is_not_a_disagreement(string heard, string unboosted, string differ)
    {
        var words = heard.Split(' ');
        var disagree = WordDoubt.Disagreements(words, unboosted.Split(' '))!;
        Assert.Equal(differ, string.Join(' ', words.Where((_, i) => disagree[i])));
    }

    [Fact]
    public void A_dictation_split_out_of_a_longer_utterance_is_found_by_its_words()
    {
        var heard = Words(("new", 0.9), ("line", 0.9), ("how", 0.9), ("are", 0.9), ("you", 0.9));

        Assert.Equal(2, TypedWordMap.PartStart(heard, "how are you"));
        Assert.Equal(0, TypedWordMap.PartStart(heard, "New line how are you."));
        Assert.Null(TypedWordMap.PartStart(heard, "goodbye"));
        Assert.Null(TypedWordMap.PartStart(heard, ""));
    }
}
