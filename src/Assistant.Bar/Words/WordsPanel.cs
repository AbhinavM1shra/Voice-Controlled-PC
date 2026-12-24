using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace Assistant.Bar;

/// <summary>
/// The panel with the dictated words and the card to change one, on the bar's thread. Both are never active, so the words go on arriving where the user
/// types. Only the box of the card can have the keyboard: after a click into it, and until the word is changed or the card closed. Then the window that
/// had it gets it back.
/// </summary>
internal sealed class WordsPanel : IDisposable
{
    /// <summary>From the right and the top of the screen, as in the design; and the gap between a word and the card about it.</summary>
    internal const double FromRight = 40, FromTop = 88, Gap = 12;

    /// <summary>The panel is at most this high, with everything around its list.</summary>
    private const double Highest = 640, AroundList = 20 + 22 + 12 + 40 + 12 + 12 + 19 + 12 + 16 + 20;

    private readonly OnTopWindow _window;
    private readonly OnTopWindow _fix;
    private readonly WordsCard _card = new();
    private readonly Action<Exception> _failed;
    private PanelFacts? _facts;
    private PanelButtons _buttons = new();
    private Point? _put;
    private (int Id, int Index)? _fixing;
    private Rect? _word;
    private nint _gives;
    private (Point From, Point Was)? _drag;

    public WordsPanel(string appName, ResourceDictionary look, Action<Exception> failed)
    {
        _failed = failed;
        _window = new OnTopWindow($"{appName}: your dictation", look, "Shadow.Dialog", 24) { Content = _card, Where = Place };
        _fix = new OnTopWindow($"{appName}: change a word", look, "Shadow.Dialog", 24) { Where = PlaceFix };
        // The shadows are windows of their own.
        ((Theme.Card)_card.Content).Shadow = null;
        _card.CloseAsked += () => Do(_buttons.Close);
        _card.Asked += OnAsked;
        // A second click on the word is the way out for whoever doesn't want to change it after all.
        _card.ChosenChanged += () =>
        {
            if (_fixing is { } word && _card.Chosen != (word.Id, word.Index)) CloseFix();
        };
        _card.Handle.MouseLeftButtonDown += OnDrag;
        _card.Handle.MouseMove += (_, _) => Drag();
        _card.Handle.MouseLeftButtonUp += (_, _) => _card.Handle.ReleaseMouseCapture();
        _card.Handle.LostMouseCapture += (_, _) => _drag = null;
        _fix.Deactivated += (_, _) => LetGo();
    }

    internal OnTopWindow Window => _window;
    internal OnTopWindow FixWindow => _fix;
    internal WordsCard Card => _card;
    internal FixCard? Fix => _fix.IsVisible ? _fix.Content as FixCard : null;

    /// <summary>The box has the keyboard.</summary>
    internal bool HasTheKeyboard { get; private set; }

    /// <summary>Which window is in front, and bringing one there. The tests' desktop has no window in front.</summary>
    internal static (Func<nint> Now, Action<nint> Bring) Front { get; set; } = (Native.Foreground, Native.Activate);

    public IEnumerable<nint> Handles => _window.Handles.Concat(_fix.Handles);

    /// <summary>What belongs on the screen now; null: nothing.</summary>
    public void Show(PanelFacts? facts, PanelButtons? buttons)
    {
        _buttons = buttons ?? new PanelButtons();
        if (ReferenceEquals(facts, _facts)) return;
        _facts = facts;
        if (facts is null || facts is { ShowsEmpty: false, Texts.Count: 0 })
        {
            CloseFix();
            // No word stays behind in it.
            _card.Show(new PanelFacts([], facts?.Marks ?? true, facts?.Learns ?? true));
            _window.Show(false);
            return;
        }
        _card.Room = Math.Min(Highest, MainScreen.Now.Room.Height - 2 * FromRight) - AroundList;
        _card.Show(facts);
        if (_fixing is { } word && !facts.Texts.Any(t => t.Id == word.Id && t.CanChange && t.Words.Any(w => w.Index == word.Index))) CloseFix();
        _window.Show(true);
        _window.UpdateLayout();
        _window.Place();
    }

    /// <summary>The bar has moved to the other end of the screen.</summary>
    public void Place()
    {
        _window.Place();
        _fix.Place();
    }

    // ---- Places ----------------------------------------------------------------------------------------------------

    private Point Place(Size size)
    {
        var room = MainScreen.Now.Room;
        return Inside(_put ?? new Point(room.Width - FromRight - size.Width, FromTop), size, room);
    }

    private static Point Inside(Point at, Size size, Size room) =>
        new(Math.Clamp(at.X, 0, Math.Max(0, room.Width - size.Width)), Math.Clamp(at.Y, 0, Math.Max(0, room.Height - size.Height)));

    private Point PlaceFix(Size size) => FixPlace(size, MainScreen.Now.Room, _word, _window.OnScreen);

