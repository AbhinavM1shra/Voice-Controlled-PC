using Assistant.Contracts;

namespace Assistant.Vision;

/// <summary>
/// Step 6 (--gesture=all, and --gesture=hands since 21 Dec 2026): hand gestures. Open palm is stop, straight onto
/// Block 8; thumbs up and down answer Block 9's question through the voice session (a risky one wants a spoken yes);
/// a short pinch clicks; a long pinch holds the left button down while the pointer moves, and opening it lets go.
/// The pointer is the head pointer with --gesture=all, the mouse with --gesture=hands (the control under it is the
/// target, so Block 9 still asks about a Send button). Not held back by speech; they need a hand in the frame and a
/// face. Every gesture held long enough is a vision.gesture line.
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
    public Func<bool, Task<GestureAnswer>>? Answer { get; set; }

    public HandGestures? Hands => _hands;

    private void StartHandGestures()
    {
        if (_engine is null || !Flag.Hands) return;
        // --gesture=hands: the pinch would click wherever the mouse is; off until the engage guards are in.
        _hands = new HandGestures(_config.Hands) { PinchOn = Flag.Head || _config.Hands.PinchWithMouse };
        if (!Flag.Head && _config.Hands.SeenHoldMs > 0) _seen = new HandSeen(_config.Hands.MinScore, _config.Hands.SeenHoldMs);
        // --gesture=hands: two-finger scroll and three-finger swipes, at the mouse pointer.
        if (!Flag.Head) _touchpad = new TouchpadGestures(_config.Hands);
    }

    private void HandleHand(HandGestureEvent e)
    {
        if (e.Outcome == GestureOutcome.Suppressed)
        {
            LogHand(e, null, e.Reason);
            return;
        }
        var now = _clock.NowMs;
        _lastHand = $"{e.Gesture} ({e.ActionWire})";
        switch (e.Action)
        {
            case HandAction.Yes or HandAction.No:
                _head?.ShowLabel(e.Action == HandAction.Yes ? "Yes" : "No");
                _ = AnswerAsync(e);
                return;
            case HandAction.Stop:
                _head?.ShowLabel("Stop");
                if (PublishNow is { } now2 && GestureIntents.ForHand(e, Pointer(), null, now) is { } stop)
                    _ = PublishHandAsync(e, stop, "open palm: stop", now2);
                return;
        }
        var pointer = Pointer();
        ControlRef? target;
        if (_head is { } head)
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

    private void HandleTouchpad(TouchpadEvent e)
    {
        var name = e.Action switch
        {
            TouchpadAction.ScrollUp => $"Scroll up {e.Amount}",
            TouchpadAction.ScrollDown => $"Scroll down {e.Amount}",
            TouchpadAction.NextApp => "Next app (Alt+Tab)",
            TouchpadAction.PreviousApp => "Previous app (Alt+Shift+Tab)",
            TouchpadAction.TaskView => "Task View (Win+Tab)",
            _ => "The desktop (Win+D)",
        };
        // Scroll notches in a row add up ("Scroll down 7"), as one stroke.
        var now = Environment.TickCount64;
        var amount = e.Action is TouchpadAction.ScrollUp or TouchpadAction.ScrollDown && _liveScroll.Action == e.Action && now - _liveLast.AtMs < 700
            ? _liveScroll.Total + e.Amount : e.Amount;
        _liveScroll = (e.Action, amount);
        if (e.Action is TouchpadAction.ScrollUp or TouchpadAction.ScrollDown) name = $"Scroll {(e.Action == TouchpadAction.ScrollUp ? "up" : "down")} {amount}";
        _liveLast = (e.Outcome == GestureOutcome.Suppressed ? $"{name}: held back" : name, now);
        if (e.Outcome == GestureOutcome.Suppressed)
        {
            LogTouchpad(e, null, e.Reason);
            return;
        }
        var at = Cursor.Position() ?? (0, 0);
        var intent = GestureIntents.ForTouchpad(e, at, _clock.NowMs);
        var line = e.Action switch
        {
            TouchpadAction.ScrollUp or TouchpadAction.ScrollDown =>
                $"two fingers: scroll {(e.Action == TouchpadAction.ScrollUp ? "up" : "down")} {e.Amount} at {at.X},{at.Y}",
            TouchpadAction.NextApp => "three fingers right: next app (Alt+Tab)",
            TouchpadAction.PreviousApp => "three fingers left: previous app (Alt+Shift+Tab)",
            TouchpadAction.TaskView => "three fingers up: Task View (Win+Tab)",
            _ => "three fingers down: the desktop (Win+D)",
        };
        _lastHand = $"{e.Gesture} ({e.ActionWire})";
        if (Publish is not { } publish)
        {
            LogTouchpad(e, null, null);
            return;
        }
        _ = PublishTouchpadAsync(e, intent, line, publish);
    }

    private async Task PublishTouchpadAsync(TouchpadEvent e, Intent intent, string line, Func<Intent, string, Task<ActionResult?>> publish)
    {
        ActionResult? result = null;
        try
        {
            result = await publish(intent, line).ConfigureAwait(false);
        }
        catch (Exception x) when (x is not OutOfMemoryException)
        {
            _say($"The {e.Gesture.Replace('_', ' ')} gesture did not go through: {x.Message}", true);
        }
        LogTouchpad(e, result?.IntentId, null);
    }

    private void LogTouchpad(TouchpadEvent e, int? intentId, GestureSuppressed? reason) =>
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
        });

    /// <summary>Where a hand gesture acts: the head pointer's point when it runs and is on, else the mouse cursor.</summary>
    private (int X, int Y) Pointer() => (_head is { } head && State.PointerOn ? head.Point : null) ?? Cursor.Position() ?? (0, 0);

    private async Task PublishHandAsync(HandGestureEvent e, Intent intent, string line, Func<Intent, string, Task<ActionResult?>> publish)
    {
        ActionResult? result = null;
        try
        {
            result = await publish(intent, line).ConfigureAwait(false);
        }
        catch (Exception x) when (x is not OutOfMemoryException)
        {
            _say($"The {e.Gesture.Replace('_', ' ')} gesture did not go through: {x.Message}", true);
        }
        // A button that did not go down is not held: opening the pinch then does nothing.
        if (e.Action == HandAction.DragStart && result?.Status != ActionStatus.Done) _hands?.DragFailed();
        LogHand(e, result?.IntentId, null);
    }

    private async Task AnswerAsync(HandGestureEvent e)
    {
        if (Answer is not { } answer) return;
        GestureSuppressed? reason = null;
        try
        {
            reason = await answer(e.Action == HandAction.Yes).ConfigureAwait(false) switch
            {
                GestureAnswer.NoQuestion => GestureSuppressed.NoQuestion,
                GestureAnswer.Risky => GestureSuppressed.RiskyQuestion,
                _ => null,
            };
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
        var now = hands.Pinch is { } pinch ? $"; now {(hands.Label.Length > 0 ? hands.Label : "no gesture")}, pinch {pinch:0.00}" : "";
        var pad = _touchpad is { } t ? $"; fingers: {t.Seen.ToString().ToLowerInvariant()}{(t.Engaged != FingerPose.None ? " (engaged)" : "")}" : "";
        return $"  Hand gestures: {(State.GesturesOn ? "on" : "off")}{now}{pad}{(hands.Dragging ? ", dragging" : "")}" +
            (_lastHand is { } last ? $"; last fired: {last}." : ".");
    }
}
