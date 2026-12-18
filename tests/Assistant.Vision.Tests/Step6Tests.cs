using Assistant.Contracts;
using Assistant.Vision;

namespace Assistant.Vision.Tests;

/// <summary>Step 6: hand gestures (--gesture=all). Synthetic classifier scores and pinch ratios only.</summary>
public class Step6Tests
{
    private static readonly HandsConfig Hands = GestureConfig.Default.Hands;

    /// <summary>A hand showing this classifier label at this score, pinched this much (0.9: open).</summary>
    private static HandObservation Hand(string gesture = "None", double score = 0.9, double pinch = 0.9) =>
        new(0.95f, 0.9f, new float[63], new float[63], gesture, (float)score, new float[8], (float)pinch, new RotatedRect(0, 0, 1, 1, 0), false);

    private static List<HandGestureEvent> Run(HandGestures hands, Func<long, HandObservation?> hand, long fromMs, long ms, GestureSuppressed? whyNot = null)
    {
        var events = new List<HandGestureEvent>();
        for (var t = fromMs; t < fromMs + ms; t += 33) events.AddRange(hands.Update(hand(t), whyNot, t));
        return events;
    }

    [Fact]
    public void Open_palm_and_thumbs_fire_once_after_their_holds()
    {
        var h = new HandGestures(Hands);
        var stop = Assert.Single(Run(h, _ => Hand("Open_Palm", 0.8), 0, 1500));
        Assert.Equal(("open_palm", HandAction.Stop, GestureOutcome.Fired), (stop.Gesture, stop.Action, stop.Outcome));
        Assert.InRange(stop.HeldMs, 400, 433);
        Assert.Equal(0.85 + 0.15 * 0.5, stop.Confidence, 3);
        Assert.Empty(Run(h, _ => Hand(), 1500, 500));
        var yes = Assert.Single(Run(h, _ => Hand("Thumb_Up", 0.95), 2000, 1000));
        Assert.Equal(("thumbs_up", HandAction.Yes), (yes.Gesture, yes.Action));
        Assert.InRange(yes.HeldMs, 500, 533);
        Assert.Equal(HandAction.No, Assert.Single(Run(new HandGestures(Hands), _ => Hand("Thumb_Down", 0.95), 0, 1000)).Action);
    }

    [Fact]
    public void A_low_score_or_another_label_is_no_gesture()
    {
        Assert.Empty(Run(new HandGestures(Hands), _ => Hand("Open_Palm", 0.5), 0, 1500));
        Assert.Empty(Run(new HandGestures(Hands), _ => Hand("Victory", 0.99), 0, 1500));
        // A change of label starts the hold again.
        Assert.Empty(Run(new HandGestures(Hands), t => Hand(t / 200 % 2 == 0 ? "Thumb_Up" : "Thumb_Down"), 0, 1500));
    }

    [Fact]
    public void Within_the_refractory_time_the_next_hand_gesture_is_suppressed()
    {
        var h = new HandGestures(Hands);
        Assert.Single(Run(h, _ => Hand("Open_Palm"), 0, 450));                  // fires at ~429
        var e = Assert.Single(Run(h, _ => Hand("Thumb_Up"), 450, 600));         // held 500 ms by ~990: within 800 ms
        Assert.Equal((GestureOutcome.Suppressed, GestureSuppressed.Refractory), (e.Outcome, e.Reason));
    }

    [Fact]
    public void Hand_gestures_need_gestures_on_and_a_face_but_not_quiet()
    {
        Assert.Equal(GestureSuppressed.GesturesOff, HandGestures.WhyNot(gesturesOn: false, face: true));
        Assert.Equal(GestureSuppressed.NoFace, HandGestures.WhyNot(true, face: false));
        Assert.Null(HandGestures.WhyNot(true, true));
        var e = Assert.Single(Run(new HandGestures(Hands), _ => Hand("Open_Palm"), 0, 1000, GestureSuppressed.NoFace));
        Assert.Equal(GestureSuppressed.NoFace, e.Reason);
    }

    [Fact]
    public void A_hand_that_blinks_out_keeps_its_hold_and_one_that_leaves_halfway_is_no_hand()
    {
        // Two frames missing at 200-266 ms: the hold goes on and fires.
        Assert.Single(Run(new HandGestures(Hands), t => t is >= 198 and < 264 ? null : Hand("Thumb_Up"), 0, 800));
        // Gone at 300 ms for good: more than half of 500 ms was held, so it is said.
        var e = Assert.Single(Run(new HandGestures(Hands), t => t < 300 ? Hand("Thumb_Up") : null, 0, 800));
        Assert.Equal(("thumbs_up", GestureSuppressed.NoHand), (e.Gesture, e.Reason));
        // Gone at 100 ms: too little to say.
        Assert.Empty(Run(new HandGestures(Hands), t => t < 100 ? Hand("Thumb_Up") : null, 0, 800));
    }

