using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Act.Handlers;
using Assistant.Act.Platform;
using Assistant.Act.Tests.Support;
using Assistant.Contracts;

namespace Assistant.Act.Tests;

/// <summary>
/// Review issue 4 (2026-12-09), Block 10's side: the keys list and format send in rich text
/// (the editor's shortcuts and auto-format) and in plain text (Markdown), on / off tracking, the
/// space before a dictation that follows Block 10's own, and what was typed last after a format.
/// </summary>
public class FormatTests
{
    private static readonly FocusedField PlainField = new("Text editor", "Edit", FieldKind.PlainText, IsPassword: false);
    private static readonly FocusedField TerminalField = new("Terminal input", "Edit", FieldKind.Terminal, IsPassword: false);

    private static (FakePlatform Fake, TestExecutor Run) Desktop(FocusedField? field = null)
    {
        var fake = new FakePlatform();
        if (field is not null) fake.Screen = Screens.Outlook(field: field);
        return (fake, new TestExecutor(HandlerSet.Create(fake.Platform), screen: new StaticScreen(fake.Screen)));
    }

    private static Intent Format(string style, string scope) =>
        Intents.Command(IntentAction.Format, args: new JsonObject { ["style"] = style, ["scope"] = scope });

    private static Intent List(IntentAction action, JsonObject? args = null) => Intents.Command(action, args: args);

    private static Intent DeleteLast(int typedIntentId) =>
        Intents.Command(IntentAction.Delete, args: new JsonObject
        {
            ["matched_phrase"] = "scratch that",
            ["scope"] = DeleteHandler.ScopeLastDictation,
            ["intent_id"] = typedIntentId,
        });

    private static async Task<ActionResult> Valid(Task<ActionResult> run)
    {
        var result = await run;
        ContractSchema.AssertValid(result);
        return result;
    }

    private static List<string> Times(int n, string key) => [.. Enumerable.Repeat(key, n)];

    // ---- format, rich text ----------------------------------------------------------------------

    [Fact]
    public async Task Bold_that_in_rich_text_selects_the_dictation_and_presses_ctrl_b()
    {
        var (fake, run) = Desktop();
        using var _ = run;
        var typed = Intents.Dictation("Hello there.");
        await run.Executor.Run(typed);
        var before = run.Executor.LastTyped;

        var result = await Valid(run.Executor.Run(Format("bold", "that")));

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.Equal(SayKeys.Formatted, result.Say!.Key);
        Assert.Equal([.. Times(12, "Shift+Left"), "Ctrl+B", "Right"], fake.Input.Pressed);
        Assert.Equal(before, run.Executor.LastTyped); // "scratch that" still removes it

        await run.Executor.Run(DeleteLast(typed.IntentId));
        Assert.Equal((1, ""), (fake.Input.Pressed.Count(p => p == "Backspace"), fake.Body.Editor!.Text));
    }

    [Fact]
    public async Task Bold_that_leaves_out_the_space_block_10_put_before_the_dictation()
    {
        var (fake, run) = Desktop();
        using var _ = run;
        await run.Executor.Run(Intents.Dictation("Hello."));
        await run.Executor.Run(Intents.Dictation("How are you."));
        Assert.Equal(["Hello.", " How are you."], fake.Input.Typed);

        await Valid(run.Executor.Run(Format("italic", "that")));

        Assert.Equal([.. Times(12, "Shift+Left"), "Ctrl+I", "Right"], fake.Input.Pressed);
    }

    [Fact]
    public async Task Format_that_with_nothing_typed_fails_and_presses_nothing()
    {
        var (fake, run) = Desktop();
        using var _ = run;

        var result = await Valid(run.Executor.Run(Format("underline", "that")));

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal(ActionErrors.NothingToFormat, result.Error);
        Assert.Equal(SayKeys.FailedNothingToFormat, result.Say!.Key);
        Assert.Empty(fake.Input.Pressed);
    }

