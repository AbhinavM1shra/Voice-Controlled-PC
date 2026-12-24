using System.Diagnostics;
using Assistant.Bar;
using Assistant.Contracts;
using Assistant.Feedback;

namespace Assistant.Voice;

/// <summary>
/// Says where the unsure words are on the screen, for the marks under them (stage 6 of the new UI). It looks several times a second: when anything has moved
/// (the user scrolls, types above them, or moves the window) the marks go at once, and come back when the words have kept still for one look.
/// </summary>
/// <param name="want">What is to be marked in the window in front; null: nothing.</param>
/// <param name="hold">Asks the app for the places.</param>
/// <param name="show">Gets the marks each time they are others.</param>
internal sealed class MarkWatch(Func<MarkedWords?> want, Func<MarkedWords, IHeldWords?> hold, Action<WordMarks> show)
{
    /// <summary>Between two looks: the shortest, and the longest for an app that needs more time to answer. The bar sees by itself, and sooner, that a window moves.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromMilliseconds(120), AtMost = TimeSpan.FromMilliseconds(400);

    /// <summary>
    /// How long to wait until the next look, so that looking takes an app a twentieth of its time at most. The words that have just been found are looked at
    /// again soon, or their marks would come late.
    /// </summary>
    /// <param name="took">The last look.</param>
    public TimeSpan Next(TimeSpan took) =>
        _held is not null && _shown.Count == 0 && _held.Boxes.Any(b => b.Count > 0) ? Every : TimeSpan.FromTicks(Math.Clamp(took.Ticks * 20, Every.Ticks, AtMost.Ticks));

    /// <summary>An app that needs longer than this to answer gets no marks: they would lag behind, and asking would slow it down.</summary>
    internal static readonly TimeSpan LongLook = TimeSpan.FromMilliseconds(60), LongHold = TimeSpan.FromMilliseconds(250);

    /// <summary>So often in a row it may be slow.</summary>
    private const int Patience = 4;

    /// <summary>
    /// So long it is left alone then, twice as long each time after that. Not for good: a whole PC that is busy for two seconds makes every app slow, and
    /// then the marks stayed away until the next start (24 Dec 2026).
    /// </summary>
    internal static readonly TimeSpan Rest = TimeSpan.FromSeconds(30), LongRest = TimeSpan.FromMinutes(8);

    internal Func<TimeSpan> Now { get; init; } = () => TimeSpan.FromMilliseconds(Environment.TickCount64);

    private readonly Dictionary<string, (TimeSpan Until, TimeSpan Rested)> _tooSlow = [];
    private MarkedWords? _for;
    private IHeldWords? _held;
    private IReadOnlyList<WordMark> _shown = [];
    private int _slow;

    public void Look()
    {
        var words = want();
        if (words is null || _tooSlow.TryGetValue(words.Key, out var rests) && Now() < rests.Until)
        {
            (_for, _held) = (null, null);
            Show(0, []);
            return;
        }
        var watch = Stopwatch.StartNew();
        if (_held is not null && ReferenceEquals(words, _for))
        {
            var still = _held.IsStill();
            if (IsSlow(words, watch.Elapsed > LongLook)) return;
            if (still)
            {
                Show(words.Window, MarksOf(words, _held));
                return;
            }
            Show(0, []);
        }
        watch.Restart();
        (_for, _held) = (words, hold(words));
        if (IsSlow(words, watch.Elapsed > LongHold)) return;
        // The user types after them, and they are where they were: then nothing blinks. Otherwise they come with the next look.
        if (_held is null || !MarksOf(words, _held).SequenceEqual(_shown)) Show(0, []);
    }

    private bool IsSlow(MarkedWords words, bool now)
    {
        _slow = now ? _slow + 1 : 0;
        if (_slow < Patience) return false;
        var rest = _tooSlow.TryGetValue(words.Key, out var before) ? TimeSpan.FromTicks(Math.Min(before.Rested.Ticks * 2, LongRest.Ticks)) : Rest;
        _tooSlow[words.Key] = (Now() + rest, rest);
        (_for, _held, _slow) = (null, null, 0);
        Show(0, []);
        return true;
    }

    private static List<WordMark> MarksOf(MarkedWords words, IHeldWords held) =>
        [.. held.Boxes.SelectMany((boxes, i) => boxes.Select(b => new WordMark(words.Words[i].Doubt == Doubt.Red ? Unsure.Very : Unsure.Yes, b.X, b.Y, b.Width, b.Height) { IsFixed = i == words.Fixed }))];

    private void Show(nint window, IReadOnlyList<WordMark> marks)
    {
        if (marks.SequenceEqual(_shown)) return;
        _shown = marks;
        show(new WordMarks(global::VoicePc.MonoClock.Now, window, marks));
    }

    /// <summary>It ends: nothing is marked any more.</summary>
    public void End() => Show(0, []);
}
