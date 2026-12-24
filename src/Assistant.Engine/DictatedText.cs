using System.Diagnostics;
using Assistant.Contracts;
using Assistant.Feedback;
using Assistant.Understand.Config;
using Assistant.Understand.Dictation;
using Assistant.Understand.Dictation.Formatting;
using Assistant.Understand.Feedback;

namespace Assistant.Voice;

/// <summary>A dictation, for a program that shows it.</summary>
/// <param name="App">The app it was typed into: "Notepad".</param>
/// <param name="CanChange">Its words are still followed there, so they can be changed from here.</param>
public sealed record Dictated(int Id, string App, IReadOnlyList<DictatedWord> Words, bool CanChange);

/// <param name="Index">Which word of the dictation it is; taken out words keep their number.</param>
/// <param name="Text">What stands there now, with its punctuation.</param>
/// <param name="Unsure">How unsure it was, unless the user has said that it is right, or has changed it.</param>
public sealed record DictatedWord(int Index, string Text, Bar.Unsure Unsure);

/// <summary>What became of a change to a word.</summary>
public enum WordResult
{
    Done,

    /// <summary>Something else stands there by now.</summary>
    Moved,

    /// <summary>It is not followed any more.</summary>
    Gone,

    /// <summary>The app with the word is not in front.</summary>
    NotInFront,

    /// <summary>Voice control is paused, stopped, or waits for an answer.</summary>
    NotNow,

    Failed,
}

/// <summary>What <see cref="DictatedText"/> needs of an engine that runs.</summary>
internal interface IWordHands
{
    /// <summary>Asleep, practising, or waiting for a yes or no.</summary>
    bool IsPaused { get; }

    /// <summary>Asleep: then nothing is read either.</summary>
    bool IsAsleep { get; }

    /// <summary>Names the user corrects are learnt.</summary>
    bool Learns { get; }

    /// <summary>Runs it after what was said before it, so that nothing else is typed meanwhile.</summary>
    Task<T> InTurnAsync<T>(Func<Task<T>> work);

    Task<bool> TypeOverAsync(TypeOver what, CancellationToken cancel);

    /// <summary>The user's own edits until now are compared and learnt from, before we change something.</summary>
    Task EndWatchAsync();

    /// <summary>From now on the last dictation stands there like this.</summary>
    void WatchAgain(string standing);

    /// <summary>Notes the fix by the rules for corrections. Returns what it noted, and whether it is learnt now.</summary>
    (IReadOnlyList<Correction> Noted, bool Learnt) Teach(string before, string after);

    void Unteach(IReadOnlyList<Correction> noted);

    void Tell(string from, string to, bool learnt, bool canUndo);
}

/// <summary>
/// What was dictated, for a program that shows it (stage 6 of the new UI): the words, how unsure each was, and where they stand in the document now.
/// The program makes one, gives it to each engine it starts (<see cref="EngineHost.Dictated"/>) and turns it on or off.
/// <para>It is not the console's --feedback: nothing is typed that is not typed without it, no second decode runs, and no word is written down. The words
/// are in memory only. A document is read (<see cref="DocumentTracker"/>) while this is on, for <see cref="FollowedFor"/> after the last dictation, and only
/// while its window is in front; never a password box, and never while voice control is asleep.</para>
/// </summary>
public sealed class DictatedText : IDisposable
{
    /// <summary>So long after the last dictation its words can be changed from here.</summary>
    public static readonly TimeSpan FollowedFor = TimeSpan.FromMinutes(5);

    /// <summary>So many dictations are kept, and so many of the last are followed.</summary>
    public const int Kept = 200, Followed = 30;

    private readonly Func<IDocumentText> _open;
    private readonly Func<(IReadOnlyList<UserTerm> Words, IReadOnlyList<CorrectionPairs.Seen> Fixes)> _known;
    private readonly IClock _clock;
    private readonly Lock _gate = new();
    private readonly List<Entry> _all = [];
    private bool _keeps, _marks;
    private int _count;
    private Following? _following;
    private IWordHands? _hands;
    private IReadOnlyList<Dictated> _shown = [];
    private (WordEdit Edit, IReadOnlyList<Correction> Noted, Following In)? _last;

    public DictatedText(UserFiles files) : this(() => new UiaDocumentText(), () => (files.Words.Terms, files.Corrections.All), new SystemClock()) { }

