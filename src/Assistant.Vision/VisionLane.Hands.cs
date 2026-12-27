using System.Globalization;
using Assistant.Contracts;

namespace Assistant.Vision;

/// <summary>
/// Step 6 (--gesture=all, and --gesture=hands since 21 Dec 2026): hand gestures. Thumbs up and down answer Block 9's
/// question through the voice session (a risky one wants a spoken yes); the touchpad gestures scroll, change tabs and
/// apps, show Task View or the desktop, and go back or forward. With hands.pinch_with_mouse a short pinch clicks and a
/// long pinch drags (off by default: hands at the keyboard read as pinches). The pointer is the head pointer with
/// --gesture=all, the mouse with --gesture=hands. Not held back by speech. Every gesture held long enough is a
/// vision.gesture line. Until 21 Dec --gesture=all had the pinch and the open palm's stop instead of the touchpad
/// gestures; an open hand is now the four-finger hold.
/// </summary>
public sealed partial class VisionLane
{
    private HandGestures? _hands;
    private HandSeen? _seen;
    private TouchpadGestures? _touchpad;
    private string? _lastHand;

    /// <summary>Puts an intent on Block 8 at once, not behind speech (the open palm's stop). Set by Assistant.Voice.</summary>
    public Func<Intent, string, Task<ActionResult?>>? PublishNow { get; set; }

    /// <summary>Thumbs up (true) or down on Block 9's question. Set by Assistant.Voice.</summary>
    /// <remarks>The second argument: the question it is for, by its intent id; another one open by then is not answered.</remarks>
    public Func<bool, int?, Task<GestureAnswer>>? Answer { get; set; }

    public HandGestures? Hands => _hands;

    private void StartHandGestures()
    {
        if (_engine is null || !Flag.Hands) return;
        // The pinch would click wherever the pointer is when the hands rest at the keyboard: off unless asked for.
        // An open hand is the four-finger hold, so the open palm is no stop.
        _hands = new HandGestures(_config.Hands) { PinchOn = _config.Hands.PinchWithMouse, StopOn = false };
        if (_config.Hands.SeenHoldMs > 0) _seen = new HandSeen(_config.Hands.MinScore, _config.Hands.SeenHoldMs);
        // The touchpad gestures (scroll, tabs, apps, Task View, the desktop, back, forward), at the pointer: with
        // --gesture=all the head moves it (21 Dec 2026, the user's ask: the head pointer and hand gestures together).
        // What is off also may not keep its place: the L of the zoom is close to one finger pointing.
        var config = Flag.Choices is null ? _config.Hands : _config.Hands with
        {
            Zoom = _config.Hands.Zoom && _choices.Allows(Gestures.ThumbAndFinger),
            CopyPaste = _config.Hands.CopyPaste && (_choices.Allows(Gestures.Rock) || _choices.Allows(Gestures.CallMe)),
            OneFinger = _config.Hands.OneFinger && _choices.Allows(Gestures.OneFinger),
            Wag = _config.Hands.Wag && _choices.Allows(Gestures.OneFinger),
            MuteHoldMs = _choices.Allows(Gestures.LittleFinger) ? _config.Hands.MuteHoldMs : 0,
        };
        _touchpad = new TouchpadGestures(config);
        _thumbs = new ThumbRules(_config.Hands);
    }

    // 22 Dec 2026: thumbs up and down answer a question, or change the volume when none is open (ThumbRules).
    private ThumbRules? _thumbs;
    private int _volumeBusy; // 1: a volume step is on its way (the next waits for its frame, none queue up)

    /// <summary>Each frame, before the thumb's yes or no: what this hold of the thumb is for, and the volume.</summary>
    private void Thumbs(HandObservation? hand, string label, GestureSuppressed? whyNot, long tMs)
    {
        if (_thumbs is not { } thumbs) return;
        bool? up = _touchpad?.ThumbSideways == true ? null : label switch { "Thumb_Up" => true, "Thumb_Down" => false, _ => null };
        var clear = Fingers.Pose(hand, _config.Hands.FingerUpRatio, _config.Hands.ThumbOutRatio) == FingerPose.Thumb;
        if (thumbs.Update(up, _bus?.Pending?.IntentId, whyNot, tMs, clear) is { } e) HandleTouchpad(e);
    }

