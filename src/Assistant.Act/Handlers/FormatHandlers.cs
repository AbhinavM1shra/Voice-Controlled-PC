using Assistant.Act.Execution;
using Assistant.Act.Platform;
using Assistant.Contracts;

namespace Assistant.Act.Handlers;

/// <summary>
/// Rich text or not (2026-12-09, review issue 4): a rich-text field (Word, Outlook, WordPad,
/// Google Docs) is formatted with the editor's own keys and auto-format; anything else gets
/// Markdown typed in, which reads well as plain text (Notepad) and renders where Markdown does.
/// </summary>
internal static class FormatTarget
{
    public static bool IsRich(ActContext context) => context.Screen?.FocusedField?.Kind == FieldKind.RichText;

    public static bool IsTerminal(ActContext context) => context.Screen?.FocusedField?.Kind == FieldKind.Terminal;

    /// <summary>Where on / off formatting applies: the focused app and field.</summary>
    public static string FocusKey(ActContext context) =>
        $"{context.Screen?.FocusedApp.Process}\n{context.Screen?.FocusedField?.Name}\n{context.Screen?.FocusedField?.ControlType}";
}

/// <summary>
/// list_start, list_next, list_end, indent, outdent (2026-12-09, review issue 4), typed the way a
/// person would. Part 2 works out what Block 10 cannot see (the marker, whether the item is still
/// empty, the level), since no screen model reads lists.
/// <list type="bullet">
/// <item>list_start: Enter first when Block 10 just typed text there (otherwise the caret is at the
/// start of a line: after "new line", or in an empty field), then args.marker ("* ", "1. "). Word
/// and Outlook turn that into a real list as you type; in plain text it is Markdown.</item>
/// <item>list_next: Enter, then args.marker (empty in rich text: the editor continues the list).</item>
/// <item>list_end: Enter twice (a new, empty item, then out of the list), or once if the item was
/// still empty (args.item_empty). Plain text with an empty item: Backspace over what started it
/// (args.erase_chars) instead.</item>
/// <item>indent / outdent: Home, Tab or Shift+Tab, End in rich text; in plain text Home, then
/// args.indent typed or deleted, End. An outdent at the top level (args.already) does nothing.</item>
/// </list>
/// Terminals: not_supported.
/// </summary>
public sealed class ListHandler(ActPlatform platform) : OsHandler(platform)
{
    public static IReadOnlyList<IntentAction> Actions { get; } =
        [IntentAction.ListStart, IntentAction.ListNext, IntentAction.ListEnd, IntentAction.Indent, IntentAction.Outdent];

    protected override ActOutcome? Refuse(ActContext context) =>
        FormatTarget.IsTerminal(context) ? ActOutcome.NotSupported(context.Intent.Action) : null;

    protected override Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        var input = Platform.Input;
        var rich = FormatTarget.IsRich(context);
        var marker = context.Arg("marker") ?? "";
        switch (context.Intent.Action)
        {
            case IntentAction.ListStart:
                Typed(context.LastTyped is null ? marker : "\n" + marker);
                if (context.LastTyped is not null) input.Press(Key.Enter);
                if (marker.Length > 0) input.Type(marker, cancel);
                return Done(SayKeys.ListStarted, ("list_type", context.Arg("list_type") ?? "bullet"));

            case IntentAction.ListNext:
                Typed("\n" + marker);
                input.Press(Key.Enter);
                if (marker.Length > 0) input.Type(marker, cancel);
                return context.IntArg("item_number") is { } number && context.Arg("list_type") == "numbered"
                    ? Done(SayKeys.ListNextDone, ("item_number", number))
                    : Done(SayKeys.ListNextDone);

            case IntentAction.ListEnd:
            {
                var empty = context.Intent.Args["item_empty"]?.GetValue<bool>() == true;
                if (empty && !rich)
                {
                    input.Repeat(context.IntArg("erase_chars") ?? 0, cancel, Key.Backspace);
                }
                else
                {
                    input.Press(Key.Enter);
                    if (!empty) input.Press(Key.Enter);
                }
                return Done(SayKeys.ListEnded);
            }

            case IntentAction.Indent:
                input.Press(Key.Home);
                if (rich) input.Press(Key.Tab);
                else input.Type(context.Arg("indent") ?? "  ", cancel);
                input.Press(Key.End);
                return Done(SayKeys.ListIndented);

            case IntentAction.Outdent:
                if (context.Intent.Args["already"]?.GetValue<bool>() == true)
                {
                    return Task.FromResult(ActOutcome.Already(ExecMethod.Keyboard, Say.Of(SayKeys.ListAlreadyOutdented)));
                }
                input.Press(Key.Home);
                if (rich) input.Press(Key.Shift, Key.Tab);
                else input.Repeat((context.Arg("indent") ?? "  ").Length, cancel, Key.Delete);
                input.Press(Key.End);
                return Done(SayKeys.ListOutdented);

            default:
                return Task.FromResult(ActOutcome.NotSupported(context.Intent.Action));
        }

