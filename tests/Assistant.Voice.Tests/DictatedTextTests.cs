using Assistant.Bar;
using Assistant.Contracts;
using Assistant.Feedback;
using Assistant.Understand.Dictation;
using Assistant.Understand.Dictation.Formatting;

namespace Assistant.Voice.Tests;

/// <summary>Stage 6, step 6: what was dictated, for the app's panel, and changing a word where it stands.</summary>
public sealed class DictatedTextTests : IDisposable
{
    private readonly FakeField _field = new();
    private readonly FixedClock _clock = new();
    private readonly CorrectionPairs _pairs = new();
    private readonly UserVocabulary _words = new();
    private readonly Hands _hands;
    private readonly DictatedText _text;
    private int _opened;

    public DictatedTextTests()
    {
        _hands = new Hands(this);
        _text = Make();
        _text.Use(panel: true, marks: false);
        _text.Connect(_hands);
    }

    private DictatedText Make(Func<IDocumentText>? open = null) => new(open ?? (() =>
    {
        _opened++;
        return _field;
    }), () => (_words.Terms, _pairs.All), _clock) { Tick = TimeSpan.FromMilliseconds(15), Patience = TimeSpan.FromSeconds(10), LandWait = TimeSpan.FromSeconds(1) };

    public void Dispose() => _text.Dispose();

    /// <summary>The engine, as far as this needs it. It types into the field.</summary>
    private sealed class Hands(DictatedTextTests of) : IWordHands
    {
        public bool IsPaused { get; set; }
        public bool IsAsleep { get; set; }
        public bool Learns { get; set; } = true;
        public bool Types { get; set; } = true;
        public List<TypeOver> Typed { get; } = [];
        public List<string> Told { get; } = [];
        public List<string> Watched { get; } = [];

        public Task<T> InTurnAsync<T>(Func<Task<T>> work) => work();

        public Task<bool> TypeOverAsync(TypeOver what, CancellationToken cancel)
        {
            Typed.Add(what);
            if (Types) of._field.Type(what.Text);
            return Task.FromResult(Types);
        }

        public Task EndWatchAsync() => Task.CompletedTask;
        public void WatchAgain(string standing) => Watched.Add(standing);
        public (IReadOnlyList<Correction> Noted, bool Learnt) Teach(string before, string after) => WordLessons.Teach(of._pairs, of._words, before, after);
        public void Unteach(IReadOnlyList<Correction> noted) => WordLessons.Unteach(of._pairs, of._words, noted);
        public void Tell(string from, string to, bool learnt, bool canUndo) => Told.Add($"{from}>{to}{(learnt ? " learnt" : "")}{(canUndo ? " undo" : "")}");
    }