    /// <summary>For the tests: another way to read documents, and another clock.</summary>
    internal DictatedText(Func<IDocumentText> open, Func<(IReadOnlyList<UserTerm>, IReadOnlyList<CorrectionPairs.Seen>)> known, IClock clock) =>
        (_open, _known, _clock) = (open, known, clock);

    /// <summary>
    /// How long typing waits for the reading before it. An app that takes longer gets its words at once, and they are not followed. The first reading in an
    /// app takes the longest (250 ms in a WPF box, 24 Dec 2026), the others 10 to 40 ms.
    /// </summary>
    internal TimeSpan Patience { get; init; } = TimeSpan.FromMilliseconds(400);

    /// <summary>The same after it was too late twice in a row: there is no use in waiting then.</summary>
    internal TimeSpan ShortPatience { get; init; } = TimeSpan.FromMilliseconds(60);

    private int _late;

    internal TimeSpan LandWait { get; init; } = TimeSpan.FromMilliseconds(DocumentTracker.LandWaitMs);

    internal TimeSpan Tick { get; init; } = TimeSpan.FromMilliseconds(DocumentTracker.PollMs);

    /// <summary>The dictations, the last one last. Empty while the panel is off.</summary>
    public IReadOnlyList<Dictated> All => Volatile.Read(ref _shown);

    /// <summary><see cref="All"/> is another one. Raised on any thread, which must not be made to wait.</summary>
    public event Action? Changed;

    /// <summary>The unsure words are somewhere else on the screen now, or none is marked. Raised on any thread, which must not be made to wait.</summary>
    public event Action<Bar.WordMarks>? MarksMoved;

    /// <summary>Documents are being read now.</summary>
    internal bool IsFollowing
    {
        get { lock (_gate) return _following is not null; }
    }

    /// <summary>What it is for. With neither it does nothing, and without the panel it keeps no words.</summary>
    /// <param name="panel">The user can see and change the words.</param>
    /// <param name="marks">The unsure ones are marked in the document.</param>
    public void Use(bool panel, bool marks)
    {
        Following? ended = null;
        lock (_gate)
        {
            if ((_keeps, _marks) == (panel, marks)) return;
            (_keeps, _marks) = (panel, marks);
            if (!panel) Drop();
            if (!panel && !marks) (ended, _following) = (_following, null);
        }
        if (!marks) MarksMoved?.Invoke(new Bar.WordMarks(global::VoicePc.MonoClock.Now, 0, []));
        ended?.Dispose();
        Show();
    }

    /// <summary>Forgets the words, as with "Forget everything".</summary>
    public void Forget()
    {
        Following? ended;
        lock (_gate)
        {
            Drop();
            (ended, _following) = (_following, null);
        }
        ended?.Dispose();
        Show();
    }

    private void Drop()
    {
        _all.Clear();
        _last = null;
    }

    // ---- From the engine -------------------------------------------------------------------------------------------

    /// <summary>An engine runs with it now, or (null) it has stopped.</summary>
    internal void Connect(IWordHands? hands)
    {
        lock (_gate) _hands = hands;
    }

    /// <summary>Right before a dictation is typed. Typing never waits longer than <see cref="Patience"/> for this, and nothing that goes wrong here gets to it.</summary>
    internal Task BeforeAsync(int chars) => Quietly(() => ReadBeforeAsync(chars));

    private async Task ReadBeforeAsync(int chars)
    {
        Following following;
        lock (_gate)
        {
            if (!_keeps && !_marks) return;
            following = _following ??= new Following(this);
        }
        var reading = Task.Run(() => following.Tracker.BeforeTypingAsync(chars));
        following.Reading = reading;
        following.WasInTime = await Task.WhenAny(reading, Task.Delay(_late < 2 ? Patience : ShortPatience)).ConfigureAwait(false) == reading && reading.IsCompletedSuccessfully;
        _late = following.WasInTime ? 0 : _late + 1;
    }

    /// <summary>Right after it. Returns at once.</summary>
    /// <param name="made">Gives null when nothing was typed, or nothing that may be shown. An error in it is the same.</param>
    internal void After(Func<FeedbackUtterance?> made)
    {
        FeedbackUtterance? typed = null;
        try
        {
            typed = made();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Then this dictation is not on the panel. It has been typed all the same.
        }
        Following? following;
        lock (_gate)
        {
            following = _following;
            if (following is null) return;
            if (typed is not null)
            {
                following.LastMs = _clock.NowMs;
                // Our own number: another engine counts from 1 again.
                typed = typed with { UtteranceId = ++_count };
                if (_keeps)
                {
                    _all.Add(new Entry(typed.UtteranceId, typed.IntentId, typed.App.Name, _hands));
                    if (_all.Count > Kept) _all.RemoveAt(0);
                }
            }
        }
        following.Add(typed);
    }

