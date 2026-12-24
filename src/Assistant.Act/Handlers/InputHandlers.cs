using System.Text.Json.Nodes;
using Assistant.Act.Execution;
using Assistant.Act.Platform;
using Assistant.Contracts;

namespace Assistant.Act.Handlers;

/// <summary>
/// Shortcut keys: copy (Ctrl+C, verified by the clipboard sequence number), paste (Ctrl+V),
/// undo (Ctrl+Z, and in a text only for what Block 10 did last there: <see cref="UndoAsync"/>), go_back (Alt+Left), select with scope all (Ctrl+A), new_line (Shift+Enter in
/// rich text, else Enter), new_paragraph (Enter); since 2026-12-09 (review issue 5) cut (Ctrl+X,
/// verified like copy) and redo (Ctrl+Y). Only copy and cut can be verified.
/// </summary>
public sealed class KeysHandler(ActPlatform platform) : OsHandler(platform)
{
    public static IReadOnlyList<IntentAction> Actions { get; } =
    [
        IntentAction.Copy, IntentAction.Paste, IntentAction.Undo, IntentAction.GoBack,
        IntentAction.Select, IntentAction.NewLine, IntentAction.NewParagraph,
        IntentAction.Cut, IntentAction.Redo,
    ];

    protected override ActOutcome? Refuse(ActContext context) =>
        context.Intent.Action == IntentAction.Select && context.Arg("scope") != "all"
            ? ActOutcome.NotSupported(IntentAction.Select)
            : null;

    protected override async Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        var input = Platform.Input;
        var undoIt = Undo.Of(IntentAction.Undo);
        // For "undo" afterwards: only what changes a text needs to know it.
        var changes = context.Intent.Action is IntentAction.Cut or IntentAction.Paste or IntentAction.Redo;
        var focused = changes || context.Intent.Action is IntentAction.NewLine or IntentAction.NewParagraph ? FocusedOrNull() : null;
        var before = changes ? focused?.ReadCursor() : null;
        // A dictation pasted a moment ago: the clipboard must be the user's own again first.
        if (context.Intent.Action is IntentAction.Copy or IntentAction.Cut or IntentAction.Paste && Platform.Insertion is { } insertion)
        {
            await insertion.SettledAsync().ConfigureAwait(false);
        }
        switch (context.Intent.Action)
        {
            case IntentAction.Copy:
                var sequence = Windows.ClipboardSequence();
                input.Press(Key.Ctrl, Key.C);
                bool copied;
                using (context.Verifying())
                {
                    copied = await WaitForAsync(() => Windows.ClipboardSequence() != sequence, Timings.ChangeWait, cancel).ConfigureAwait(false);
                }
                return ActOutcome.Done(ExecMethod.Keyboard, Say.Of(SayKeys.CopyDone), verified: copied);
            case IntentAction.Cut:
            {
                // 2026-12-09 (review issue 5): verified like copy, by the clipboard sequence number.
                var clip = Windows.ClipboardSequence();
                input.Press(Key.Ctrl, Key.X);
                bool cut;
                using (context.Verifying())
                {
                    cut = await WaitForAsync(() => Windows.ClipboardSequence() != clip, Timings.ChangeWait, cancel).ConfigureAwait(false);
                }
                if (cut) await ChangedAsync().ConfigureAwait(false);
                return ActOutcome.Done(ExecMethod.Keyboard, Say.Of(SayKeys.CutDone), verified: cut) with { Undo = undoIt };
            }
            case IntentAction.Redo:
                // What "undo" took away was no Ctrl+Z, so Ctrl+Y would not bring it back.
                if (context.LastChange is { TookAway: { } gone, After: { } left } last && IsSame(last.Element, focused) && before == left)
                {
                    await BringBackAsync(focused!, left, cancel).ConfigureAwait(false);
                    context.Change = new OwnChange(focused) { Typed = gone };
                    return ActOutcome.Done(ExecMethod.Keyboard, Say.Of(SayKeys.RedoDone)) with { Undo = undoIt };
                }
                input.Press(Key.Ctrl, Key.Y);
                await ChangedAsync().ConfigureAwait(false);
                return ActOutcome.Done(ExecMethod.Keyboard, Say.Of(SayKeys.RedoDone)) with { Undo = undoIt };
            case IntentAction.Paste:
                input.Press(Key.Ctrl, Key.V);
                await ChangedAsync().ConfigureAwait(false);
                return ActOutcome.Done(ExecMethod.Keyboard, Say.Of(SayKeys.PasteDone)) with { Undo = undoIt };
            case IntentAction.Undo:
                return await UndoAsync(context, cancel).ConfigureAwait(false);
            case IntentAction.GoBack:
                input.Press(Key.Alt, Key.Left);
                return ActOutcome.Done(ExecMethod.Keyboard, Say.Of(SayKeys.GoBackDone));
            case IntentAction.Select:
                input.Press(Key.Ctrl, Key.A);
                return ActOutcome.Done(ExecMethod.Keyboard, Say.Of(SayKeys.SelectAll));
            case IntentAction.NewLine:
                if (context.Screen?.FocusedField?.Kind == FieldKind.RichText) input.Press(Key.Shift, Key.Enter);
                else input.Press(Key.Enter);
                context.Change = new OwnChange(focused) { Typed = LineEnd(context, focused) };
                return ActOutcome.Done(ExecMethod.Keyboard, Say.Of(SayKeys.NewLineDone)) with { Undo = undoIt };
            case IntentAction.NewParagraph:
                input.Press(Key.Enter);
                context.Change = new OwnChange(focused) { Typed = LineEnd(context, focused) };
                return ActOutcome.Done(ExecMethod.Keyboard, Say.Of(SayKeys.NewParagraphDone)) with { Undo = undoIt };
            default:
                return ActOutcome.NotSupported(context.Intent.Action);
        }