        // For "undo": in Word the marker turns into a real list, and then it isn't found and stays.
        void Typed(string text)
        {
            var focused = FocusedOrNull();
            if (text.Length > 0) context.Change = new OwnChange(focused) { Typed = new TypedRecord(context.Intent.IntentId, text.Length, focused, null) { Text = text } };
        }
    }

    private static Task<ActOutcome> Done(string key, params (string Name, System.Text.Json.Nodes.JsonNode? Value)[] args) =>
        Task.FromResult(ActOutcome.Done(ExecMethod.Keyboard, Say.Of(key, args)) with { Undo = Undo.Of(IntentAction.Undo) });
}

/// <summary>
/// format (2026-12-09, review issue 4; CONTRACT-CHANGES.md). args.style: bold, italic, underline,
/// heading_1..3, normal. args.scope: that, on, off, paragraph.
/// <list type="bullet">
/// <item>Rich text. Bold, italic, underline with Ctrl+B / Ctrl+I / Ctrl+U: "that" selects the last
/// dictation first (Shift+Left over it, leaving out the space Block 10 put before it) and puts the
/// caret back at its end (Right); "on" / "off" press the key for what is typed next. Headings with
/// Ctrl+Alt+1..3, normal text with Ctrl+Shift+N (Word, Outlook; Google Docs has the headings).</item>
/// <item>Elsewhere, Markdown: "**", "*", "&lt;u&gt;" .. "&lt;/u&gt;" around the last dictation (Left over it,
/// the opening mark, Right over it, the closing one) or typed for on / off; "# " .. "### " at the
/// start of the line for a heading. Normal text: not_supported.</item>
/// </list>
/// "that" is the selected text, if there is any (28 Dec 2026), else what Block 10 typed last, still in the same element (else failed
/// nothing_to_format). On / off are remembered per app and field, so "bold on" twice does not turn
/// it off again (already); "bold off" for bold Block 10 did not turn on does nothing (already).
/// The last dictation stays the last after a format ("scratch that" still removes it), longer by
/// the marks in Markdown; after "bold on" / "off" in Markdown it does not.
/// </summary>
public sealed class FormatHandler(ActPlatform platform) : OsHandler(platform)
{
    private readonly Lock _gate = new();
    private readonly HashSet<string> _on = new(StringComparer.Ordinal);
    private string? _onFor;

    protected override ActOutcome? Refuse(ActContext context) =>
        FormatTarget.IsTerminal(context)
        || (context.Arg("style") is "normal" or "bigger" or "smaller" && !FormatTarget.IsRich(context))
        || Style(context) is null
            ? ActOutcome.NotSupported(IntentAction.Format)
            : null;