    /// <summary>Whether a thumb held long enough for a yes or no is one: it was shown for the question that is open.</summary>
    private bool ThumbAnswers(HandGestureEvent e)
    {
        if (_thumbs is not { } thumbs) return true;
        switch (thumbs.Use)
        {
            case ThumbUse.Volume when _config.Hands.Volume:
                return false; // the volume says so itself
            case ThumbUse.Ignored when _bus?.Pending is not null:
                Say("Lower your thumb, then show it again to answer.", true, new LaneNews(LaneNewsKind.ThumbTooEarly));
                LogHand(e, null, GestureSuppressed.Refractory);
                return false;
            case ThumbUse.Answer:
                return true;
            default: // no question, one just gone, or hands.volume off
                LogHand(e, null, GestureSuppressed.NoQuestion);
                return false;
        }
    }

    private string? _sign;
    private long _signTMs, _handDidMs = long.MinValue / 4;

    /// <summary>
    /// The hand that is followed has just done something, or makes a sign that may become something. Otherwise it may be at rest, at the chin or on the
    /// keyboard, and the camera looks whether the other hand is there (<see cref="HandTracker"/>). A sign that leads to nothing for this long is a resting
    /// hand that only looks like one.
    /// </summary>
    private bool HandInUse(HandObservation hand, long tMs)
    {
        if (_hands?.Dragging == true || _clock.NowMs - Volatile.Read(ref _handDidMs) < 1500) return true;
        var sign = Gestures.Of(Fingers.Pose(hand, _config.Hands.FingerUpRatio, _config.Hands.ThumbOutRatio)) ?? (hand.GestureScore >= _config.Hands.MinScore ? Gestures.Of(hand.Gesture) : null);
        if (sign != _sign) (_sign, _signTMs) = (sign, tMs);
        return sign is not null && tMs - _signTMs < (_choices.Allows(sign) ? 8000 : 3000);
    }

    private void HandleHand(HandGestureEvent e)
    {
        Volatile.Write(ref _handDidMs, _clock.NowMs);
        if (e.Outcome == GestureOutcome.Suppressed)
        {
            LogHand(e, null, e.Reason);
            return;
        }
        if (IsOnlyShown(e.ActionWire))
        {
            LogHand(e, null, null);
            return;
        }
        var now = _clock.NowMs;
        _lastHand = $"{e.Gesture} ({e.ActionWire})";
        switch (e.Action)
        {
            case HandAction.Yes or HandAction.No:
                _head?.ShowLabel(e.Action == HandAction.Yes ? "Yes" : "No");
                _ = AnswerAsync(e, _thumbs?.Answers);
                return;
            case HandAction.Stop:
                _head?.ShowLabel("Stop");
                Tell(e.Gesture, "stop");
                if (PublishNow is { } now2 && GestureIntents.ForHand(e, Pointer(), null, now) is { } stop)
                    _ = PublishHandAsync(e, stop, "open palm: stop", now2);
                return;
        }
        var pointer = Pointer();
        ControlRef? target;
        if (_head is { } head && _choices.Head)
        {
            target = State.PointerOn ? head.Target : null;
            if (e.Action == HandAction.Click && GestureIntents.ClickBlocked(target, head.StillMs(now), State.PointerOn, _config.Face) is { } blocked)
            {
                LogHand(e, null, blocked);
                return;
            }
        }
        else
        {
            // --gesture=hands: the mouse points where the user put it; the control under it, if one is known.
            target = _live?.At(pointer.X, pointer.Y);
        }
        // The drop is where the pointer is, not the control it snapped to.
        var on = e.Action == HandAction.DragEnd ? null : target;
        if (Publish is not { } publish || GestureIntents.ForHand(e, pointer, on, now) is not { } intent)
        {
            if (e.Action == HandAction.DragStart) _hands?.DragFailed();
            LogHand(e, null, null);
            return;
        }
        _head?.ShowLabel(e.Action switch { HandAction.Click => "Click", HandAction.DragStart => "Drag", _ => "Drop" });
        var where = on is null ? $"at {pointer.X},{pointer.Y}" : $"on {ControlKinds.Describe(on)}";
        var line = e.Action switch
        {
            HandAction.Click => $"pinch: click {where}",
            HandAction.DragStart => $"pinch held: button down {where}; move the {(_head is null ? "mouse" : "head")} to drag, open the pinch to drop",
            _ => $"pinch opened: button up {where}",
        };
        _ = PublishHandAsync(e, intent, line, publish);
    }

