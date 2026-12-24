using System.Windows;
using System.Windows.Threading;
using VoicePc;
using VoicePc.Feedback;

namespace Assistant.Bar;

/// <summary>Where a card goes: under the bar in the middle, or above it when the bar is at the bottom. It never covers what it is about.</summary>
internal static class CardPlace
{
    /// <summary>Between the bar and the card, and between the card and what it must not cover.</summary>
    internal const double Gap = 12, Beside = 24;

    /// <param name="room">The screen without the taskbar, in the design's pixels.</param>
    /// <param name="bar">Where the bar is, also when it is hidden.</param>
    /// <param name="keepFree">What the card must not cover.</param>
    public static Point Of(Size card, Size room, Rect bar, bool atBottom, IReadOnlyList<Rect> keepFree)
    {
        var y = Math.Clamp(atBottom ? bar.Top - Gap - card.Height : bar.Bottom + Gap, 0, Math.Max(0, room.Height - card.Height));
        var middle = Inside(new Point((room.Width - card.Width) / 2, y));
        if (IsFree(middle)) return middle;
        var all = keepFree.Aggregate(Rect.Union);
        Point[] others =
        [
            new(all.Right + Beside, y), new(all.Left - Beside - card.Width, y),
            new(middle.X, all.Bottom + Beside), new(middle.X, all.Top - Beside - card.Height),
        ];
        foreach (var other in others)
            if (Inside(other) == other && IsFree(other)) return other;
        // There is no room anywhere: then it is better to see the question.
        return middle;

        Point Inside(Point at) => new(Math.Clamp(at.X, 0, Math.Max(0, room.Width - card.Width)), Math.Clamp(at.Y, 0, Math.Max(0, room.Height - card.Height)));

        bool IsFree(Point at) => !keepFree.Any(k => k.IntersectsWith(new Rect(at, card)));
    }
}

/// <summary>A list that the user has opened from the bar.</summary>
internal enum OpenList
{
    None,
    Help,
    Heard,
}

/// <summary>
/// The cards of the bar: one at a time. A question comes before the others, and when it is over the list that was open is there again.
/// </summary>
internal sealed class BarCards : IDisposable
{
    /// <summary>The card about the microphone goes by itself, and that is an answer, too.</summary>
    internal static readonly TimeSpan MicrophoneCard = TimeSpan.FromSeconds(20);

    private readonly OnTopWindow _window;
    private readonly Outlines _outlines;
    private readonly DispatcherTimer _clock;
    private readonly Func<Rect> _bar;
    private readonly Func<bool> _atBottom;
    private object? _shown;
    private Asks? _asks;
    private IReadOnlyList<Rect> _keepFree = [];
    private bool _outlined;

