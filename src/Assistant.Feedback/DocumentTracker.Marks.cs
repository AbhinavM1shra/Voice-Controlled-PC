using Assistant.Contracts;
using Assistant.Understand.Feedback;

namespace Assistant.Feedback;

/// <summary>The unsure words of one field, in their order in its text.</summary>
/// <param name="Key">The field's.</param>
/// <param name="Window">The window it is in.</param>
public sealed record MarkedWords(string Key, object Element, nint Window, IReadOnlyList<(int Start, string Text, Doubt Doubt)> Words)
{
    /// <summary>Which of them has just been put right: it is there for a few seconds, however sure it was. -1: none.</summary>
    public int Fixed { get; init; } = -1;

    /// <summary>Until then.</summary>
    internal long FixedUntilMs { get; init; }

    /// <summary>The same without it, always the same object; null: there was nothing else.</summary>
    internal MarkedWords? Afterwards => _afterwards ??= Words.Count > 1 ? new MarkedWords(Key, Element, Window, [.. Words.Where((_, i) => i != Fixed)]) : null;

    private MarkedWords? _afterwards;
}

/// <summary>The part for marking the unsure words in the document itself.</summary>
public sealed partial class DocumentTracker
{
    /// <summary>So many of the last ones are marked: each costs a little, several times a second.</summary>
    public const int MostMarks = 20;

    private IReadOnlyList<MarkedWords> _marked = [];

    /// <summary>
    /// What is to be marked in the window in front, as of the last reading; null: nothing. It is the same object for as long as the words and their places in
    /// the text are the same.
    /// </summary>
    public MarkedWords? MarkedInFront() => Volatile.Read(ref _marked) is { Count: > 0 } marked && _docs.Foreground() is var front && marked.LastOrDefault(m => m.Window == front) is { } here
        ? here.Fixed >= 0 && _clock.NowMs >= here.FixedUntilMs ? here.Afterwards : here : null;

    /// <summary>So long a word that was put right from the panel has its green line, so that the user finds it in the text.</summary>
    public const int FixedForMs = 4000;

    private (Word Word, long UntilMs)? _fixed;

    private void PublishMarked()
    {
        var now = new List<MarkedWords>();
        // The field that was dictated into last comes last.
        foreach (var field in _utterances.Where(u => u.Field is not null && u.NotFollowed is null).GroupBy(u => u.Field!).OrderBy(g => g.Max(u => u.TypedAtMs)))
        {
            if (!_fields.TryGetValue(field.Key, out var doc)) continue;
            // A word that the user has changed, or has said is right, is theirs.
            var words = field.SelectMany(u => u.Words).Where(w => w is { State: WordState.Live, Now: not null, Marked: not false } && w.Doubt != Doubt.None && w.Now.Text == w.Typed)
                .TakeLast(MostMarks).Select(w => (w.Now!.Start, w.Now.Text, w.Doubt)).OrderBy(w => w.Start).ToList();
            var (at, until) = (-1, 0L);
            if (_fixed is { Word: { State: WordState.Live, Now: { } put } just, UntilMs: var ends } && ends > _clock.NowMs && field.Any(u => u.Words.Contains(just)))
            {
                words = [.. words.Append((put.Start, put.Text, Doubt.None)).OrderBy(w => w.Item1)];
                (at, until) = (words.FindIndex(w => w.Start == put.Start), ends);
            }
            if (words.Count == 0) continue;
            var before = _marked.FirstOrDefault(m => m.Key == doc.Key);
            now.Add(before is not null && before.Window == doc.Window && ReferenceEquals(before.Element, doc.Element) && before.Fixed == at && before.Words.SequenceEqual(words) ? before
                : new MarkedWords(doc.Key, doc.Element, doc.Window, words) { Fixed = at, FixedUntilMs = until });
        }
        Volatile.Write(ref _marked, now);
    }

    /// <summary>Their places on the screen now; null: the app doesn't say, or the text is another one by now.</summary>
    public IHeldWords? Hold(MarkedWords words) => _docs.Hold(words.Element, [.. words.Words.Select(w => (w.Start, w.Text))]);
}