    /// <summary>--gesture=hands: a touchpad gesture onto Block 8 through the voice session (in order with speech), at the mouse pointer.</summary>
    /// <summary>--gesture-window: the last touchpad gesture, as the live view shows it, and when (Environment.TickCount64).</summary>
    private (string? Text, long AtMs) _liveLast;
    private (TouchpadAction Action, int Total) _liveScroll;

    // Scroll notches go one intent at a time: those that come while one is on its way are sent together after it, so a
    // busy PC never queues up scrolls that go on after the fingers have stopped (21 Dec 2026: 1-6 s behind in a slow run).
    private readonly Lock _scrollGate = new();
    private bool _scrollBusy;
    private (TouchpadEvent Event, long AtMs)? _scrollWaiting;

    /// <summary>Notches gathered while a scroll is on its way are sent only if the last came this recently.</summary>
    private const int ScrollStaleMs = 400;

    private void HandleTouchpad(TouchpadEvent e)
    {
        Volatile.Write(ref _handDidMs, _clock.NowMs);
        var name = e.Action switch
        {
            TouchpadAction.ScrollUp => $"Scroll up {e.Amount}",
            TouchpadAction.ScrollDown => $"Scroll down {e.Amount}",
            TouchpadAction.NextTab => "Next tab (Ctrl+Tab)",
            TouchpadAction.PreviousTab => "Tab before (Ctrl+Shift+Tab)",
            TouchpadAction.NextApp => "Next app (Alt+Tab)",
            TouchpadAction.PreviousApp => "App before (Alt+Shift+Tab)",
            TouchpadAction.TaskView => "Task View (Win+Tab)",
            TouchpadAction.ShowDesktop => "The desktop (Win+D)",
            TouchpadAction.Back => "Back (Alt+Left)",
            TouchpadAction.Copy => "Copy (Ctrl+C)",
            TouchpadAction.Paste => "Paste (Ctrl+V)",
            TouchpadAction.PageTop => "Top of the page (Ctrl+Home)",
            TouchpadAction.PageEnd => "End of the page (Ctrl+End)",
            TouchpadAction.VolumeUp => "Volume up",
            TouchpadAction.VolumeDown => "Volume down",
            TouchpadAction.Mute => "Mute, or sound again",
            TouchpadAction.ZoomIn => "Zoom in",
            TouchpadAction.ZoomOut => "Zoom out",
            _ => "Forward (Alt+Right)",
        };
        // The pinch zoom only where hands.zoom_apps allows (Ctrl+wheel on a browser page zooms the whole page).
        if (e.Action is TouchpadAction.ZoomIn or TouchpadAction.ZoomOut && e.Outcome == GestureOutcome.Fired && !ZoomAllowedHere())
        {
            e = e with { Outcome = GestureOutcome.Suppressed, Reason = GestureSuppressed.NoTarget };
            if (!_zoomRefusedSaid)
            {
                _zoomRefusedSaid = true;
                _say($"Zoom works only in windows named in hands.zoom_apps ({string.Join(", ", _config.Hands.ZoomApps)}); this one is not.", false);
            }
        }
        // Scroll notches in a row add up ("Scroll down 7"), as one stroke.
        var now = Environment.TickCount64;
        var scroll = e.Action is TouchpadAction.ScrollUp or TouchpadAction.ScrollDown;
        var amount = scroll && _liveScroll.Action == e.Action && now - _liveLast.AtMs < 700 ? _liveScroll.Total + e.Amount : e.Amount;
        _liveScroll = (e.Action, amount);
        if (scroll) name = $"Scroll {(e.Action == TouchpadAction.ScrollUp ? "up" : "down")} {amount}";
        var held = e.Reason switch
        {
            GestureSuppressed.Refractory => "a return stroke, not done",
            GestureSuppressed.UserInput => "held back: keyboard or mouse just used",
            GestureSuppressed.GesturesOff => "held back: gestures are off",
            GestureSuppressed.NoTarget when e.Action is TouchpadAction.ZoomIn or TouchpadAction.ZoomOut => "not here: this window is not in hands.zoom_apps",
            _ => "held back",
        };
        _liveLast = (e.Outcome == GestureOutcome.Suppressed ? $"{name}: {held}" : name, now);
        if (e.Outcome == GestureOutcome.Suppressed)
        {
            LogTouchpad(e, null, e.Reason);
            return;
        }
        _lastHand = $"{e.Gesture} ({e.ActionWire})";
        if (IsOnlyShown(e.ActionWire) || Publish is not { } publish)
        {
            LogTouchpad(e, null, null);
            return;
        }
        if (scroll && !GoesOn(e)) return;
        if (scroll)
        {
            lock (_scrollGate)
            {
                if (_scrollBusy)
                {
                    var gathered = _scrollWaiting is { } w && w.Event.Action == e.Action ? Math.Min(w.Event.Amount + e.Amount, 10) : e.Amount;
                    _scrollWaiting = (e with { Amount = gathered }, _clock.NowMs);
                    return;
                }
                _scrollBusy = true;
            }
        }
        if (e.Action is TouchpadAction.VolumeUp or TouchpadAction.VolumeDown && Interlocked.Exchange(ref _volumeBusy, 1) == 1) return;
        SendTouchpad(e, publish);
    }