        async Task ChangedAsync() => context.Change = await SeenAsync(focused, before, cancel).ConfigureAwait(false);
    }

    private static TypedRecord LineEnd(ActContext context, IUiElement? focused) => new(context.Intent.IntentId, 1, focused, null) { Text = "\n" };

    /// <summary>
    /// "Undo". In a text it must never take away what the user has typed (25 Dec 2026), and Ctrl+Z does that: many apps count what was typed by hand and what was
    /// dictated right after it as one step. So it takes back what Block 10 did last in this box, and only when it finds everything as it left it: its own words
    /// exactly as they stand, anything else with Ctrl+Z. Where no text can be, as in a list of files, it is Ctrl+Z as ever.
    /// </summary>
    private async Task<ActOutcome> UndoAsync(ActContext context, CancellationToken cancel)
    {
        var focused = FocusedOrNull();
        var now = focused?.ReadCursor();
        if (focused is not null && now is null && NoText.Contains(focused.ControlType))
        {
            Platform.Input.Press(Key.Ctrl, Key.Z);
            return ActOutcome.Done(ExecMethod.Keyboard, Say.Of(SayKeys.UndoDone));
        }
        if (context.LastChange is not { TookAway: null } change) return Kept(context, SayKeys.FailedNothingToUndo, "nothing of its own to undo");
        if (change.Typed is { } typed)
        {
            var taken = await TakeAwayAsync(context, typed, cancel).ConfigureAwait(false);
            if (taken.Status == ActionStatus.Done) context.Change = await SeenAsync(focused, now, cancel).ConfigureAwait(false) is { } seen ? seen with { TookAway = typed } : null;
            return taken;
        }
        if (now is null || !IsSame(change.Element, focused) || now != change.After) return Kept(context, SayKeys.FailedNothingToUndo, "the text is another one since the last change");
        await BringBackAsync(focused!, now, cancel).ConfigureAwait(false);
        return ActOutcome.Done(ExecMethod.Keyboard, Say.Of(SayKeys.UndoDone));
    }

    /// <summary>Ctrl+Z. Many apps select what comes back, and the next words would replace that: then the cursor goes to its end.</summary>
    private async Task BringBackAsync(IUiElement focused, CaretPlace before, CancellationToken cancel)
    {
        Platform.Input.Press(Key.Ctrl, Key.Z);
        if (await SettledAsync(focused, before, cancel, selected: true).ConfigureAwait(false) is { Selected.Length: > 0 }) Platform.Input.Press(Key.Right);
    }

    private static bool IsSame(IUiElement? then, IUiElement? now)
    {
        try
        {
            return then is not null && now is not null && then.SameAs(now);
        }
        catch (ActException)
        {
            return false;
        }
    }

    /// <summary>What has the focus where no text is typed. Everything else may hold one, also when it can't be read.</summary>
    private static readonly HashSet<string> NoText = new(StringComparer.Ordinal)
    {
        "Button", "CheckBox", "RadioButton", "SplitButton", "Hyperlink", "Image", "List", "ListItem", "Tree", "TreeItem", "Tab", "TabItem", "Menu", "MenuBar", "MenuItem",
        "ToolBar", "Slider", "ScrollBar", "Thumb", "Header", "HeaderItem", "ProgressBar", "StatusBar", "ToolTip",
    };
}

