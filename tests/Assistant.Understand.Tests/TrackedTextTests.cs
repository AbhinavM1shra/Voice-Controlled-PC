using Assistant.Understand.Feedback;

namespace Assistant.Understand.Tests;

/// <summary>Feedback experiment 1, step 3 (15 Dec 2026): following typed words through edits. Pure.</summary>
public class TrackedTextTests
{
    /// <summary>The words of <paramref name="text"/> to track, by position.</summary>
    private static List<WordSpan> Track(string text, params string[] words)
    {
        var spans = new List<WordSpan>();
        var from = 0;
        foreach (var w in words)
        {
            var at = text.IndexOf(w, from, StringComparison.Ordinal);
            spans.Add(new WordSpan(at, w));
            from = at + w.Length;
        }
        return spans;
    }

    private static List<WordOutcome> Edit(string before, string after, IReadOnlyList<WordSpan> words, bool glue = true) =>
        TrackedText.Apply(before, after, TrackedText.Diff(before, after)!, words, glue);

    [Fact]
    public void Diff_finds_the_one_changed_region()
    {
        Assert.Null(TrackedText.Diff("same", "same"));
        Assert.Equal(new TextEdit(6, 6, ""), TrackedText.Diff("Hello there friend.", "Hello friend."));
        Assert.Equal(new TextEdit(6, 0, "big "), TrackedText.Diff("Hello world", "Hello big world")); // as good as (5, " big")
        Assert.Equal(new TextEdit(0, 0, "x"), TrackedText.Diff("", "x"));
    }

    [Fact]
    public void A_deleted_word_is_deleted_and_the_words_after_it_move()
    {
        const string before = "Hello there friend.";
        var words = Track(before, "Hello", "there", "friend.");

        var outcomes = Edit(before, "Hello friend.", words);

        Assert.Equal([WordFate.Unchanged, WordFate.Deleted, WordFate.Unchanged], outcomes.Select(o => o.Fate));
        Assert.Equal(new WordSpan(0, "Hello"), outcomes[0].Now);
        Assert.Equal(new WordSpan(6, "friend."), outcomes[2].Now);
    }

    [Fact]
    public void A_word_typed_over_is_replaced_with_what_was_typed()
    {
        const string before = "Call Rahl today.";
        var words = Track(before, "Call", "Rahl", "today.");

        var outcomes = Edit(before, "Call Rahul today.", words);

        Assert.Equal([WordFate.Unchanged, WordFate.Replaced, WordFate.Unchanged], outcomes.Select(o => o.Fate));
        Assert.Equal(new WordSpan(5, "Rahul"), outcomes[1].Now);
        Assert.Equal(new WordSpan(11, "today."), outcomes[2].Now);
    }

    [Fact]
    public void Typing_over_a_selected_word_letter_by_letter_ends_as_one_replacement()
    {
        // Select "there", type "c", then "a", then "t": three readings, 300 ms apart.
        var text = "Hello there friend.";
        var word = Track(text, "there")[0];
        foreach (var next in new[] { "Hello c friend.", "Hello ca friend.", "Hello cat friend." })
        {
            var outcome = Edit(text, next, [word]).Single();
            Assert.Equal(WordFate.Replaced, outcome.Fate);
            word = outcome.Now!;
            text = next;
        }
        Assert.Equal(new WordSpan(6, "cat"), word);
    }

    [Fact]
    public void Letters_typed_onto_a_word_change_it_but_a_new_word_after_it_does_not()
    {
        const string before = "I like cat";
        var words = Track(before, "I", "like", "cat");

        Assert.Equal(WordFate.Replaced, Edit(before, "I like cats", words)[2].Fate);
        Assert.Equal(new WordSpan(7, "cats"), Edit(before, "I like cats", words)[2].Now);
        Assert.All(Edit(before, "I like cat and dog", words), o => Assert.Equal(WordFate.Unchanged, o.Fate));
    }

    [Fact]
    public void Block_10s_own_typing_next_to_a_word_never_changes_it()
    {
        const string before = "Hello.";
        var words = Track(before, "Hello.");

        Assert.Equal(WordFate.Replaced, Edit(before, "Hello.How", words).Single().Fate);
        Assert.Equal(new WordOutcome(WordFate.Unchanged, new WordSpan(0, "Hello.")), Edit(before, "Hello.How", words, glue: false).Single());
    }

    [Fact]
    public void Text_typed_before_the_words_moves_them()
    {
        const string before = "see you Friday.";
        var words = Track(before, "see", "you", "Friday.");

        var outcomes = Edit(before, "Dear Priya, see you Friday.", words);

        Assert.All(outcomes, o => Assert.Equal(WordFate.Unchanged, o.Fate));
        Assert.Equal([12, 16, 20], outcomes.Select(o => o.Now!.Start));
    }