    private readonly RestingHand _resting = new();
    private ScrollEnds? _scrollEnds;
    private bool _scrollEndSaid;
    private long _lookedMs;
    private int _looking;

    /// <summary>What the window at a point looks like, coarsely; tests give their own.</summary>
    internal Func<int, int, byte[]?> LookAtWindow { get; set; } = WindowLook.At;

    /// <summary>One finger may scroll one step further: the page still moves, and it has not gone on for too long. A wag is one stroke for each step, so it ends by itself.</summary>
    private bool GoesOn(TouchpadEvent e)
    {
        if (e.Gesture == FingerWag.Id) return true;
        var ends = _scrollEnds ??= new ScrollEnds(_config.Hands.ScrollLongestMs);
        bool goesOn;
        lock (ends) goesOn = ends.Step(e.Action == TouchpadAction.ScrollUp, _clock.NowMs);
        if (goesOn)
        {
            _scrollEndSaid = false;
            LookWhetherItMoves(ends);
            return true;
        }
        if (_scrollEndSaid) return false;
        _scrollEndSaid = true;
        LogTouchpad(e, null, GestureSuppressed.NoTarget, new System.Text.Json.Nodes.JsonObject { ["scroll_ended"] = ends.Over });
        Say(ends.Over == "too long" ? "Stopped scrolling. Lower your finger, and point again to go on." : "The page doesn’t move any more.", false, new LaneNews(LaneNewsKind.Gesture) { Gesture = e.Gesture, Action = ends.Over == "too long" ? "scroll_stopped" : "scroll_end" });
        return false;
    }

    // Three times a second, and never two at once: the frames don't wait for it.
    private void LookWhetherItMoves(ScrollEnds ends)
    {
        var now = _clock.NowMs;
        if (now - _lookedMs < 330 || Interlocked.Exchange(ref _looking, 1) == 1) return;
        _lookedMs = now;
        var at = Cursor.Position() ?? (0, 0);
        void Look()
        {
            try
            {
                var picture = LookAtWindow(at.Item1, at.Item2);
                lock (ends) ends.Look(picture, now);
            }
            finally
            {
                Volatile.Write(ref _looking, 0);
            }
        }
        if (LooksAtOnce) Look();
        else ThreadPool.QueueUserWorkItem(_ => Look());
    }

    /// <summary>For tests, whose clock doesn't wait.</summary>
    internal bool LooksAtOnce { get; set; }

    private bool _zoomRefusedSaid;

