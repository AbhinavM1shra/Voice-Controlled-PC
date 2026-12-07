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
        var sensitive = context.Screen?.FocusedField?.IsPassword == true || FocusedOrNull()?.IsPassword == true;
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
        });
    }
}