    protected override Task<ActOutcome> ActAsync(ActContext context, CancellationToken cancel)
    {
        var style = Style(context)!;
        var scope = context.Arg("scope") ?? (style.StartsWith("heading", StringComparison.Ordinal) || style == "normal" ? "paragraph" : "that");
        var rich = FormatTarget.IsRich(context);
        // Not for "undo" (no context.Change): the text is the same afterwards, so nobody can see whether the app has done it. Had it not, Ctrl+Z would take away
        // what the user typed last.
        return Task.FromResult(style switch
        {
            "heading_1" or "heading_2" or "heading_3" or "normal" => Paragraph(context, style, scope, rich, cancel),
            _ => scope switch
            {
                "on" or "off" => OnOff(context, style, scope, rich, cancel),
                _ => That(context, style, scope, rich, cancel),
            },
        });
    }

    private ActOutcome That(ActContext context, string style, string scope, bool rich, CancellationToken cancel)
    {
        var input = Platform.Input;
        // 28 Dec 2026: "make that bold" seven times in Notepad, and each time only the last dictation counted. What the user has selected is what is meant.
        if (FocusedOrNull()?.ReadCursor()?.Selected is { } selected && !string.IsNullOrWhiteSpace(selected)) return Selection(context, selected, style, scope, rich, cancel);
        if (context.LastTyped is not { } typed || !StillWhereTyped(context, typed, FocusedOrNull()))
        {
            context.Note(context.LastTyped is null ? "nothing typed since the last action" : "focus is not where that text was typed");
            return ActOutcome.Failed(ActionErrors.NothingToFormat, Say.Of(SayKeys.FailedNothingToFormat, ("style", style)));
        }
        var chars = typed.Chars - typed.LeadingSpaces;
        if (rich)
        {
            input.Repeat(chars, cancel, Key.Shift, Key.Left);
            Give(style);
            input.Press(Key.Right); // collapse the selection at its end, where typing goes on
            context.KeepTyped(typed);
        }
        else
        {
            var (open, close) = Marks(style);
            input.Repeat(chars, cancel, Key.Left);
            input.Type(open, cancel);
            input.Repeat(chars, cancel, Key.Right);
            input.Type(close, cancel);
            context.KeepTyped(typed with
            {
                Chars = typed.Chars + open.Length + close.Length, LastChar = close[^1], Text = typed.Text is { } text ? $"{text[..typed.LeadingSpaces]}{open}{text[typed.LeadingSpaces..]}{close}" : null,
            });
        }
        return Formatted(style, scope);
    }

    /// <summary>Most characters that marks are put around: the cursor walks over each.</summary>
    private const int MostMarked = 80;

    /// <summary>
    /// The selected text: with the editor's own key where it has one, and Notepad has bold and italic, too. Elsewhere Ctrl+U or Ctrl+B can do something
    /// else (Chrome shows the page's source), so there it gets the marks.
    /// </summary>
    private ActOutcome Selection(ActContext context, string selected, string style, string scope, bool rich, CancellationToken cancel)
    {
        context.Note($"{selected.Length} selected characters");
        if (rich || style != "underline" && IsNotepad(context))
        {
            Give(style);
            return Formatted(style, scope);
        }
        if (selected.Length > MostMarked || selected.Contains('\n') || selected.Contains('\r')) return ActOutcome.NotSupported(IntentAction.Format);
        var (open, close) = Marks(style);
        Platform.Input.Press(Key.Left); // to where the selection begins
        Platform.Input.Type(open, cancel);
        Platform.Input.Repeat(selected.Length, cancel, Key.Right);
        Platform.Input.Type(close, cancel);
        return Formatted(style, scope);
    }

    /// <summary>
    /// The editor's own key for it. Bigger and smaller: two sizes, so that one can see it. The button on the ribbon can't always be read (29 Dec 2026: then the model
    /// typed "20", and that took the place of the whole selected text).
    /// </summary>
    private void Give(string style)
    {
        if (style is "bigger" or "smaller") Platform.Input.Repeat(2, CancellationToken.None, Key.Ctrl, Key.Shift, style == "bigger" ? Key.Period : Key.Comma);
        else Platform.Input.Press(Key.Ctrl, KeyFor(style));
    }

