using Assistant.Contracts;
using Assistant.Understand.Config;
using Assistant.Understand.Feedback;

namespace Assistant.Feedback;

/// <summary>What the tester did to one typed word, found by comparing readings of the document (how: edit).</summary>
/// <param name="Before">The word as the log last knew it.</param>
/// <param name="After">What stands there now; null when deleted.</param>
/// <param name="MsSinceTyped">From the dictation being typed to the tester starting this change.</param>
public sealed record WordChange(int UtteranceId, int IntentId, int WordIndex, FeedbackActionKind Action, string Before, string? After,
    Doubt Doubt, double? Conf, long MsSinceTyped);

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
public sealed record WordView(int Index, string Typed, string? Now, Doubt Doubt, double? Conf, bool IsLastWord, WordState State);

/// <param name="NotFollowed">Why the words cannot be found in the app; null when they are followed.</param>
public sealed record UtteranceView(int UtteranceId, int IntentId, string App, long TypedAtMs, string? NotFollowed, IReadOnlyList<WordView> Words);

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
public sealed class DocumentTracker
{
    public const int PollMs = 300;

    /// <summary>A word's change is reported once the word has stayed the same this long.</summary>
    public const int SettleMs = 1200;

    /// <summary>After Block 10 types, how long to wait for the keys to reach the document.</summary>
    public const int LandWaitMs = 1000;

    /// <summary>Readings in a row that fail before a field counts as gone (about 3 s).</summary>
    public const int GoneAfter = 10;

    /// <summary>Block 10 typing for longer than this without <see cref="AfterTypingAsync"/>: polling goes on.</summary>
    private const int TypingAtMost = 5000;

    private readonly IDocumentText _docs;
    private readonly IClock _clock;
    private readonly FeedbackConfig _config;
    private readonly TimeSpan _landWait;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, Doc> _fields = [];
    private readonly List<Tracked> _utterances = [];
    private (DocumentRead Read, (int Start, string Text)? Caret)? _before;
    private long? _typingSince;
    private IReadOnlyList<UtteranceView> _views = [];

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

    /// <summary>Right before Block 10 types a dictation: brings the words up to date, then reads the focused field and its caret.</summary>
    public async Task BeforeTypingAsync(CancellationToken cancel = default)
    {
        var changes = new List<WordChange>();
        await _gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            PollLocked(changes);
            var read = _docs.ReadFocused();
            if (read?.Text is { } text && _fields.TryGetValue(read.Key, out var doc))
            {
                doc.Element = read.Element;
                if (TrackedText.Diff(doc.Text, text) is { } edit) Track(doc, text, edit, byTester: true, changes);
                doc.Text = text;
            }
            _before = read is null ? null : (read, read.Text is null ? null : _docs.Selection(read.Element));
            _typingSince = _clock.NowMs;
            Settle(changes, flush: false);
            Publish();
        }
        finally
        {
            _gate.Release();
        }
        Raise(changes);
    }

    /// <summary>
    /// Right after Block 10 typed: finds the typed words in what the field gained and follows them.
    /// <paramref name="typed"/> null: nothing to follow (not a dictation the feedback layer shows);
    /// Block 10's typing is still never taken for the tester's.
    /// </summary>
    public async Task<UtteranceView?> AfterTypingAsync(FeedbackUtterance? typed, CancellationToken cancel = default)
    {
        var changes = new List<WordChange>();
        Tracked? added = null;
        await _gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            var before = _before;
            _before = null;
            if (typed is null)
            {
                if (before is { Read.Text: not null } b && _fields.TryGetValue(b.Read.Key, out var known) && _docs.Read(b.Read.Element) is { } now)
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

    private async Task<Tracked> FollowAsync(FeedbackUtterance typed, (DocumentRead Read, (int Start, string Text)? Caret)? before,
        List<WordChange> changes, CancellationToken cancel)
    {
        var tokens = typed.Typed is { } t
            ? t.Select((w, i) => new Word(i, w.Text, w.Doubt, w.Conf, w.IsLastWord)).ToList()
            : typed.TypedText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select((w, i) => new Word(i, w, Doubt.None, null, false)).ToList();
        var tracked = new Tracked(typed.UtteranceId, typed.IntentId, typed.App.Name, _clock.NowMs, tokens);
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
            if (_docs.Read(b.Read.Element) is { } now)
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
        doc.Element = b.Read.Element;
        if (text is not null)
        {
            if (edit is not null) Track(doc, text, edit, byTester: false, changes);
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

    /// <summary>Reads every followed field; true when any text changed.</summary>
    private bool PollLocked(List<WordChange> changes)
    {
        if (_typingSince is { } since && _clock.NowMs - since < TypingAtMost) return false; // Block 10 is typing
        var changed = false;
        foreach (var (key, doc) in _fields.ToList())
        {
            var text = _docs.Read(doc.Element);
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
        return changed;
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
        // Words deleted a moment ago (not yet reported): text typed where one was brings it back as a replacement.
        foreach (var w in mine.SelectMany(u => u.Words).Where(w => w.State == WordState.Live && w.Now is null && w.Gap >= 0 && !deletedNow.Contains(w)))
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
                    continue;
                }
                if (w.FirstChangeMs is not { } first || !flush && now - w.LastChangeMs < SettleMs) continue;
                if (current is null)
                {
                    changes.Add(new WordChange(u.UtteranceId, u.IntentId, w.Index, FeedbackActionKind.Deleted, w.Reported, null, w.Doubt, w.Conf, first - u.TypedAtMs));
                    w.State = WordState.Deleted;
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

    private void Publish() => Volatile.Write(ref _views, _utterances.Select(View).OfType<UtteranceView>().ToList());

    private static UtteranceView? View(Tracked? u) => u is null ? null : new UtteranceView(u.UtteranceId, u.IntentId, u.App, u.TypedAtMs, u.NotFollowed,
        u.Words.Select(w => new WordView(w.Index, w.Typed, w.State == WordState.Live ? w.Now?.Text : null, w.Doubt, w.Conf, w.IsLastWord, w.State switch
        {
            WordState.Live when u.NotFollowed is not null => WordState.NotFollowed,
            WordState.Live when w.Now is null => WordState.Deleted, // deleted a moment ago, not yet reported
            var state => state,
        })).ToList());

    private sealed class Doc(string key, object element, string text)
    {
        public string Key { get; } = key;

        public object Element { get; set; } = element;

        public string Text { get; set; } = text;

        public int Failures { get; set; }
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

        public long LastChangeMs { get; set; }

        public WordState State { get; set; } = WordState.Live;

        public void Touch(long now)
        {
            FirstChangeMs ??= now;
            LastChangeMs = now;
        }
    }
}
