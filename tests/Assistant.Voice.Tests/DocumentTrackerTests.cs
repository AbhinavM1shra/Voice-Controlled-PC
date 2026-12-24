using Assistant.Contracts;
using Assistant.Feedback;
using Assistant.Understand.Config;
using Assistant.Understand.Feedback;

namespace Assistant.Voice.Tests;

/// <summary>
/// Feedback experiment 1, step 3 (15 Dec 2026): following dictated words in the document, on a
/// fake field (its text, caret and selection), with app time in the test's hands.
/// </summary>
public class DocumentTrackerTests
{
    /// <summary>A text field as UI Automation would read it.</summary>
    private sealed class FakeField : IDocumentText
    {
        public string Text { get; set; } = "";

        public int Caret { get; set; }

        public int Selected { get; set; }

        /// <summary>Readings that fail (an app not answering, a closed window).</summary>
        public bool Gone { get; set; }

        public string? NoText { get; set; }

        /// <summary>Texts the next readings show first (Block 10's keys still on their way).</summary>
        public Queue<string> Late { get; } = new();

        public object Element { get; } = new();

        public int Reads { get; private set; }

        /// <summary>Select finds other text where the word should be (UI Automation's positions disagree).</summary>
        public bool Misplaced { get; set; }

        /// <summary>The window in front (the field's is 1).</summary>
        public nint Front { get; set; } = 1;

        /// <summary>The focused field's key ("field-1" is the field dictated into).</summary>
        public string FocusedKey { get; set; } = "field-1";

        /// <summary>Chrome's address bar (17 Dec 2026): one line, and it reads as its own name when empty.</summary>
        public string? Name { get; set; }

        public bool OneLine { get; set; }

        private string Shown => Text.Length == 0 && Name is not null ? Name : Text;

        public DocumentRead? ReadFocused() => Gone ? null
            : new DocumentRead(Element, FocusedKey, 1, "notepad", NoText is null ? Shown : null, NoText) { Name = Name, OneLine = OneLine };

        public string? Read(object element)
        {
            Reads++;
            if (Gone) return null;
            return Late.TryDequeue(out var early) ? early : Shown;
        }

        public bool Select(object element, int start, string expected)
        {
            if (Misplaced || start < 0 || start + expected.Length > Text.Length || Text.Substring(start, expected.Length) != expected) return false;
            (Caret, Selected) = (start, expected.Length);
            return true;
        }

        /// <summary>The app does not say what is selected this time.</summary>
        public bool NoSelection { get; set; }

        public (int Start, string Text)? Selection(object element) => NoSelection ? null : (Caret, Text.Substring(Caret, Selected));

        public nint Foreground() => Front;

        /// <summary>Types at the caret, over the selection.</summary>
        public void Type(string text)
        {
            Text = Text[..Caret] + text + Text[(Caret + Selected)..];
            Caret += text.Length;
            Selected = 0;
        }

        /// <summary>Selects <paramref name="what"/> (its first occurrence from <paramref name="from"/>).</summary>
        public void SelectText(string what, int from = 0) => (Caret, Selected) = (Text.IndexOf(what, from, StringComparison.Ordinal), what.Length);

        public void Backspace()
        {
            if (Selected > 0)
            {
                Type("");
                return;
            }
            Text = Text[..(Caret - 1)] + Text[Caret..];
            Caret--;
        }
    }

    private readonly FakeField _field = new();
    private readonly FixedClock _clock = new();
    private readonly List<WordChange> _changes = [];
    private readonly DocumentTracker _tracker;
    private int _ids;

    public DocumentTrackerTests()
    {
        _tracker = new DocumentTracker(_field, new FeedbackConfig { RecentUtterances = 3 }, _clock, TimeSpan.FromMilliseconds(1000)); // room for a slow PC: it looks every 50 ms
        _tracker.WordChanged += _changes.Add;
    }

    private static FeedbackUtterance Utterance(int id, string text, params Doubt[] doubts)
    {
        var tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return new FeedbackUtterance
        {
            TMs = 1000, Session = "s1", UtteranceId = id, IntentId = id, App = new FeedbackApp("notepad", "Notepad"),
            EndReason = EndReason.Silence, Confidence = 0.5,
            Heard = tokens.Select((t, i) => new FeedbackHeardWord(t.ToLowerInvariant(), 0.9, i == tokens.Length - 1)).ToList(),
            TypedText = text,
            Typed = tokens.Select((t, i) => new FeedbackTypedWord(t, [i], 0.9, i < doubts.Length ? doubts[i] : Doubt.None, i == tokens.Length - 1)).ToList(),
            Dropped = [], BoostedText = null, UnboostedText = null, UnboostedMs = null, Status = ActionStatus.Done,
        };
    }