    private static bool IsNotepad(ActContext context) => Path.GetFileNameWithoutExtension(context.Screen?.FocusedApp.Process ?? "").Equals("notepad", StringComparison.OrdinalIgnoreCase);

    private ActOutcome OnOff(ActContext context, string style, string scope, bool rich, CancellationToken cancel)
    {
        var on = scope == "on";
        lock (_gate)
        {
            var key = FormatTarget.FocusKey(context);
            if (_onFor != key)
            {
                _on.Clear();
                _onFor = key;
            }
            if (_on.Contains(style) == on)
            {
                if (rich) context.KeepTyped(context.LastTyped);
                return ActOutcome.Already(ExecMethod.Keyboard, Say.Of(SayKeys.FormatAlready, ("style", style), ("scope", scope)), on ? "on" : "off");
            }
            if (on) _on.Add(style);
            else _on.Remove(style);
        }
        if (rich)
        {
            Platform.Input.Press(Key.Ctrl, KeyFor(style));
            context.KeepTyped(context.LastTyped); // nothing typed, the caret did not move
        }
        else
        {
            var (open, close) = Marks(style);
            var text = on ? open : close;
            // "Hello." then "bold on": "Hello. **", not "Hello.**" (the words after the mark follow it with no space).
            if (on && context.LastTyped is { LastChar: { } last } before && !char.IsWhiteSpace(last)
                && StillWhereTyped(context, before, FocusedOrNull())) text = " " + text;
            Platform.Input.Type(text, cancel);
            // "word." then "bold off" then "Next.": "**word.** Next.", not "**word.**Next." (issue 4 gap,
            // 9 Dec). The closing mark joins what was typed last, so the next dictation gets its space and
            // "scratch that" takes the mark with the words. After an opening mark nothing is kept: the
            // words follow it with no space.
            if (!on && context.LastTyped is { } typed && StillWhereTyped(context, typed, FocusedOrNull()))
                context.KeepTyped(typed with { Chars = typed.Chars + text.Length, LastChar = text[^1], Text = typed.Text is null ? null : typed.Text + text });
        }
        return Formatted(style, scope);
    }

    private ActOutcome Paragraph(ActContext context, string style, string scope, bool rich, CancellationToken cancel)
    {
        var input = Platform.Input;
        if (rich)
        {
            if (style == "normal") input.Press(Key.Ctrl, Key.Shift, Key.N);
            else input.Press(Key.Ctrl, Key.Alt, style switch { "heading_1" => Key.D1, "heading_2" => Key.D2, _ => Key.D3 });
        }
        else
        {
            input.Press(Key.Home);
            input.Type(style switch { "heading_1" => "# ", "heading_2" => "## ", _ => "### " }, cancel);
            input.Press(Key.End);
        }
        context.KeepTyped(context.LastTyped); // the dictation itself is unchanged and the caret is back at its end
        return Formatted(style, scope);
    }

    private static string? Style(ActContext context) => context.Arg("style") switch
    {
        "bold" or "italic" or "underline" or "heading_1" or "heading_2" or "heading_3" or "normal" => context.Arg("style"),
        "bigger" or "smaller" when context.Arg("scope") is null or "that" => context.Arg("style"),
        _ => null,
    };

    private static Key KeyFor(string style) => style switch { "bold" => Key.B, "italic" => Key.I, _ => Key.U };

    private static (string Open, string Close) Marks(string style) => style switch
    {
        "bold" => ("**", "**"),
        "italic" => ("*", "*"),
        _ => ("<u>", "</u>"),
    };

    private static ActOutcome Formatted(string style, string scope) =>
        ActOutcome.Done(ExecMethod.Keyboard, Say.Of(SayKeys.Formatted, ("style", style), ("scope", scope))) with { Undo = Undo.Of(IntentAction.Undo) };
}
