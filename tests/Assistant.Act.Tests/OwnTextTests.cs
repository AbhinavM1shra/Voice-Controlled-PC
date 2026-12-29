using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>"Scratch that" and "undo" never take text away that Block 10 has not typed (25 Dec 2026).</summary>
public sealed class OwnTextTests : IDisposable
{
    private readonly FakePlatform _fake = new();
    private readonly TestExecutor _run;

    public OwnTextTests() => _run = new TestExecutor(HandlerSet.Create(_fake.Platform), screen: new StaticScreen(_fake.Screen));

    public void Dispose() => _run.Dispose();

    private FakeEditor Box => _fake.Body.Editor!;

    private async Task<ActionResult> Dictate(string text)
    {
        var typed = Intents.Dictation(text);
        _last = typed.IntentId;
        return await _run.Executor.Run(typed);
    }

    private int _last;

    private async Task<ActionResult> Scratch()
    {
        var result = await _run.Executor.Run(Intents.Command(IntentAction.Delete, args: new JsonObject { ["scope"] = DeleteHandler.ScopeLastDictation, ["intent_id"] = _last, ["recovery"] = "scratch_that" }));
        ContractSchema.AssertValid(result);
        return result;
    }

    private async Task<ActionResult> Say(IntentAction action, JsonObject? args = null)
    {
        var result = await _run.Executor.Run(Intents.Command(action, args: args));
        ContractSchema.AssertValid(result);
        return result;
    }

    /// <summary>Nothing was pressed since then, the text is the same, and it says why.</summary>
    private void Nothing(ActionResult result, string why, string text)
    {
        Assert.Equal((ActionStatus.Blocked, ActionErrors.NothingToDelete, why), (result.Status, result.Error, result.Say!.Key));
        Assert.Equal(text, Box.Text);
        Assert.DoesNotContain(_fake.Input.Pressed, k => k is "Backspace" or "Ctrl+Z");
        Assert.Equal(Box.Start, Box.End); // nothing is left selected that the next key would replace
    }

    // ---- "Scratch that" ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Only_its_own_words_go()
    {
        Box.Type("Dear Ana, ");
        await Dictate("the meeting is on Friday.");
        var result = await Scratch();
        Assert.Equal((ActionStatus.Done, "Dear Ana, "), (result.Status, Box.Text));
        Assert.Equal(["Backspace"], _fake.Input.Pressed); // once, for what is selected
    }

    [Fact]
    public async Task Not_when_the_user_has_typed_on_by_hand_and_again_when_that_is_gone()
    {
        Box.Type("Dear Ana, ");
        await Dictate("the meeting is on Friday.");
        Box.Type(" Yours, Krish");
        Nothing(await Scratch(), SayKeys.FailedNotBeforeCursor, "Dear Ana, the meeting is on Friday. Yours, Krish");
        for (var i = 0; i < " Yours, Krish".Length; i++) Box.Press(Key.Backspace);
        Assert.Equal(ActionStatus.Done, (await Scratch()).Status);
        Assert.Equal("Dear Ana, ", Box.Text);
    }

    [Fact]
    public async Task Not_when_the_cursor_is_somewhere_else_and_again_when_it_is_back()
    {
        Box.Type("Dear Ana, this was written by hand and is long enough. ");
        await Dictate("Hello.");
        var all = Box.Text;
        foreach (var place in new[] { 0, 9, 30, all.Length - 1 })
        {
            Box.Click(place);
            Nothing(await Scratch(), SayKeys.FailedNotBeforeCursor, all);
            Assert.Equal(place, Box.Start);
        }
        Box.Click(all.Length);
        Assert.Equal(ActionStatus.Done, (await Scratch()).Status);
        Assert.Equal("Dear Ana, this was written by hand and is long enough. ", Box.Text);
    }

    [Fact]
    public async Task Not_when_the_user_has_changed_a_letter_of_it_or_selected_something()
    {
        await Dictate("The meeting is on Friday.");
        Box.Click(4, 11);
        var result = await Scratch();
        Assert.Equal((SayKeys.FailedNotBeforeCursor, 4, 11), (result.Say!.Key, Box.Start, Box.End));
        Box.Type("dinner!");
        Box.Click(Box.Text.Length);
        Nothing(await Scratch(), SayKeys.FailedNotBeforeCursor, "The dinner! is on Friday.");
    }