    /// <summary>A dictation as the session runs it: read, Block 10 types, read again.</summary>
    private async Task<UtteranceView?> Dictate(string text, string? landed = null)
    {
        await _tracker.BeforeTypingAsync();
        _field.Type(landed ?? text);
        return await _tracker.AfterTypingAsync(Utterance(++_ids, text));
    }

    /// <summary>App time moves on and the 300 ms reading runs.</summary>
    private async Task Later(int ms)
    {
        _clock.NowMs += ms;
        await _tracker.PollAsync();
    }

    /// <summary>A reading sees the change, and a later one, once the word has stayed so, reports it.</summary>
    private async Task Settled()
    {
        await Later(300);
        await Later(DocumentTracker.SettleMs);
    }

    private WordView Word(int utterance, int index) => _tracker.Utterances.Single(u => u.UtteranceId == utterance).Words[index];

    [Fact]
    public async Task Typed_words_are_found_where_Block_10_typed_them()
    {
        _field.Text = "Dear Priya, ";
        _field.Caret = _field.Text.Length;

        var view = await Dictate("see you Friday.");

        Assert.NotNull(view);
        Assert.Null(view.NotFollowed);
        Assert.Equal(["see", "you", "Friday."], view.Words.Select(w => w.Now));
        Assert.All(view.Words, w => Assert.Equal(WordState.Live, w.State));
    }

