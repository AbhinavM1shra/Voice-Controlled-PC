using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Threading;
using Assistant.Theme;
using VoicePc;
using VoicePc.Feedback;
using VoicePc.Routing;
using VoicePc.Speech;
using BarState = VoicePc.Feedback.BarState;

namespace Assistant.Bar;

/// <summary>
/// Joins the parts of the bar, on its thread: what happens goes into the partner's <see cref="FeedbackModel"/>, its state and our own facts become a
/// <see cref="BarLook"/>, and its sounds and words for screen readers are given. What is pressed goes to the engine or the app, on another thread.
/// </summary>
internal sealed class BarControl
{
    /// <summary>From the top of the screen, or from the taskbar.</summary>
    internal const double FromEdge = 12;


    private readonly StatusBar _bar;
    private readonly Func<bool> _isCurrent;
    private readonly ResourceDictionary _look = new();
    private readonly ThemeManager _colors;
    private readonly OnTopWindow _window;
    private readonly BarView _view = new();
    private readonly SpeakerWindow _speaker;
    private readonly BarCards _cards;
    private readonly WordsPanel _words;
    private readonly Marks _marks;
    private readonly OnTopWindow _camera;
    private readonly CameraLight _light = new();
    private readonly OnTopWindow _gesture;
    private readonly GestureMessage _message = new();
    private GestureDid? _did;
    private SmallNote? _note;
    private TimeSpan _didUntil;
    private OpenList _open;
    private readonly Sounds _sounds = new();
    private readonly DispatcherTimer _tick;
    private readonly DispatcherTimer _wave;
    private FeedbackModel _model = new();
    private BarButtons? _buttons;
    private readonly BarMemory _memory = new();
    private BarWishes _wishes = new();
    private HintView? _hint;
    private double _loud;
    private bool _over;
    private bool _closed;

