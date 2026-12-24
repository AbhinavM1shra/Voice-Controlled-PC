using Assistant.Contracts;
using Assistant.Understand.Config;
using Assistant.Understand.Feedback;

namespace Assistant.Feedback;

/// <summary>What the tester did to one typed word: found by comparing readings of the document (how: edit), or done on the panel.</summary>
/// <param name="Before">The word as the log last knew it.</param>
/// <param name="After">What stands there now; null when deleted (and for selected, marked and text_moved).</param>
/// <param name="MsSinceTyped">From the dictation being typed to the tester starting this change.</param>
public sealed record WordChange(int UtteranceId, int IntentId, int WordIndex, FeedbackActionKind Action, string Before, string? After,
    Doubt Doubt, double? Conf, long MsSinceTyped, FeedbackHow How = FeedbackHow.Edit)
{
    /// <summary>Round 3: the dictation that was typed over the word (replaced_by_dictation, overwritten).</summary>
    public int? ByUtteranceId { get; init; }
}

/// <summary>One typed word of one dictation.</summary>
public sealed record WordRef(int UtteranceId, int IntentId, int Index);

/// <summary>The word selected from the panel that a dictation is about to be typed over.</summary>
/// <param name="Text">As it stands in the field, its punctuation included.</param>
/// <param name="StartsSentence">Nothing, a line break or a sentence's end is before it.</param>
public sealed record SelectedWord(string Text, bool StartsSentence);

/// <summary>What a panel action came to.</summary>
public enum PanelResult
{
    Done,
    /// <summary>The word is not where it should be (or the selection is not it): nothing was done.</summary>
    TextMoved,
    /// <summary>The word is not followed in the app (or was deleted): nothing to select.</summary>
    NotFollowed,
    /// <summary>Block 10 is typing, or the app with the word is not in front: nothing was done.</summary>
    Busy,
    /// <summary>Block 10 did not press Delete, or the word did not go.</summary>
    Failed,
    /// <summary>The app with the word is not in front, or another box in it has the keyboard: nothing was done.</summary>
    NotInFront,
}

/// <summary>A typed word as the panel shows it.</summary>
public enum WordState
{
    /// <summary>Where it was typed, or where it moved; <see cref="WordView.Now"/> is what stands there.</summary>
    Live,
    /// <summary>Deleted (struck through).</summary>
    Deleted,
    /// <summary>Not followed: never found in the document, typed over by a later dictation, or the field is gone.</summary>
    NotFollowed,
}

/// <param name="Typed">As Block 10 typed it.</param>
/// <param name="Now">What stands there now (a replaced word shows the new text); null when deleted or not followed.</param>
/// <param name="Marked">The panel's ✗ (true) or ✓ (false); null when not marked.</param>
/// <param name="TypedOver">Round 3: gone because a dictation was typed over it, after a click on the panel selected it.</param>
public sealed record WordView(int Index, string Typed, string? Now, Doubt Doubt, double? Conf, bool IsLastWord, WordState State, bool? Marked = null, bool TypedOver = false);

/// <param name="NotFollowed">Why the words cannot be found in the app; null when they are followed.</param>
/// <param name="WouldDrop">Round 2, step 2: normal mode would have held this dictation back or dropped it (the panel greys it).</param>
public sealed record UtteranceView(int UtteranceId, int IntentId, string App, long TypedAtMs, string? NotFollowed, IReadOnlyList<WordView> Words,
    WouldDropReason? WouldDrop = null);

/// <summary>
/// Feedback experiment 1, step 3 (15 Dec 2026): where each dictation landed in the document and
/// what happens to its words afterwards. Right before Block 10 types a dictation the focused field
/// and its caret are read (<see cref="BeforeTypingAsync"/>); right after, the field is read again
/// and the typed words are found in what was added (<see cref="AfterTypingAsync"/>). Every 300 ms
/// (<see cref="PollAsync"/>) each followed field is read again and the change is lined up against
/// the words: unchanged (maybe moved along), deleted, replaced, or moved elsewhere. A change is
/// reported once the word has stayed the same for <see cref="SettleMs"/> (typing over a word letter
/// by letter is one replacement). The last <see cref="FeedbackConfig.RecentUtterances"/>
/// dictations are followed. Fields without a text pattern, password fields and very long
/// documents are not followed: the panel shows their words without places. Nothing here is written anywhere.
/// </summary>
public sealed partial class DocumentTracker
{
    public const int PollMs = 300;

