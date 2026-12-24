using Assistant.Contracts;
using Assistant.Understand.Feedback;

namespace Assistant.Feedback;

/// <summary>What Block 10 has to type where the word is selected (stage 6 of the new UI).</summary>
/// <param name="Text">Empty: the selection only goes.</param>
/// <param name="IntentId">The dictation the word is of.</param>
/// <param name="Longer">So much longer that dictation is afterwards; less than 0: shorter.</param>
/// <param name="LastChar">Its last character afterwards; null: nothing is left of it.</param>
public sealed record TypeOver(string Text, int IntentId, int Longer, char? LastChar)
{
    /// <summary>The window with the selected word: only there may it be typed, and in no other that comes to the front meanwhile.</summary>
    public nint Window { get; init; }

    /// <summary>So many characters are replaced, and so many of the dictation come after them (-1: not known). With both it is known how the whole of it stands afterwards.</summary>
    public int Over { get; init; }

    public int Tail { get; init; } = -1;
}

/// <summary>A word that was changed or taken out for the user, and what is needed to take that back.</summary>
/// <param name="From">The word without its punctuation.</param>
/// <param name="To">Empty: it was taken out.</param>
/// <param name="Before">The dictation as it stood in the document, and <paramref name="After"/> the change.</param>
public sealed record WordEdit(WordRef Word, string From, string To, string Before, string After)
{
    /// <summary>Where the change begins, what stood there and what stands there now.</summary>
    internal TextEdit Done { get; init; } = new(0, 0, "");

    internal string Old { get; init; } = "";

    /// <summary>The whole text after it.</summary>
    internal string Text { get; init; } = "";

    internal WordSpan Was { get; init; } = new(0, "");
}

/// <summary>The part for a program with a panel of its own: a word is changed or taken out where it stands, and the caret goes back to where it was.</summary>
public sealed partial class DocumentTracker
{
    /// <summary>How long the window with the word may take to come to the front, when another one has just given the keyboard back.</summary>
    internal TimeSpan FrontWait { get; init; } = TimeSpan.FromMilliseconds(700);

    /// <summary>The window in front has a field that is followed.</summary>
    public bool IsInFront => Volatile.Read(ref _windows) is { Count: > 0 } windows && windows.Contains(_docs.Foreground());

    private IReadOnlyList<nint> _windows = [];

