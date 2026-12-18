using Assistant.Contracts;

namespace Assistant.Vision;

/// <summary>
/// Step 6 (--gesture=all): hand gestures. Open palm is stop, straight onto Block 8; thumbs up and down answer Block
/// 9's question through the voice session (a risky one wants a spoken yes); a short pinch clicks; a long pinch
/// holds the left button down while the head moves the pointer, and opening it lets go. Not held back by speech;
/// they need a hand in the frame and a face. Every gesture held long enough is a vision.gesture line.
/// </summary>
public sealed partial class VisionLane
{
    private HandGestures? _hands;
    private string? _lastHand;

    /// <summary>Puts an intent on Block 8 at once, not behind speech (the open palm's stop). Set by Assistant.Voice.</summary>
    public Func<Intent, string, Task<ActionResult?>>? PublishNow { get; set; }

    /// <summary>Thumbs up (true) or down on Block 9's question. Set by Assistant.Voice.</summary>
    public Func<bool, Task<GestureAnswer>>? Answer { get; set; }

    public HandGestures? Hands => _hands;

    private void StartHandGestures()
    {
        if (_engine is null || Flag.Mode != GestureMode.All) return;
        _hands = new HandGestures(_config.Hands);
        _engine.Observed += OnHandFrame;
    }

    private void OnHandFrame(FrameResult result)
    {
        if (_hands is not { } hands || _head is not { } head) return;
        if (_gestureCalibration is not null || head.Calibrating) return;
        var whyNot = HandGestures.WhyNot(State.GesturesOn, result.Face is not null);
        foreach (var e in hands.Update(result.Hand, whyNot, result.FrameTMs)) HandleHand(e, head);
    }

    private void HandleHand(HandGestureEvent e, HeadPointerDriver head)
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
                head.ShowLabel(e.Action == HandAction.Yes ? "Yes" : "No");
                _ = AnswerAsync(e);
                return;
            case HandAction.Stop:
                head.ShowLabel("Stop");
                if (PublishNow is { } now2 && GestureIntents.ForHand(e, Pointer(head), null, now) is { } stop)
                    _ = PublishHandAsync(e, stop, "open palm: stop", now2);
                return;
        }
        var target = State.PointerOn ? head.Target : null;
        if (e.Action == HandAction.Click && GestureIntents.ClickBlocked(target, head.StillMs(now), State.PointerOn, _config.Face) is { } blocked)
        {
            LogHand(e, null, blocked);
            return;
        }
        var pointer = Pointer(head);
        // The drop is where the pointer is, not the control it snapped to.
        var on = e.Action == HandAction.DragEnd ? null : target;
        if (Publish is not { } publish || GestureIntents.ForHand(e, pointer, on, now) is not { } intent)
        {
            if (e.Action == HandAction.DragStart) _hands?.DragFailed();
            LogHand(e, null, null);
            return;
        }
        head.ShowLabel(e.Action switch { HandAction.Click => "Click", HandAction.DragStart => "Drag", _ => "Drop" });
        var where = on is null ? $"at {pointer.X},{pointer.Y}" : $"on {ControlKinds.Describe(on)}";
        var line = e.Action switch
        {
            HandAction.Click => $"pinch: click {where}",
            HandAction.DragStart => $"pinch held: button down {where}; move the head to drag, open the pinch to drop",
            _ => $"pinch opened: button up {where}",
        };
        _ = PublishHandAsync(e, intent, line, publish);
    }

    private (int X, int Y) Pointer(HeadPointerDriver head) => (State.PointerOn ? head.Point : null) ?? Cursor.Position() ?? (0, 0);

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
        if (_hands is not { Dragging: true } hands || Publish is not { } publish || _head is not { } head) return;
        hands.DragEnded();
        var up = GestureIntents.ForHand(new HandGestureEvent("pinch", HandAction.DragEnd, GestureOutcome.Fired, null, 0, 0, 0.95), Pointer(head), null, _clock.NowMs)!;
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
        return $"  Hand gestures: {(State.GesturesOn ? "on" : "off")}{now}{(hands.Dragging ? ", dragging" : "")}" +
            (_lastHand is { } last ? $"; last fired: {last}." : ".");
    }
}