    private static FeedbackUtterance Utterance(string text, params Doubt[] doubts)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return new FeedbackUtterance
        {
            TMs = 1, Session = "", UtteranceId = 7, IntentId = 42, App = new FeedbackApp("notepad", "Notepad"), EndReason = EndReason.Silence, Confidence = 0.5,
            Heard = [], TypedText = text, Typed = words.Select((w, i) => new FeedbackTypedWord(w, [i], 0.5, i < doubts.Length ? doubts[i] : Doubt.None, i == words.Length - 1)).ToList(),
            Dropped = [], BoostedText = null, UnboostedText = null, UnboostedMs = null, Status = ActionStatus.Done,
        };
    }

    private async Task<Dictated> Dictate(string text, params Doubt[] doubts)
    {
        var count = _text.All.Count;
        await _text.BeforeAsync(text.Length);
        _field.Type(text);
        _text.After(() => Utterance(text, doubts));
        await Until(() => _text.All.Count > count);
        return _text.All[^1];
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 500 && !done(); i++) await Task.Delay(10);
        Assert.True(done());
    }

    private string Words(int id = 1) => string.Join(' ', _text.All.Single(d => d.Id == id).Words.Select(w => w.Text));

    private const string Sentence = "Remind Ramon about the meeting in room Buddha.";

    [Fact]
    public async Task The_words_are_there_with_how_unsure_they_were()
    {
        var said = await Dictate(Sentence, Doubt.None, Doubt.Yellow);

        Assert.Equal((1, "Notepad", true), (said.Id, said.App, said.CanChange));
        Assert.Equal(Sentence, Words());
        Assert.Equal([1], said.Words.Where(w => w.Unsure == Unsure.Yes).Select(w => w.Index));
    }

    [Fact]
    public async Task A_word_is_changed_where_it_stands_and_the_caret_goes_back()
    {
        await Dictate(Sentence, Doubt.None, Doubt.Yellow);
        _field.Type(" And more");
        var caret = _field.Caret;

        Assert.Equal(WordResult.Done, await _text.ChangeAsync(1, 1, "Raunak", misheard: false));

        Assert.Equal("Remind Raunak about the meeting in room Buddha. And more", _field.Text);
        Assert.Equal((caret + 1, 0), (_field.Caret, _field.Selected));
        Assert.Equal("Remind Raunak about the meeting in room Buddha.", Words());
        Assert.Equal(Unsure.No, _text.All[0].Words[1].Unsure); // the user has said what it is
        Assert.Equal(["Ramon>Raunak undo"], _hands.Told);
        Assert.Equal([new TypeOver("Raunak", 42, 1, '.') { Window = 1, Over = 5, Tail = Sentence.Length - "Remind Ramon".Length }], _hands.Typed);
        Assert.Equal(["Remind Raunak about the meeting in room Buddha."], _hands.Watched);
    }

    [Fact]
    public async Task The_punctuation_of_a_word_stays_unless_the_user_types_another()
    {
        await Dictate(Sentence);
        await _text.ChangeAsync(1, 7, "Gandhi", misheard: false);
        Assert.Equal("Remind Ramon about the meeting in room Gandhi.", _field.Text);
        await _text.ChangeAsync(1, 7, "Gandhi?", misheard: false);
        Assert.Equal("Remind Ramon about the meeting in room Gandhi?", _field.Text);
        Assert.Equal('?', _hands.Typed[^1].LastChar);
    }

    [Theory]
    [InlineData(0, "Ramon about the meeting in room Buddha.", '.')]
    [InlineData(1, "Remind about the meeting in room Buddha.", '.')]
    [InlineData(7, "Remind Ramon about the meeting in room.", '.')]
    public async Task A_word_is_taken_out_with_a_space_and_can_come_back(int index, string left, char last)
    {
        await Dictate(Sentence);
        var caret = _field.Caret;

        Assert.Equal(WordResult.Done, await _text.ChangeAsync(1, index, null, misheard: true));

        Assert.Equal(left, _field.Text);
        Assert.Equal(left.Length, _field.Caret);
        Assert.Equal(last, _hands.Typed[^1].LastChar);
        Assert.Equal(7, _text.All[0].Words.Count);
        Assert.Empty(_pairs.All);

        Assert.Equal(WordResult.Done, await _text.UndoAsync());
        Assert.Equal((Sentence, caret), (_field.Text, _field.Caret));
        Assert.Equal(Sentence, Words());
    }

    [Fact]
    public async Task A_word_that_was_taken_out_comes_back_although_more_was_typed_but_not_into_another_text()
    {
        await Dictate(Sentence);
        await _text.ChangeAsync(1, 1, null, misheard: false);
        _field.Type(" More.");
        Assert.Equal(WordResult.Done, await _text.UndoAsync());
        Assert.Equal(Sentence + " More.", _field.Text);

        await _text.ChangeAsync(1, 1, null, misheard: false);
        _field.PutCaret(_field, 0, 0);
        _field.Type("Please. ");
        Assert.Equal(WordResult.Done, await _text.UndoAsync());
        Assert.Equal("Please. " + Sentence + " More.", _field.Text);

        await _text.ChangeAsync(1, 1, null, misheard: false);
        _field.SelectText(_field.Text);
        _field.Type("Something else");
        Assert.Equal(WordResult.Moved, await _text.UndoAsync());
        Assert.Equal("Something else", _field.Text);
    }

    [Fact]
    public async Task A_change_can_be_taken_back_once_also_after_more_was_typed()
    {
        await Dictate(Sentence);
        await _text.ChangeAsync(1, 7, "Gandhi", misheard: false);
        _field.Type(" More.");

        Assert.Equal(WordResult.Done, await _text.UndoAsync());
        Assert.Equal(Sentence + " More.", _field.Text);
        Assert.Equal("Gandhi>Buddha", _hands.Told[^1]);
        Assert.Equal(WordResult.Gone, await _text.UndoAsync());
    }

    /// <summary>By the rules of "Learn names you correct": a name that sounds alike, twice.</summary>
    [Fact]
    public async Task A_misheard_name_is_learnt_the_second_time_and_a_change_of_mind_is_not()
    {
        for (var i = 1; i <= 3; i++) await Dictate((i == 1 ? "" : " ") + "Tell Raman about it.");

        await _text.ChangeAsync(1, 1, "Ramon", misheard: false);
        Assert.Empty(_pairs.All);
        await _text.ChangeAsync(2, 1, "Ramon", misheard: true);
        Assert.Equal(("Ramon", "Raman", 1), _pairs.All.Select(p => (p.Term, p.Heard, p.Count)).Single());
        Assert.Empty(_words.Terms);
        await _text.ChangeAsync(3, 1, "Ramon", misheard: true);
        Assert.Equal("Ramon", _words.Terms.Single().Term);
        Assert.Equal(["Raman>Ramon undo", "Raman>Ramon undo", "Raman>Ramon learnt undo"], _hands.Told);

        await _text.UndoAsync();
        Assert.Empty(_words.Terms);
        Assert.Equal(1, _pairs.All.Single().Count);
    }

    [Fact]
    public async Task With_learning_off_nothing_is_noted()
    {
        _hands.Learns = false;
        await Dictate("Tell Raman about it.");
        await _text.ChangeAsync(1, 1, "Ramon", misheard: true);
        Assert.Empty(_pairs.All);
    }

    [Fact]
    public async Task Nothing_is_typed_when_the_app_is_not_in_front_or_the_text_is_another_one()
    {
        await Dictate(Sentence);
        _field.Front = 2;
        Assert.Equal(WordResult.NotInFront, await _text.ChangeAsync(1, 1, "Rahul", misheard: false));
        _field.Front = 1;
        _field.Misplaced = true;
        Assert.Equal(WordResult.Moved, await _text.ChangeAsync(1, 1, "Rahul", misheard: false));
        _field.Misplaced = false;
        // Another box of the same window has the keyboard, and the app doesn't let it go.
        (_field.FocusedKey, _field.CanFocus) = ("find", false);
        Assert.Equal(WordResult.NotInFront, await _text.ChangeAsync(1, 1, "Rahul", misheard: false));
        _field.CanFocus = true;
        Assert.Empty(_hands.Typed);

        Assert.Equal(WordResult.Done, await _text.ChangeAsync(1, 1, "Rahul", misheard: false));
        Assert.StartsWith("Remind Rahul about", _field.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task When_nothing_was_typed_it_says_so_and_the_caret_is_back()
    {
        await Dictate(Sentence);
        var caret = _field.Caret;
        _hands.Types = false;
        Assert.Equal(WordResult.Failed, await _text.ChangeAsync(1, 1, "Rahul", misheard: true));
        Assert.Equal((Sentence, caret, 0), (_field.Text, _field.Caret, _field.Selected));
        Assert.Empty(_hands.Told);
        Assert.Empty(_pairs.All);
    }

    [Fact]
    public async Task Paused_nothing_is_read_and_nothing_changed()
    {
        await Dictate(Sentence);
        (_hands.IsPaused, _hands.IsAsleep) = (true, true);
        await Task.Delay(60);
        var reads = _field.Reads;
        await Task.Delay(150);
        Assert.Equal(reads, _field.Reads);
        Assert.Equal(WordResult.NotNow, await _text.ChangeAsync(1, 1, "Rahul", misheard: false));
        Assert.Null(await _text.PlaceAsync(1, 1));

        (_hands.IsPaused, _hands.IsAsleep) = (false, false);
        await Until(() => _field.Reads > reads);
        Assert.NotNull(await _text.PlaceAsync(1, 1));
    }

    [Fact]
    public async Task With_no_engine_nothing_is_read_or_changed_and_the_words_stay()
    {
        await Dictate(Sentence);
        _text.Connect(null);
        await Task.Delay(60);
        var reads = _field.Reads;
        await Task.Delay(100);
        Assert.Equal(reads, _field.Reads);
        Assert.Equal(WordResult.NotNow, await _text.ChangeAsync(1, 1, "Rahul", misheard: false));
        Assert.Equal(Sentence, Words());
    }

    /// <summary>An app that writes the words in another way, or not at all.</summary>
    [Fact]
    public async Task A_document_that_does_not_have_the_words_is_not_read_again()
    {
        await _text.BeforeAsync(5);
        _field.Type("Something else");
        _text.After(() => Utterance("Words that never came"));
        await Until(() => _text.All.Count == 1);
        Assert.False(_text.All[0].CanChange);
        await Task.Delay(60);
        var reads = _field.Reads;
        await Task.Delay(150);
        Assert.Equal(reads, _field.Reads);
    }

    [Fact]
    public async Task Only_the_window_in_front_is_read()
    {
        await Dictate(Sentence);
        _field.Front = 2;
        await Task.Delay(60);
        var reads = _field.Reads;
        await Task.Delay(100);
        Assert.Equal(reads, _field.Reads);
    }

    [Fact]
    public async Task Five_minutes_after_the_last_dictation_nothing_is_read_any_more()
    {
        await Dictate(Sentence);
        _clock.NowMs += (long)DictatedText.FollowedFor.TotalMilliseconds + 1;
        await Until(() => !_text.IsFollowing);
        var reads = _field.Reads;
        await Task.Delay(100);
        Assert.Equal(reads, _field.Reads);
        Assert.False(_text.All[0].CanChange);
        Assert.Equal(WordResult.Gone, await _text.ChangeAsync(1, 1, "Rahul", misheard: false));

        // The next dictation is followed again, and the words from before are still there to read.
        await Dictate(" Once more.");
        Assert.Equal([false, true], _text.All.Select(d => d.CanChange));
        Assert.Equal(2, _opened);
    }

    [Fact]
    public async Task Off_it_reads_nothing_and_switched_off_it_forgets()
    {
        await Dictate(Sentence);
        _text.Use(panel: false, marks: false);
        Assert.Empty(_text.All);
        Assert.False(_text.IsFollowing);
        var reads = _field.Reads;
        await _text.BeforeAsync(5);
        _field.Type("Words.");
        _text.After(() => Utterance("Words."));
        await Task.Delay(60);
        Assert.Equal(reads, _field.Reads);
        Assert.Empty(_text.All);

        _text.Use(panel: true, marks: false);
        Assert.Empty(_text.All);
    }

    [Fact]
    public async Task Without_the_panel_the_marks_keep_no_words()
    {
        _text.Use(panel: false, marks: true);
        await _text.BeforeAsync(5);
        _field.Type("Words.");
        _text.After(() => Utterance("Words."));
        await Task.Delay(60);
        Assert.True(_text.IsFollowing);
        Assert.Empty(_text.All);
    }

    /// <summary>A word that was put right from the panel has a green line for a few seconds, also when it was not unsure; then it has none.</summary>
    [Fact]
    public async Task A_word_that_was_just_put_right_is_marked_for_a_moment()
    {
        IReadOnlyList<WordMark> marks = [];
        _text.MarksMoved += now => marks = now.Marks;
        _text.Use(panel: true, marks: true);
        await Dictate(Sentence, Doubt.None, Doubt.None, Doubt.None, Doubt.None, Doubt.None, Doubt.None, Doubt.None, Doubt.Red);
        await Until(() => marks.Count == 1);
        Assert.Equal(WordResult.Done, await _text.ChangeAsync(1, 1, "Raunak", misheard: false));
        await Until(() => marks.Count == 2);
        Assert.Equal([true, false], marks.Select(m => m.IsFixed));
        Assert.Equal(Unsure.Very, marks[1].Unsure);
        _clock.NowMs += DocumentTracker.FixedForMs;
        await Until(() => marks.Count == 1);
        Assert.False(marks[0].IsFixed);
        // Taken back, it is not put right any more; and one that is taken out has no place.
        Assert.Equal(WordResult.Done, await _text.ChangeAsync(1, 1, "Rahul", misheard: false));
        await Until(() => marks.Count == 2);
        Assert.Equal(WordResult.Done, await _text.UndoAsync());
        await Until(() => marks.All(m => !m.IsFixed));
        Assert.Equal(WordResult.Done, await _text.ChangeAsync(1, 2, null, misheard: false));
        await Task.Delay(100);
        Assert.DoesNotContain(marks, m => m.IsFixed);
    }

    /// <summary>Step 7: the marks in the document follow the words, and go with the reason for them.</summary>
    [Fact]
    public async Task The_unsure_words_are_marked_where_they_stand_until_they_are_changed_or_right()
    {
        var marks = "";
        _text.MarksMoved += now => marks = string.Join(' ', now.Marks.Select(m => $"{m.Unsure}@{m.X},{m.Y}"));
        await Dictate(Sentence, Doubt.None, Doubt.Yellow, Doubt.None, Doubt.None, Doubt.None, Doubt.None, Doubt.None, Doubt.Red);
        await Task.Delay(400);
        Assert.Equal("", marks); // the switch is off

        _text.Use(panel: true, marks: true);
        await Until(() => marks == "Yes@70,40 Very@390,40");
        _field.Scrolled = 15;
        await Until(() => marks == "Yes@70,25 Very@390,25");
        (_hands.IsAsleep, _hands.IsPaused) = (true, true);
        await Until(() => marks == "");
        (_hands.IsAsleep, _hands.IsPaused) = (false, false);
        await Until(() => marks == "Yes@70,25 Very@390,25");

        await _text.ChangeAsync(1, 1, "Rahul", misheard: false);
        _clock.NowMs += DocumentTracker.FixedForMs; // until then it has the green line of a word that was put right
        await Until(() => marks == "Very@390,25");
        _text.SayItIsRight(1, 7);
        await Until(() => marks == "");
        Assert.Single(_text.All);
    }

    [Fact]
    public async Task The_marks_go_with_their_window_and_when_they_are_switched_off()
    {
        var marks = 0;
        _text.MarksMoved += now => marks = now.Marks.Count;
        _text.Use(panel: false, marks: true);
        await _text.BeforeAsync(5);
        _field.Type("Ask Ramon.");
        _text.After(() => Utterance("Ask Ramon.", Doubt.None, Doubt.Red));
        await Until(() => marks == 1);
        _field.Front = 2;
        await Until(() => marks == 0);
        _field.Front = 1;
        await Until(() => marks == 1);
        _text.Use(panel: false, marks: false);
        Assert.Equal(0, marks);
    }

    [Fact]
    public async Task Words_the_user_deletes_go_and_what_they_type_over_one_shows()
    {
        await Dictate(Sentence, Doubt.None, Doubt.Red);
        _field.SelectText("Ramon");
        _field.Type("Rahul");
        await Until(() => Words().StartsWith("Remind Rahul", StringComparison.Ordinal));
        Assert.Equal(Unsure.No, _text.All[0].Words[1].Unsure);
        _field.SelectText(_field.Text);
        _field.Type("");
        await Until(() => _text.All.Count == 0);
    }

    [Fact]
    public async Task A_word_that_is_right_is_not_marked_any_more()
    {
        await Dictate(Sentence, Doubt.None, Doubt.Red);
        _text.SayItIsRight(1, 1);
        Assert.Equal(Unsure.No, _text.All[0].Words[1].Unsure);
        Assert.Empty(_hands.Typed);
    }

    /// <summary>Each engine counts from 1. The panel keeps the words over a new start, and must not change the new engine's dictation with the same number.</summary>
    [Fact]
    public async Task A_word_from_before_a_new_start_has_no_number_for_the_new_engine()
    {
        await Dictate(Sentence);
        var next = new Hands(this);
        _text.Connect(next);
        Assert.Equal(WordResult.Done, await _text.ChangeAsync(1, 1, "Raunak", misheard: false));
        Assert.Equal(-1, Assert.Single(next.Typed).IntentId);
    }

    /// <summary>An app that hangs: the words go in at once, and only aren't followed.</summary>
    [Fact]
    public async Task Typing_does_not_wait_for_an_app_that_does_not_answer()
    {
        using var hangs = new ManualResetEventSlim();
        using var text = new DictatedText(() =>
        {
            hangs.Wait(TimeSpan.FromSeconds(20));
            return _field;
        }, () => ([], []), _clock) { Patience = TimeSpan.FromMilliseconds(100) };
        text.Use(panel: true, marks: false);
        text.Connect(_hands);

        var waited = System.Diagnostics.Stopwatch.StartNew();
        await text.BeforeAsync(5);
        Assert.InRange(waited.ElapsedMilliseconds, 50, 15_000); // it hangs for twenty seconds, and the patience is a tenth of one
        _field.Type("Hello there.");
        waited.Restart();
        text.After(() => Utterance("Hello there."));
        Assert.InRange(waited.ElapsedMilliseconds, 0, 200);
        Assert.True(text.All.Count == 0);
        hangs.Set();

        await Until(() => text.All.Count == 1);
        Assert.False(text.All[0].CanChange);
        Assert.Equal(["Hello", "there."], text.All[0].Words.Select(w => w.Text));
    }

    /// <summary>The engine's own loop calls this: whatever goes wrong here must not take the sentence with it.</summary>
    [Fact]
    public async Task An_error_in_here_never_gets_to_the_engine()
    {
        using var text = new DictatedText(() => throw new InvalidOperationException("no UI Automation"), () => ([], []), _clock);
        text.Use(panel: true, marks: true);
        text.Connect(_hands);
        await text.BeforeAsync(5);
        text.After(() => throw new InvalidOperationException("no words"));
        await text.BeforeAsync(5);
        text.After(() => Utterance("Hello there."));
        await Until(() => text.All.Count == 1);
        Assert.False(text.All[0].CanChange);
    }

    [Fact]
    public async Task Two_dictations_right_after_each_other_are_both_followed()
    {
        await _text.BeforeAsync(5);
        _field.Type("One two.");
        _text.After(() => Utterance("One two."));
        await _text.BeforeAsync(5);
        _field.Type(" Three four.");
        _text.After(() => Utterance(" Three four."));
        await Until(() => _text.All.Count == 2);
        Assert.Equal([true, true], _text.All.Select(d => d.CanChange));
        Assert.Equal(WordResult.Done, await _text.ChangeAsync(1, 1, "2", misheard: false));
        Assert.Equal("One 2. Three four.", _field.Text);
        Assert.Equal('.', _hands.Typed[^1].LastChar);
    }

    // ---- Suggestions ------------------------------------------------------------------------------------------------

    private static IReadOnlyList<string> For(string word, (string Term, string[] Heard)[] words, params (string Term, string Heard, int Count)[] fixes) =>
        WordSuggestions.For(word, [.. words.Select(w => new UserTerm(w.Term, w.Heard))], [.. fixes.Select((f, i) => new CorrectionPairs.Seen(f.Term, f.Heard, f.Count, i))]);

    [Fact]
    public void Suggestions_are_the_users_words_that_sound_alike()
    {
        var words = ((string, string[])[])[("Raman", []), ("Priya", []), ("Buddha", []), ("Rahul", ["Ramon"]), ("Kubernetes", [])];
        Assert.Equal(["Rahul", "Raman"], For("Ramon", words));
        Assert.Equal([], For("Friday", words));
        Assert.Equal([], For("meeting", words));
        Assert.Equal(["Buddha"], For("Budda", words));
        Assert.Equal(["Kubernetes"], For("Cubernetes", words));
    }

    [Fact]
    public void What_the_user_changed_this_word_to_before_comes_first_and_there_are_at_most_three()
    {
        Assert.Equal(["Rahul", "Raunak"], For("Ramon", [], ("Raunak", "ramon", 1), ("Rahul", "Ramon", 3)));
        Assert.Equal(3, For("Ramon", [("Raman", []), ("Romain", []), ("Ramona", []), ("Raymon", [])]).Count);
        Assert.Equal([], For("Ramon", [("Ramon", [])]));
        Assert.Equal(["ramon"], For("Ramon", [("ramon", [])])); // only written in another way
    }

    [Fact]
    public void An_everyday_word_and_numbers_get_none_that_only_sound_alike()
    {
        Assert.Equal([], For("there", [("Theyre", [])]));
        Assert.Equal([], For("3:30", [("330", [])]));
        Assert.Equal([], For("room", [("Rahim", [])]));
        Assert.Equal([], For("", [("Raman", [])]));
    }
}