    // ---- From the panel --------------------------------------------------------------------------------------------

    /// <summary>Changes a word in the user's document, or takes it out (<paramref name="to"/> null).</summary>
    /// <param name="misheard">The user said this word, and it was heard as another one.</param>
    public Task<WordResult> ChangeAsync(int id, int index, string? to, bool misheard) => InTurnAsync(id, async (following, hands, word) =>
    {
        to = to?.Trim();
        if (to is { Length: 0 }) return WordResult.Failed;
        await hands.EndWatchAsync().ConfigureAwait(false);
        var (result, edit) = await following.Tracker.ChangeAsync(word(index), to, hands.TypeOverAsync).ConfigureAwait(false);
        await WatchAgainAsync(following, hands).ConfigureAwait(false);
        if (edit is null) return Of(result);
        // "I changed my mind" teaches nothing, and a word that is taken out doesn't either.
        var (noted, learnt) = misheard && to is not null && hands.Learns ? hands.Teach(edit.Before, edit.After) : ([], false);
        lock (_gate) _last = (edit, noted, following);
        hands.Tell(edit.From, edit.To, learnt, canUndo: true);
        return WordResult.Done;
    });

    /// <summary>Takes the last change back, and what it has taught.</summary>
    public Task<WordResult> UndoAsync()
    {
        (WordEdit Edit, IReadOnlyList<Correction> Noted, Following In)? last;
        lock (_gate) (last, _last) = (_last, null);
        if (last is not { } undo) return Task.FromResult(WordResult.Gone);
        return InTurnAsync(undo.Edit.Word.UtteranceId, async (following, hands, _) =>
        {
            if (following != undo.In) return WordResult.Gone;
            await hands.EndWatchAsync().ConfigureAwait(false);
            var result = await following.Tracker.TakeBackAsync(undo.Edit, hands.TypeOverAsync).ConfigureAwait(false);
            await WatchAgainAsync(following, hands).ConfigureAwait(false);
            if (result != PanelResult.Done) return Of(result);
            hands.Unteach(undo.Noted);
            hands.Tell(undo.Edit.To, undo.Edit.From, learnt: false, canUndo: false);
            return WordResult.Done;
        });
    }

    /// <summary>The user says that a word is right: it isn't marked any more.</summary>
    public void SayItIsRight(int id, int index)
    {
        Following? following;
        Entry? entry;
        lock (_gate)
        {
            (following, entry) = (_following, _all.Find(e => e.Id == id));
            if (entry is null) return;
            entry.Right.Add(index);
        }
        Show();
        if (following is not null) _ = Quietly(() => following.Tracker.MarkAsync(new WordRef(id, entry.IntentId, index), wrong: false));
    }

    /// <summary>What it could be instead: up to three, from the user's own words and what they have corrected before.</summary>
    public IReadOnlyList<string> SuggestionsFor(int id, int index)
    {
        var word = All.FirstOrDefault(d => d.Id == id)?.Words.FirstOrDefault(w => w.Index == index);
        if (word is null) return [];
        var (words, fixes) = _known();
        return WordSuggestions.For(SaidWord.Parts(word.Text).Word, words, fixes);
    }

    /// <summary>Where a word is on the screen, in real pixels: where it begins, when it is on two lines. Null: nobody knows, or it is not to be seen.</summary>
    public async Task<(double X, double Y, double Width, double Height)?> PlaceAsync(int id, int index)
    {
        Following? following;
        Entry? entry;
        lock (_gate) (following, entry) = (_hands is { IsAsleep: false } ? _following : null, _all.Find(e => e.Id == id));
        if (following is null || entry is null) return null;
        IReadOnlyList<ScreenBox>? places = null;
        await Quietly(async () => places = await following.Tracker.PlacesAsync(new WordRef(id, entry.IntentId, index)).ConfigureAwait(false)).ConfigureAwait(false);
        return places is [var at, ..] ? (at.X, at.Y, at.Width, at.Height) : null;
    }