    [Fact]
    public async Task Not_in_another_box_also_when_the_same_words_stand_there()
    {
        await Dictate("Hello.");
        var other = new FakeUiElement { Name = "Subject", ControlType = "Edit", Editor = new FakeEditor() };
        other.Editor.Type("Hello.");
        _fake.Tree.Focused = other;
        Nothing(await Scratch(), SayKeys.FailedNotBeforeCursor, "Hello.");
        Assert.Equal("Hello.", other.Editor.Text);
        // And UI Automation does not say which box it is.
        _fake.Tree.Focused = null;
        Nothing(await Scratch(), SayKeys.FailedCantReadBox, "Hello.");
        Assert.Equal("Hello.", other.Editor.Text);
    }

    /// <summary>29 Dec 2026: Word reads the mark of each item out as text, and after a list "undo that" found its own words no more.</summary>
    [Theory]
    [InlineData("Bring:\r\u2022 A blanket\r\u2022 A drink", "Bring:\nA blanket\nA drink", true)]
    [InlineData("1.\tEggs\r2.\tMilk", "Eggs\nMilk", true)]
    [InlineData("In 2026. Then", "In 2026. Then", true)]
    [InlineData("We need 3. eggs", "We need eggs", false)] // in the middle of a line it is text
    [InlineData("\u2022 A blanket", "A drink", false)]
    public void The_mark_of_an_item_is_no_text(string stands, string typed, bool same) => Assert.Equal(same, OwnText.Same(stands, typed));

