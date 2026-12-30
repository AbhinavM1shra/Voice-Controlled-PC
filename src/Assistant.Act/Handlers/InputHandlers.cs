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

    /// <summary>
    /// 29 Dec 2026: in a console Ctrl+C with nothing selected does not copy, it ends the program that runs there. Windows Terminal and
    /// VS Code copy with Ctrl+Shift+C as well, and the old console window with Ctrl+Insert.
    /// </summary>
    private Key[] CopyKeys(ActContext context)
    {
        var front = Windows.Foreground();
        var process = front == 0 ? "" : Windows.ProcessName(Windows.ProcessIdOf(front));
        if (TextInsertion.Terminals.Contains(process)) return process.Equals("WindowsTerminal", StringComparison.OrdinalIgnoreCase) ? [Key.Ctrl, Key.Shift, Key.C] : [Key.Ctrl, Key.Insert];
        return FormatTarget.IsTerminal(context) ? [Key.Ctrl, Key.Shift, Key.C] : [Key.Ctrl, Key.C];
    }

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
                input.Press(CopyKeys(context));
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

    protected override async Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        // 23 Dec 2026 (act.check_field): a plan that clicked a field types only once the cursor is in it.
        if (TypingField.Of(context) is { } field && await new TypingField(Platform, field).ReachAsync(context, cancel).ConfigureAwait(false) is { } elsewhere) return elsewhere;
        // Written text takes seconds anyway, and what comes next ("make it shorter") needs to know where it went.
        var focused = Blocks(context) is { Count: > 0 } ? await FocusedSoonAsync(cancel).ConfigureAwait(false) : FocusedOrNull();
        return Type(context, focused, cancel);
    }

    /// <summary>Where the text went, when no box could say before that it has the cursor: the one that has it now, in the same window. Never a password.</summary>
    private IUiElement? Landed(nint window)
    {
        if (window == 0 || Windows.Foreground() != window) return null;
        return FocusedOrNull() is { IsPassword: false } now ? now : null;
    }

    private ActOutcome Type(ActContext context, IUiElement? focused, CancellationToken cancel)
    {
        var text = context.Arg("text") ?? "";
        var sensitive = context.Screen?.FocusedField?.IsPassword == true || focused?.IsPassword == true;
        // The program's own password boxes are never filled in by voice (23 Dec 2026).
        if (sensitive && Windows.ProcessIdOf(Windows.Foreground()) == Environment.ProcessId)
        {
            context.Note("not typed: a password box of this program");
            return ActOutcome.Blocked(ActionErrors.NotEnabled, Say.Name(SayKeys.FailedNotEnabled, "the password box"));
        }
        // Talk and act (21 Dec 2026): text the planner wrote, with its layout, goes into Word or Outlook
        // with the editor's own styles; anywhere else args.text (the same words as plain lines) is typed.
        if (!sensitive && FormatTarget.IsRich(context) && Blocks(context) is { Count: > 0 } blocks)
            return TypeStyled(context, blocks, focused, cancel);
        // A dictation right after Block 10's own, in the same place, continues it: "Hello." then
        // "How are you." used to come out as "Hello.How are you." (2026-12-09). Never in a password.
        // Over a selected word (--feedback sets args.over_selection) the space before it is there already.
        // Not when the box has been emptied since, as after sending a message (24 Dec 2026, the first real run: " The garden looks green").
        var goesOn = !sensitive && !OverSelection(context) && text.Length > 0 && (context.LastTyped ?? context.GoesOnAfter) is { LastChar: not null } before
            && StillWhereTyped(context, before, focused) && !IsEmpty(focused) ? before.LastChar : null;
        // What really stands before the cursor, when the box says it: the user can have typed on, or moved the cursor (25 Dec 2026: two spaces after "by hand. ").
        var place = sensitive || text.Length == 0 ? null : focused?.ReadCursor();
        if (goesOn is not null && place is not null) goesOn = place.Before.Length > 0 ? place.Before[^1] : null;
        var spaces = goesOn is not null && NeedsSpace(goesOn, text[0]) ? 1 : 0;
        if (spaces > 0) text = " " + text;
        // Phase 4: the field's text before typing, for the after-check (never for a password).
        // Stage 6 of the new UI: a word of an earlier dictation is changed where it stands, from the program's own panel, which looks itself whether it arrived.
        var fixes = !sensitive && OverSelection(context) ? context.Intent.Args[FixesArg] as JsonObject : null;
        if (!sensitive && focused is not null && text.Length > 0 && fixes is null) context.CheckState = new TypedCheck(focused, ReadValue(focused), text, place);
        // Again right before the key: a message can have come to the front since the first look.
        if (WindowOfFix(context.Intent) is { } only && only != 0 && Windows.Foreground() != only)
            return ActOutcome.Blocked(ActionErrors.FocusChanged, Say.App(SayKeys.BlockedFocusChanged, ""));
        if (fixes is not null) context.KeepTyped(Fixed(context.LastTyped, fixes, text));
        if (fixes is not null && text.Length == 0) Platform.Input.Press(Key.Delete);
        if (text.Length > 0)
        {
            // 20 Dec 2026: long text in one paste (a few ms) instead of 25 ms a character.
            var front = Windows.Foreground();
            var process = front == 0 ? "" : Windows.ProcessName(Windows.ProcessIdOf(front));
            var pasted = !sensitive && Platform.Insertion is { } insertion && insertion.ShouldPaste(text, process)
                && insertion.TryPaste(text, process, Platform.Input, cancel, Arrived(context));
            if (pasted) context.Note("pasted");
            else TypeLooking(context, text, process, everyOne: false, cancel);
        }

        var say = text.Length == 0 ? null
            : sensitive ? Say.Of(SayKeys.TypedPassword, ("chars", text.Length))
            : Say.Of(SayKeys.Typed, ("chars", text.Length), ("text", text));
        return new ActOutcome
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
        };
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
        var patience = Platform.Insertion?.LateRestoreAfter ?? TimeSpan.Zero;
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
                // Also when a list was written here before: its next item would get a second bullet.
                if (!list || before is "bullet" or "numbered" || before is null && goesOn) input.Press(Key.Ctrl, Key.Shift, Key.N);
                if (style == "heading_1") input.Press(Key.Ctrl, Key.Alt, Key.D1);
                if (list) input.Type(style == "numbered" ? "1. " : "* ", cancel);
            }
            if (Platform.Insertion is { } insertion && insertion.ShouldPaste(words, process) && insertion.TryPaste(words, process, input, cancel, IsThere(focused, words)))
            {
                pasted = true;
                // The next block goes on the clipboard, too: Word had not read the one before yet, so one fact stood there twice and another one was lost.
                if (!Await(IsThere(focused, words), patience, cancel)) patience = TimeSpan.FromMilliseconds(500); // it is written there in another way
            }
            else input.Type(words, cancel);
            typed += words.Length;
            before = style;
        }
        // Until 29 Dec 2026 Normal was given here, for what comes after. The cursor still stands in the last item then, and that one lost its bullet each time.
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
            TypedInto = focused ?? Landed(front),
            LeadingSpaces = 0,
            LastChar = all.Length > 0 ? all[^1] : null,
        };
    }

    /// <summary>The box typed into, its text before (null: it doesn't say), what was typed, and where the cursor was (null: it doesn't say).</summary>
    /// <param name="Again">It was taken away and typed once more.</param>
    private sealed record TypedCheck(IUiElement Field, string? Before, string Text, CaretPlace? Start, bool Again = false);

    // ---- While it types (27 Dec 2026) --------------------------------------------------------------------------------

    /// <summary>A box that needs longer than this to show a letter is slow: then the next one waits for each.</summary>
    private static readonly TimeSpan Slow = TimeSpan.FromMilliseconds(80);

    /// <summary>And one that needs longer than this gets the rest in one go.</summary>
    private static readonly TimeSpan VerySlow = TimeSpan.FromMilliseconds(200);

    /// <summary>So many letters are waited for at the beginning, and later one in <see cref="LookEvery"/>.</summary>
    private const int LookFirst = 3, LookEvery = 6;

    /// <summary>
    /// Looks at the box while it is typed into, so that never more than one letter is on its way in an app that is slow. Null: the box doesn't say what stands
    /// before its cursor. It ends when the box shows something else, such as a word that the app has corrected: what came of it is looked at in the end.
    /// </summary>
    /// <param name="canPaste">What is left can be pasted, so a very slow box needn't get it letter by letter.</param>
    private Func<int, AfterLook>? Look(ActContext context, bool everyOne, bool canPaste)
    {
        if (context.CheckState is not TypedCheck { Start: { } start } typed) return null;
        var (slow, looked, longest) = (everyOne, 0, TimeSpan.Zero);
        return sent =>
        {
            // Not every box tells of a space at its end, so nobody waits long for one.
            var isSpace = char.IsWhiteSpace(typed.Text[sent - 1]);
            if (!slow && (isSpace || looked >= LookFirst && sent % LookEvery != 0)) return AfterLook.GoOn;
            looked++;
            var seen = start;
            for (var watch = System.Diagnostics.Stopwatch.StartNew(); ; Thread.Sleep(10))
            {
                if (typed.Field.ReadCursor() is not { } now) return AfterLook.LookNoMore;
                if (OwnText.Stands(start, now, typed.Text[..sent]))
                {
                    if (watch.Elapsed > longest) longest = watch.Elapsed;
                    if (watch.Elapsed <= Slow) return AfterLook.GoOn;
                    if (canPaste && watch.Elapsed > VerySlow && typed.Text.Length - sent >= 3) return AfterLook.Stop;
                    if (!slow) context.Note("a slow box: each letter waits for the one before");
                    slow = true;
                    return AfterLook.GoOn;
                }
                // It moves, and not to what was typed: it writes something of its own.
                if (now != seen && watch.Elapsed > Slow && now.Before.Length > 0 && now.Before != start.Before && !OwnText.Stands(start, now, typed.Text[..(sent - 1)])) return AfterLook.LookNoMore;
                seen = now;
                // As long as this box has needed for a letter, and a good deal more.
                if (isSpace && watch.Elapsed > (longest * 3 is var three && three > 4 * Slow ? three : 4 * Slow)) return AfterLook.GoOn;
                if (watch.Elapsed < Slow) continue;
                if (watch.Elapsed > Timings.ArriveWait || Elsewhere(typed) is not null) return AfterLook.LookNoMore;
            }
        };
    }

    /// <summary>Letter by letter; and in a box that turns out to be very slow the rest is pasted.</summary>
    private void TypeLooking(ActContext context, string text, string process, bool everyOne, CancellationToken cancel)
    {
        var canPaste = Platform.Insertion?.CanPaste(process) == true;
        var typed = Platform.Input.Type(text, Look(context, everyOne, canPaste), cancel);
        if (typed >= text.Length) return;
        if (Platform.Insertion!.TryPaste(text[typed..], process, Platform.Input, cancel, Arrived(context)))
        {
            context.Note("a very slow box: the rest was pasted");
            return;
        }
        // The clipboard holds something that could not be put back.
        var look = Look(context, everyOne: true, canPaste: false);
        Platform.Input.Type(text[typed..], look is null ? null : more => look(typed + more), cancel);
    }

    /// <summary>Whether the typed text shows, for whoever has to know it later; null: the box can't say.</summary>
    private static bool Await(Func<bool>? done, TimeSpan atMost, CancellationToken cancel)
    {
        for (var watch = System.Diagnostics.Stopwatch.StartNew(); done?.Invoke() == false;)
        {
            if (watch.Elapsed >= atMost) return false;
            if (cancel.WaitHandle.WaitOne(30)) cancel.ThrowIfCancellationRequested();
        }
        return true;
    }

    /// <summary>
    /// The end of a pasted block stands before the cursor, or the box can't say. Word that has just started reads the clipboard late: after half a second it was
    /// the user's own again, and Word said that it "has encountered a problem", with only the heading written (29 Dec 2026).
    /// </summary>
    private static Func<bool>? IsThere(IUiElement? field, string words)
    {
        if (field is null) return null;
        var end = OwnText.Normal(words.Length > 40 ? words[^40..] : words).Trim();
        return () =>
        {
            try
            {
                return field.ReadCursor() is not { } now || OwnText.Normal(now.Before).Contains(end, StringComparison.OrdinalIgnoreCase);
            }
            catch (ActException)
            {
                return false; // it is busy with it
            }
        };
    }

    private static Func<bool>? Arrived(ActContext context) =>
        context.CheckState is TypedCheck { Start: { } start } typed ? () => typed.Field.ReadCursor() is not { } now || OwnText.Stands(start, now, typed.Text) : null;

    /// <summary>
    /// The keyboard is in another box now, and the text is there. A web page can put another box in the place of the one that was clicked, as soon as the
    /// first letter comes (27 Dec 2026: the search box of a shop, twice; the text was there, and Enter was never pressed). Null: it isn't.
    /// </summary>
    private IUiElement? Elsewhere(TypedCheck typed)
    {
        try
        {
            if (FocusedOrNull() is not { IsPassword: false } other || other.SameAs(typed.Field)) return null;
            var want = Squash(typed.Text);
            return other.ReadCursor() is { } place && OwnText.Normal(place.Before).EndsWith(OwnText.Normal(typed.Text).TrimStart(), StringComparison.OrdinalIgnoreCase)
                || ReadValue(other) is { } value && Squash(value).Contains(want, StringComparison.OrdinalIgnoreCase) ? other : null;
        }
        catch (ActException)
        {
            return null;
        }
    }

    // ---- And in the end ----------------------------------------------------------------------------------------------

    private const string NotThere = "the field does not show the text", OtherLetters = "it came out with other letters",
        NotKnown = "it came out with other letters, and I can’t tell which ones are mine";

    /// <summary>
    /// Phase 4: the box now holds what was typed: right before the cursor when it says that, else somewhere in it. Unknown when it says neither. A slow app
    /// gets more time; when other letters stand there already, waiting is of no use.
    /// <para>28 Dec 2026 (Abhinav): when the box does not show the words, they are not known to be lost: a box on a web page can go on reporting an old
    /// text, or be another one by now. So that is no failure (<see cref="PostCheck.NotSeen"/>), and what the plan does next is done. On 29 Dec four of six
    /// searches on Flipkart and one on IMDb had ended there, before Enter.</para>
    /// </summary>
    protected override async Task<PostCheck?> CheckAsync(ActContext context, CancellationToken cancel)
    {
        if (context.CheckState is not TypedCheck typed || typed.Before is null && typed.Start is null) return null;
        var want = Squash(typed.Text);
        if (want.Length == 0) return null;
        var (known, wrong, changed) = (false, false, false);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var landed = await WaitForAsync(() =>
        {
            var place = typed.Start is null ? null : typed.Field.ReadCursor();
            if (place is not null && OwnText.Stands(typed.Start!, place, typed.Text)) return true;
            var value = typed.Before is null ? null : ReadValue(typed.Field);
            // The same words can have stood there before: with the cursor known they must be there once more.
            if (value is not null && Times(value, want) > (place is null || typed.Start is { Selected.Length: > 0 } ? 0 : Times(typed.Before!, want))) return true;
            (known, changed) = (place is not null || value is not null, place is not null && place != typed.Start || value is not null && Squash(value) != Squash(typed.Before!));
            wrong = place is not null && OwnText.Between(typed.Start!, place, typed.Text) is { } own && own.Length == typed.Text.Length;
            if (watch.Elapsed < Timings.ChangeWait) return false;
            if (!wrong && Elsewhere(typed) is { } other)
            {
                context.CheckState = typed with { Field = other };
                context.Note("the text is in another box that has taken the place of the first");
                return true;
            }
            return wrong;
        }, Timings.ArriveWait > Timings.ChangeWait ? Timings.ArriveWait : Timings.ChangeWait, cancel).ConfigureAwait(false);
        if (landed && !(wrong && !IsThere())) return PostCheck.Pass;
        if (!known) return null;
        if (wrong || typed.Start is { } start && typed.Field.ReadCursor() is { } now && OwnText.Between(start, now, typed.Text) is not null) return PostCheck.Fail(typed.Again ? OtherLetters + " twice" : OtherLetters);
        return PostCheck.NotSeen(changed ? NotKnown : NotThere);

        bool IsThere() => typed.Start is { } from && typed.Field.ReadCursor() is { } at && OwnText.Stands(from, at, typed.Text);
    }

    private static int Times(string text, string want)
    {
        var (all, times) = (Squash(text), 0);
        for (var at = all.IndexOf(want, StringComparison.OrdinalIgnoreCase); at >= 0; at = all.IndexOf(want, at + want.Length, StringComparison.OrdinalIgnoreCase)) times++;
        return times;
    }

    /// <summary>
    /// Once more, when that is safe: other letters have arrived. Exactly those are taken away, and the text goes in once more, pasted where that is possible,
    /// because a paste can't mix up letters (27 Dec 2026). Anything else stays as it is: until 30 Dec a box that seemed empty got its old text and the new words
    /// through its Value pattern, and where it only reported an old text that took away what had been dictated before (Abhinav: one field, 9 dictations in a row).
    /// </summary>
    protected override async Task<bool> RetryAsync(ActContext context, CancellationToken cancel)
    {
        if (context.CheckState is not TypedCheck { Again: false } typed) return false;
        var place = typed.Start is null ? null : typed.Field.ReadCursor();
        if (place is not null && place != typed.Start)
        {
            if (OwnText.Between(typed.Start!, place, typed.Text) is not { } stands) return false;
            var taken = await TakeAwayAsync(context, new TypedRecord(context.Intent.IntentId, stands.Length, typed.Field, null) { Text = stands }, cancel).ConfigureAwait(false);
            if (taken.Status != ActionStatus.Done) return false;
            if (await SettledAsync(typed.Field, place, cancel).ConfigureAwait(false) is not { } clean || clean.Before != typed.Start!.Before) return false;
            typed = typed with { Again = true };
            context.CheckState = typed;
            var front = Windows.Foreground();
            var process = front == 0 ? "" : Windows.ProcessName(Windows.ProcessIdOf(front));
            if (Platform.Insertion is not { } insertion || !insertion.CanPaste(process) || !insertion.TryPaste(typed.Text, process, Platform.Input, cancel, Arrived(context)))
                TypeLooking(context, typed.Text, process, everyOne: true, cancel);
            return true;
        }
        return false;
    }

    /// <summary>
    /// The box that the text is in; and after a failed check what stands there of it, so that "scratch that" can take that away. It looks itself whether it
    /// still stands there, so nothing else can go.
    /// </summary>
    protected override ActOutcome Checked(ActContext context, ActOutcome outcome)
    {
        if (context.CheckState is not TypedCheck typed) return outcome;
        if (outcome.Status == ActionStatus.Done) return outcome with { TypedInto = typed.Field };
        var text = typed.Start is { } start && typed.Field.ReadCursor() is { } now ? OwnText.Between(start, now, typed.Text) ?? typed.Text : typed.Text;
        return outcome with { TypedText = text, TypedInto = typed.Field, TextLength = text.Length, LastChar = text[^1] };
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