/// <summary>
/// type_text: types args.text with the keyboard, one character at a time (stop or the timeout
/// ends it part-way). Sensitive when the snapshot's focused field or the live focused element is
/// a password: then the result and the log never carry the text.
/// </summary>
public sealed class TypeTextHandler(ActPlatform platform) : OsHandler(platform)
{
    /// <summary>No space after these: the next word belongs to them.</summary>
    private const string Opening = "([{“‘";

    /// <summary>No space before these: they belong to the word before.</summary>
    private const string Closing = ",.;:!?)]}”’";

    protected override Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        var text = context.Arg("text") ?? "";
        var focused = FocusedOrNull();
        var sensitive = context.Screen?.FocusedField?.IsPassword == true || focused?.IsPassword == true;
        // The program's own password boxes are never filled in by voice (23 Dec 2026).
        if (sensitive && Windows.ProcessIdOf(Windows.Foreground()) == Environment.ProcessId)
        {
            context.Note("not typed: a password box of this program");
            return Task.FromResult(ActOutcome.Blocked(ActionErrors.NotEnabled, Say.Name(SayKeys.FailedNotEnabled, "the password box")));
        }
        // Talk and act (21 Dec 2026): text the planner wrote, with its layout, goes into Word or Outlook
        // with the editor's own styles; anywhere else args.text (the same words as plain lines) is typed.
        if (!sensitive && FormatTarget.IsRich(context) && Blocks(context) is { Count: > 0 } blocks)
            return Task.FromResult(TypeStyled(context, blocks, focused, cancel));
        // A dictation right after Block 10's own, in the same place, continues it: "Hello." then
        // "How are you." used to come out as "Hello.How are you." (2026-12-09). Never in a password.
        // Over a selected word (--feedback sets args.over_selection) the space before it is there already.
        // Not when the box has been emptied since, as after sending a message (24 Dec 2026, the first real run: " The garden looks green").
        var goesOn = !sensitive && !OverSelection(context) && text.Length > 0 && (context.LastTyped ?? context.GoesOnAfter) is { LastChar: not null } before
            && StillWhereTyped(context, before, focused) && !IsEmpty(focused) ? before.LastChar : null;
        // What really stands before the cursor, when the box says it: the user can have typed on, or moved the cursor (25 Dec 2026: two spaces after "by hand. ").
        if (goesOn is not null && focused?.ReadCursor() is { } place) goesOn = place.Before.Length > 0 ? place.Before[^1] : null;
        var spaces = goesOn is not null && NeedsSpace(goesOn, text[0]) ? 1 : 0;
        if (spaces > 0) text = " " + text;
        // Phase 4: the field's text before typing, for the after-check (never for a password).
        // Stage 6 of the new UI: a word of an earlier dictation is changed where it stands, from the program's own panel, which looks itself whether it arrived.
        var fixes = !sensitive && OverSelection(context) ? context.Intent.Args[FixesArg] as JsonObject : null;
        if (!sensitive && focused is not null && text.Length > 0 && fixes is null) context.CheckState = new TypedCheck(focused, ReadValue(focused), text);
        // Again right before the key: a message can have come to the front since the first look.
        if (WindowOfFix(context.Intent) is { } only && only != 0 && Windows.Foreground() != only)
            return Task.FromResult(ActOutcome.Blocked(ActionErrors.FocusChanged, Say.App(SayKeys.BlockedFocusChanged, "")));
        if (fixes is not null) context.KeepTyped(Fixed(context.LastTyped, fixes, text));
        if (fixes is not null && text.Length == 0) Platform.Input.Press(Key.Delete);
        if (text.Length > 0)
        {
            // 20 Dec 2026: long text in one paste (a few ms) instead of 25 ms a character.
            var front = Windows.Foreground();
            var process = front == 0 ? "" : Windows.ProcessName(Windows.ProcessIdOf(front));
            var pasted = !sensitive && Platform.Insertion is { } insertion && insertion.ShouldPaste(text, process)
                && insertion.TryPaste(text, process, Platform.Input, cancel);
            if (pasted) context.Note("pasted");
            else Platform.Input.Type(text, cancel);
        }