    private async Task<WordResult> InTurnAsync(int id, Func<Following, IWordHands, Func<int, WordRef>, Task<WordResult>> work)
    {
        IWordHands? hands;
        Following? following;
        Entry? entry;
        lock (_gate) (hands, following, entry) = (_hands, _following, _all.Find(e => e.Id == id));
        if (hands is null || hands.IsPaused) return WordResult.NotNow;
        if (following is null || entry is null) return WordResult.Gone;
        try
        {
            return await hands.InTurnAsync(async () => hands.IsPaused ? WordResult.NotNow : await work(following, entry.Hands == hands ? hands : new OtherHands(hands), index => new WordRef(id, entry.IntentId, index)).ConfigureAwait(false)).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return WordResult.Failed; // the app went away in the middle of it
        }
    }

    /// <summary>What the user changes in the last dictation from now on is theirs again.</summary>
    private async Task WatchAgainAsync(Following following, IWordHands hands)
    {
        int last;
        lock (_gate)
        {
            if (_all.Count == 0) return;
            last = _all[^1].Id;
        }
        if (await following.Tracker.StandingAsync(last).ConfigureAwait(false) is { Length: > 0 } standing) hands.WatchAgain(standing);
    }

    private static Bar.Unsure Of(Doubt doubt) => doubt switch
    {
        Doubt.Red => Bar.Unsure.Very,
        Doubt.Yellow => Bar.Unsure.Yes,
        _ => Bar.Unsure.No,
    };

    private static WordResult Of(PanelResult result) => result switch
    {
        PanelResult.Done => WordResult.Done,
        PanelResult.TextMoved => WordResult.Moved,
        PanelResult.NotFollowed => WordResult.Gone,
        PanelResult.NotInFront => WordResult.NotInFront,
        PanelResult.Busy => WordResult.NotNow,
        _ => WordResult.Failed,
    };

    // ---- What is shown ---------------------------------------------------------------------------------------------

    private void Show()
    {
        lock (_gate)
        {
            var followed = _following?.Tracker.Utterances.ToDictionary(u => u.UtteranceId) ?? [];
            var shown = new List<Dictated>();
            foreach (var entry in _all.ToList())
            {
                if (followed.TryGetValue(entry.Id, out var view)) entry.View = view;
                if (entry.View is not { } last) continue; // it is only just being typed
                var isFollowed = view is { NotFollowed: null };
                var words = last.Words.Where(w => w.State != WordState.Deleted).Select(w => new DictatedWord(w.Index, w.Now ?? w.Typed,
                    entry.Right.Contains(w.Index) || w.Marked == false || w.Now is not null && w.Now != w.Typed ? Bar.Unsure.No : Of(w.Doubt))).ToList();
                if (words.Count > 0) shown.Add(new Dictated(entry.Id, entry.App, words, isFollowed));
            }
            Volatile.Write(ref _shown, shown);
        }
        Changed?.Invoke();
    }

    public void Dispose() => Use(false, false);

    private static async Task Quietly(Func<Task> work)
    {
        try
        {
            await work().ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // The app or the field went away.
        }
    }

    /// <summary>
    /// Another engine than the one that typed the dictation: that one's numbers began at 1 again, so the same number can be another dictation by now, and "scratch that"
    /// must not be told that it is longer.
    /// </summary>
    private sealed class OtherHands(IWordHands hands) : IWordHands
    {
        public bool IsAsleep => hands.IsAsleep;
        public bool IsPaused => hands.IsPaused;
        public bool Learns => hands.Learns;
        public Task<T> InTurnAsync<T>(Func<Task<T>> work) => hands.InTurnAsync(work);
        public Task<bool> TypeOverAsync(TypeOver what, CancellationToken cancel) => hands.TypeOverAsync(what with { IntentId = -1 }, cancel);
        public Task EndWatchAsync() => hands.EndWatchAsync();
        public void WatchAgain(string standing) => hands.WatchAgain(standing);
        public (IReadOnlyList<Correction> Noted, bool Learnt) Teach(string before, string after) => hands.Teach(before, after);
        public void Unteach(IReadOnlyList<Correction> noted) => hands.Unteach(noted);
        public void Tell(string from, string to, bool learnt, bool canUndo) => hands.Tell(from, to, learnt, canUndo);
    }

    private sealed class Entry(int id, int intentId, string app, IWordHands? hands)
    {
        /// <summary>The engine that typed it.</summary>
        public IWordHands? Hands { get; } = hands;
        public int Id { get; } = id;
        public int IntentId { get; } = intentId;
        public string App { get; } = app;
        public HashSet<int> Right { get; } = [];

        /// <summary>As it was last seen; it stays when it is no longer followed.</summary>
        public UtteranceView? View { get; set; }
    }