    /// <summary>Changes a word to <paramref name="to"/>, with the punctuation it had; null: takes it out, and a space with it.</summary>
    /// <param name="type">Has Block 10 type over what is selected; false: it did not.</param>
    /// <returns>The edit, when it is done and something has changed.</returns>
    public async Task<(PanelResult Result, WordEdit? Edit)> ChangeAsync(WordRef word, string? to, Func<TypeOver, CancellationToken, Task<bool>> type, CancellationToken cancel = default)
    {
        var changes = new List<WordChange>();
        await _gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            PollLocked(changes);
            Settle(changes, flush: false);
            if (Placed(word) is not { } placed) return (PanelResult.NotFollowed, null);
            var doc = _fields[placed.Utterance.Field!];
            var span = placed.Word.Now!;
            var (front, core, end) = SaidWord.Parts(span.Text);
            // What the user has typed can bring its own punctuation.
            if (to is { Length: > 0 } && SaidWord.Parts(to).After.Length > 0) end = "";
            if (to == core) return (PanelResult.Done, null); // nothing to do
            var (from, length) = to is null ? Taken(doc.Text, span) : (span.Start + front.Length, span.Text.Length - front.Length - end.Length);
            var (result, edit) = await EditLockedAsync(placed.Utterance, doc, from, length, to ?? "", type, cancel).ConfigureAwait(false);
            if (edit is null)
            {
                if (result == PanelResult.TextMoved) changes.Add(Change(placed, FeedbackActionKind.TextMoved, null));
                return (result, null);
            }
            var before = Standing(placed.Utterance, doc.Text);
            var old = doc.Text.Substring(from, length);
            Replace(placed.Word, doc, edit, to is null ? null : new WordSpan(span.Start, front + edit.NewText + end), changes);
            _fixed = to is null ? null : (placed.Word, _clock.NowMs + FixedForMs);
            return (PanelResult.Done, new WordEdit(word, core, to ?? "", before, Standing(placed.Utterance, doc.Text)) { Done = edit, Old = old, Text = doc.Text, Was = span });
        }
        finally
        {
            Publish();
            _gate.Release();
            Raise(changes, always: true);
        }
    }

    /// <summary>Takes a change back.</summary>
    public async Task<PanelResult> TakeBackAsync(WordEdit edit, Func<TypeOver, CancellationToken, Task<bool>> type, CancellationToken cancel = default)
    {
        var changes = new List<WordChange>();
        await _gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            PollLocked(changes);
            Settle(changes, flush: false);
            if (Find(edit.Word) is not { } found || found.Utterance.Field is not { } key || !_fields.TryGetValue(key, out var doc)) return PanelResult.NotFollowed;
            var at = edit.Done.Start;
            if (found.Word is { State: WordState.Live, Now: { } now })
            {
                if (SaidWord.Parts(now.Text).Word != SaidWord.Parts(edit.To).Word) return PanelResult.TextMoved; // the user has changed it since
                at = now.Start + (edit.Done.Start - edit.Was.Start);
            }
            // A word that is gone is not followed: its place is only known when all that has changed since is on one side of it.
            else if (TrackedText.Diff(edit.Text, doc.Text) is { } since)
            {
                if (since.OldEnd <= at && since.Start < at) at += since.Delta;
                else if (since.Start < at) return PanelResult.TextMoved;
            }
            var (result, back) = await EditLockedAsync(found.Utterance, doc, at, edit.Done.NewText.Length, edit.Old, type, cancel).ConfigureAwait(false);
            if (back is null) return result;
            Replace(found.Word, doc, back, new WordSpan(at + (edit.Was.Start - edit.Done.Start), edit.Was.Text), changes);
            _fixed = null;
            return PanelResult.Done;
        }
        finally
        {
            Publish();
            _gate.Release();
            Raise(changes, always: true);
        }
    }

    /// <summary>Where a word is on the screen now; null: nobody knows, empty: it is not to be seen.</summary>
    public async Task<IReadOnlyList<ScreenBox>?> PlacesAsync(WordRef word, CancellationToken cancel = default)
    {
        await _gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            if (Placed(word) is not { } placed) return null;
            var doc = _fields[placed.Utterance.Field!];
            return doc.Window != 0 && _docs.Foreground() != doc.Window ? null : _docs.Places(doc.Element, placed.Word.Now!.Start, placed.Word.Now.Text);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>A dictation's words as they stand in the document, with what is between them.</summary>
    public async Task<string> StandingAsync(int utteranceId)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return _utterances.FirstOrDefault(u => u.UtteranceId == utteranceId) is { Field: { } key } found && _fields.TryGetValue(key, out var doc) ? Standing(found, doc.Text) : "";
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// What goes with a word that is taken out: one of the spaces around it. The punctuation after it stays, because it is the sentence's: of "in room Buddha."
    /// "in room." is left.
    /// </summary>
    internal static (int Start, int Length) Taken(string text, WordSpan word)
    {
        var (front, core, end) = SaidWord.Parts(word.Text);
        var (from, to) = front.Length > 0 ? (word.Start, word.End) : (word.Start, word.Start + core.Length);
        var spaceBefore = from > 0 && text[from - 1] == ' ';
        if (spaceBefore && (to == text.Length || !char.IsLetterOrDigit(text[to]) && text[to] != ' ')) return (from - 1, to - from + 1);
        if (to < text.Length && text[to] == ' ' && (from == 0 || char.IsWhiteSpace(text[from - 1]))) return (from, to - from + 1);
        return (from, to - from);
    }

    /// <summary>Selects the text there, has it typed over, waits until the document shows that, and puts the caret back. The edit is null when it was not done.</summary>
    private async Task<(PanelResult, TextEdit?)> EditLockedAsync(Tracked utterance, Doc doc, int start, int length, string text, Func<TypeOver, CancellationToken, Task<bool>> type, CancellationToken cancel)
    {
        if (_typingSince is not null) return (PanelResult.Busy, null);
        if (!await HasTheKeyboardAsync(doc, cancel).ConfigureAwait(false)) return (PanelResult.NotInFront, null);
        var before = doc.Text;
        var old = before.Substring(start, length);
        var caret = _docs.Selection(doc.Element);
        // The one that has the keyboard now, as was just looked at.
        var window = doc.Window != 0 ? doc.Window : _docs.Foreground();
        if (!(length > 0 ? _docs.Select(doc.Element, start, old) : _docs.PutCaret(doc.Element, start, 0)))
        {
            // It may have selected something all the same, and the user's next key would replace that.
            if (caret is { } still) _docs.PutCaret(doc.Element, still.Start, still.Text.Length);
            return (PanelResult.TextMoved, null);
        }

        var after = string.Concat(before.AsSpan(0, start), text, before.AsSpan(start + length));
        var last = StandingEnd(utterance, before);
        var left = start <= last && start + length >= last ? start + text.Length : last + text.Length - length;
        // "Scratch that" and the next dictation go by how long this one is and what its last character is.
        var what = new TypeOver(text, utterance.IntentId, text.Length - length, left > 0 && left <= after.Length ? after[left - 1] : null)
        {
            Window = window, Over = Letters(before.AsSpan(start, length)), Tail = start + length <= last ? Letters(before.AsSpan(start + length, last - start - length)) : -1,
        };

        // As they were typed: a line end is one key.
        static int Letters(ReadOnlySpan<char> text) => text.Length - text.Count("\r\n");
        TextEdit? edit = null;
        if (await type(what, cancel).ConfigureAwait(false))
        {
            var waited = System.Diagnostics.Stopwatch.StartNew();
            while (edit is null)
            {
                var late = waited.Elapsed >= _landWait;
                // An app can write it in its own way ("’" for "'"): then what stands there counts, once it has had the time.
                if (Read(doc) is { } now && now != before && TrackedText.Insertion(before, now, start, length) is { } there && there.Start == start && there.OldLength == length
                    && (there.NewText.Length == text.Length || late && there.NewText.Length > 0)) edit = there;
                else if (late) break;
                else await Task.Delay(30, cancel).ConfigureAwait(false);
            }
        }
        if (caret is { } was)
        {
            var end = was.Start + was.Text.Length;
            if (edit is null) _docs.PutCaret(doc.Element, was.Start, was.Text.Length);
            else if (was.Start >= start + length) _docs.PutCaret(doc.Element, was.Start + edit.Delta, was.Text.Length);
            else if (end <= start) _docs.PutCaret(doc.Element, was.Start, was.Text.Length);
        }
        return (edit is null ? PanelResult.Failed : PanelResult.Done, edit);
    }

    /// <summary>The field has the keyboard, or gets it back when its window is in front.</summary>
    private async Task<bool> HasTheKeyboardAsync(Doc doc, CancellationToken cancel)
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (doc.Window != 0 && _docs.Foreground() != doc.Window)
        {
            if (waited.Elapsed >= FrontWait) return false;
            await Task.Delay(30, cancel).ConfigureAwait(false);
        }
        while (_docs.ReadFocused()?.Key != doc.Key)
        {
            if (waited.Elapsed >= FrontWait || !_docs.Focus(doc.Element)) return false;
            await Task.Delay(30, cancel).ConfigureAwait(false);
        }
        return true;
    }

    /// <summary>The word is <paramref name="now"/> after this edit, or gone; the other words of the field move along.</summary>
    private void Replace(Word word, Doc doc, TextEdit edit, WordSpan? now, List<WordChange> changes)
    {
        var text = string.Concat(doc.Text.AsSpan(0, edit.Start), edit.NewText, doc.Text.AsSpan(edit.OldEnd));
        (word.Now, word.State, word.Gap, word.FirstChangeMs, word.Wiped) = (null, WordState.Deleted, -1, null, false);
        Track(doc, text, edit, byTester: false, changes);
        doc.Text = text;
        if (now is null) return;
        (word.Now, word.State, word.Reported) = (now, WordState.Live, now.Text);
    }

    private static int StandingEnd(Tracked utterance, string text) =>
        utterance.Words.Where(w => w is { State: WordState.Live, Now: not null }).Select(w => w.Now!.End).DefaultIfEmpty(0).Max() is var end && end <= text.Length ? end : text.Length;

    private static string Standing(Tracked utterance, string text)
    {
        var start = utterance.Words.Where(w => w is { State: WordState.Live, Now: not null }).Select(w => w.Now!.Start).DefaultIfEmpty(0).Min();
        var end = StandingEnd(utterance, text);
        return end > start ? text[start..end] : "";
    }
}
