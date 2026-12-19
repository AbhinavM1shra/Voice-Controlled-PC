using Assistant.Act.Execution;
using Assistant.Act.Platform;
using Assistant.Contracts;

namespace Assistant.Act.Handlers;

/// <summary>
/// Shortcut keys: copy (Ctrl+C, verified by the clipboard sequence number), paste (Ctrl+V),
/// undo (Ctrl+Z), go_back (Alt+Left), select with scope all (Ctrl+A), new_line (Shift+Enter in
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
                var before = Windows.ClipboardSequence();
                input.Press(Key.Ctrl, Key.X);
                bool cut;
                using (context.Verifying())
                {
                    cut = await WaitForAsync(() => Windows.ClipboardSequence() != before, Timings.ChangeWait, cancel).ConfigureAwait(false);
                }
                return ActOutcome.Done(ExecMethod.Keyboard, Say.Of(SayKeys.CutDone), verified: cut) with { Undo = undoIt };
            }
            case IntentAction.Redo:
                input.Press(Key.Ctrl, Key.Y);
                return ActOutcome.Done(ExecMethod.Keyboard, Say.Of(SayKeys.RedoDone)) with { Undo = undoIt };
            case IntentAction.Paste:
                input.Press(Key.Ctrl, Key.V);
                return ActOutcome.Done(ExecMethod.Keyboard, Say.Of(SayKeys.PasteDone)) with { Undo = undoIt };
            case IntentAction.Undo:
                input.Press(Key.Ctrl, Key.Z);
                return ActOutcome.Done(ExecMethod.Keyboard, Say.Of(SayKeys.UndoDone));
            case IntentAction.GoBack:
                input.Press(Key.Alt, Key.Left);
                return ActOutcome.Done(ExecMethod.Keyboard, Say.Of(SayKeys.GoBackDone));
            case IntentAction.Select:
                input.Press(Key.Ctrl, Key.A);
                return ActOutcome.Done(ExecMethod.Keyboard, Say.Of(SayKeys.SelectAll));
            case IntentAction.NewLine:
                if (context.Screen?.FocusedField?.Kind == FieldKind.RichText) input.Press(Key.Shift, Key.Enter);
                else input.Press(Key.Enter);
                return ActOutcome.Done(ExecMethod.Keyboard, Say.Of(SayKeys.NewLineDone)) with { Undo = undoIt };
            case IntentAction.NewParagraph:
                input.Press(Key.Enter);
                return ActOutcome.Done(ExecMethod.Keyboard, Say.Of(SayKeys.NewParagraphDone)) with { Undo = undoIt };
            default:
                return ActOutcome.NotSupported(context.Intent.Action);
        }
    }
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
        // A dictation right after Block 10's own, in the same place, continues it: "Hello." then
        // "How are you." used to come out as "Hello.How are you." (2026-12-09). Never in a password.
        var spaces = !sensitive && text.Length > 0 && context.LastTyped is { } before
            && NeedsSpace(before.LastChar, text[0]) && StillWhereTyped(context, before, focused) ? 1 : 0;
        if (spaces > 0) text = " " + text;
        // Phase 4: the field's text before typing, for the after-check (never for a password).
        if (!sensitive && focused is not null && text.Length > 0) context.CheckState = new TypedCheck(focused, ReadValue(focused), text);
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
            TypedInto = focused,
            LeadingSpaces = spaces,
            LastChar = text.Length > 0 ? text[^1] : null,
        });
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
/// removes what Block 10 typed for args.intent_id, by pressing Backspace once per character it
/// logged, and only if that type_text is still the last thing Block 10 did and focus is still
/// on the element (else on the app) it typed into. Anything else fails nothing_to_delete and
/// removes nothing. Every other delete ("delete that") stays not_supported.
/// </summary>
public sealed class DeleteHandler(ActPlatform platform) : OsHandler(platform)
{
    /// <summary>The delete's args.scope for the last dictation (Part 2's Block 6 sends it).</summary>
    public const string ScopeLastDictation = "last_dictation";

    protected override ActOutcome? Refuse(ActContext context) =>
        context.Arg("scope") == ScopeLastDictation ? null : ActOutcome.NotSupported(IntentAction.Delete);

    protected override Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        var typed = context.LastTyped;
        if (typed is null || typed.IntentId != context.IntArg("intent_id"))
        {
            context.Note(typed is null ? "nothing typed since the last action" : $"the last type_text is intent {typed.IntentId}");
            return Task.FromResult(NothingToDelete());
        }
        if (!StillWhereTyped(context, typed, FocusedOrNull()))
        {
            context.Note("focus is not where that text was typed");
            return Task.FromResult(NothingToDelete());
        }

        var pressed = Platform.Input.Repeat(typed.Chars, cancel, Key.Backspace);
        if (pressed < typed.Chars) context.Note($"stopped after {pressed} of {typed.Chars}");
        return Task.FromResult(new ActOutcome
        {
            Status = ActionStatus.Done,
            Method = ExecMethod.Keyboard,
            Verified = null,
            Say = Say.Of(SayKeys.DeletedDictation, ("chars", pressed)),
            Undo = Undo.Of(IntentAction.Undo),
            TextLength = pressed,
        });
    }

    private static ActOutcome NothingToDelete() =>
        ActOutcome.Failed(ActionErrors.NothingToDelete, Say.Of(SayKeys.FailedNothingToDelete));
}