    [Fact]
    public void A_short_pinch_clicks_on_release_and_a_very_short_one_does_nothing()
    {
        Assert.Empty(Run(new HandGestures(Hands), t => Hand(pinch: t < 100 ? 0.1 : 0.9), 0, 600));
        var h = new HandGestures(Hands);
        var e = Assert.Single(Run(h, t => Hand(pinch: t < 300 ? 0.1 : 0.9), 0, 600));
        Assert.Equal(("pinch", HandAction.Click, GestureOutcome.Fired), (e.Gesture, e.Action, e.Outcome));
        Assert.InRange(e.HeldMs, 290, 340);
        Assert.Equal(0.6, e.Peak, 3);
        // Between pinch_enter and pinch_exit it is still a pinch (hysteresis).
        Assert.Single(Run(new HandGestures(Hands), t => Hand(pinch: t < 100 ? 0.1 : t < 300 ? 0.3 : 0.9), 0, 600));
    }

    [Fact]
    public void A_long_pinch_holds_the_button_until_it_opens_or_the_hand_leaves()
    {
        var h = new HandGestures(Hands);
        var events = Run(h, t => Hand(pinch: t < 1500 ? 0.1 : 0.9), 0, 2000);
        Assert.Equal([HandAction.DragStart, HandAction.DragEnd], events.Select(e => e.Action));
        Assert.InRange(events[0].HeldMs, 600, 633);
        Assert.False(h.Dragging);
        var gone = new HandGestures(Hands);
        var left = Run(gone, t => t < 1000 ? Hand(pinch: 0.1) : null, 0, 1500);
        Assert.Equal([HandAction.DragStart, HandAction.DragEnd], left.Select(e => e.Action));
        Assert.False(gone.Dragging);
    }

    [Fact]
    public void A_suppressed_drag_is_said_once_and_its_release_clicks_nothing()
    {
        var h = new HandGestures(Hands);
        var events = Run(h, t => Hand(pinch: t < 1500 ? 0.1 : 0.9), 0, 2000, GestureSuppressed.GesturesOff);
        var e = Assert.Single(events);
        Assert.Equal((HandAction.DragStart, GestureSuppressed.GesturesOff), (e.Action, e.Reason));
        Assert.False(h.Dragging);
    }

    [Fact]
    public void A_pinch_does_not_start_while_the_classifier_sees_a_gesture()
    {
        var events = Run(new HandGestures(Hands), t => Hand("Open_Palm", 0.9, pinch: t < 300 ? 0.1 : 0.9), 0, 1000);
        Assert.All(events, e => Assert.NotEqual("pinch", e.Gesture));
    }

    [Fact]
    public void Each_hand_action_makes_its_intent_valid_against_the_contract()
    {
        var save = new ControlRef("Save", "Button", [100, 100, 40, 30], [ControlPattern.Invoke], true);
        HandGestureEvent Fired(string id, HandAction action) => new(id, action, GestureOutcome.Fired, null, 0.8, 450, 0.95);
        var stop = GestureIntents.ForHand(Fired("open_palm", HandAction.Stop), (5, 6), save, 9000)!;
        Assert.Equal((IntentAction.Stop, null), (stop.Action, stop.Target));
        var click = GestureIntents.ForHand(Fired("pinch", HandAction.Click), (5, 6), save, 9000)!;
        Assert.Equal((IntentAction.ClickPoint, 120, "pinch"), (click.Action, (int)click.Args["x"]!, (string)click.Args["gesture"]!));
        var down = GestureIntents.ForHand(Fired("pinch", HandAction.DragStart), (5, 6), save, 9000)!;
        Assert.Equal((IntentAction.PointerDown, 120, "left"), (down.Action, (int)down.Args["x"]!, (string)down.Args["button"]!));
        var up = GestureIntents.ForHand(Fired("pinch", HandAction.DragEnd), (5, 6), null, 9000)!;
        Assert.Equal((IntentAction.PointerUp, 5), (up.Action, (int)up.Args["x"]!));
        Assert.Null(GestureIntents.ForHand(Fired("thumbs_up", HandAction.Yes), (5, 6), null, 9000));
        var id = 1;
        foreach (var intent in new[] { stop, click, down, up })
            Schema.AssertValid(intent with { IntentId = id++, Target = intent.Target is { } t ? t with { App = "Explorer" } : null });
    }

    [Fact]
    public void Hand_holds_are_settings_and_only_for_the_three_gestures()
    {
        Assert.Equal(400, Hands.HoldMs["open_palm"]);
        Assert.Equal(500, Hands.HoldMs["thumbs_up"]);
        Assert.Equal(500, Hands.HoldMs["thumbs_down"]);
        Assert.Contains("open_palm, thumbs_up and thumbs_down", Assert.Throws<InvalidDataException>(() =>
            GestureConfig.FromUnderstandYaml("gesture:\n  hands:\n    hold_ms:\n      victory: 300\n")).Message);
        Assert.Equal(("stop", "drag_end"), (new HandGestureEvent("x", HandAction.Stop, GestureOutcome.Fired, null, 0, 0, 0).ActionWire,
            new HandGestureEvent("x", HandAction.DragEnd, GestureOutcome.Fired, null, 0, 0, 0).ActionWire));
    }
}