    [Fact]
    public void Deleting_a_whole_sentence_deletes_each_word()
    {
        const string before = "One. Two three. Four.";
        var words = Track(before, "Two", "three.");

        var outcomes = Edit(before, "One. Four.", words);

        Assert.All(outcomes, o => Assert.Equal(new WordOutcome(WordFate.Deleted, null), o));
    }

    [Fact]
    public void Two_words_typed_over_two_words_pair_up()
    {
        const string before = "send it to rahul sharma now";
        var words = Track(before, "rahul", "sharma");

        var outcomes = Edit(before, "send it to Rahul Sharma now", words);

        Assert.Equal([new WordSpan(11, "Rahul"), new WordSpan(17, "Sharma")], outcomes.Select(o => o.Now));
        Assert.All(outcomes, o => Assert.Equal(WordFate.Replaced, o.Fate));
    }

    [Fact]
    public void Block_10s_insertion_is_located_token_by_token()
    {
        var spans = TrackedText.Locate(" Hello there, friend.", 40, ["Hello", "there,", "friend.", "missing"]);

        Assert.Equal([new WordSpan(41, "Hello"), new WordSpan(47, "there,"), new WordSpan(54, "friend."), null], spans);
    }

    [Fact]
    public void A_word_cut_and_pasted_elsewhere_in_one_go_is_moved()
    {
        const string before = "send rahul the file today";
        var words = Track(before, "rahul", "file");

        var outcomes = Edit(before, "send the file today rahul", words);

        Assert.Equal(new WordOutcome(WordFate.Moved, new WordSpan(20, "rahul")), outcomes[0]);
        Assert.Equal(new WordOutcome(WordFate.Unchanged, new WordSpan(9, "file")), outcomes[1]);
    }

    [Fact]
    public void A_word_glued_to_later_typing_stays_itself_when_only_the_rest_changes()
    {
        // Block 10 typed "How" straight after "Hello." (tracked); the tester then changes "How" to "Who".
        const string before = "Hello.How are you";
        var words = Track(before, "Hello.");

        Assert.Equal(new WordOutcome(WordFate.Unchanged, new WordSpan(0, "Hello.")), Edit(before, "Hello.Who are you", words).Single());
        Assert.Equal(WordFate.Replaced, Edit(before, "Hi.How are you", words).Single().Fate);
    }

    [Fact]
    public void A_deleted_word_comes_back_as_what_is_typed_in_its_place()
    {
        // "there" backspaced away (gap at 6), then "c" typed there.
        var (gap, back) = TrackedText.Gap("Hello c friend.", new TextEdit(6, 0, "c"), 6);
        Assert.Equal((6, new WordSpan(6, "c")), (gap, back));

        // Typing elsewhere only moves the gap.
        Assert.Equal((11, null), TrackedText.Gap("Dear Hello  friend.", new TextEdit(0, 0, "Dear "), 6) is var (g, b) ? (g, b) : default);
        Assert.Equal((6, null), TrackedText.Gap("Hello  friend!", new TextEdit(13, 1, "!"), 6) is var (g2, b2) ? (g2, b2) : default);
        // A space typed there brings nothing back.
        Assert.Null(TrackedText.Gap("Hello   friend.", new TextEdit(6, 0, " "), 6).Back);
    }

    [Fact]
    public void Each_of_two_words_in_one_new_token_is_not_both_given_it()
    {
        const string before = "rahul sharma called";
        var words = Track(before, "rahul", "sharma");

        var outcomes = Edit(before, "RahulSharma called", words);

        Assert.Equal(new WordOutcome(WordFate.Replaced, new WordSpan(0, "RahulSharma")), outcomes[0]);
        Assert.Equal(WordFate.Deleted, outcomes[1].Fate);
    }

    [Fact]
    public void Typing_at_the_caret_is_placed_at_the_caret()
    {
        // " you" typed right after "see" in "see you": Diff alone would put it after the old "you".
        Assert.Equal(new TextEdit(3, 0, " you"), TrackedText.Insertion("see you", "see you you", caretStart: 3));
        Assert.Equal(new TextEdit(7, 0, " you"), TrackedText.Insertion("see you", "see you you", caretStart: null));
        // Over a selection.
        Assert.Equal(new TextEdit(4, 3, "dog"), TrackedText.Insertion("the cat sat", "the dog sat", caretStart: 4, selected: 3));
        // The text around the caret changed too: the diff decides.
        Assert.Equal(TrackedText.Diff("the cat", "a cat"), TrackedText.Insertion("the cat", "a cat", caretStart: 7));
        Assert.Null(TrackedText.Insertion("same", "same", caretStart: 2));
    }
}
