using Assistant.Contracts;

namespace Assistant.Vision;

/// <summary>What a hand gesture does (Step 6, --gesture=all).</summary>
public enum HandAction
{
    /// <summary>Open palm: stop (Block 10's stop, at once).</summary>
    Stop,
    /// <summary>Thumbs up: yes to Block 9's question (not a risky one: those want a spoken yes).</summary>
    Yes,
    /// <summary>Thumbs down: no to Block 9's question.</summary>
    No,
    /// <summary>A short pinch: a click.</summary>
    Click,
    /// <summary>A long pinch: the mouse button down; the head drags.</summary>
    DragStart,
    /// <summary>The pinch opened (or the hand left) while dragging: the button up.</summary>
    DragEnd,
}

/// <summary>What a thumbs up or down did to Block 9's question.</summary>
public enum GestureAnswer
{
    Answered,
    /// <summary>No question was waiting.</summary>
    NoQuestion,
    /// <summary>A thumbs up on a risky question (a risky control, risky keys, closing a window): it wants a spoken yes.</summary>
    Risky,
}

/// <summary>A hand gesture held long enough: it fired, or why not.</summary>
/// <param name="Peak">The classifier's highest score while held (pinch: 1 minus the smallest pinch over pinch_enter, at least 0).</param>
public sealed record HandGestureEvent(string Gesture, HandAction Action, GestureOutcome Outcome, GestureSuppressed? Reason, double Peak, int HeldMs, double Confidence)
{
    public string ActionWire => Action switch
    {
        HandAction.Stop => "stop",
        HandAction.Yes => "yes",
        HandAction.No => "no",
        HandAction.Click => "click",
        HandAction.DragStart => "drag_start",
        _ => "drag_end",
    };
}

/// <summary>
/// The hand gestures (Step 6): open palm, thumbs up and thumbs down from the gesture classifier (score at least
/// hands.min_score, held hands.hold_ms), and the pinch (thumb tip to index tip under hands.pinch_enter of the hand's
/// size, open again above pinch_exit): released after pinch_click_ms a click, held to pinch_drag_ms the mouse button
/// down until it opens. Not held back by speech; they need a hand in the frame and a face. A hand gone for more than
/// <see cref="MissingFrames"/> frames ends a hold (said as no_hand when it was half done) and lets go of a drag.
/// </summary>
public sealed class HandGestures(HandsConfig config)
{
    /// <summary>Frames in a row without the hand that a hold survives (the detector blinks).</summary>
    public const int MissingFrames = 2;

    public static readonly IReadOnlyDictionary<string, (string Id, HandAction Action)> Labels = new Dictionary<string, (string, HandAction)>(StringComparer.Ordinal)
    {
        ["Open_Palm"] = ("open_palm", HandAction.Stop),
        ["Thumb_Up"] = ("thumbs_up", HandAction.Yes),
        ["Thumb_Down"] = ("thumbs_down", HandAction.No),
    };

    private string? _holding; // classifier label being held
    private long _holdSinceMs;
    private double _holdPeak;
    private bool _holdDone;
    private int _missing;
    private long _lastFireMs = long.MinValue / 4;
    private long _pinchSinceMs = -1;
    private double _pinchLeast = double.MaxValue;

    /// <summary>The mouse button is down for a pinch drag.</summary>
    public bool Dragging { get; private set; }

    /// <summary>The pinch clicks and drags (false: --gesture=hands without hands.pinch_with_mouse; a pinch is then nothing).</summary>
    public bool PinchOn { get; init; } = true;

    /// <summary>
    /// The open palm stops (false: --gesture=hands, where an open hand is the four-finger swipe pose; held still before
    /// a swipe it would stop whatever runs).
    /// </summary>
    public bool StopOn { get; init; } = true;

    /// <summary>The pinch ratio last frame (null: no hand), for the console.</summary>
    public double? Pinch { get; private set; }

    /// <summary>The classifier's label last frame ("" none), for the console.</summary>
    public string Label { get; private set; } = "";

    /// <summary>The drag was let go elsewhere (its button-up made, or it failed): no drag_end is due.</summary>
    public void DragEnded() => Dragging = false;

    /// <summary>A drag start that did not go through: the pinch no longer holds the button.</summary>
    public void DragFailed() => Dragging = false;

    /// <summary>A confidence from 0.85 at hands.min_score to 1.0 at a score of 1.</summary>
    public double Confidence(double score) =>
        0.85 + 0.15 * Math.Clamp((score - config.MinScore) / Math.Max(1e-6, 1 - config.MinScore), 0, 1);

    /// <summary>
    /// Why a hand gesture may not fire now (null: armed): gestures off, no face, or the user's own keyboard or mouse
    /// in the last hands.quiet_after_input_ms (Step 9: hands typing or on the mouse look like pinches;
    /// <paramref name="sinceInputMs"/>: since then, null: none seen).
    /// </summary>
    public static GestureSuppressed? WhyNot(bool gesturesOn, bool face, HandsConfig? config = null, long? sinceInputMs = null) =>
        !gesturesOn ? GestureSuppressed.GesturesOff
        : !face ? GestureSuppressed.NoFace
        : sinceInputMs < (config ?? new HandsConfig()).QuietAfterInputMs ? GestureSuppressed.UserInput
        : null;