    [Fact]
    public async Task A_dictation_normal_mode_would_drop_keeps_its_reason_for_the_panel()
    {
        // Round 2, step 2: the panel shows it in grey italics; it is followed like any other.
        await _tracker.BeforeTypingAsync();
        _field.Type("Mm-hmm.");
        var view = await _tracker.AfterTypingAsync(Utterance(++_ids, "Mm-hmm.", Doubt.Red) with { WouldDrop = true, WouldDropReason = WouldDropReason.Noise });
        var clear = await Dictate("see you Friday.");

        Assert.Equal(WouldDropReason.Noise, view!.WouldDrop);
        Assert.Equal(WordState.Live, Assert.Single(view.Words).State);
        Assert.Null(clear!.WouldDrop);
        Assert.Equal([WouldDropReason.Noise, null], _tracker.Utterances.Select(u => u.WouldDrop));
        Assert.Contains("dropped as noise", FeedbackPanel.WouldDropTip(WouldDropReason.Noise), StringComparison.Ordinal);
        Assert.Contains("held back", FeedbackPanel.WouldDropTip(WouldDropReason.Unsure), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_same_word_typed_again_is_placed_at_the_caret()
    {
        // "see you" was there; "you" is dictated after "see": the first "you" is the new one.
        _field.Text = "see you";
        _field.Caret = 3;
        await Dictate("you", landed: " you");

        _field.Caret = _field.Text.Length;
        _field.Backspace(); // the tester takes the old "you" away, letter by letter
        _field.Backspace();
        _field.Backspace();
        await Settled();

        Assert.Empty(_changes);
        Assert.Equal("you", Word(1, 0).Now);
    }

    [Fact]
    public async Task A_deleted_word_is_reported_once_it_settles()
    {
        await Dictate("see you Friday.");
        _clock.NowMs = 5000;

        _field.SelectText("you ");
        _field.Backspace();
        await Later(300);
        Assert.Empty(_changes);
        Assert.Equal(WordState.Deleted, Word(1, 1).State); // shown struck through at once

        await Settled();
        var change = Assert.Single(_changes);
        Assert.Equal((FeedbackActionKind.Deleted, "you", null, 1), (change.Action, change.Before, change.After, change.WordIndex));
        Assert.Equal(5300 - 1000, change.MsSinceTyped); // typed at 1000, first changed at 5300
        Assert.Equal("Friday.", Word(1, 2).Now);
    }

    [Fact]
    public async Task Typing_over_a_word_letter_by_letter_is_one_replacement()
    {
        await Dictate("see you Friday.");

        _field.SelectText("Friday.");
        foreach (var next in new[] { "M", "o", "n", "d", "a", "y", "." })
        {
            _field.Type(next);
            await Later(300);
        }
        Assert.Empty(_changes);
        Assert.Equal("Monday.", Word(1, 2).Now);

        await Settled();
        var change = Assert.Single(_changes);
        Assert.Equal((FeedbackActionKind.Replaced, "Friday.", "Monday."), (change.Action, change.Before, change.After));
    }

    [Fact]
    public async Task Backspacing_a_word_away_and_typing_another_is_one_replacement()
    {
        await Dictate("call Rahl now");

        _field.Caret = "call Rahl".Length;
        for (var i = 0; i < 4; i++)
        {
            _field.Backspace();
            await Later(200);
        }
        foreach (var c in "Rahul")
        {
            _field.Type(c.ToString());
            await Later(200);
        }
        await Settled();

        var change = Assert.Single(_changes);
        Assert.Equal((FeedbackActionKind.Replaced, "Rahl", "Rahul"), (change.Action, change.Before, change.After));
        Assert.Equal("Rahul", Word(1, 1).Now);
    }

    [Fact]
    public async Task A_word_changed_and_changed_back_is_not_reported()
    {
        await Dictate("see you Friday.");

        _field.SelectText("you");
        _field.Type("u");
        await Later(300);
        _field.SelectText("u", 4);
        _field.Type("you");
        await Settled();

        Assert.Empty(_changes);
    }

    [Fact]
    public async Task A_replaced_word_reports_its_next_change_from_the_new_text()
    {
        await Dictate("call Rahl now");
        _field.SelectText("Rahl");
        _field.Type("Rahul");
        await Settled();
        _field.SelectText("Rahul");
        _field.Type("");
        await Settled();

        Assert.Equal([(FeedbackActionKind.Replaced, "Rahl", "Rahul"), (FeedbackActionKind.Deleted, "Rahul", null)],
            _changes.Select(c => (c.Action, c.Before, c.After)));
    }

    [Fact]
    public async Task Block_10s_next_dictation_is_not_taken_for_the_testers_typing()
    {
        await Dictate("Hello.");
        await Later(300);

        await Dictate("How are you.", landed: " How are you."); // Block 10 adds the space
        await Settled();

        Assert.Empty(_changes);
        Assert.Equal("Hello.", Word(1, 0).Now);
        Assert.Equal(["How", "are", "you."], _tracker.Utterances[1].Words.Select(w => w.Now));
    }

    [Fact]
    public async Task Typing_Block_10_did_for_something_else_is_not_the_testers_either()
    {
        await Dictate("Hello.");

        await _tracker.BeforeTypingAsync();
        _field.Type("x");
        await _tracker.AfterTypingAsync(null);
        await Settled();

        Assert.Empty(_changes);
    }

    [Fact]
    public async Task Text_typed_elsewhere_moves_the_words_along_unreported()
    {
        await Dictate("see you Friday.");

        _field.Caret = 0;
        _field.Type("Dear Priya, ");
        await Settled();

        Assert.Empty(_changes);
        Assert.Equal(["see", "you", "Friday."], _tracker.Utterances[0].Words.Select(w => w.Now));
    }

    [Fact]
    public async Task A_word_cut_and_pasted_in_one_go_is_moved_at_once()
    {
        await Dictate("send Rahul the file");

        _field.Text = "send the file Rahul";
        await Later(300);

        var change = Assert.Single(_changes);
        Assert.Equal((FeedbackActionKind.Moved, "Rahul", "Rahul"), (change.Action, change.Before, change.After));
        Assert.Equal(WordState.Live, Word(1, 1).State);
    }

    [Fact]
    public async Task Keys_that_reach_the_document_late_are_waited_for()
    {
        await _tracker.BeforeTypingAsync();
        _field.Late.Enqueue("");
        _field.Late.Enqueue("Hel");
        _field.Type("Hello there.");

        var view = await _tracker.AfterTypingAsync(Utterance(1, "Hello there."));

        Assert.Null(view!.NotFollowed);
        Assert.Equal(["Hello", "there."], view.Words.Select(w => w.Now));
    }

    [Fact]
    public async Task Words_that_never_arrive_are_shown_without_places()
    {
        await _tracker.BeforeTypingAsync();
        _field.Type("Something else");

        var view = await _tracker.AfterTypingAsync(Utterance(1, "Hello there."));

        Assert.Equal("the typed words were not found in the field", view!.NotFollowed);
        Assert.All(view.Words, w => Assert.Equal(WordState.NotFollowed, w.State));
    }

    [Fact]
    public async Task A_field_without_a_text_pattern_is_not_followed_and_says_why()
    {
        _field.NoText = "notepad gives no text pattern for this field";

        var view = await Dictate("Hello there.");

        Assert.Equal("not followed: notepad gives no text pattern for this field", view!.NotFollowed);
        Assert.Equal(["Hello", "there."], view.Words.Select(w => w.Typed));
        Assert.All(view.Words, w => Assert.Equal(WordState.NotFollowed, w.State));
    }

    [Fact]
    public async Task A_field_that_stops_answering_is_given_up_after_about_three_seconds()
    {
        await Dictate("Hello there.");

        _field.Gone = true;
        for (var i = 0; i < DocumentTracker.GoneAfter - 1; i++) await Later(300);
        Assert.Null(_tracker.Utterances[0].NotFollowed);
        await Later(300);

        Assert.Equal("the field is gone", _tracker.Utterances[0].NotFollowed);
        Assert.Empty(_changes); // closing the window deletes nothing
    }

    [Fact]
    public async Task Words_of_two_dictations_gone_in_one_edit_are_cleared_not_deleted()
    {
        // 15 Dec 2026 live run: select all and delete made 21 "corrections".
        _field.Text = "Notes: ";
        _field.Caret = _field.Text.Length;
        await Dictate("Hello everyone.");
        await Dictate("Very good.", landed: " Very good.");

        _field.SelectText("Hello everyone. Very good.");
        _field.Backspace();
        await Settled();

        Assert.Equal(4, _changes.Count);
        Assert.All(_changes, c => Assert.Equal((FeedbackActionKind.Cleared, FeedbackHow.Edit, (string?)null), (c.Action, c.How, c.After)));
        Assert.All(_tracker.Utterances.SelectMany(u => u.Words), w => Assert.Equal(WordState.Deleted, w.State));
    }

    [Fact]
    public async Task A_field_left_empty_clears_its_words()
    {
        // A chat message sent: the box empties.
        await Dictate("See you soon.");

        _field.Text = "";
        _field.Caret = 0;
        await Settled();

        Assert.Equal(["See", "you", "soon."], _changes.Select(c => c.Before));
        Assert.All(_changes, c => Assert.Equal(FeedbackActionKind.Cleared, c.Action));
    }

    [Fact]
    public async Task A_whole_dictation_deleted_among_others_is_still_a_correction()
    {
        _field.Text = "Notes: ";
        _field.Caret = _field.Text.Length;
        await Dictate("Okay.");
        await Dictate("Call Rahul.", landed: " Call Rahul.");

        _field.SelectText("Okay. ");
        _field.Backspace();
        await Settled();

        var change = Assert.Single(_changes);
        Assert.Equal((FeedbackActionKind.Deleted, "Okay."), (change.Action, change.Before));
    }

    [Fact]
    public async Task Text_typed_over_everything_is_not_taken_for_the_cleared_words()
    {
        await Dictate("One two.");
        await Dictate("Three.", landed: " Three.");

        _field.SelectText(_field.Text);
        _field.Type("Fresh start");
        await Settled();

        Assert.Equal(3, _changes.Count);
        Assert.All(_changes, c => Assert.Equal(FeedbackActionKind.Cleared, c.Action));
    }

    [Fact]
    public async Task Only_the_last_few_dictations_are_followed()
    {
        foreach (var text in new[] { "One.", " Two.", " Three.", " Four." }) await Dictate(text.Trim(), landed: text);

        Assert.Equal([2, 3, 4], _tracker.Utterances.Select(u => u.UtteranceId));
        _field.SelectText("One.");
        _field.Type("");
        await Settled();
        Assert.Empty(_changes);
    }

    [Fact]
    public async Task Nothing_is_read_while_Block_10_is_typing()
    {
        await Dictate("Hello.");
        await _tracker.BeforeTypingAsync();
        var reads = _field.Reads;

        _field.Type(" More");
        await Later(300);

        Assert.Equal(reads, _field.Reads);
        Assert.Empty(_changes);
    }

    [Fact]
    public async Task At_the_end_changes_not_yet_settled_are_reported()
    {
        await Dictate("see you Friday.");
        _field.SelectText("you ");
        _field.Type("");
        await Later(300);

        await _tracker.FlushAsync();

        Assert.Equal(FeedbackActionKind.Deleted, Assert.Single(_changes).Action);
    }

    [Fact]
    public async Task A_dictation_typed_over_a_followed_word_stops_following_it_silently()
    {
        await Dictate("call Rahl now");

        _field.SelectText("Rahl"); // selected, then "Rahul" dictated over it
        await _tracker.BeforeTypingAsync();
        _field.Type("Rahul");
        await _tracker.AfterTypingAsync(Utterance(++_ids, "Rahul"));
        await Settled();

        Assert.Empty(_changes);
        Assert.Equal(WordState.NotFollowed, Word(1, 1).State);
        Assert.Equal("now", Word(1, 2).Now);
    }

    // Round 3, step 1a (17 Dec 2026): one-line fields. Sessions 20261215-181113-1536 and 20261215-193759-b1d0, where
    // Chrome's address bar emptied or went to a website and its words were logged as corrections.

    private void AddressBar() => (_field.Name, _field.OneLine) = ("Address and search bar", true);

    private FeedbackReport Report(params string[] texts) => FeedbackReport.Build(
        texts.Select((t, i) => Utterance(i + 1, t)),
        _changes.Select(c => FeedbackLog.Action("s1", c, 5000)));

    [Theory]
    [InlineData("Yeah.")] // 1536, utterance 7: "Yeah." -> "Address and search bar"
    [InlineData("Accession.")] // utterance 11
    [InlineData("Yes.")] // utterance 12, and b1d0 utterance 21
    public async Task An_emptied_address_bar_reads_as_its_name_and_its_word_is_cleared(string word)
    {
        AddressBar();
        var view = await Dictate(word);
        Assert.Equal(word, view!.Words[0].Now); // typed into a field that read "Address and search bar"

        _field.SelectText(word);
        _field.Backspace();
        await Settled();

        var change = Assert.Single(_changes);
        Assert.Equal((FeedbackActionKind.Cleared, word, (string?)null), (change.Action, change.Before, change.After));
        Assert.Equal(0, Report(word).Corrected);

        // The next words typed there by hand are not the old word's new text (utterance 12: "Yes." -> "10.").
        _field.Type("10.162.");
        await Settled();
        Assert.Single(_changes);
    }

    [Fact]
    public async Task An_address_bar_backspaced_away_word_by_word_is_cleared_as_a_whole()
    {
        // 1536, utterance 4: "that", "was." deleted, then "Okay," -> "Address and search bar".
        AddressBar();
        await Dictate("Okay, but that was.");

        _field.SelectText(" that was.");
        _field.Backspace();
        await Later(600);
        _field.SelectText(_field.Text);
        _field.Backspace();
        await Settled();

        Assert.Equal(["Okay,", "but", "that", "was."], _changes.Select(c => c.Before).Order(StringComparer.Ordinal).OrderBy(b => Array.IndexOf(["Okay,", "but", "that", "was."], b)));
        Assert.All(_changes, c => Assert.Equal((FeedbackActionKind.Cleared, (string?)null), (c.Action, c.After)));
    }

    [Fact]
    public async Task A_word_already_reported_deleted_is_taken_back_when_the_rest_of_the_bar_follows()
    {
        // 1536, utterance 17: "clear." was reported deleted 1.2 s before the bar was empty.
        AddressBar();
        const string Said = "I tap in the clear.";
        await Dictate(Said);

        foreach (var gone in new[] { " clear.", " the", " in" })
        {
            _field.SelectText(gone);
            _field.Backspace();
            await Later(600);
        }
        Assert.Equal((FeedbackActionKind.Deleted, "clear."), (Assert.Single(_changes).Action, _changes[0].Before));
        _field.SelectText(_field.Text);
        _field.Backspace();
        await Settled();

        Assert.Equal(6, _changes.Count); // "clear." twice: deleted, then cleared
        Assert.All(_changes.Skip(1), c => Assert.Equal(FeedbackActionKind.Cleared, c.Action));
        Assert.Equal((0, 5), (Report(Said).Corrected, Report(Said).Cleared));
    }

    [Fact]
    public async Task Going_to_a_website_clears_the_words_in_the_address_bar()
    {
        // b1d0, utterance 22.
        AddressBar();
        await Dictate("I am open in dictation mode.");

        _field.Text = "claude.ai/chat/c2001171-24a1-480a-b4a0-eca17be5c747";
        _field.Caret = 0;
        await Settled();

        Assert.Equal(6, _changes.Count);
        Assert.All(_changes, c => Assert.Equal(FeedbackActionKind.Cleared, c.Action));
    }

    [Fact]
    public async Task One_change_over_the_whole_of_a_one_line_field_clears_it()
    {
        _field.OneLine = true; // a search box
        await Dictate("cheap phones");

        _field.SelectText(_field.Text);
        foreach (var c in "weather today")
        {
            _field.Type(c.ToString());
            await Later(100);
        }
        await Settled();

        Assert.Equal(2, _changes.Count);
        Assert.All(_changes, c => Assert.Equal(FeedbackActionKind.Cleared, c.Action));
    }

    [Fact]
    public async Task A_word_fixed_in_a_one_line_field_is_still_a_correction()
    {
        _field.OneLine = true;
        await Dictate("tickets for Rahl");

        _field.SelectText("Rahl");
        _field.Type("Rahul");
        await Settled();

        var change = Assert.Single(_changes);
        Assert.Equal((FeedbackActionKind.Replaced, "Rahl", "Rahul"), (change.Action, change.Before, change.After));
    }

    [Fact]
    public async Task In_a_document_one_dictation_typed_over_by_hand_is_still_a_correction()
    {
        await Dictate("Riya.");

        _field.SelectText("Riya.");
        _field.Type("Karthik.");
        await Settled();

        Assert.Equal(FeedbackActionKind.Replaced, Assert.Single(_changes).Action);
    }

    [Theory]
    [InlineData("expanded=false;multiline=false;required=false", null, 24, "", true)] // Chrome's address bar, an input box
    [InlineData("expanded=false;multiline=true;required=false", null, 18, "Chat box", false)] // a chat box of one line so far
    [InlineData(null, 0x50010080, 600, "", true)] // a Win32 edit: its style says (ES_AUTOHSCROLL)
    [InlineData(null, 0x50010044, 22, "", false)] // ES_MULTILINE
    [InlineData("", null, 32, "find this", true)] // a WinUI search box
    [InlineData("", null, 32, "two\rlines", false)]
    [InlineData("", null, 300, "", false)]
    public void One_line_fields_are_told_from_the_rest(string? aria, int? style, double height, string text, bool oneLine) =>
        Assert.Equal(oneLine, UiaDocumentText.IsOneLine(aria, style, height, text));

    // Round 3, step 1b (17 Dec 2026): a dictation typed over the word the panel had selected.

    private async Task<UtteranceView?> DictateOverSelected(int word, string text)
    {
        Assert.Equal(PanelResult.Done, await _tracker.SelectAsync(new WordRef(1, 1, word)));
        _changes.Clear();
        return await Dictate(text);
    }

    [Theory]
    [InlineData("Rahul", true)]
    [InlineData("Rahul Kumar Singh", true)] // three words
    [InlineData("Yes, so here the model says that okay", false)] // 17 Dec, 20261217-155507-f6b9 utterance 4
    public async Task A_dictation_over_the_selected_word_is_a_correction_when_it_is_short(string said, bool correction)
    {
        await Dictate("call Rahl now");
        await DictateOverSelected(1, said);
        await Settled();

        Assert.Equal($"call {said} now", _field.Text);
        var change = Assert.Single(_changes);
        Assert.Equal((correction ? FeedbackActionKind.ReplacedByDictation : FeedbackActionKind.Overwritten, "Rahl", said, 2, FeedbackHow.Panel),
            (change.Action, change.Before, change.After, change.ByUtteranceId, change.How));
        Assert.Equal((1, 1, 1), (change.UtteranceId, change.IntentId, change.WordIndex));
        Assert.Equal((WordState.Deleted, true), (Word(1, 1).State, Word(1, 1).TypedOver));
        Assert.Equal("now", Word(1, 2).Now);
        var report = Report("call Rahl now", said);
        Assert.Equal(correction ? (1, 0) : (0, 1), (report.Corrected, report.Overwritten));
        Assert.Null(_tracker.Selected);
    }

    [Theory]
    [InlineData("Rahl will join. Call Candy.", 0, "Rahl", true)]
    [InlineData("Rahl will join. Call Candy.", 2, "join.", false)]
    [InlineData("Rahl will join. Call Candy.", 3, "Call", true)]
    [InlineData("Rahl will join. Call Candy.", 4, "Candy.", false)]
    public async Task Before_typing_it_says_which_word_goes(string text, int word, string over, bool startsSentence)
    {
        await Dictate(text);
        Assert.Null(await _tracker.BeforeTypingAsync());
        await _tracker.AfterTypingAsync(null);
        await _tracker.SelectAsync(new WordRef(1, 1, word));

        Assert.Equal(new SelectedWord(over, startsSentence), await _tracker.BeforeTypingAsync());
    }

    [Fact]
    public async Task A_word_selected_by_hand_is_not_the_panels()
    {
        await Dictate("call Rahl now");
        _field.SelectText("Rahl");
        Assert.Null(await _tracker.BeforeTypingAsync());
    }

    [Fact]
    public async Task A_long_dictation_is_not_read_back_while_Block_10_is_still_typing_it()
    {
        // The cause of that session's "14th" -> half a sentence: 250 characters took 7.5 s to type, and after 5 s the
        // half typed so far was read as the tester's typing.
        const string Said = "Yes, so here the model says that okay the yellow lines are the ones that it can say that maybe okay this is the correct answer";
        await Dictate("The Review meet is on the 14th of December.");
        await _tracker.SelectAsync(new WordRef(1, 1, 6));
        _changes.Clear();

        await _tracker.BeforeTypingAsync(Said.Length);
        _field.Type(Said[..60]);
        await Later(6000);
        await Later(DocumentTracker.SettleMs + 300);
        Assert.Empty(_changes);
        _field.Type(Said[60..]);
        await _tracker.AfterTypingAsync(Utterance(++_ids, Said));
        await Settled();

        Assert.Equal((FeedbackActionKind.Overwritten, "14th", Said), (Assert.Single(_changes).Action, _changes[0].Before, _changes[0].After));
    }

    [Fact]
    public async Task The_word_counts_as_selected_until_something_else_is()
    {
        await Dictate("call Rahl now");
        Assert.Null(_tracker.Selected);
        await _tracker.SelectAsync(new WordRef(1, 1, 1));
        await Later(300);
        Assert.Equal(new WordRef(1, 1, 1), _tracker.Selected); // the panel shows its hint

        var raised = 0;
        _tracker.Changed += () => raised++;
        _field.Caret = _field.Text.Length; // the tester clicks at the end of the text
        _field.Selected = 0;
        await Later(300);
        Assert.Null(_tracker.Selected);
        Assert.Equal(1, raised);

        _changes.Clear();
        await Dictate("today", landed: " today");
        await Settled();
        Assert.Empty(_changes);
        Assert.Equal("Rahl", Word(1, 1).Now);
    }

    [Fact]
    public async Task One_failed_reading_of_the_selection_does_not_lose_the_picked_word()
    {
        await Dictate("call Rahl now");
        await _tracker.SelectAsync(new WordRef(1, 1, 1));
        _field.NoSelection = true;
        await Later(300);
        Assert.Null(_tracker.Selected);
        _field.NoSelection = false;

        _changes.Clear();
        await Dictate("Rahul");
        Assert.Equal(FeedbackActionKind.ReplacedByDictation, Assert.Single(_changes).Action);
    }

    // Step 4: the panel's actions.

    /// <summary>Block 10 pressing Delete on the field (what the session's press_keys does).</summary>
    private Task<bool> PressDelete(CancellationToken _)
    {
        _field.Backspace();
        return Task.FromResult(true);
    }

    [Fact]
    public async Task Clicking_a_word_selects_it_in_the_app()
    {
        await Dictate("call Rahl now");

        Assert.Equal(PanelResult.Done, await _tracker.SelectAsync(new WordRef(1, 1, 1)));

        Assert.Equal((5, 4), (_field.Caret, _field.Selected));
        var change = Assert.Single(_changes);
        Assert.Equal((FeedbackActionKind.Selected, "Rahl", FeedbackHow.Panel), (change.Action, change.Before, change.How));
    }

    [Fact]
    public async Task A_word_not_where_it_should_be_is_text_moved_and_nothing_is_selected()
    {
        await Dictate("call Rahl now");
        _field.Caret = _field.Text.Length;
        _field.Misplaced = true;

        Assert.Equal(PanelResult.TextMoved, await _tracker.SelectAsync(new WordRef(1, 1, 1)));
        Assert.Equal(PanelResult.TextMoved, await _tracker.DeleteAsync(new WordRef(1, 1, 1), PressDelete));

        Assert.Equal("call Rahl now", _field.Text);
        Assert.Equal((13, 0), (_field.Caret, _field.Selected));
        Assert.All(_changes, c => Assert.Equal(FeedbackActionKind.TextMoved, c.Action));
        Assert.Equal(2, _changes.Count);
    }

    [Fact]
    public async Task Delete_selects_the_word_checked_and_Block_10_deletes_it()
    {
        await Dictate("call Rahl now");

        Assert.Equal(PanelResult.Done, await _tracker.DeleteAsync(new WordRef(1, 1, 1), PressDelete));
        await Settled();

        Assert.Equal("call  now", _field.Text);
        var change = Assert.Single(_changes);
        Assert.Equal((FeedbackActionKind.Deleted, "Rahl", (string?)null, FeedbackHow.Panel), (change.Action, change.Before, change.After, change.How));
        Assert.Equal(WordState.Deleted, Word(1, 1).State);
        Assert.Equal("now", Word(1, 2).Now);
        Assert.Equal(PanelResult.NotFollowed, await _tracker.DeleteAsync(new WordRef(1, 1, 1), PressDelete)); // gone already
    }

    [Fact]
    public async Task Delete_is_refused_while_another_window_is_in_front()
    {
        await Dictate("call Rahl now");
        _field.Front = 2;

        Assert.Equal(PanelResult.Busy, await _tracker.DeleteAsync(new WordRef(1, 1, 1), PressDelete));

        Assert.Equal("call Rahl now", _field.Text);
        Assert.Empty(_changes);
    }

    [Fact]
    public async Task Delete_that_Block_10_did_not_press_changes_nothing()
    {
        await Dictate("call Rahl now");

        Assert.Equal(PanelResult.Failed, await _tracker.DeleteAsync(new WordRef(1, 1, 1), _ => Task.FromResult(false)));
        await Settled();

        Assert.Equal("call Rahl now", _field.Text);
        Assert.Empty(_changes);
        Assert.Equal(WordState.Live, Word(1, 1).State);
    }

    [Fact]
    public async Task Wrong_and_right_mark_the_word_and_touch_nothing_in_the_app()
    {
        await Dictate("call Rahl now");

        Assert.Equal(PanelResult.Done, await _tracker.MarkAsync(new WordRef(1, 1, 1), wrong: true));
        Assert.Equal(PanelResult.Done, await _tracker.MarkAsync(new WordRef(1, 1, 0), wrong: false));

        Assert.Equal([(FeedbackActionKind.MarkedWrong, "Rahl"), (FeedbackActionKind.MarkedRight, "call")], _changes.Select(c => (c.Action, c.Before)));
        Assert.All(_changes, c => Assert.Equal(FeedbackHow.Panel, c.How));
        Assert.Equal((true, false), (Word(1, 1).Marked, Word(1, 0).Marked));
        Assert.Equal("call Rahl now", _field.Text);
        Assert.Equal(PanelResult.NotFollowed, await _tracker.MarkAsync(new WordRef(9, 9, 0), wrong: true));
    }

    [Fact]
    public async Task Words_not_followed_can_still_be_marked_but_not_selected()
    {
        _field.NoText = "notepad gives no text pattern for this field";
        await Dictate("call Rahl now");

        Assert.Equal(PanelResult.NotFollowed, await _tracker.SelectAsync(new WordRef(1, 1, 1)));
        Assert.Equal(PanelResult.Done, await _tracker.MarkAsync(new WordRef(1, 1, 1), wrong: true));
    }

    // Step 5: the mark hotkey.

    [Fact]
    public async Task The_mark_hotkey_marks_the_selected_dictated_words_wrong()
    {
        _field.Text = "Note: ";
        _field.Caret = 6;
        await Dictate("send five lakh to Priya");

        _field.SelectText("five lakh");
        Assert.Equal(PanelResult.Done, await _tracker.MarkSelectionAsync());

        Assert.Equal([("five", FeedbackActionKind.MarkedWrong, FeedbackHow.Hotkey), ("lakh", FeedbackActionKind.MarkedWrong, FeedbackHow.Hotkey)],
            _changes.Select(c => (c.Before, c.Action, c.How)));
        Assert.Equal([1, 2], _changes.Select(c => c.WordIndex));
        Assert.True(Word(1, 2).Marked);
    }

    [Fact]
    public async Task With_nothing_selected_the_word_at_the_caret_is_marked()
    {
        await Dictate("send five lakh to Priya");

        _field.Caret = "send fi".Length;
        _field.Selected = 0;
        Assert.Equal(PanelResult.Done, await _tracker.MarkSelectionAsync());

        Assert.Equal("five", Assert.Single(_changes).Before);
    }

    [Fact]
    public async Task Part_of_a_word_selected_marks_the_word()
    {
        await Dictate("send five lakh to Priya");

        _field.SelectText("akh");
        await _tracker.MarkSelectionAsync();

        Assert.Equal("lakh", Assert.Single(_changes).Before);
    }

    [Fact]
    public async Task A_selection_with_no_dictated_word_marks_nothing()
    {
        _field.Text = "Typed by hand. ";
        _field.Caret = _field.Text.Length;
        await Dictate("Hello there.");

        _field.SelectText("by hand");
        Assert.Equal(PanelResult.NotFollowed, await _tracker.MarkSelectionAsync());
        _field.FocusedKey = "another-field";
        _field.SelectText("Hello");
        Assert.Equal(PanelResult.NotFollowed, await _tracker.MarkSelectionAsync());

        Assert.Empty(_changes);
    }

    [Fact]
    public async Task Words_edited_since_the_last_reading_are_found_where_they_are_now()
    {
        await Dictate("see you Friday.");

        _field.Caret = 0;
        _field.Type("Dear Priya, ");
        _field.SelectText("Friday.");
        await _tracker.MarkSelectionAsync(); // no reading since the edit: it reads first

        Assert.Equal("Friday.", Assert.Single(_changes).Before);
    }

    [Fact]
    public async Task The_mark_hotkey_waits_while_Block_10_types()
    {
        await Dictate("see you Friday.");
        await _tracker.BeforeTypingAsync();

        _field.SelectText("you");
        Assert.Equal(PanelResult.Busy, await _tracker.MarkSelectionAsync());
        Assert.Empty(_changes);
    }

    [Theory]
    [InlineData("W", 0x57u)]
    [InlineData("w", 0x57u)]
    [InlineData("7", 0x37u)]
    [InlineData("F1", 0x70u)]
    [InlineData("F24", 0x87u)]
    public void Hotkey_keys_map_to_virtual_keys(string key, uint vk) => Assert.Equal(vk, MarkHotkey.VirtualKey(key));

    [Fact]
    public void Hotkey_modifiers_map_to_RegisterHotKey_flags()
    {
        Assert.Equal(3u, MarkHotkey.Modifiers(HotkeyModifiers.Ctrl | HotkeyModifiers.Alt)); // MOD_CONTROL 2 + MOD_ALT 1
        Assert.Equal(12u, MarkHotkey.Modifiers(HotkeyModifiers.Shift | HotkeyModifiers.Win));
        Assert.Throws<ArgumentException>(() => MarkHotkey.VirtualKey("F25"));
    }
}