        var say = text.Length == 0 ? null
            : sensitive ? Say.Of(SayKeys.TypedPassword, ("chars", text.Length))
            : Say.Of(SayKeys.Typed, ("chars", text.Length), ("text", text));
        return Task.FromResult(new ActOutcome
        {
            Status = ActionStatus.Done,
            Method = ExecMethod.Keyboard,
            Verified = null,
            Sensitive = sensitive,
            Say = say,
            Undo = text.Length > 0 ? Undo.Of(IntentAction.Undo) : null,
            TextLength = text.Length,
            TypedText = sensitive ? null : text,
            TypedInto = focused,
            LeadingSpaces = spaces,
            CharBefore = goesOn,
            LastChar = text.Length > 0 ? text[^1] : null,
        });
    }

    /// <summary>
    /// {intent_id, longer, last_char, window, over, tail}: the dictation that a word is changed in, how much longer that makes it, what it ends with then, the
    /// window it is in, how many characters are replaced, and how many of the dictation come after them.
    /// </summary>
    public const string FixesArg = "fixes";

    /// <summary>
    /// The one window that a changed word may be typed in; null: this is no such change. The program's panel has selected the word there. The window of the last
    /// words, where dictation goes back to, can be another one (24 Dec 2026: after "switch to Outlook" and a click back into Word, "Remove" brought up Outlook and pressed Delete there).
    /// </summary>
    internal static nint? WindowOfFix(Intent intent) =>
        intent.Action == IntentAction.TypeText && intent.Args[FixesArg] is JsonObject fixes ? (nint)(fixes["window"]?.GetValue<long>() ?? 0) : null;

    /// <summary>What was typed last, when a word is changed: "scratch that" takes away as much as is there now, and the next dictation goes on after it.</summary>
    private static TypedRecord? Fixed(TypedRecord? last, JsonObject fixes, string text)
    {
        if (last is null || last.IntentId != (fixes["intent_id"]?.GetValue<int>() ?? 0)) return last;
        var chars = last.Chars + (fixes["longer"]?.GetValue<int>() ?? 0);
        // As it stands now. When that can't be worked out nobody knows it, and then it is not taken away.
        string? stands = null;
        if (last.Text is { } was && fixes["over"]?.GetValue<int>() is { } over && fixes["tail"]?.GetValue<int>() is { } tail && over >= 0 && tail >= 0 && was.Length - tail - over is >= 0 and var at)
            stands = string.Concat(was.AsSpan(0, at), text, was.AsSpan(at + over));
        return chars <= 0 ? null : last with { Chars = chars, Text = stands, LastChar = fixes["last_char"]?.GetValue<string>() is { Length: > 0 } end ? end[0] : null };
    }

    private static bool OverSelection(ActContext context) =>
        context.Intent.Args["over_selection"] is System.Text.Json.Nodes.JsonValue given && given.TryGetValue<bool>(out var over) && over;

    /// <summary>args.layout: [{style, text}], style heading_1, bullet, numbered or normal; null when absent or empty.</summary>
    internal static IReadOnlyList<(string Style, string Text)>? Blocks(ActContext context)
    {
        if (context.Intent.Args["layout"] is not JsonArray layout) return null;
        var blocks = new List<(string, string)>();
        foreach (var node in layout)
        {
            if (node is not JsonObject block || block["text"] is not JsonValue t || !t.TryGetValue<string>(out var words) || words.Trim().Length == 0) continue;
            var style = block["style"] is JsonValue st && st.TryGetValue<string>(out var named) ? named : "normal";
            blocks.Add((style, words.Trim()));
        }
        return blocks.Count > 0 ? blocks : null;
    }

    /// <summary>
    /// Each block on a paragraph of its own: a heading with Ctrl+Alt+1, a list item started with "* " or
    /// "1. " (the editor's auto-format makes the list and carries it on after Enter), anything else with
    /// Ctrl+Shift+N first (Normal, which also ends a list). The text of a block is pasted when long, as
    /// dictation is. There is no after-check: the field's text no longer reads as what was sent.
    /// TextLength counts the characters and the Enters, so "scratch that" takes the text back; it can
    /// leave an empty list item behind, as Backspace takes away a bullet before the line before it.
    /// </summary>
    private ActOutcome TypeStyled(ActContext context, IReadOnlyList<(string Style, string Text)> blocks, IUiElement? focused, CancellationToken cancel)
    {
        var input = Platform.Input;
        var front = Windows.Foreground();
        var process = front == 0 ? "" : Windows.ProcessName(Windows.ProcessIdOf(front));
        var typed = 0;
        var pasted = false;
        string? before = null;
        // Something typed here just before: the written text starts on a paragraph of its own.
        var goesOn = context.LastTyped is { } last && StillWhereTyped(context, last, focused);
        if (goesOn)
        {
            input.Press(Key.Enter);
            typed++;
        }
        foreach (var (style, words) in blocks)
        {
            cancel.ThrowIfCancellationRequested();
            var list = style is "bullet" or "numbered";
            if (before is not null)
            {
                input.Press(Key.Enter);
                typed++;
            }
            if (!list || before != style)
            {
                if (!list || before is "bullet" or "numbered") input.Press(Key.Ctrl, Key.Shift, Key.N);
                if (style == "heading_1") input.Press(Key.Ctrl, Key.Alt, Key.D1);
                if (list) input.Type(style == "numbered" ? "1. " : "* ", cancel);
            }
            if (Platform.Insertion is { } insertion && insertion.ShouldPaste(words, process) && insertion.TryPaste(words, process, input, cancel)) pasted = true;
            else input.Type(words, cancel);
            typed += words.Length;
            before = style;
        }
        // What comes after (dictation, more text) is Normal again, not part of a list or a heading.
        if (before is not "normal") input.Press(Key.Ctrl, Key.Shift, Key.N);
        if (pasted) context.Note("pasted");
        context.Note($"styled: {blocks.Count} blocks");
        var all = string.Join(' ', blocks.Select(b => b.Text));
        return new ActOutcome
        {
            Status = ActionStatus.Done,
            Method = ExecMethod.Keyboard,
            Verified = null,
            Sensitive = false,
            Say = Say.Of(SayKeys.Typed, ("chars", typed), ("text", all)),
            Undo = Undo.Of(IntentAction.Undo),
            TextLength = typed,
            TypedText = (goesOn ? "\n" : "") + string.Join('\n', blocks.Select(b => b.Text)),
            TypedInto = focused,
            LeadingSpaces = 0,
            LastChar = all.Length > 0 ? all[^1] : null,
        };
    }

    /// <summary>The field typed into, its text before (null: no Value pattern), and what was typed.</summary>
    private sealed record TypedCheck(IUiElement Field, string? Before, string Text);

    /// <summary>Phase 4: the field's text (Value pattern) now holds what was typed. Unknown without a Value pattern.</summary>
    protected override async Task<PostCheck?> CheckAsync(ActContext context, CancellationToken cancel)
    {
        if (context.CheckState is not TypedCheck typed || typed.Before is null) return null;
        var want = Squash(typed.Text);
        if (want.Length == 0) return null;
        string? now = null;
        var landed = await WaitForAsync(() => (now = ReadValue(typed.Field)) is { } value && Squash(value).Contains(want, StringComparison.OrdinalIgnoreCase),
            Timings.ChangeWait, cancel).ConfigureAwait(false);
        if (landed) return PostCheck.Pass;
        return now is null ? null : PostCheck.Fail("the field does not show the text");
    }

    /// <summary>Phase 4: keys first, then the Value pattern, only when none of the keys landed.</summary>
    protected override Task<bool> RetryAsync(ActContext context, CancellationToken cancel)
    {
        if (context.CheckState is not TypedCheck { Before: { } before } typed) return Task.FromResult(false);
        if (ReadValue(typed.Field) is not { } now || Squash(now) != Squash(before)) return Task.FromResult(false); // some landed: typing again would double it
        try
        {
            return Task.FromResult(typed.Field.TrySetValue(before + typed.Text));
        }
        catch (Exception e) when (e is ActException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return Task.FromResult(false);
        }
    }

    /// <summary>Nothing stands in it, or only what can't be seen. False when it can't say.</summary>
    private static bool IsEmpty(IUiElement? field) => field is not null && ReadValue(field) is { } value && value.All(c => char.IsWhiteSpace(c) || c is '\u200B' or '\uFEFF');

    internal static string? ReadValue(IUiElement element)
    {
        try
        {
            return element.Value;
        }
        catch (Exception e) when (e is ActException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    /// <summary>Whitespace runs as one space ("\r\n" in Notepad's text), trimmed.</summary>
    internal static string Squash(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static bool NeedsSpace(char? last, char next) =>
        last is { } l && !char.IsWhiteSpace(l) && !Opening.Contains(l) && !char.IsWhiteSpace(next) && !Closing.Contains(next);
}

/// <summary>
/// delete. Only the recovery form is supported: args.scope last_dictation ("make that a command",
/// "scratch that")
/// removes what Block 10 typed for args.intent_id: only if that type_text is still the last thing
/// Block 10 did, and exactly that text still stands right before the cursor in the same box
/// (<see cref="OsHandler.TakeAwayAsync"/>, 25 Dec 2026). Anything else is nothing_to_delete and
/// removes nothing. Every other delete ("delete that") stays not_supported.
/// </summary>
public sealed class DeleteHandler(ActPlatform platform) : OsHandler(platform)
{
    /// <summary>The delete's args.scope for the last dictation (Part 2's Block 6 sends it).</summary>
    public const string ScopeLastDictation = "last_dictation";

    protected override ActOutcome? Refuse(ActContext context) =>
        context.Arg("scope") == ScopeLastDictation ? null : ActOutcome.NotSupported(IntentAction.Delete);

    protected override async Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        var typed = context.LastTyped;
        if (typed is null || typed.IntentId != context.IntArg("intent_id"))
        {
            context.Note(typed is null ? "nothing typed since the last action" : $"the last type_text is intent {typed.IntentId}");
            return NothingToDelete();
        }
        var focused = FocusedOrNull();
        var before = focused?.ReadCursor();
        var taken = await TakeAwayAsync(context, typed, cancel).ConfigureAwait(false);
        if (taken.Status == ActionStatus.Done) context.Change = await SeenAsync(focused, before, cancel).ConfigureAwait(false);
        return taken;
    }

    private static ActOutcome NothingToDelete() =>
        ActOutcome.Failed(ActionErrors.NothingToDelete, Say.Of(SayKeys.FailedNothingToDelete));
}