    public BarCards(string appName, ResourceDictionary look, Func<Rect> bar, Func<bool> atBottom, Func<Rect?> keepFree)
    {
        (_bar, _atBottom) = (bar, atBottom);
        _window = new OnTopWindow($"{appName}: card", look, "Shadow.Dialog", 24) { Where = size => CardPlace.Of(size, MainScreen.Now.Room, _bar(), _atBottom(), keepFree() is { } other ? [.. _keepFree, other] : _keepFree) };
        _outlines = new Outlines(look);
        _outlines.Gone += () =>
        {
            _outlined = false;
            if (_asks is { } asks && _window.Content is QuestionCard card) card.Show(QuestionWords.Of(asks, isOutlined: false), _thumbs);
        };
        _clock = new DispatcherTimer(DispatcherPriority.Background, Dispatcher.CurrentDispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
        _clock.Tick += (_, _) => ShowTime();
    }

    /// <summary>The user answered a question by its number.</summary>
    public event Action<int, CardAnswer>? Answered;

    /// <summary>"Ask me again": the number of the question that had its yes too late. Null: the card was closed.</summary>
    public event Action<int, bool>? AskAgain;

    public event Action<BarAct>? Pressed;

    /// <summary>The list was closed with its ✕.</summary>
    public event Action? ListClosed;

    internal OnTopWindow Window => _window;

    internal Outlines Outlines => _outlines;

    internal FrameworkElement? Card => _window.IsVisible ? _window.Content as FrameworkElement : null;

    /// <summary>All handles, for a bar that hangs.</summary>
    public IEnumerable<nint> Handles => _window.Handles.Concat(_outlines.Windows.Select(w => new System.Windows.Interop.WindowInteropHelper(w).Handle));

    private bool _thumbs;

    /// <summary>Shows what belongs on the screen now.</summary>
    /// <param name="help">What can be said, only asked for when that list is open.</param>
    public void Show(BarFacts facts, OpenList list, RecognitionMode mode, Func<IReadOnlyList<HelpSection>>? help, bool isBarShown)
    {
        _thumbs = facts.Camera is { IsOn: true, Thumbs: true } && facts.Question is { NeedsVoice: false };
        if (facts.Question is { } asks) ShowQuestion(asks);
        else if (facts.InVain is { } vain) ShowInVain(vain);
        else if (facts.MicrophoneGone is { } gone) ShowMicrophoneGone(gone);
        else if (list == OpenList.Help && help is not null && isBarShown) ShowList((list, mode), card => card.ShowHelp(help()));
        else if (list == OpenList.Heard && isBarShown) ShowList((list, facts.Lines), card => card.ShowHeard(facts.Lines, facts.AppName));
        else Hide();
        // "Which one?" has no card: what it is about gets its line all the same.
        if (facts.Question is null) _outlines.Show(facts.News is WhichOne { Places: var places } ? places : [], OutlineWindow.Near);
    }

    /// <summary>After the bar has moved, or the screen is another one.</summary>
    public void Place() => _window.Place();

    private void ShowQuestion(Asks asks)
    {
        if (Equals(_shown, asks)) return;
        var isSame = _asks?.Question == asks.Question && _window.Content is QuestionCard;
        _asks = asks;
        _outlined = asks.Place is { } place && (isSame ? _outlined : _outlines.Show([place]));
        if (asks.Place is null) _outlines.Clear();
        _keepFree = _outlined && asks.Place is { } p ? [Around(p)] : [];
        var card = isSame ? (QuestionCard)_window.Content : new QuestionCard();
        card.Show(QuestionWords.Of(asks, _outlined), _thumbs);
        if (!isSame) card.Answered += answer => Answered?.Invoke(asks.Question, answer);
        Put(asks, card);
        ShowTime();
        _clock.Interval = TimeSpan.FromMilliseconds(BarView.Moves() ? 100 : 1000);
        _clock.Start();
    }

    internal static QuestionWords InVain(string button) => new($"{button} wasn’t clicked", "The screen changed after you were asked, so nothing was clicked.", "Close", "Ask me again");

    private void ShowInVain(AskedInVain vain)
    {
        if (Equals(_shown, vain)) return;
        var card = new QuestionCard();
        card.Show(InVain(vain.Button), hasTime: false);
        card.Answered += answer => AskAgain?.Invoke(vain.Question, answer == CardAnswer.Yes);
        _keepFree = [];
        Put(vain, card);
    }

    private void ShowMicrophoneGone(AppNote gone)
    {
        if (Equals(_shown, gone)) return;
        var card = new NoteCard();
        card.ShowMicrophoneGone(gone.Name);
        card.Pressed += act => Pressed?.Invoke(act);
        _keepFree = [];
        Put(gone, card);
    }

    private void ShowList(object key, Action<ListCard> fill)
    {
        if (Equals(_shown, key)) return;
        var card = _window.Content as ListCard ?? new ListCard();
        if (card.Tag is null)
        {
            card.Tag = this;
            card.CloseAsked += () => ListClosed?.Invoke();
        }
        fill(card);
        var bar = _bar();
        var room = MainScreen.Now.Room;
        card.Room = (_atBottom() ? bar.Top : room.Height - bar.Bottom) - 2 * CardPlace.Gap;
        _keepFree = [];
        Put(key, card);
    }

    private void Put(object key, FrameworkElement card)
    {
        _shown = key;
        if (key is not Asks)
        {
            _clock.Stop();
            _asks = null;
        }
        // The shadow is a window of its own: on the card it would catch the clicks beside it.
        if (card is System.Windows.Controls.UserControl { Content: Assistant.Theme.Card inside }) inside.Shadow = null;
        _window.Content = card;
        _window.Show(true);
        _window.UpdateLayout();
        _window.Place();
    }

    private void Hide()
    {
        _clock.Stop();
        _asks = null;
        if (_shown is null) return;
        _shown = null;
        _window.Show(false);
        // Nothing of what was heard stays behind in it.
        _window.Content = null;
    }

    private void ShowTime()
    {
        if (_asks is not { } asks || _window.Content is not QuestionCard card) return;
        card.ShowTime(asks.Time + asks.Lasts - MonoClock.Now, asks.Lasts);
    }

    private static Rect Around(OnScreen place)
    {
        var at = MainScreen.Now.FromPixels(place.X, place.Y, place.Width, place.Height);
        at.Inflate(OutlineWindow.Around, OutlineWindow.Around);
        return at;
    }

    public void Dispose()
    {
        _clock.Stop();
        _outlines.Dispose();
        _window.Close();
    }
}