    /// <summary>Under the word, or above it when there is no room; beside the panel when nobody knows where the word is. It covers neither.</summary>
    internal static Point FixPlace(Size card, Size room, Rect? word, Rect panel)
    {
        if (word is { } at)
        {
            var x = Math.Clamp(at.Left - 4, 0, Math.Max(0, room.Width - card.Width));
            foreach (var y in (double[])[at.Bottom + Gap, at.Top - Gap - card.Height])
            {
                // Beside the panel, when it would be under it.
                foreach (var left in (double[])[x, panel.Left - Gap - card.Width])
                {
                    var here = new Rect(new Point(left, y), card);
                    if (here is { Left: >= 0, Top: >= 0 } && here.Right <= room.Width && here.Bottom <= room.Height && !here.IntersectsWith(panel)) return here.TopLeft;
                }
            }
        }
        var beside = panel.Left - Gap - card.Width;
        return Inside(new Point(beside >= 0 ? beside : panel.Right + Gap, panel.Top), card, room);
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        _drag = (Pointer(), _window.OnScreen.TopLeft);
        _card.Handle.CaptureMouse();
    }

    private void Drag()
    {
        if (_drag is not var (from, was)) return;
        var now = Pointer();
        // A click with a shaking hand is not a wish to move it.
        if (_put is null && (now - from).Length < 4) return;
        _put = was + (now - from);
        _window.Place();
        if (_word is null) _fix.Place();
    }

    /// <summary>In the design's pixels. The window moves with the pointer, so not from its corner.</summary>
    private static Point Pointer()
    {
        var at = Native.Pointer();
        return MainScreen.Now.FromPixels(at.X, at.Y, 0, 0).TopLeft;
    }

    // ---- What is asked ---------------------------------------------------------------------------------------------

    private void OnAsked(int id, int index, WordAct act)
    {
        switch (act)
        {
            case WordAct.Right:
                var buttons = _buttons;
                Do(() => buttons.Right(id, index));
                break;
            case WordAct.Remove:
                Change(id, index, null, misheard: false);
                break;
            default:
                OpenFix(id, index);
                break;
        }
    }

    private async void OpenFix(int id, int index)
    {
        try
        {
            var wasOpen = _fixing == (id, index);
            CloseFix();
            if (wasOpen) return; // "Fix" again: changed their mind
            var (buttons, facts) = (_buttons, _facts);
            if (facts?.Texts.FirstOrDefault(t => t.Id == id)?.Words.FirstOrDefault(w => w.Index == index) is not { } word) return;
            _fixing = (id, index);
            // The app with the word may be slow to say where it is, and then the card opens beside the panel.
            var place = Task.Run(() => buttons.Place(id, index));
            var suggestions = Task.Run(() => buttons.Suggestions(id, index));
            await Task.WhenAny(Task.WhenAll(place, suggestions), Task.Delay(TimeSpan.FromMilliseconds(700)));
            if (_fixing != (id, index)) return; // closed meanwhile
            _word = place is { IsCompletedSuccessfully: true, Result: { } at } ? MainScreen.Now.FromPixels(at.X, at.Y, at.Width, at.Height) : null;
            var card = new FixCard(WordsCard.Bare(word.Text), suggestions.IsCompletedSuccessfully ? suggestions.Result : [], facts.Learns);
            ((Theme.Card)card.Content).Shadow = null;
            card.Decided += (to, misheard) => Change(id, index, to, misheard);
            card.KeyboardAsked += TakeTheKeyboard;
            card.CloseAsked += CloseFix;
            _fix.Content = card;
            _fix.Show(true);
            _fix.UpdateLayout();
            _fix.Place();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            _failed(e);
        }
    }

    private async void Change(int id, int index, string? to, bool misheard)
    {
        try
        {
            var buttons = _buttons;
            CloseFix();
            _card.Tell(id, index, await Task.Run(() => buttons.Change(id, index, to, misheard)));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            _failed(e);
            _card.Tell(id, index, PanelAnswer.Failed);
        }
    }

    private void CloseFix()
    {
        GiveBack();
        (_fixing, _word) = (null, null);
        _fix.Show(false);
        _fix.Content = null;
    }

    // ---- The keyboard ----------------------------------------------------------------------------------------------

    private void TakeTheKeyboard()
    {
        if (HasTheKeyboard || Fix is not { } card) return;
        _gives = Front.Now();
        HasTheKeyboard = true;
        Native.MayActivate(_fix.Handle, true);
        card.Field.Focusable = true;
        Front.Bring(_fix.Handle);
        Keyboard.Focus(card.Field);
    }

    /// <summary>The window that had the keyboard before gets it back, and with it the place in its text.</summary>
    private void GiveBack()
    {
        if (!HasTheKeyboard) return;
        var to = _gives;
        LetGo();
        if (to != 0) Front.Bring(to);
    }

    /// <summary>The user went on in another window, or it is given back: the card is as before the click.</summary>
    private void LetGo()
    {
        if (!HasTheKeyboard) return;
        (HasTheKeyboard, _gives) = (false, 0);
        if (_fix.Content is FixCard card) card.Field.Focusable = false;
        Native.MayActivate(_fix.Handle, false);
    }

    private void Do(Action what) => Task.Run(() =>
    {
        try
        {
            what();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            _failed(e);
        }
    });

    public void Dispose()
    {
        CloseFix();
        _window.Close();
        _fix.Close();
    }
}