    /// <summary>28 Dec 2026: "make that bold" seven times in Notepad, with "nothing was typed" each time.</summary>
    [Theory]
    [InlineData(true, "WINWORD.EXE", "bold", "Ctrl+B")]
    [InlineData(true, "WINWORD.EXE", "underline", "Ctrl+U")]
    [InlineData(false, "Notepad.exe", "bold", "Ctrl+B")]
    [InlineData(false, "Notepad.exe", "italic", "Ctrl+I")]
    public async Task The_selected_text_is_formatted_though_block_10_did_not_type_it(bool rich, string process, string style, string key)
    {
        var (fake, run) = Selecting("some words of the user", 5, rich, process);
        using var _ = run;
        var result = await Valid(run.Executor.Run(Format(style, "that")));
        Assert.Equal((ActionStatus.Done, SayKeys.Formatted), (result.Status, result.Say!.Key));
        Assert.Equal([key], fake.Input.Pressed);
        Assert.Equal("some words of the user", fake.Body.Editor!.Text);
    }

    /// <summary>In a plain box of another app Ctrl+B or Ctrl+U can do something else.</summary>
    [Fact]
    public async Task In_another_plain_box_the_selected_text_gets_marks_around_it()
    {
        var (fake, run) = Selecting("some words", 5, rich: false, "chrome.exe");
        using var _ = run;
        Assert.Equal(ActionStatus.Done, (await Valid(run.Executor.Run(Format("bold", "that")))).Status);
        Assert.Equal("some **words**", fake.Body.Editor!.Text);
        Assert.DoesNotContain(fake.Input.Pressed, p => p.StartsWith("Ctrl", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_long_selection_in_a_plain_box_is_left_alone()
    {
        var (fake, run) = Selecting(new string('a', 200), 200, rich: false, "chrome.exe");
        using var _ = run;
        Assert.Equal(ActionStatus.NotSupported, (await run.Executor.Run(Format("bold", "that"))).Status);
        Assert.Empty(fake.Input.Pressed);
    }

    /// <summary>Text with its last characters selected by the user.</summary>
    private static (FakePlatform Fake, TestExecutor Run) Selecting(string text, int last, bool rich, string process)
    {
        var fake = new FakePlatform();
        var screen = rich ? Screens.Outlook() : Screens.Outlook(field: PlainField);
        fake.Screen = screen with { FocusedApp = screen.FocusedApp with { Process = process } };
        fake.Windows.Add(1, 100, Path.GetFileNameWithoutExtension(process), "Re: Quarterly review - Message", "rctrl_renwnd32");
        foreach (var letter in text) fake.Body.Editor!.Send(letter);
        Assert.Equal(BeforeCursor.Selected, fake.Body.Editor!.Select(text[^last..]));
        return (fake, new TestExecutor(HandlerSet.Create(fake.Platform), screen: new StaticScreen(fake.Screen)));
    }

    [Fact]
    public async Task Format_that_after_another_action_fails()
    {
        var (fake, run) = Desktop();
        using var _ = run;
        await run.Executor.Run(Intents.Dictation("Hello there."));
        await run.Executor.Run(Intents.Command(IntentAction.NewLine));
        fake.Input.Pressed.Clear();

        var result = await Valid(run.Executor.Run(Format("bold", "that")));

        Assert.Equal(ActionErrors.NothingToFormat, result.Error);
        Assert.Empty(fake.Input.Pressed);
    }

    [Fact]
    public async Task On_and_off_are_remembered_so_a_repeat_is_already_done()
    {
        var (fake, run) = Desktop();
        using var _ = run;

        Assert.Equal(ActionStatus.Done, (await Valid(run.Executor.Run(Format("bold", "on")))).Status);
        var again = await Valid(run.Executor.Run(Format("bold", "on")));
        Assert.Equal(ActionStatus.Already, again.Status);
        Assert.Equal(SayKeys.FormatAlready, again.Say!.Key);
        Assert.Equal(ActionStatus.Done, (await Valid(run.Executor.Run(Format("bold", "off")))).Status);
        Assert.Equal(ActionStatus.Already, (await Valid(run.Executor.Run(Format("bold", "off")))).Status);
        Assert.Equal(ActionStatus.Already, (await Valid(run.Executor.Run(Format("italic", "off")))).Status); // never turned on

        Assert.Equal(["Ctrl+B", "Ctrl+B"], fake.Input.Pressed);
    }

    [Fact]
    public async Task Bold_on_in_rich_text_keeps_the_last_dictation_so_the_next_one_gets_its_space()
    {
        var (fake, run) = Desktop();
        using var _ = run;
        await run.Executor.Run(Intents.Dictation("Hello."));
        await run.Executor.Run(Format("bold", "on"));
        await run.Executor.Run(Intents.Dictation("World."));

        Assert.Equal(["Hello.", " World."], fake.Input.Typed);
    }

    /// <summary>29 Dec 2026: the button for it wasn't read, and then the model typed "20" over the whole selected text.</summary>
    [Theory]
    [InlineData("bigger", "Ctrl+Shift+Period")]
    [InlineData("smaller", "Ctrl+Shift+Comma")]
    public async Task Bigger_and_smaller_letters_are_keys_and_nothing_is_typed(string style, string keys)
    {
        var (fake, run) = Desktop();
        using var _ = run;
        await run.Executor.Run(Intents.Dictation("Hi."));

        Assert.Equal(ActionStatus.Done, (await Valid(run.Executor.Run(Format(style, "that")))).Status);
        Assert.Equal(["Hi."], fake.Input.Typed);
        Assert.Equal([keys, keys, "Right"], fake.Input.Pressed.SkipWhile(k => k == "Shift+Left"));
    }

    [Theory]
    [InlineData("heading_1", "Ctrl+Alt+D1")]
    [InlineData("heading_2", "Ctrl+Alt+D2")]
    [InlineData("heading_3", "Ctrl+Alt+D3")]
    [InlineData("normal", "Ctrl+Shift+N")]
    public async Task Headings_in_rich_text_use_the_editor_shortcuts(string style, string keys)
    {
        var (fake, run) = Desktop();
        using var _ = run;

        var result = await Valid(run.Executor.Run(Format(style, "paragraph")));

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.Equal([keys], fake.Input.Pressed);
    }

    // ---- format, plain text (Markdown) ------------------------------------------------------------

    [Fact]
    public async Task Bold_that_in_plain_text_wraps_the_dictation_in_markdown_and_scratch_that_removes_it_all()
    {
        var (fake, run) = Desktop(PlainField);
        using var _ = run;
        var typed = Intents.Dictation("Hello there.");
        await run.Executor.Run(typed);

        var result = await Valid(run.Executor.Run(Format("bold", "that")));

        Assert.Equal(ActionStatus.Done, result.Status);
        Assert.Equal([.. Times(12, "Left"), .. Times(12, "Right")], fake.Input.Pressed);
        Assert.Equal(["Hello there.", "**", "**"], fake.Input.Typed);
        Assert.Equal(16, run.Executor.LastTyped!.Chars); // longer by the marks
        Assert.Equal('*', run.Executor.LastTyped.LastChar);

        await run.Executor.Run(DeleteLast(typed.IntentId));
        Assert.Equal((1, ""), (fake.Input.Pressed.Count(p => p == "Backspace"), fake.Body.Editor!.Text));
    }

    [Theory]
    [InlineData("italic", "*", "*")]
    [InlineData("underline", "<u>", "</u>")]
    public async Task On_and_off_in_plain_text_type_the_marks(string style, string open, string close)
    {
        var (fake, run) = Desktop(PlainField);
        using var _ = run;

        await Valid(run.Executor.Run(Format(style, "on")));
        await Valid(run.Executor.Run(Format(style, "off")));

        Assert.Equal([open, close], fake.Input.Typed);
        Assert.Empty(fake.Input.Pressed);
    }

    [Fact]
    public async Task Bold_on_in_plain_text_after_a_dictation_puts_a_space_first()
    {
        var (fake, run) = Desktop(PlainField);
        using var _ = run;
        await run.Executor.Run(Intents.Dictation("Hello."));

        await Valid(run.Executor.Run(Format("bold", "on")));

        Assert.Equal(["Hello.", " **"], fake.Input.Typed);
    }

    [Fact]
    public async Task A_dictation_after_bold_off_in_plain_text_gets_its_space()
    {
        // Issue 4 gap (9 Dec): "bold on", "word.", "bold off", "Next." came out as "**word.**Next.".
        var (fake, run) = Desktop(PlainField);
        using var _ = run;
        await Valid(run.Executor.Run(Format("bold", "on")));
        var word = Intents.Dictation("word.");
        await run.Executor.Run(word);
        await Valid(run.Executor.Run(Format("bold", "off")));
        Assert.Equal(7, run.Executor.LastTyped!.Chars); // the words and the closing mark
        Assert.Equal('*', run.Executor.LastTyped.LastChar);

        await run.Executor.Run(Intents.Dictation("Next."));

        Assert.Equal(["**", "word.", "**", " Next."], fake.Input.Typed);
        Assert.Equal("**word.** Next.", string.Concat(fake.Input.Typed));
    }

    [Fact]
    public async Task A_heading_in_plain_text_is_hashes_at_the_start_of_the_line()
    {
        var (fake, run) = Desktop(PlainField);
        using var _ = run;

        await Valid(run.Executor.Run(Format("heading_2", "paragraph")));

        Assert.Equal(["Home", "End"], fake.Input.Pressed);
        Assert.Equal(["## "], fake.Input.Typed);
    }

    [Fact]
    public async Task Normal_text_in_plain_text_and_any_format_in_a_terminal_are_not_supported()
    {
        var (plainFake, plain) = Desktop(PlainField);
        using (plain)
        {
            Assert.Equal(ActionStatus.NotSupported, (await Valid(plain.Executor.Run(Format("normal", "paragraph")))).Status);
            Assert.Empty(plainFake.Input.Pressed);
        }

        var (termFake, term) = Desktop(TerminalField);
        using (term)
        {
            Assert.Equal(ActionStatus.NotSupported, (await Valid(term.Executor.Run(Format("bold", "on")))).Status);
            Assert.Equal(ActionStatus.NotSupported, (await Valid(term.Executor.Run(List(IntentAction.ListStart, new() { ["marker"] = "* " })))).Status);
            Assert.Empty(termFake.Input.Pressed);
            Assert.Empty(termFake.Input.Typed);
        }
    }

    // ---- lists ------------------------------------------------------------------------------------

    [Fact]
    public async Task List_start_presses_enter_only_after_block_10s_own_typing()
    {
        var (fake, run) = Desktop();
        using var _ = run;

        var first = await Valid(run.Executor.Run(List(IntentAction.ListStart, new() { ["marker"] = "* ", ["list_type"] = "bullet" })));
        Assert.Equal(SayKeys.ListStarted, first.Say!.Key);
        Assert.Empty(fake.Input.Pressed);
        Assert.Equal(["* "], fake.Input.Typed);

        await run.Executor.Run(Intents.Dictation("Milk."));
        await Valid(run.Executor.Run(List(IntentAction.ListStart, new() { ["marker"] = "1. ", ["list_type"] = "numbered" })));
        Assert.Equal(["Enter"], fake.Input.Pressed);
        Assert.Equal("1. ", fake.Input.Typed[^1]);
    }

    [Fact]
    public async Task List_next_types_the_marker_only_when_there_is_one()
    {
        var (fake, run) = Desktop();
        using var _ = run;

        await Valid(run.Executor.Run(List(IntentAction.ListNext, new() { ["marker"] = "" })));          // rich text
        await Valid(run.Executor.Run(List(IntentAction.ListNext, new() { ["marker"] = "2. " })));       // plain text

        Assert.Equal(["Enter", "Enter"], fake.Input.Pressed);
        Assert.Equal(["2. "], fake.Input.Typed);
    }

    [Fact]
    public async Task List_end_presses_enter_twice_or_once_for_an_empty_item()
    {
        var (fake, run) = Desktop();
        using var _ = run;

        await Valid(run.Executor.Run(List(IntentAction.ListEnd, new() { ["item_empty"] = false })));
        Assert.Equal(["Enter", "Enter"], fake.Input.Pressed);

        fake.Input.Pressed.Clear();
        var result = await Valid(run.Executor.Run(List(IntentAction.ListEnd, new() { ["item_empty"] = true, ["erase_chars"] = 2 })));
        Assert.Equal(SayKeys.ListEnded, result.Say!.Key);
        Assert.Equal(["Enter"], fake.Input.Pressed);
    }

    [Fact]
    public async Task List_end_on_an_empty_plain_text_item_erases_its_marker()
    {
        var (fake, run) = Desktop(PlainField);
        using var _ = run;

        await Valid(run.Executor.Run(List(IntentAction.ListEnd, new() { ["item_empty"] = true, ["erase_chars"] = 4 })));

        Assert.Equal(Times(4, "Backspace"), fake.Input.Pressed);
    }

    [Fact]
    public async Task Indent_and_outdent_in_rich_text_use_tab()
    {
        var (fake, run) = Desktop();
        using var _ = run;

        Assert.Equal(SayKeys.ListIndented, (await Valid(run.Executor.Run(List(IntentAction.Indent, new() { ["level"] = 1 })))).Say!.Key);
        Assert.Equal(SayKeys.ListOutdented, (await Valid(run.Executor.Run(List(IntentAction.Outdent, new() { ["level"] = 0 })))).Say!.Key);

        Assert.Equal(["Home", "Tab", "End", "Home", "Shift+Tab", "End"], fake.Input.Pressed);
    }

    [Fact]
    public async Task Indent_and_outdent_in_plain_text_type_and_delete_the_spaces()
    {
        var (fake, run) = Desktop(PlainField);
        using var _ = run;

        await Valid(run.Executor.Run(List(IntentAction.Indent, new() { ["level"] = 1, ["indent"] = "   " })));
        await Valid(run.Executor.Run(List(IntentAction.Outdent, new() { ["level"] = 0, ["indent"] = "   " })));

        Assert.Equal(["   "], fake.Input.Typed);
        Assert.Equal(["Home", "End", "Home", "Delete", "Delete", "Delete", "End"], fake.Input.Pressed);
    }

    [Fact]
    public async Task Outdent_at_the_top_level_does_nothing()
    {
        var (fake, run) = Desktop();
        using var _ = run;

        var result = await Valid(run.Executor.Run(List(IntentAction.Outdent, new() { ["level"] = 0, ["already"] = true })));

        Assert.Equal(ActionStatus.Already, result.Status);
        Assert.Equal(SayKeys.ListAlreadyOutdented, result.Say!.Key);
        Assert.Empty(fake.Input.Pressed);
    }

    // ---- the space before a dictation -------------------------------------------------------------

    [Theory]
    [InlineData("Hello.", "How are you.", " How are you.")]
    [InlineData("See (", "page two)", "page two)")]   // no space after an opening bracket
    [InlineData("Hello", ", world.", ", world.")]     // none before closing punctuation
    public async Task A_dictation_after_block_10s_own_gets_a_space_when_it_needs_one(string first, string second, string typed)
    {
        var (fake, run) = Desktop();
        using var _ = run;
        await run.Executor.Run(Intents.Dictation(first));

        await run.Executor.Run(Intents.Dictation(second));

        Assert.Equal(typed, fake.Input.Typed[^1]);
        Assert.Equal(typed.Length - second.Length, run.Executor.LastTyped!.LeadingSpaces);
    }

    /// <summary>The first real run, 24 Dec 2026: after a message was sent, the next one began with a space.</summary>
    [Theory]
    [InlineData("", "How are you.")]
    [InlineData("\uFEFF\n", "How are you.")]
    [InlineData("Hello.", " How are you.")]
    [InlineData(null, " How are you.")] // it can't say what stands in it
    public async Task No_space_when_the_box_was_emptied_since(string? stands, string typed)
    {
        var (fake, run) = Desktop();
        using var _ = run;
        var box = new FakeUiElement { ControlType = "Edit" };
        fake.Tree.Focused = box;
        await run.Executor.Run(Intents.Dictation("Hello."));
        box.TextValue = stands;
        await run.Executor.Run(Intents.Dictation("How are you."));
        Assert.Equal(typed, fake.Input.Typed[1]);
    }

    /// <summary>The second real run, 24 Dec 2026: after "scratch that" the next sentence was glued to the one before: "on Friday.Our new office".</summary>
    [Fact]
    public async Task After_scratch_that_the_next_dictation_goes_on_after_the_one_before()
    {
        var (fake, run) = Desktop();
        using var _ = run;
        fake.Tree.Focused = new FakeUiElement { ControlType = "Edit", TextValue = "Hello.", Editor = new FakeEditor() };
        var first = await run.Executor.Run(Intents.Dictation("Hello."));
        var second = await run.Executor.Run(Intents.Dictation("How are you."));
        Assert.Equal(ActionStatus.Done, (await run.Executor.Run(DeleteLast(second.IntentId))).Status);

        // It can't be asked to take back the first one, too: that is as before.
        Assert.Null(run.Executor.LastTyped);
        Assert.Equal(ActionErrors.NothingToDelete, (await run.Executor.Run(DeleteLast(first.IntentId))).Error);
        await run.Executor.Run(Intents.Dictation("Bye."));
        Assert.Equal(" Bye.", fake.Input.Typed[^1]);
    }

    [Fact]
    public async Task After_scratch_that_of_the_only_dictation_nothing_is_put_before_the_next()
    {
        var (fake, run) = Desktop();
        using var _ = run;
        var only = await run.Executor.Run(Intents.Dictation("Hello."));
        await run.Executor.Run(DeleteLast(only.IntentId));
        await run.Executor.Run(Intents.Dictation("Bye."));
        Assert.Equal("Bye.", fake.Input.Typed[^1]);
    }

    [Fact]
    public async Task No_space_when_typed_over_a_selected_word()
    {
        // Feedback run 17 Dec 2026: a word clicked on the panel and said again was typed with a second space before it.
        var (fake, run) = Desktop();
        using var _ = run;
        await run.Executor.Run(Intents.Dictation("Fazahul will join."));
        var over = Intents.Dictation("Rahul");
        over.Args["over_selection"] = true;

        await run.Executor.Run(over);

        Assert.Equal("Rahul", fake.Input.Typed[^1]);
    }

    private static Contracts.Intent Fix(string text, int intentId, int longer, string last)
    {
        var fix = Intents.Dictation(text);
        fix.Args["over_selection"] = true;
        fix.Args["fixes"] = new JsonObject { ["intent_id"] = intentId, ["longer"] = longer, ["last_char"] = last };
        return fix;
    }

    /// <summary>A word changed on the app's panel (stage 6): "scratch that" takes away what is there now, and not one letter more.</summary>
    [Fact]
    public async Task A_word_changed_later_leaves_the_dictation_the_last_one()
    {
        var (fake, run) = Desktop();
        using var _ = run;
        var said = await run.Executor.Run(Intents.Dictation("Ask Budda."));

        await run.Executor.Run(Fix("Buddha", said.IntentId, 1, "."));
        Assert.Equal(("Buddha", 11, '.'), (fake.Input.Typed[^1], run.Executor.LastTyped!.Chars, run.Executor.LastTyped.LastChar));

        // Taken out: only the selection goes.
        var pressed = fake.Input.Pressed.Count;
        await run.Executor.Run(Fix("", said.IntentId, -7, "."));
        Assert.Equal((pressed + 1, 4), (fake.Input.Pressed.Count, run.Executor.LastTyped!.Chars));

        // A word of an earlier dictation changes nothing about the last one, and the next goes on after it.
        await run.Executor.Run(Fix("Longer", said.IntentId - 1, 5, "x"));
        Assert.Equal(4, run.Executor.LastTyped!.Chars);
        await run.Executor.Run(Intents.Dictation("Now."));
        Assert.Equal(" Now.", fake.Input.Typed[^1]);
    }

    [Fact]
    public async Task No_space_after_another_action_or_in_a_password_field()
    {
        var (fake, run) = Desktop();
        using (run)
        {
            await run.Executor.Run(Intents.Dictation("Hello."));
            await run.Executor.Run(Intents.Command(IntentAction.NewLine));
            await run.Executor.Run(Intents.Dictation("Next line."));
            Assert.Equal("Next line.", fake.Input.Typed[^1]);
        }

        var (pwFake, pw) = Desktop(new FocusedField("Password", "Edit", FieldKind.Other, IsPassword: true));
        using (pw)
        {
            await pw.Executor.Run(Intents.Dictation("abc"));
            await pw.Executor.Run(Intents.Dictation("def"));
            Assert.Equal(["abc", "def"], pwFake.Input.Typed);
        }
    }

    // ---- timeouts ---------------------------------------------------------------------------------

    [Fact]
    public void Format_and_delete_get_time_for_each_character_they_go_over()
    {
        var options = new ExecutorOptions();
        var longText = new TypedRecord(1, 200, null, "OUTLOOK.EXE");

        Assert.True(options.TimeoutFor(Format("bold", "that"), longText) > options.TimeoutFor(Format("bold", "that")));
        Assert.True(options.TimeoutFor(DeleteLast(1), longText) > options.TimeoutFor(DeleteLast(1)));
    }
}