    public BarControl(StatusBar bar, Func<bool> isCurrent)
    {
        (_bar, _isCurrent) = (bar, isCurrent);
        _look.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Assistant.Theme;component/Theme.xaml", UriKind.Absolute) });
        _look.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Assistant.Theme;component/Controls/OurWindow.xaml", UriKind.Absolute) });
        _colors = new ThemeManager(_look) { Appearance = bar.Wishes.Appearance };
        _colors.FollowWindows();
        _view.Pressed += OnPressed;
        _window = new OnTopWindow(bar.Wishes.AppName, _look, "Shadow.Bar", 32) { Content = _view, Where = Place };
        _window.MouseEnter += (_, _) => Over(true);
        _window.MouseLeave += (_, _) => Over(false);
        // It is always there, so that a screen reader hears it also while the bar is hidden.
        _speaker = new SpeakerWindow(bar.Wishes.AppName, _look);
        _speaker.Show();
        _tick = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) =>
        {
            var now = MonoClock.Now;
            if ((_did is not null || _note is not null) && now >= _didUntil) ShowGesture(null);
            var asked = Facts.Question;
            var changed = _model.Tick(now) | _memory.Tick(now);
            // His sentence goes with our card, and not a moment later.
            if (asked is not null && Facts.Question is null) _model.DismissQuestion();
            if (changed) Render();
        }, Dispatcher.CurrentDispatcher);
        _wave = new DispatcherTimer(DispatcherPriority.Render, Dispatcher.CurrentDispatcher) { Interval = TimeSpan.FromMilliseconds(50) };
        _wave.Tick += (_, _) => Wave();
        // On the screen for as long as the camera runs, whatever else is hidden.
        _camera = new OnTopWindow($"{bar.Wishes.AppName}: camera", _look) { Content = _light, Where = size => new Point(MainScreen.Now.Room.Width - 44 - size.Width, 32) };
        _light.OffAsked += () =>
        {
            if (_buttons is { } buttons) Do(buttons.CameraOff);
        };
        _gesture = new OnTopWindow($"{bar.Wishes.AppName}: gesture", _look, "Shadow.Popover", 22, clicksGoThrough: true) { Content = _message, Where = PlaceMessage };
        _cards = new BarCards(bar.Wishes.AppName, _look, () => CardSpot.BarAt(MainScreen.Now.Room, _wishes.AtBottom), () => _wishes.AtBottom, () => _wishes.KeepFree);
        _words = new WordsPanel(bar.Wishes.AppName, _look, bar.OnButtonFailed);
        _marks = new Marks(_look);
        _cards.Answered += OnAnswered;
        _cards.AskAgain += OnAskAgain;
        _cards.Pressed += OnCardPressed;
        _cards.ListClosed += () => Open(OpenList.None);
        _memory.Change(f => f with { Lines = bar.Lines });
        foreach (var one in bar.Lasting()) Take(one);
    }

    internal BarView View => _view;

    internal OnTopWindow Window => _window;

    /// <summary>All windows it has on the screen.</summary>
    internal IReadOnlyList<Window> Windows => [_window, _speaker, _cards.Window, _camera, _gesture, _words.Window, _words.FixWindow, _marks.Window, .. _cards.Outlines.Windows];

    internal BarCards Cards => _cards;

    internal WordsPanel Words => _words;

    internal Marks Marks => _marks;

    internal ThemeManager Colors => _colors;

    internal BarState State => _model.Snapshot(MonoClock.Now);

    internal BarFacts Facts => _memory.Now;

    /// <summary>Takes in what is new, and shows it.</summary>
    public void Drain()
    {
        if (_closed || !_isCurrent()) return;
        var wishes = _bar.Wishes;
        if (wishes != _wishes) Use(wishes);
        var more = false;
        foreach (var one in _bar.News())
        {
            Take(one);
            more |= one is not (InputLevel or WordMarks);
        }
        if (more || _view.Look is null) Render();
    }

    /// <summary>Everything goes from the screen, and the thread ends.</summary>
    public void Close()
    {
        if (_closed) return;
        _closed = true;
        _tick.Stop();
        _wave.Stop();
        _colors.Dispose();
        _cards.Dispose();
        _words.Dispose();
        _marks.Dispose();
        _camera.Close();
        _gesture.Close();
        _window.Close();
        _speaker.Close();
        _sounds.Dispose();
        Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
    }

    /// <summary>From another thread, when this one hangs: nothing of it is seen any more.</summary>
    public void Vanish()
    {
        foreach (var window in _handles) Native.Vanish(window);
    }

    private volatile nint[] _handles = [];

    /// <summary>In the middle of the main screen, at the top or above the taskbar.</summary>
    private Point Place(Size size)
    {
        var room = MainScreen.Now.Room;
        return new Point((room.Width - size.Width) / 2, _wishes.AtBottom ? room.Height - FromEdge - size.Height : FromEdge);
    }

    /// <summary>Low on the screen, above a bar that is at the bottom; or next to the place that it is about.</summary>
    private Point PlaceMessage(Size size)
    {
        var room = MainScreen.Now.Room;
        if (_note?.At is { } place)
        {
            const double free = 28; // below the pointer and the ring around it
            var at = MainScreen.Now.FromPixels(place.X, place.Y, 0, 0);
            // On another screen it stays where it always is.
            if (new Rect(room).Contains(at))
            {
                var y = at.Y + free + size.Height + FromEdge <= room.Height ? at.Y + free : at.Y - free - size.Height;
                return new Point(Math.Clamp(at.X - size.Width / 2, FromEdge, Math.Max(FromEdge, room.Width - FromEdge - size.Width)), Math.Max(FromEdge, y));
            }
        }
        return new Point((room.Width - size.Width) / 2, room.Height - FromEdge - CardSpot.Bar.Height - 2 * FromEdge - size.Height);
    }

    /// <summary>A gesture did something; null: that was a second ago.</summary>
    private void ShowGesture(GestureDid? did)
    {
        (_did, _note) = (did, null);
        // The app that came in front and the new volume are only known a moment later.
        var words = did is null ? null : GestureWords.Of(did, Facts.App.Length > 0 && _frontSince >= did.Time ? Facts.App : "", Facts.News is Did { Kind: DidKind.Volume } set && set.Time >= did.Time - TimeSpan.FromSeconds(1) ? set.Words : "");
        if (words is null)
        {
            _gesture.Show(false);
            return;
        }
        ShowMessage(words);
    }

    private void ShowMessage(GestureWords words)
    {
        _message.Show(words);
        _gesture.Show(true);
        _gesture.UpdateLayout();
        _gesture.Place();
    }

    private TimeSpan _frontSince = TimeSpan.MaxValue;

    private void Use(BarWishes wishes)
    {
        var moves = wishes.AtBottom != _wishes.AtBottom || wishes.KeepFree != _wishes.KeepFree;
        _wishes = wishes;
        if (_colors.Appearance != wishes.Appearance) _colors.Appearance = wishes.Appearance;
        _memory.Change(f => f with { AppName = wishes.AppName, Phase = wishes.Phase, Why = wishes.Why, PausedByHand = wishes.PausedByHand, WaitsFor = wishes.WaitsFor });
        Render();
        _window.Show(wishes.IsShown);
        if (moves) _window.Place();
        if (!wishes.IsShown)
        {
            Over(false);
            Open(OpenList.None);
        }
        ShowCards();
        _words.Show(wishes.Words, wishes.WordButtons);
        KnowHandles();
        if (moves) _cards.Place();
        if (moves) _gesture.Place();
        Move();
    }

    private void Take(object one)
    {
        switch (one)
        {
            case StatusBar.Connected { Buttons: var buttons }:
                // What was heard stays; what the last engine was doing is over.
                _buttons = buttons;
                _memory.Restart();
                _memory.Change(f => f with { TalkKey = buttons?.TalkKey ?? f.TalkKey });
                _model = new FeedbackModel(new FeedbackOptions { TalkKeyName = Facts.TalkKey }, RecognitionMode.Command, buttons?.FollowsFocus ?? false);
                break;
            case StatusBar.Forgotten:
                _memory.Change(f => f with { Lines = [] });
                break;
            case WordMarks marks:
                _marks.Show(marks);
                KnowHandles();
                break;
            case SpeechEvent e:
                if (e is CommandRoute { Match.Id: CommandIds.WhatCanISay }) _open = OpenList.Help;
                if (e is Did { Kind: DidKind.Stopped }) _open = OpenList.None;
                var now = MonoClock.Now;
                var hint = _hint;
                foreach (var cue in _model.Apply(e, now)) Give(cue);
                var state = _model.Snapshot(now);
                _hint = state.Hint;
                _memory.Apply(e, now, newHint: state is { Problem: null, Hint: not null } && (e is VoicePc.Execution.UserNotice || state.Hint != hint));
                if (e is InputLevel) _loud = state.Level;
                if (e is InFront front) _frontSince = front.Time;
                if (e is GestureDid gesture)
                {
                    _didUntil = now + TimeSpan.FromSeconds(1.1);
                    ShowGesture(gesture);
                }
                else if (e is SmallNote note)
                {
                    _didUntil = now + TimeSpan.FromSeconds(3);
                    (_did, _note) = (null, note);
                    ShowMessage(GestureWords.Of(note));
                    // The other one comes with a line for the bar, which is read aloud already.
                    if (note.Kind is SmallNoteKind.GestureIsOff or SmallNoteKind.GestureHeld or SmallNoteKind.PointerStuck) _speaker.Say(GestureWords.Of(note).Text, false);
                }
                else if (_did is { } shown && e is InFront or Did) ShowGesture(shown);
                break;
        }
    }

    private void Give(FeedbackCue cue)
    {
        // Never into what the user is just saying.
        if (cue.Earcon != Earcon.None && _wishes.Sounds && !_model.Hearing && _buttons?.PlaysSound(_sounds.LengthOf(cue.Earcon)) != false) _sounds.Start(cue.Earcon);
        if (cue.Announcement is { Length: > 0 } words) _speaker.Say(words, cue.Important);
    }

    private void Render()
    {
        if (_closed) return;
        var state = State;
        _bar.Lines = Facts.Lines;
        _memory.Change(f => f with { HelpIsOpen = _open == OpenList.Help });
        _view.Show(BarTable.Look(state, Facts, _over));
        _view.ShowTools(_over, canHelp: _buttons?.Help is not null);
        ShowCards();
        _view.ShowMode(_buttons is null ? null : "Click to change between commands and dictation");
        if (_view.Look is { HasLevel: true } != _wave.IsEnabled) Move();
    }

    // The sound level moves only while it listens and is seen.
    private void Move()
    {
        var moves = _view.Look is { HasLevel: true } && _wishes.IsShown;
        if (moves == _wave.IsEnabled) return;
        if (moves) _wave.Start();
        else _wave.Stop();
        _shownLoud = 0;
        Wave();
    }

    private double _shownLoud;

    private void Wave()
    {
        // Quick up and slow down, as in a tape recorder. Without animations it follows the voice in steps.
        _shownLoud = BarView.Moves() && _loud < _shownLoud ? Math.Max(_loud, _shownLoud - 0.08) : _loud;
        _view.ShowLevel(Math.Sqrt(_shownLoud));
    }

    private void Over(bool on)
    {
        if (_over == on) return;
        _over = on;
        Render();
    }

    private void OnPressed(BarPress what)
    {
        switch (what)
        {
            case BarPress.Microphone when _buttons is { } buttons:
                Do(State.Mode == RecognitionMode.Sleep ? () => buttons.Mode(ControlAction.Wake) : buttons.HandsFree);
                break;
            case BarPress.Mode when _buttons is { } buttons:
                var next = _model.Mode switch
                {
                    RecognitionMode.Sleep => ControlAction.Wake,
                    RecognitionMode.Spelling => ControlAction.AutoMode,
                    _ when _model.Policy == ModePolicy.Auto => ControlAction.CommandMode,
                    RecognitionMode.Command => ControlAction.DictationMode,
                    _ => ControlAction.AutoMode,
                };
                Do(() => buttons.Mode(next));
                break;
            case BarPress.Button when _view.Look?.Button is { Does: var act }:
                if (act == BarAct.Stop && _buttons is { } running) Do(running.Stop);
                else if (act == BarAct.Undo && _buttons is { } typed) Do(typed.Undo);
                else _bar.OnPressed(act);
                // What was told has its answer.
                if (Facts.News is AppNote)
                {
                    _memory.Change(f => f with { News = null });
                    Render();
                }
                break;
            case BarPress.Help:
                Open(_open == OpenList.Help ? OpenList.None : OpenList.Help);
                break;
            case BarPress.History:
                Open(_open == OpenList.Heard ? OpenList.None : OpenList.Heard);
                break;
            case BarPress.Close:
                _bar.Change(w => w with { IsShown = false });
                _bar.OnHidden();
                break;
        }
    }

    private void Open(OpenList list)
    {
        if (_open == list) return;
        _open = list;
        Render();
    }

    private void ShowCards()
    {
        if (_closed) return;
        var help = _buttons?.Help;
        _cards.Show(Facts, _open, _model.Mode, help is null ? null : () => help(_model.Mode), _wishes.IsShown);
        if (Facts.Camera is not { IsOn: true }) _light.Close();
        _camera.Show(Facts.Camera is { IsOn: true });
        KnowHandles();
    }

    private void KnowHandles() => _handles = [.. _window.Handles, .. _cards.Handles, .. _camera.Handles, .. _gesture.Handles, .. _words.Handles, _marks.Handle];

    // The card goes at once, and the engine finds out whether the question still waits.
    private void OnAnswered(int question, CardAnswer answer)
    {
        _memory.Change(f => f with { Question = null });
        _model.DismissQuestion();
        Render();
        if (_buttons is not { } buttons) return;
        Do(answer == CardAnswer.TypeIt ? () => buttons.TypeIt(question) : () => buttons.Answer(question, answer == CardAnswer.Yes));
    }

    private void OnAskAgain(int question, bool again)
    {
        _memory.Change(f => f with { InVain = null });
        Render();
        if (again && _buttons is { } buttons) Do(() => buttons.AskAgain(question));
    }

    private void OnCardPressed(BarAct act)
    {
        _memory.Change(f => f with { MicrophoneGone = null });
        Render();
        _bar.OnPressed(act);
    }

    private void Do(Action what) => Task.Run(() =>
    {
        try
        {
            what();
        }
        catch (Exception e)
        {
            _bar.OnButtonFailed(e);
        }
    });
}

