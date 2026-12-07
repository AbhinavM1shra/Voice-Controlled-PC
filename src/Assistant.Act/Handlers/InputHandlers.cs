using Assistant.Act.Execution;
using Assistant.Act.Platform;
using Assistant.Contracts;

namespace Assistant.Act.Handlers;

/// <summary>
/// Shortcut keys: copy (Ctrl+C, verified by the clipboard sequence number), paste (Ctrl+V),
/// undo (Ctrl+Z), go_back (Alt+Left), select with scope all (Ctrl+A), new_line (Shift+Enter in
/// rich text, else Enter), new_paragraph (Enter). Only copy can be verified.
/// </summary>
public sealed class KeysHandler(ActPlatform platform) : OsHandler(platform)
{
    public static IReadOnlyList<IntentAction> Actions { get; } =
    [
        IntentAction.Copy, IntentAction.Paste, IntentAction.Undo, IntentAction.GoBack,
        IntentAction.Select, IntentAction.NewLine, IntentAction.NewParagraph,
    ];

    protected override ActOutcome? Refuse(ActContext context) =>
        context.Intent.Action == IntentAction.Select && context.Arg("scope") != "all"
            ? ActOutcome.NotSupported(IntentAction.Select)
            : null;

    protected override async Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        var input = Platform.Input;
        var undoIt = Undo.Of(IntentAction.Undo);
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
    protected override Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        var text = context.Arg("text") ?? "";
        var focused = FocusedOrNull();
        var sensitive = context.Screen?.FocusedField?.IsPassword == true || focused?.IsPassword == true;
        if (text.Length > 0) Platform.Input.Type(text, cancel);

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
        });
    }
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
        if (!StillThere(context, typed))
        {
            context.Note("focus is not where that text was typed");
            return Task.FromResult(NothingToDelete());
        }

        var pressed = 0;
        for (; pressed < typed.Chars && !cancel.IsCancellationRequested; pressed++) Platform.Input.Press(Key.Backspace);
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

    /// <summary>The same element has focus, or, when UI Automation could not say then or now, the same app.</summary>
    private bool StillThere(ActContext context, TypedRecord typed)
    {
        var focused = FocusedOrNull();
        if (typed.Element is not null && focused is not null) return SameElement(typed.Element, focused);
        return typed.Process is null || string.Equals(typed.Process, context.Screen?.FocusedApp.Process, StringComparison.OrdinalIgnoreCase);
    }

    private static bool SameElement(Platform.IUiElement a, Platform.IUiElement b)
    {
        try
        {
            return a.SameAs(b);
        }
        catch (ActException)
        {
            return false;
        }
    }

    private static ActOutcome NothingToDelete() =>
        ActOutcome.Failed(ActionErrors.NothingToDelete, Say.Of(SayKeys.FailedNothingToDelete));
}