    /// <summary>29 Dec 2026: UI Automation can't say for a moment where the cursor is.</summary>
    [Fact]
    public async Task Where_the_cursor_is_is_asked_again()
    {
        await Dictate("Hello.");
        _fake.Tree.Unsure = 2;
        Assert.Equal(ActionStatus.Done, (await Scratch()).Status);
        Assert.Equal("", Box.Text);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)] // it says its text, and can't select it
    public async Task Not_when_the_box_cannot_be_read(bool reads, bool selects)
    {
        (Box.CanBeRead, Box.CanSelect) = (reads, selects);
        await Dictate("Hello.");
        Nothing(await Scratch(), SayKeys.FailedCantReadBox, "Hello.");
    }

    [Fact]
    public async Task Never_in_a_password_and_what_was_typed_there_is_not_kept()
    {
        _fake.Body.IsPassword = true;
        await Dictate("secret");
        Assert.Null(_run.Executor.LastTyped!.Text);
        Nothing(await Scratch(), SayKeys.FailedCantReadBox, "secret");
        Nothing(await Say(IntentAction.Undo), SayKeys.FailedNothingToUndo, "secret");
    }

    /// <summary>The app has its own line ends and quotes. A text that has become shorter is another one: "1/2" that Word has made "½".</summary>
    [Theory]
    [InlineData("It’s “fine” – yes", "It's \"fine\" - yes", true)]
    [InlineData("one\r\ntwo\rthree\vfour", "one\ntwo\nthree\nfour", true)]
    [InlineData("a\u00A0b\u200B", "a b", true)]
    [InlineData("Hello", "hello", true)] // a capital at the start of a sentence
    [InlineData("½ cup", "1/2 cup", false)]
    [InlineData("Hello ", "Hello", false)]
    public void The_same_words(string stands, string typed, bool same) => Assert.Equal(same, OwnText.Same(stands, typed));

    [Fact]
    public async Task Two_dictations_the_second_goes_with_its_space_and_bold_marks_go_with_the_words()
    {
        await Dictate("On Friday.");
        await Dictate("In our office.");
        Assert.Equal("On Friday. In our office.", Box.Text);
        await Say(IntentAction.Format, new JsonObject { ["style"] = "bold", ["scope"] = "that" }); // Outlook: with Ctrl+B
        Assert.Equal(ActionStatus.Done, (await Scratch()).Status);
        Assert.Equal("On Friday.", Box.Text);
    }

    /// <summary>The space before the next dictation goes by what stands before the cursor, and not by what the app typed last.</summary>
    [Theory]
    [InlineData(" By hand. ", "On Friday. By hand. In our office.")]
    [InlineData(" By hand.", "On Friday. By hand. In our office.")]
    [InlineData(" (", "On Friday. (In our office.")]
    public async Task After_typing_by_hand_there_is_one_space(string byHand, string stands)
    {
        await Dictate("On Friday.");
        Box.Type(byHand);
        await Dictate("In our office.");
        Assert.Equal(stands, Box.Text);
    }

    /// <summary>A word that was changed on the panel: all of the dictation goes as it stands then, and not one letter more.</summary>
    [Theory]
    [InlineData(7, 5, 13, "Rahul K.", "Remind Rahul K. about Friday.")]
    [InlineData(7, 6, 13, "", "Remind about Friday.")]
    [InlineData(7, 5, null, "Rahul", "Remind Rahul about Friday.")] // where it ends is not known
    public async Task After_a_changed_word_it_goes_as_it_stands(int start, int over, int? tail, string word, string stands)
    {
        Box.Type("Dear Ana, ");
        await Dictate("Remind Ramon about Friday.");
        var at = "Dear Ana, ".Length + start;
        if (tail is not null) tail = "Remind Ramon about Friday.".Length - start - over;
        Box.Click(at, at + over);
        var fixes = new JsonObject { ["intent_id"] = _last, ["longer"] = word.Length - over, ["last_char"] = ".", ["window"] = 1L, ["over"] = over, ["tail"] = tail ?? -1 };
        await _run.Executor.Run(Intents.Dictation(word) with { Args = new JsonObject { ["text"] = word, ["over_selection"] = true, [TypeTextHandler.FixesArg] = fixes } });
        Assert.Equal("Dear Ana, " + stands, Box.Text);
        Box.Click(Box.Text.Length);
        _fake.Input.Pressed.Clear();
        if (tail is null) Nothing(await Scratch(), SayKeys.FailedCantReadBox, "Dear Ana, " + stands);
        else
        {
            Assert.Equal(ActionStatus.Done, (await Scratch()).Status);
            Assert.Equal("Dear Ana, ", Box.Text);
        }
    }

    // ---- "Undo" --------------------------------------------------------------------------------------------------------

    /// <summary>Ctrl+Z would have taken "Dear Ana, " along: for the app it was typed in one go.</summary>
    [Fact]
    public async Task Undo_after_a_dictation_leaves_what_was_typed_by_hand_before_it()
    {
        Box.Type("Dear Ana, ");
        await Dictate("the meeting is on Friday.");
        Assert.Equal(ActionStatus.Done, (await Say(IntentAction.Undo)).Status);
        Assert.Equal("Dear Ana, ", Box.Text);
        // There is nothing more of its own.
        _fake.Input.Pressed.Clear();
        Nothing(await Say(IntentAction.Undo), SayKeys.FailedNothingToUndo, "Dear Ana, ");
    }

    [Fact]
    public async Task Undo_does_nothing_when_the_last_change_was_the_users()
    {
        Box.Type("By hand.");
        Nothing(await Say(IntentAction.Undo), SayKeys.FailedNothingToUndo, "By hand.");
        await Dictate("Hello.");
        Box.Type(" More by hand.");
        Nothing(await Say(IntentAction.Undo), SayKeys.FailedNotBeforeCursor, "By hand.Hello. More by hand.");
    }

    [Fact]
    public async Task Undo_takes_back_a_cut_and_a_paste_but_not_what_was_typed_after_them()
    {
        Box.Type("One two three.");
        Box.Click(4, 8);
        _fake.Windows.Clipboard = 1;
        _fake.Input.OnPress = _ => _fake.Windows.Clipboard++; // the clipboard has something new
        await Say(IntentAction.Cut);
        Assert.Equal("One three.", Box.Text);
        await Say(IntentAction.Undo);
        Assert.Equal(("One two three.", 8, 8), (Box.Text, Box.Start, Box.End)); // what came back is not selected any more

        Box.Clip = "and a half ";
        await Say(IntentAction.Paste);
        Assert.Equal("One two and a half three.", Box.Text);
        await Say(IntentAction.Undo);
        Assert.Equal("One two three.", Box.Text);

        await Say(IntentAction.Paste);
        Box.Type("by hand ");
        _fake.Input.Pressed.Clear();
        Nothing(await Say(IntentAction.Undo), SayKeys.FailedNothingToUndo, "One two and a half by hand three.");
    }

    /// <summary>What did not change the text left no step for Ctrl+Z either: that would take away what was typed by hand.</summary>
    [Fact]
    public async Task Undo_of_a_paste_of_nothing_and_of_bold_leaves_what_was_typed_by_hand()
    {
        Box.Type("By hand.");
        await Say(IntentAction.Paste);
        Nothing(await Say(IntentAction.Undo), SayKeys.FailedNothingToUndo, "By hand.");
        await Say(IntentAction.Format, new JsonObject { ["style"] = "bold", ["scope"] = "on" });
        Nothing(await Say(IntentAction.Undo), SayKeys.FailedNothingToUndo, "By hand.");
    }

    [Fact]
    public async Task Undo_brings_scratched_words_back_and_the_next_ones_go_after_them()
    {
        Box.Type("Dear Ana, ");
        await Dictate("Hello.");
        await Scratch();
        await Say(IntentAction.Undo);
        Assert.Equal(("Dear Ana, Hello.", 16, 16), (Box.Text, Box.Start, Box.End));
        await Dictate(" How are you.");
        Assert.Equal("Dear Ana, Hello. How are you.", Box.Text);
    }

    [Fact]
    public async Task Redo_brings_back_what_undo_took_away_and_undo_takes_it_away_again()
    {
        Box.Type("Dear Ana, ");
        await Dictate("Hello.");
        await Say(IntentAction.Undo);
        await Say(IntentAction.Redo);
        Assert.Equal(("Dear Ana, Hello.", 16, 16), (Box.Text, Box.Start, Box.End));
        await Say(IntentAction.Undo);
        Assert.Equal("Dear Ana, ", Box.Text);
    }

    [Fact]
    public async Task Undo_of_a_new_line_takes_only_the_line_end()
    {
        Box.Type("By hand.");
        await Say(IntentAction.NewParagraph);
        Assert.Equal("By hand.\r\n", Box.Text);
        await Say(IntentAction.Undo);
        Assert.Equal("By hand.", Box.Text); // Ctrl+Z would have taken all of it
    }

    [Fact]
    public async Task Undo_where_nothing_can_be_read_does_nothing_and_in_a_list_of_files_it_is_as_ever()
    {
        Box.CanBeRead = false;
        await Dictate("Hello.");
        Nothing(await Say(IntentAction.Undo), SayKeys.FailedCantReadBox, "Hello.");
        foreach (var type in new[] { "Pane", "Custom", "Document", "DataItem" })
        {
            _fake.Tree.Focused = new FakeUiElement { ControlType = type };
            Assert.Equal(ActionStatus.Blocked, (await Say(IntentAction.Undo)).Status);
        }
        Assert.Empty(_fake.Input.Pressed);
        _fake.Tree.Focused = new FakeUiElement { ControlType = "ListItem", Name = "Letter.docx" };
        Assert.Equal(SayKeys.UndoDone, (await Say(IntentAction.Undo)).Say!.Key);
        Assert.Equal(["Ctrl+Z"], _fake.Input.Pressed);
    }

    /// <summary>Something else that ran in between: then nobody knows what Ctrl+Z would take back.</summary>
    [Fact]
    public async Task Undo_after_something_else_does_nothing()
    {
        await Dictate("Hello.");
        await Say(IntentAction.Select, new JsonObject { ["scope"] = "all" });
        Box.Click(6);
        Nothing(await Say(IntentAction.Undo), SayKeys.FailedNothingToUndo, "Hello.");
    }
}