    /// <summary>A word's change is reported once the word has stayed the same this long.</summary>
    public const int SettleMs = 1200;

    /// <summary>After Block 10 types, how long to wait for the keys to reach the document.</summary>
    public const int LandWaitMs = 1000;

    /// <summary>Readings in a row that fail before a field counts as gone (about 3 s).</summary>
    public const int GoneAfter = 10;

    /// <summary>
    /// Block 10 typing for longer than this, and <see cref="TypingMsPerChar"/> for each character, without
    /// <see cref="AfterTypingAsync"/>: polling goes on.
    /// </summary>
    private const int TypingAtMost = 5000;

    /// <summary>
    /// About three times what Block 10 needs (17 Dec 2026, Word: 250 characters took 7.5 s). With 5 s flat, half of
    /// that dictation was read as the tester's own typing: "14th" was logged as replaced by it.
    /// </summary>
    private const int TypingMsPerChar = 100;

    /// <summary>A dictation of up to this many words typed over a word the panel selected is the tester saying the right word.</summary>
    public const int CorrectionMaxWords = 3;

    private readonly IDocumentText _docs;
    private readonly IClock _clock;
    private readonly FeedbackConfig _config;
    private readonly TimeSpan _landWait;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, Doc> _fields = [];
    private readonly List<Tracked> _utterances = [];
    private (DocumentRead Read, (int Start, string Text)? Caret)? _before;
    private long? _typingSince;
    private long _typingAtMost = TypingAtMost;
    private IReadOnlyList<UtteranceView> _views = [];
    /// <summary>The last word a click on the panel selected in the app, and whether it is still selected there.</summary>
    private (Tracked Utterance, Word Word)? _picked;
    private WordRef? _selected;

    /// <param name="landWait">How long to wait for Block 10's keys to reach the document (default <see cref="LandWaitMs"/>).</param>
    public DocumentTracker(IDocumentText docs, FeedbackConfig config, IClock clock, TimeSpan? landWait = null)
    {
        _docs = docs;
        _config = config;
        _clock = clock;
        _landWait = landWait ?? TimeSpan.FromMilliseconds(LandWaitMs);
    }

    /// <summary>A word changed (deleted, replaced, moved), as found by the 300 ms readings.</summary>
    public event Action<WordChange>? WordChanged;

    /// <summary>The views changed (a dictation added, a word changed).</summary>
    public event Action? Changed;

    /// <summary>The followed dictations, oldest first.</summary>
    public IReadOnlyList<UtteranceView> Utterances => Volatile.Read(ref _views);

    /// <summary>Round 3: the word a click on the panel selected, while it is still what is selected in the app (the panel's hint).</summary>
    public WordRef? Selected => Volatile.Read(ref _selected);