    /// <summary>The window in front: its process name or title contains one of hands.zoom_apps.</summary>
    private bool ZoomAllowedHere()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == 0) return false;
        var title = new System.Text.StringBuilder(512);
        _ = GetWindowTextW(hwnd, title, title.Capacity);
        string? process = null;
        try
        {
            _ = GetWindowThreadProcessId(hwnd, out var pid);
            using var p = System.Diagnostics.Process.GetProcessById((int)pid);
            process = p.ProcessName;
        }
        catch (Exception x) when (x is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
        var allowed = PinchZoom.Allowed(_config.Hands.ZoomApps, process, title.ToString());
        if (allowed) _zoomRefusedSaid = false;
        return allowed;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int GetWindowTextW(nint hwnd, System.Text.StringBuilder text, int max);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    private void SendTouchpad(TouchpadEvent e, Func<Intent, string, Task<ActionResult?>> publish)
    {
        var at = Cursor.Position() ?? (0, 0);
        var intent = GestureIntents.ForTouchpad(e, at, _clock.NowMs);
        var line = e.Action switch
        {
            TouchpadAction.ScrollUp => $"{(e.Gesture == FingerWag.Id ? "finger wagging, fingertip up" : "pointing up")}: scroll up {e.Amount} at {at.X},{at.Y}",
            TouchpadAction.ScrollDown => $"{(e.Gesture == FingerWag.Id ? "finger wagging, fingertip down" : "pointing down")}: scroll down {e.Amount} at {at.X},{at.Y}",
            TouchpadAction.NextTab => "two fingers pointing right: next tab (Ctrl+Tab)",
            TouchpadAction.PreviousTab => "two fingers pointing left: the tab before (Ctrl+Shift+Tab)",
            TouchpadAction.NextApp => "three fingers right: next app (Alt+Tab)",
            TouchpadAction.PreviousApp => "three fingers left: the app before (Alt+Shift+Tab)",
            TouchpadAction.TaskView => "four fingers held up: Task View (Win+Tab)",
            TouchpadAction.ShowDesktop => "four fingers pointing down: the desktop (Win+D)",
            TouchpadAction.Back => "thumb pointing left: back (Alt+Left)",
            TouchpadAction.Copy => "rock sign held: copy (Ctrl+C)",
            TouchpadAction.Paste => "\"call me\" sign held: paste (Ctrl+V)",
            TouchpadAction.PageTop => "two fingers held up: the top of the page (Ctrl+Home)",
            TouchpadAction.PageEnd => "two fingers held down: the end of the page (Ctrl+End)",
            TouchpadAction.VolumeUp => $"thumb up, no question open: volume up {e.Amount}%",
            TouchpadAction.VolumeDown => $"thumb down, no question open: volume down {e.Amount}%",
            TouchpadAction.Mute => "little finger held: mute, or sound again",
            TouchpadAction.ZoomIn => $"thumb and index opened: zoom in (Ctrl+wheel) at {at.X},{at.Y}",
            TouchpadAction.ZoomOut => $"thumb and index closed: zoom out (Ctrl+wheel) at {at.X},{at.Y}",
            _ => "thumb pointing right: forward (Alt+Right)",
        };
        _ = PublishTouchpadAsync(e, intent, line, publish);
    }

    private async Task PublishTouchpadAsync(TouchpadEvent e, Intent intent, string line, Func<Intent, string, Task<ActionResult?>> publish)
    {
        ActionResult? result = null;
        try
        {
            result = await AnswerOf(publish(intent, line)).ConfigureAwait(false);
            if (result?.Status is ActionStatus.Done or ActionStatus.Already) Tell(e.Gesture, e.ActionWire);
        }
        catch (Exception x) when (x is not OutOfMemoryException)
        {
            _say($"The {e.Gesture.Replace('_', ' ')} gesture did not go through: {x.Message}", true);
        }
        LogTouchpad(e, result?.IntentId, null);
        if (e.Action is TouchpadAction.VolumeUp or TouchpadAction.VolumeDown) Interlocked.Exchange(ref _volumeBusy, 0);
        if (e.Action is not (TouchpadAction.ScrollUp or TouchpadAction.ScrollDown)) return;
        TouchpadEvent? next = null;
        lock (_scrollGate)
        {
            if (_scrollWaiting is { } w && _clock.NowMs - w.AtMs <= ScrollStaleMs) next = w.Event;
            _scrollWaiting = null;
            _scrollBusy = next is not null;
        }
        if (next is not null) SendTouchpad(next, publish);
    }

    private void LogTouchpad(TouchpadEvent e, int? intentId, GestureSuppressed? reason, System.Text.Json.Nodes.JsonObject? more = null) =>
        _log.Write(new VisionGesture
        {
            TMs = _clock.NowMs,
            Session = _log.Session,
            Gesture = e.Gesture,
            Peak = e.Distance,
            HeldMs = e.HeldMs,
            Outcome = reason is null ? GestureOutcome.Fired : GestureOutcome.Suppressed,
            Reason = reason,
            Action = e.ActionWire,
            IntentId = intentId,
        }, more);

    /// <summary>Where a hand gesture acts: the head pointer's point when it runs and is on, else the mouse cursor.</summary>
    private (int X, int Y) Pointer() => (_head is { } head && State.PointerOn ? head.Point : null) ?? Cursor.Position() ?? (0, 0);

    private async Task PublishHandAsync(HandGestureEvent e, Intent intent, string line, Func<Intent, string, Task<ActionResult?>> publish)
    {
        ActionResult? result = null;
        try
        {
            result = await AnswerOf(publish(intent, line)).ConfigureAwait(false);
            if (result?.Status == ActionStatus.Done && e.Action != HandAction.Stop) Tell(e.Gesture, e.ActionWire);
        }
        catch (Exception x) when (x is not OutOfMemoryException)
        {
            _say($"The {e.Gesture.Replace('_', ' ')} gesture did not go through: {x.Message}", true);
        }
        // A button that did not go down is not held: opening the pinch then does nothing.
        if (e.Action == HandAction.DragStart && result?.Status != ActionStatus.Done) _hands?.DragFailed();
        LogHand(e, result?.IntentId, null);
    }

    private async Task AnswerAsync(HandGestureEvent e, int? question)
    {
        if (Answer is not { } answer) return;
        GestureSuppressed? reason = null;
        try
        {
            reason = await answer(e.Action == HandAction.Yes, question).ConfigureAwait(false) switch
            {
                GestureAnswer.NoQuestion => GestureSuppressed.NoQuestion,
                GestureAnswer.Risky => GestureSuppressed.RiskyQuestion,
                _ => null,
            };
            if (reason != GestureSuppressed.NoQuestion) Tell(e.Gesture, reason == GestureSuppressed.RiskyQuestion ? "not_enough" : e.ActionWire);
        }
        catch (Exception x) when (x is not OutOfMemoryException)
        {
            _say($"The {e.Gesture.Replace('_', ' ')} gesture did not go through: {x.Message}", true);
        }
        LogHand(e, null, reason);
    }

    /// <summary>
    /// The camera closing or the app ending while a pinch holds the button: let go of it (never leave a button down).
    /// Assistant.Voice calls it before the voice session ends.
    /// </summary>
    public async Task ReleaseHeldButtonAsync()
    {
        if (_hands is not { Dragging: true } hands || Publish is not { } publish) return;
        hands.DragEnded();
        var up = GestureIntents.ForHand(new HandGestureEvent("pinch", HandAction.DragEnd, GestureOutcome.Fired, null, 0, 0, 0.95), Pointer(), null, _clock.NowMs)!;
        try
        {
            await publish(up, "ending: button up").WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (Exception x) when (x is TimeoutException or InvalidOperationException or ObjectDisposedException)
        {
            // Ending anyway.
        }
    }

    private void LogHand(HandGestureEvent e, int? intentId, GestureSuppressed? reason) =>
        _log.Write(new VisionGesture
        {
            TMs = _clock.NowMs,
            Session = _log.Session,
            Gesture = e.Gesture,
            Peak = e.Peak,
            HeldMs = e.HeldMs,
            Outcome = reason is null ? GestureOutcome.Fired : GestureOutcome.Suppressed,
            Reason = reason,
            Action = e.ActionWire,
            IntentId = intentId,
        });

    /// <summary>The console's hand gesture line.</summary>
    private string? HandStatusLine()
    {
        if (_hands is not { } hands) return null;
        var now = hands.Pinch is { } pinch ? string.Create(CultureInfo.InvariantCulture, $"; now {(hands.Label.Length > 0 ? hands.Label : "no gesture")}, pinch {pinch:0.00}") : "";
        var pad = _touchpad is { } t ? $"; fingers: {t.Seen.ToString().ToLowerInvariant()}{(t.Engaged != FingerPose.None ? " (engaged)" : "")}" : "";
        return $"  Hand gestures: {(State.GesturesOn ? "on" : "off")}{now}{pad}{(hands.Dragging ? ", dragging" : "")}" +
            (_lastHand is { } last ? $"; last fired: {last}." : ".");
    }
}