    /// <summary>UI Automation, once somebody asks: making it takes a moment, and typing must not wait for that.</summary>
    private sealed class LateText(Func<IDocumentText> open) : IDocumentText, IDisposable
    {
        private readonly Lazy<IDocumentText> _real = new(open);

        public DocumentRead? ReadFocused() => _real.Value.ReadFocused();
        public string? Read(object element) => _real.Value.Read(element);
        public bool Select(object element, int start, string expected) => _real.Value.Select(element, start, expected);
        public (int Start, string Text)? Selection(object element) => _real.Value.Selection(element);
        public nint Foreground() => _real.Value.Foreground();
        public bool PutCaret(object element, int start, int length) => _real.Value.PutCaret(element, start, length);
        public bool Focus(object element) => _real.Value.Focus(element);
        public IReadOnlyList<ScreenBox>? Places(object element, int start, string expected) => _real.Value.Places(element, start, expected);
        public IHeldWords? Hold(object element, IReadOnlyList<(int Start, string Text)> words) => _real.Value.Hold(element, words);

        public void Dispose()
        {
            if (_real.IsValueCreated) (_real.Value as IDisposable)?.Dispose();
        }
    }

    /// <summary>The reading of documents, from the first dictation until some minutes after the last. The texts are forgotten with it.</summary>
    private sealed class Following : IDisposable
    {
        private readonly DictatedText _of;
        private readonly LateText _documents;
        private readonly CancellationTokenSource _stop = new();
        private Task _adding = Task.CompletedTask;

        public Following(DictatedText of)
        {
            (_of, _documents, LastMs) = (of, new LateText(of._open), of._clock.NowMs);
            Tracker = new DocumentTracker(_documents, new FeedbackConfig { RecentUtterances = Followed }, of._clock, of.LandWait);
            Tracker.Changed += of.Show;
            _ = Task.Run(RunAsync);
            _ = Task.Run(MarkAsync);
        }

        public DocumentTracker Tracker { get; }
        public Task Reading { get; set; } = Task.CompletedTask;
        public bool WasInTime { get; set; }
        public long LastMs { get; set; }

        public void Add(FeedbackUtterance? typed)
        {
            var (reading, inTime, before) = (Reading, WasInTime, _adding);
            _adding = Task.Run(() => Quietly(async () =>
            {
                await before.ConfigureAwait(false);
                await Quietly(() => reading).ConfigureAwait(false);
                await Tracker.AfterTypingAsync(typed, _stop.Token, inTime).ConfigureAwait(false);
            }));
        }

        private async Task RunAsync()
        {
            var failed = 0;
            using var timer = new PeriodicTimer(_of.Tick);
            try
            {
                while (await timer.WaitForNextTickAsync(_stop.Token).ConfigureAwait(false))
                {
                    if (_of._clock.NowMs - LastMs > (long)FollowedFor.TotalMilliseconds || failed >= 5)
                    {
                        _of.End(this);
                        return;
                    }
                    try
                    {
                        if (_of._hands is not { IsAsleep: false } || !Tracker.IsInFront) continue;
                        await Tracker.PollAsync(_stop.Token).ConfigureAwait(false);
                        failed = 0;
                    }
                    catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
                    {
                        failed++;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // it ends
            }
        }

        /// <summary>Its own loop: the marks are looked at more often than the text is read, and not while that waits for an app.</summary>
        private async Task MarkAsync()
        {
            var marks = new MarkWatch(() => _of._marks && _of._hands is { IsAsleep: false } ? Tracker.MarkedInFront() : null, Tracker.Hold, now => _of.MarksMoved?.Invoke(now));
            var took = TimeSpan.Zero;
            try
            {
                while (true)
                {
                    await Task.Delay(marks.Next(took), _stop.Token).ConfigureAwait(false);
                    var watch = Stopwatch.StartNew();
                    try
                    {
                        marks.Look();
                    }
                    catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
                    {
                        marks.End(); // the app went away; the next look is another try
                    }
                    took = watch.Elapsed;
                }
            }
            catch (OperationCanceledException)
            {
                // it ends
            }
            marks.End();
        }

        public void Dispose()
        {
            Tracker.Changed -= _of.Show;
            _stop.Cancel();
            _documents.Dispose();
        }
    }

    private void End(Following following)
    {
        lock (_gate)
        {
            if (_following != following) return;
            _following = null;
        }
        following.Dispose();
        Show();
    }
}