/// <summary>
/// Speaks to screen readers for the bar. It is a window of one pixel that nobody sees and every click goes through: a screen reader hears nothing from
/// a window that is hidden, and the bar can be.
/// </summary>
internal sealed class SpeakerWindow : Window
{
    /// <summary>The tests put something else here, to hear it.</summary>
    internal static Action<UIElement, string, bool> Announce { get; set; } = (from, words, important) =>
    {
        try
        {
            UIElementAutomationPeer.CreatePeerForElement(from)?.RaiseNotificationEvent(AutomationNotificationKind.Other,
                important ? AutomationNotificationProcessing.ImportantMostRecent : AutomationNotificationProcessing.MostRecent, words, "Assistant.Bar");
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // Nobody listens, or no longer.
        }
    };

    public SpeakerWindow(string appName, ResourceDictionary look)
    {
        Title = $"{appName}: messages";
        Resources = look;
        (WindowStyle, ResizeMode, AllowsTransparency, Background) = (WindowStyle.None, ResizeMode.NoResize, true, System.Windows.Media.Brushes.Transparent);
        (ShowActivated, ShowInTaskbar, Focusable, IsHitTestVisible) = (false, false, false, false);
        (Left, Top, Width, Height) = (0, 0, 1, 1);
        SourceInitialized += (_, _) => Native.NeverActivate(new System.Windows.Interop.WindowInteropHelper(this).Handle, clicksGoThrough: true);
    }

    public void Say(string words, bool important) => Announce(this, words, important);
}