    /// <summary>Right before Block 10 types a dictation: brings the words up to date, then reads the focused field and its caret.</summary>
    /// <param name="chars">How much it will type: long dictation takes seconds, and is not read back as the tester's typing meanwhile.</param>
    /// <returns>The word it will be typed over, when that is still exactly the one a click on the panel selected.</returns>
    public async Task<SelectedWord?> BeforeTypingAsync(int chars = 0, CancellationToken cancel = default)
    {
        var changes = new List<WordChange>();
        SelectedWord? over = null;
        await _gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            PollLocked(changes);
            var read = _docs.ReadFocused();
            // An empty field can read as its own name: then there is no caret to go by in what it gives.
            var shown = read?.Text is { } raw ? FieldText.Shown(raw, read.Name, read.Placeholder) : null;
            var caret = shown is null || shown.Length == 0 && read!.Text!.Length > 0 ? null : _docs.Selection(read!.Element);
            if (read is not null) read = read with { Text = shown };
            if (shown is not null && _fields.TryGetValue(read!.Key, out var doc))
            {
                doc.Seen(read);
                if (TrackedText.Diff(doc.Text, shown) is { } edit) Track(doc, shown, edit, byTester: true, changes);
                doc.Text = shown;
            }
            _before = read is null ? null : (read, caret);
            if (shown is not null && PickedAt(read!.Key, caret) is { Word.Now: { } span })
                over = new SelectedWord(span.Text, shown[..Math.Min(span.Start, shown.Length)].TrimEnd(' ', '\u00a0') is var front && (front.Length == 0 || front[^1] is '.' or '?' or '!' or '\r' or '\n' or '\v'));
            _typingSince = _clock.NowMs;
            _typingAtMost = TypingAtMost + (long)TypingMsPerChar * Math.Max(0, chars);
            Settle(changes, flush: false);
            Publish();
        }
        finally
        {
            _gate.Release();
        }
        Raise(changes);
        return over;
    }

    /// <summary>
    /// Right after Block 10 typed: finds the typed words in what the field gained and follows them.
    /// <paramref name="typed"/> null: nothing to follow (not a dictation the feedback layer shows);
    /// Block 10's typing is still never taken for the tester's.
    /// </summary>
    /// <param name="wasReadBefore">False: the reading before it came too late to tell what was there without these words, so they are not followed.</param>
    public async Task<UtteranceView?> AfterTypingAsync(FeedbackUtterance? typed, CancellationToken cancel = default, bool wasReadBefore = true)
    {
        var changes = new List<WordChange>();
        Tracked? added = null;
        await _gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            var before = wasReadBefore ? _before : null;
            _before = null;
            if (typed is null)
            {
                if (before is { Read.Text: not null } b && _fields.TryGetValue(b.Read.Key, out var known) && Read(b.Read) is { } now)
                {
                    if (TrackedText.Diff(known.Text, now) is { } edit) Track(known, now, edit, byTester: false, changes);
                    known.Text = now;
                }
                return null;
            }
            added = await FollowAsync(typed, before, changes, cancel).ConfigureAwait(false);
            _utterances.Add(added);
            while (_utterances.Count > _config.RecentUtterances)
            {
                var oldest = _utterances[0];
                _utterances.RemoveAt(0);
                if (oldest.Field is { } key && !_utterances.Any(u => u.Field == key)) _fields.Remove(key);
            }
            // The words were not found there, and no others are: then there is nothing to read this field for (24 Dec 2026).
            if (added.NotFollowed is not null && added.Field is { } unread && !_utterances.Any(u => u.Field == unread && u.NotFollowed is null)) _fields.Remove(unread);
            Settle(changes, flush: false);
            Publish();
        }
        finally
        {
            _typingSince = null;
            _gate.Release();
        }
        Raise(changes, always: true);
        return View(added);
    }

    /// <summary>Reads every followed field again and lines the change up against its words.</summary>
    public async Task PollAsync(CancellationToken cancel = default)
    {
        var changes = new List<WordChange>();
        bool changed;
        await _gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            changed = PollLocked(changes);
            Settle(changes, flush: false);
            if (changed || changes.Count > 0) Publish();
        }
        finally
        {
            _gate.Release();
        }
        Raise(changes, always: changed);
    }

    /// <summary>Polls every <see cref="PollMs"/> until cancelled.</summary>
    public async Task RunAsync(CancellationToken cancel)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(PollMs));
        try
        {
            while (await timer.WaitForNextTickAsync(cancel).ConfigureAwait(false)) await PollAsync(cancel).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // stopping
        }
    }

    /// <summary>At the end: one last reading, and every change not yet settled reported now.</summary>
    public async Task FlushAsync()
    {
        var changes = new List<WordChange>();
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            PollLocked(changes);
            Settle(changes, flush: true);
            Publish();
        }
        finally
        {
            _gate.Release();
        }
        Raise(changes);
    }

    /// <summary>
    /// The panel's click on a word: selects it in the app, after checking the text there is still
    /// exactly the word (and the selection then is too). Not: "text moved", and nothing is selected.
    /// </summary>
    public async Task<PanelResult> SelectAsync(WordRef word, CancellationToken cancel = default)
    {
        var changes = new List<WordChange>();
        PanelResult result;
        await _gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            PollLocked(changes);
            Settle(changes, flush: false);
            var placed = Placed(word);
            result = placed is null ? PanelResult.NotFollowed
                : _typingSince is not null ? PanelResult.Busy
                : SelectChecked(placed.Value, changes);
            if (result == PanelResult.Done)
            {
                _picked = placed;
                Volatile.Write(ref _selected, word);
                changes.Add(Change(placed!.Value, FeedbackActionKind.Selected, null));
            }
            Publish();
        }
        finally
        {
            _gate.Release();
        }
        Raise(changes, always: true);
        return result;
    }

    /// <summary>
    /// The panel's 🗑: selects the word (checked, as <see cref="SelectAsync"/>), has Block 10 press
    /// Delete (<paramref name="pressDelete"/>, which says whether it did), and sees the word go.
    /// Only while the app with the word is in front; never while Block 10 is typing.
    /// </summary>
    public async Task<PanelResult> DeleteAsync(WordRef word, Func<CancellationToken, Task<bool>> pressDelete, CancellationToken cancel = default)
    {
        var changes = new List<WordChange>();
        PanelResult result;
        await _gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            PollLocked(changes);
            Settle(changes, flush: false);
            result = await DeleteLockedAsync(word, pressDelete, changes, cancel).ConfigureAwait(false);
            Publish();
        }
        finally
        {
            _gate.Release();
        }
        Raise(changes, always: true);
        return result;
    }

    /// <summary>The panel's ✗ (<paramref name="wrong"/>) or ✓: marks the word, nothing in the app changes.</summary>
    public async Task<PanelResult> MarkAsync(WordRef word, bool wrong, CancellationToken cancel = default)
    {
        var changes = new List<WordChange>();
        await _gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            if (Find(word) is not { } found) return PanelResult.NotFollowed;
            found.Word.Marked = wrong;
            changes.Add(Change(found, wrong ? FeedbackActionKind.MarkedWrong : FeedbackActionKind.MarkedRight, null));
            Publish();
        }
        finally
        {
            _gate.Release();
        }
        Raise(changes, always: true);
        return PanelResult.Done;
    }

    /// <summary>
    /// The mark hotkey: the dictated words in the app's selection (or at the caret, when nothing is
    /// selected) are marked wrong (how: hotkey). Done: at least one word was marked; NotFollowed:
    /// the selection holds no followed word; Busy: Block 10 is typing.
    /// </summary>
    public async Task<PanelResult> MarkSelectionAsync(CancellationToken cancel = default)
    {
        var changes = new List<WordChange>();
        PanelResult result;
        await _gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            result = MarkSelectionLocked(changes);
            Publish();
        }
        finally
        {
            _gate.Release();
        }
        Raise(changes, always: true);
        return result;
    }

    private PanelResult MarkSelectionLocked(List<WordChange> changes)
    {
        if (_typingSince is not null) return PanelResult.Busy;
        PollLocked(changes);
        Settle(changes, flush: false);
        if (_docs.ReadFocused() is not { Text: { } raw } read || !_fields.TryGetValue(read.Key, out var doc)) return PanelResult.NotFollowed;
        var text = FieldText.Shown(raw, read.Name, read.Placeholder);
        if (TrackedText.Diff(doc.Text, text) is { } edit) Track(doc, text, edit, byTester: true, changes);
        doc.Text = text;
        if (_docs.Selection(read.Element) is not { } selection) return PanelResult.NotFollowed;
        var (from, to) = (selection.Start, selection.Start + selection.Text.Length);
        var marked = 0;
        foreach (var u in _utterances.Where(u => u.Field == doc.Key && u.NotFollowed is null))
        {
            foreach (var w in u.Words.Where(w => w.State == WordState.Live && w.Now is not null))
            {
                var span = w.Now!;
                // A selection takes the words it overlaps; a caret, the word it is in or touches.
                var inside = from == to ? span.Start <= from && from <= span.End : span.Start < to && from < span.End;
                if (!inside) continue;
                w.Marked = true;
                changes.Add(Change((u, w), FeedbackActionKind.MarkedWrong, null) with { How = FeedbackHow.Hotkey });
                marked++;
            }
        }
        return marked > 0 ? PanelResult.Done : PanelResult.NotFollowed;
    }

    private async Task<PanelResult> DeleteLockedAsync(WordRef word, Func<CancellationToken, Task<bool>> pressDelete, List<WordChange> changes, CancellationToken cancel)
    {
        if (Placed(word) is not { } placed) return PanelResult.NotFollowed;
        if (_typingSince is not null) return PanelResult.Busy;
        var doc = _fields[placed.Utterance.Field!];
        if (doc.Window != 0 && _docs.Foreground() != doc.Window) return PanelResult.Busy;
        var selected = SelectChecked(placed, changes);
        if (selected != PanelResult.Done) return selected;

        var span = placed.Word.Now!;
        var before = doc.Text;
        if (!await pressDelete(cancel).ConfigureAwait(false)) return PanelResult.Failed;
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            if (Read(doc) is { } now && TrackedText.Insertion(before, now, span.Start, span.Text.Length) is { NewText.Length: 0, OldLength: > 0 } edit
                && edit.Start == span.Start && edit.OldLength == span.Text.Length)
            {
                // The word went: it is deleted (by the panel); the other words move along.
                placed.Word.Now = null;
                placed.Word.State = WordState.Deleted;
                changes.Add(Change(placed, FeedbackActionKind.Deleted, null));
                Track(doc, now, edit, byTester: true, changes);
                doc.Text = now;
                return PanelResult.Done;
            }
            if (waited.Elapsed >= _landWait) return PanelResult.Failed;
            await Task.Delay(50, cancel).ConfigureAwait(false);
        }
    }

    /// <summary>Selects the placed word if the text there is still exactly it; else logs text_moved.</summary>
    private PanelResult SelectChecked((Tracked Utterance, Word Word) placed, List<WordChange> changes)
    {
        var doc = _fields[placed.Utterance.Field!];
        if (_docs.Select(doc.Element, placed.Word.Now!.Start, placed.Word.Now.Text)) return PanelResult.Done;
        changes.Add(Change(placed, FeedbackActionKind.TextMoved, null));
        return PanelResult.TextMoved;
    }

    private (Tracked Utterance, Word Word)? Find(WordRef word) =>
        _utterances.FirstOrDefault(u => u.UtteranceId == word.UtteranceId && u.IntentId == word.IntentId) is { } u && word.Index >= 0 && word.Index < u.Words.Count
            ? (u, u.Words[word.Index]) : null;

    /// <summary>The word, when it is followed and in place in a field that is still read.</summary>
    private (Tracked Utterance, Word Word)? Placed(WordRef word) =>
        Find(word) is { } found && found.Utterance.NotFollowed is null && found.Utterance.Field is { } key && _fields.ContainsKey(key)
        && found.Word is { State: WordState.Live, Now: not null } ? found : null;

    private WordChange Change((Tracked Utterance, Word Word) found, FeedbackActionKind action, string? after) =>
        new(found.Utterance.UtteranceId, found.Utterance.IntentId, found.Word.Index, action, found.Word.Now?.Text ?? found.Word.Reported, after,
            found.Word.Doubt, found.Word.Conf, _clock.NowMs - found.Utterance.TypedAtMs, FeedbackHow.Panel);

    private async Task<Tracked> FollowAsync(FeedbackUtterance typed, (DocumentRead Read, (int Start, string Text)? Caret)? before,
        List<WordChange> changes, CancellationToken cancel)
    {
        var tokens = typed.Typed is { } t
            ? t.Select((w, i) => new Word(i, w.Text, w.Doubt, w.Conf, w.IsLastWord)).ToList()
            : typed.TypedText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select((w, i) => new Word(i, w, Doubt.None, null, false)).ToList();
        var tracked = new Tracked(typed.UtteranceId, typed.IntentId, typed.App.Name, _clock.NowMs, tokens) { WouldDrop = typed.WouldDropReason };
        if (before is not { } b)
        {
            tracked.NotFollowed = "no text field could be read before typing";
            return tracked;
        }
        if (b.Read.Text is not { } old)
        {
            tracked.NotFollowed = $"not followed: {b.Read.NoText ?? "no text"}";
            return tracked;
        }

        // Block 10's keys reach the document a little after it returns.
        TextEdit? edit = null;
        string? text = null;
        List<WordSpan?>? spans = null;
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            if (Read(b.Read) is { } now)
            {
                text = now;
                edit = TrackedText.Insertion(old, now, b.Caret?.Start, b.Caret?.Text.Length ?? 0);
                spans = edit is null ? null : TrackedText.Locate(edit.NewText, edit.Start, tokens.Select(w => w.Typed).ToList());
                if (spans is not null && spans.All(s => s is not null)) break;
            }
            if (waited.Elapsed >= _landWait) break;
            await Task.Delay(50, cancel).ConfigureAwait(false);
        }

        if (!_fields.TryGetValue(b.Read.Key, out var doc))
        {
            doc = new Doc(b.Read.Key, b.Read.Element, old);
            _fields[b.Read.Key] = doc;
        }
        doc.Seen(b.Read);
        if (text is not null)
        {
            if (edit is not null)
            {
                TypedOver(typed, b, changes);
                Track(doc, text, edit, byTester: false, changes);
            }
            doc.Text = text;
        }
        tracked.Field = b.Read.Key;
        if (spans is null)
        {
            tracked.NotFollowed = text is null ? "the field could not be read after typing" : "the typed words were not found in the field";
            return tracked;
        }
        for (var i = 0; i < tokens.Count; i++)
        {
            tokens[i].Now = spans[i];
            if (spans[i] is null) tokens[i].State = WordState.NotFollowed;
        }
        if (spans.All(s => s is null)) tracked.NotFollowed = "the typed words were not found in the field";
        return tracked;
    }

    /// <summary>
    /// Round 3: this dictation was typed over the word a click on the panel had selected (the selection right before
    /// typing was still exactly that word). Up to <see cref="CorrectionMaxWords"/> words: the tester said the right
    /// word. More: most likely the word was still selected when they went on dictating, so it is only overwritten.
    /// </summary>
    private void TypedOver(FeedbackUtterance typed, (DocumentRead Read, (int Start, string Text)? Caret) before, List<WordChange> changes)
    {
        if (PickedAt(before.Read.Key, before.Caret) is not { } picked) return;
        var words = typed.TypedText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        if (words == 0) return;
        var action = words <= CorrectionMaxWords ? FeedbackActionKind.ReplacedByDictation : FeedbackActionKind.Overwritten;
        changes.Add(Change(picked, action, typed.TypedText) with { ByUtteranceId = typed.UtteranceId });
        picked.Word.Now = null; // the new dictation's words are followed as its own
        picked.Word.State = WordState.Deleted;
        picked.Word.TypedOver = true;
        Unpick();
    }

    /// <summary>The word picked on the panel, when the selection in this field is exactly it.</summary>
    private (Tracked Utterance, Word Word)? PickedAt(string field, (int Start, string Text)? selection) =>
        _picked is { } picked && selection is { Text.Length: > 0 } s && picked.Utterance.Field == field
        && picked.Word is { State: WordState.Live, Now: { } span } && span.Start == s.Start && span.Text == s.Text ? picked : null;

    /// <summary>Whether the word picked on the panel is still what is selected in the app; true when that changed.</summary>
    private bool PickedPolled()
    {
        if (_selected is null) return false;
        if (_picked is { } p && p.Word is { State: WordState.Live, Now: { } span } && p.Utterance.Field is { } key && _fields.TryGetValue(key, out var doc))
        {
            if (_docs.Selection(doc.Element) is not { } selection)
            {
                Volatile.Write(ref _selected, null); // not read this time: the hint goes, the word stays picked for the next dictation
                return true;
            }
            if (selection.Start == span.Start && selection.Text == span.Text) return false;
        }
        Unpick();
        return true;
    }

    private void Unpick()
    {
        _picked = null;
        Volatile.Write(ref _selected, null);
    }

    private string? Read(DocumentRead field) => _docs.Read(field.Element) is { } text ? FieldText.Shown(text, field.Name, field.Placeholder) : null;

    private string? Read(Doc doc) => _docs.Read(doc.Element) is { } text ? FieldText.Shown(text, doc.Name, doc.Placeholder) : null;

    /// <summary>Reads every followed field; true when any text changed.</summary>
    private bool PollLocked(List<WordChange> changes)
    {
        if (_typingSince is { } since && _clock.NowMs - since < _typingAtMost) return false; // Block 10 is typing
        var changed = false;
        foreach (var (key, doc) in _fields.ToList())
        {
            var text = Read(doc);
            if (text is null)
            {
                if (++doc.Failures < GoneAfter) continue;
                _fields.Remove(key);
                foreach (var u in _utterances.Where(u => u.Field == key))
                {
                    u.NotFollowed ??= "the field is gone";
                    foreach (var w in u.Words.Where(w => w.State == WordState.Live && w.Now is not null)) w.State = WordState.NotFollowed;
                }
                changed = true;
                continue;
            }
            doc.Failures = 0;
            if (TrackedText.Diff(doc.Text, text) is not { } edit) continue;
            Track(doc, text, edit, byTester: true, changes);
            doc.Text = text;
            changed = true;
        }
        return PickedPolled() || changed;
    }

    /// <summary>Moves the field's words through one edit. <paramref name="byTester"/> false: Block 10's own typing, which changes no word.</summary>
    private void Track(Doc doc, string text, TextEdit edit, bool byTester, List<WordChange> changes)
    {
        var now = _clock.NowMs;
        var mine = _utterances.Where(u => u.Field == doc.Key).ToList();
        var placed = mine.SelectMany(u => u.Words.Select(w => (u, w))).Where(x => x.w.State == WordState.Live && x.w.Now is not null)
            .OrderBy(x => x.w.Now!.Start).ToList();
        var outcomes = TrackedText.Apply(doc.Text, text, edit, placed.Select(x => x.w.Now!).ToList(), glue: byTester);
        var deletedNow = new HashSet<Word>();
        for (var i = 0; i < placed.Count; i++)
        {
            var (u, w) = placed[i];
            var outcome = outcomes[i];
            if (!byTester && outcome.Fate != WordFate.Unchanged)
            {
                // Typed over by a later dictation (it replaced a selection): no longer followed, nothing reported.
                w.Now = null;
                w.State = WordState.NotFollowed;
                continue;
            }
            switch (outcome.Fate)
            {
                case WordFate.Unchanged:
                    w.Now = outcome.Now;
                    break;
                case WordFate.Replaced:
                    w.Now = outcome.Now;
                    w.Touch(now);
                    break;
                case WordFate.Deleted:
                    w.Now = null;
                    w.Gap = edit.Start;
                    w.Touch(now);
                    deletedNow.Add(w);
                    break;
                case WordFate.Moved:
                    w.Now = outcome.Now;
                    changes.Add(new WordChange(u.UtteranceId, u.IntentId, w.Index, FeedbackActionKind.Moved, w.Reported, w.Now!.Text, w.Doubt, w.Conf, now - u.TypedAtMs));
                    break;
            }
        }
        // A wipe, not a correction (15 Dec 2026 live runs: one select-all delete made 21 "corrections"):
        // one edit that takes words of two or more dictations at once, or leaves the field empty
        // (a chat message sent). Those words are reported cleared.
        if (byTester)
        {
            if (now - doc.LastEditMs > SettleMs) doc.EditingSinceMs = now;
            doc.LastEditMs = now;
            var hit = placed.Where((_, i) => outcomes[i].Fate is WordFate.Deleted or WordFate.Replaced).ToList();
            if (hit.Count > 0 && (hit.Select(x => x.u).Distinct().Count() >= 2 || string.IsNullOrWhiteSpace(text)))
                foreach (var (_, w) in hit) w.Wiped = true;
            // Round 3: a one-line field used up (Enter, a website opened) or typed over as a whole. The words that went
            // just before, in the same go (the field backspaced away word by word), went for the same reason.
            if (doc.OneLine && FieldText.UsedUp(doc.Text, text, edit))
            {
                foreach (var (_, w) in hit) w.Wiped = true;
                foreach (var (u, w) in mine.SelectMany(u => u.Words.Select(w => (u, w))))
                {
                    if (w.State == WordState.Live && w.Now is null && w.Gap >= 0) w.Wiped = true;
                    else if (w.DeletedMs >= doc.EditingSinceMs)
                    {
                        // Already reported deleted: cleared after deleted takes the correction back (the reports read it so).
                        changes.Add(new WordChange(u.UtteranceId, u.IntentId, w.Index, FeedbackActionKind.Cleared, w.Reported, null, w.Doubt, w.Conf, now - u.TypedAtMs));
                        w.DeletedMs = -1;
                    }
                }
            }
        }
        // Words deleted a moment ago (not yet reported): text typed where one was brings it back as a replacement.
        // Not after a wipe: what is typed next is new text.
        foreach (var w in mine.SelectMany(u => u.Words).Where(w => w.State == WordState.Live && w.Now is null && w.Gap >= 0 && !w.Wiped && !deletedNow.Contains(w)))
        {
            var (gap, back) = TrackedText.Gap(text, edit, w.Gap);
            w.Gap = gap;
            if (!byTester || back is null) continue;
            var taken = placed.Any(x => x.w.Now is { } other && other.Start < back.End && back.Start < other.End);
            if (taken) continue;
            w.Now = back;
            w.Touch(now);
        }
    }

    /// <summary>Reports each word that has stayed changed for <see cref="SettleMs"/> (all of them when flushing).</summary>
    private void Settle(List<WordChange> changes, bool flush)
    {
        var now = _clock.NowMs;
        foreach (var u in _utterances)
        {
            foreach (var w in u.Words.Where(w => w.State == WordState.Live && (w.Now is not null || w.Gap >= 0)))
            {
                var current = w.Now?.Text;
                if (current == w.Reported)
                {
                    w.FirstChangeMs = null; // changed back
                    w.Wiped = false;
                    continue;
                }
                if (w.FirstChangeMs is not { } first || !flush && now - w.LastChangeMs < SettleMs) continue;
                if (w.Wiped)
                {
                    changes.Add(new WordChange(u.UtteranceId, u.IntentId, w.Index, FeedbackActionKind.Cleared, w.Reported, current, w.Doubt, w.Conf, first - u.TypedAtMs));
                    w.Now = null; // gone with the rest: no longer followed
                    w.State = WordState.Deleted;
                }
                else if (current is null)
                {
                    changes.Add(new WordChange(u.UtteranceId, u.IntentId, w.Index, FeedbackActionKind.Deleted, w.Reported, null, w.Doubt, w.Conf, first - u.TypedAtMs));
                    w.State = WordState.Deleted;
                    w.DeletedMs = w.LastChangeMs;
                }
                else
                {
                    changes.Add(new WordChange(u.UtteranceId, u.IntentId, w.Index, FeedbackActionKind.Replaced, w.Reported, current, w.Doubt, w.Conf, first - u.TypedAtMs));
                    w.Reported = current;
                }
                w.FirstChangeMs = null;
            }
        }
    }

    private void Raise(List<WordChange> changes, bool always = false)
    {
        foreach (var change in changes) WordChanged?.Invoke(change);
        if (always || changes.Count > 0) Changed?.Invoke();
    }

    private void Publish()
    {
        Volatile.Write(ref _windows, [.. _fields.Values.Select(d => d.Window).Where(w => w != 0).Distinct()]);
        Volatile.Write(ref _views, _utterances.Select(View).OfType<UtteranceView>().ToList());
        PublishMarked();
    }

    private static UtteranceView? View(Tracked? u) => u is null ? null : new UtteranceView(u.UtteranceId, u.IntentId, u.App, u.TypedAtMs, u.NotFollowed,
        u.Words.Select(w => new WordView(w.Index, w.Typed, w.State == WordState.Live ? w.Now?.Text : null, w.Doubt, w.Conf, w.IsLastWord, w.State switch
        {
            WordState.Live when u.NotFollowed is not null => WordState.NotFollowed,
            WordState.Live when w.Now is null => WordState.Deleted, // deleted a moment ago, not yet reported
            var state => state,
        }, w.Marked, w.TypedOver)).ToList(), u.WouldDrop);

    private sealed class Doc(string key, object element, string text)
    {
        public string Key { get; } = key;

        public object Element { get; set; } = element;

        public string Text { get; set; } = text;

        /// <summary>The window the field was last read in front of (0: unknown).</summary>
        public nint Window { get; set; }

        public int Failures { get; set; }

        public string? Name { get; private set; }

        public string? Placeholder { get; private set; }

        public bool OneLine { get; private set; }

        /// <summary>The tester's last change here, and the first of those that came one right after another up to it.</summary>
        public long LastEditMs { get; set; } = long.MinValue / 2;

        public long EditingSinceMs { get; set; }

        /// <summary>The field as it was read in focus.</summary>
        public void Seen(DocumentRead read)
        {
            Element = read.Element;
            Window = read.Window;
            Name = read.Name;
            Placeholder = read.Placeholder;
            OneLine = read.OneLine;
        }
    }

    private sealed class Tracked(int utteranceId, int intentId, string app, long typedAtMs, List<Word> words)
    {
        public int UtteranceId { get; } = utteranceId;

        public int IntentId { get; } = intentId;

        public string App { get; } = app;

        public long TypedAtMs { get; } = typedAtMs;

        public List<Word> Words { get; } = words;

        /// <summary>The field's key; null when it was never read.</summary>
        public string? Field { get; set; }

        public string? NotFollowed { get; set; }

        public WouldDropReason? WouldDrop { get; init; }
    }

    private sealed class Word(int index, string typed, Doubt doubt, double? conf, bool isLastWord)
    {
        public int Index { get; } = index;

        public string Typed { get; } = typed;

        public Doubt Doubt { get; } = doubt;

        public double? Conf { get; } = conf;

        public bool IsLastWord { get; } = isLastWord;

        /// <summary>Where it is now; null when deleted (or never found).</summary>
        public WordSpan? Now { get; set; }

        /// <summary>Deleted and not yet reported: where it was. -1: never deleted.</summary>
        public int Gap { get; set; } = -1;

        /// <summary>The text the log knows: as typed, then as last reported.</summary>
        public string Reported { get; set; } = typed;

        public long? FirstChangeMs { get; set; }

        /// <summary>Changed by a wipe (<see cref="FeedbackActionKind.Cleared"/>), not a correction.</summary>
        public bool Wiped { get; set; }

        public long LastChangeMs { get; set; }

        /// <summary>When it went, once reported deleted by the tester's edit; -1: not.</summary>
        public long DeletedMs { get; set; } = -1;

        /// <summary>A dictation was typed over it while it was selected from the panel.</summary>
        public bool TypedOver { get; set; }

        public WordState State { get; set; } = WordState.Live;

        public bool? Marked { get; set; }

        public void Touch(long now)
        {
            FirstChangeMs ??= now;
            LastChangeMs = now;
        }
    }
}