    /// <summary>One frame (hand null: none in the frame). What fired or was suppressed this frame.</summary>
    public List<HandGestureEvent> Update(HandObservation? hand, GestureSuppressed? whyNot, long tMs)
    {
        var events = new List<HandGestureEvent>();
        Pinch = hand?.Pinch;
        Label = hand is not null && hand.GestureScore >= config.MinScore ? hand.Gesture : "";
        if (hand is null)
        {
            _missing++;
            if (_missing <= MissingFrames) return events;
            if (_holding is { } label && !_holdDone && tMs - _holdSinceMs >= HoldFor(label) / 2)
            {
                var (id, action) = Labels[label];
                events.Add(new(id, action, GestureOutcome.Suppressed, GestureSuppressed.NoHand, Round(_holdPeak), (int)(tMs - _holdSinceMs), 0));
            }
            _holding = null;
            EndPinch(events, tMs, hand: false);
            return events;
        }
        _missing = 0;

        // The classifier's gestures.
        var current = Labels.ContainsKey(Label) && (StopOn || Label != "Open_Palm") ? Label : null;
        if (current != _holding)
        {
            _holding = current;
            _holdSinceMs = tMs;
            _holdPeak = hand.GestureScore;
            _holdDone = false;
        }
        else if (_holding is { } held && !_holdDone)
        {
            _holdPeak = Math.Max(_holdPeak, hand.GestureScore);
            if (tMs - _holdSinceMs >= HoldFor(held))
            {
                _holdDone = true;
                var (id, action) = Labels[held];
                var reason = whyNot ?? (tMs - _lastFireMs < config.RefractoryMs ? GestureSuppressed.Refractory : (GestureSuppressed?)null);
                if (reason is null) _lastFireMs = tMs;
                events.Add(new(id, action, reason is null ? GestureOutcome.Fired : GestureOutcome.Suppressed, reason, Round(_holdPeak),
                    (int)(tMs - _holdSinceMs), reason is null ? Round(Confidence(_holdPeak)) : 0));
            }
        }

        // The pinch.
        if (_pinchSinceMs < 0)
        {
            if (PinchOn && hand.Pinch < config.PinchEnter && current is null)
            {
                _pinchSinceMs = tMs;
                _pinchLeast = hand.Pinch;
            }
        }
        else if (hand.Pinch > config.PinchExit)
        {
            EndPinch(events, tMs, hand: true, whyNot);
        }
        else
        {
            _pinchLeast = Math.Min(_pinchLeast, hand.Pinch);
            if (!Dragging && tMs - _pinchSinceMs >= config.PinchDragMs && _pinchSinceMs != long.MaxValue)
            {
                var reason = whyNot ?? (tMs - _lastFireMs < config.RefractoryMs ? GestureSuppressed.Refractory : (GestureSuppressed?)null);
                if (reason is null)
                {
                    _lastFireMs = tMs;
                    Dragging = true;
                    events.Add(new("pinch", HandAction.DragStart, GestureOutcome.Fired, null, PinchPeak(), (int)(tMs - _pinchSinceMs), 0.95));
                }
                else
                {
                    events.Add(new("pinch", HandAction.DragStart, GestureOutcome.Suppressed, reason, PinchPeak(), (int)(tMs - _pinchSinceMs), 0));
                    _pinchSinceMs = long.MaxValue; // said once; nothing more until it opens
                }
            }
        }
        return events;
    }

    private void EndPinch(List<HandGestureEvent> events, long tMs, bool hand, GestureSuppressed? whyNot = null)
    {
        if (_pinchSinceMs < 0) return;
        var since = _pinchSinceMs;
        _pinchSinceMs = -1;
        if (Dragging)
        {
            // The button goes up however the pinch ended: a drag is never left hanging.
            Dragging = false;
            events.Add(new("pinch", HandAction.DragEnd, GestureOutcome.Fired, null, PinchPeak(), since == long.MaxValue ? 0 : (int)(tMs - since), 0.95));
            return;
        }
        if (!hand || since == long.MaxValue) return;
        var held = tMs - since;
        if (held < config.PinchClickMs || held >= config.PinchDragMs) return;
        var reason = whyNot ?? (tMs - _lastFireMs < config.RefractoryMs ? GestureSuppressed.Refractory : (GestureSuppressed?)null);
        if (reason is null) _lastFireMs = tMs;
        events.Add(new("pinch", HandAction.Click, reason is null ? GestureOutcome.Fired : GestureOutcome.Suppressed, reason, PinchPeak(), (int)held,
            reason is null ? 0.95 : 0));
    }

    private double PinchPeak() => Round(Math.Max(0, 1 - _pinchLeast / config.PinchEnter));

    private int HoldFor(string label) => config.HoldMs.TryGetValue(Labels[label].Id, out var ms) ? ms : 500;

    private static double Round(double value) => Math.Round(Math.Max(0, value), 3);
}
