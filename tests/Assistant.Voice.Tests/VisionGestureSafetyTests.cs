using Assistant.Act.Safety;
using Assistant.Contracts;
using Assistant.Vision;

namespace Assistant.Voice.Tests;

/// <summary>Vision lane, Step 6: what a gesture may answer or run past Block 9.</summary>
public class VisionGestureSafetyTests
{
    [Theory]
    [InlineData(GateReasons.Confidence, true)]
    [InlineData(GateReasons.TypeOrDo, true)]
    [InlineData(GateReasons.NearCommand, true)]
    [InlineData(GateReasons.RiskyControl, false)]
    [InlineData(GateReasons.RiskyKeys, false)]
    [InlineData(GateReasons.CloseWindow, false)]
    [InlineData(null, false)]
    public void A_thumbs_up_answers_only_questions_that_are_not_risky(string? reason, bool answers) =>
        Assert.Equal(answers, VoiceSession.ThumbsUpAnswers(reason));

    private static readonly SafetyGate Gate = new(new SafetyOptions { RiskWords = ["send", "delete"] });

    [Fact]
    public void An_open_palm_stop_runs_without_a_question()
    {
        var stop = GestureIntents.ForHand(new HandGestureEvent("open_palm", HandAction.Stop, GestureOutcome.Fired, null, 0.7, 400, 0.89), (10, 10), null, 5000)!;
        Assert.Equal(GateDecision.Run, Gate.Decide(stop with { IntentId = 1 }));
    }

    [Fact]
    public void A_gesture_click_or_drag_on_a_risky_control_asks_and_elsewhere_runs()
    {
        var send = new ControlRef("Send", "Button", [0, 0, 40, 20], [ControlPattern.Invoke], true);
        var save = send with { Name = "Save" };
        var pinch = new HandGestureEvent("pinch", HandAction.Click, GestureOutcome.Fired, null, 0.6, 300, 0.95);
        var down = pinch with { Action = HandAction.DragStart };
        Assert.Equal(GateDecision.Ask, Gate.Decide(GestureIntents.ForHand(pinch, (5, 5), send, 5000)! with { IntentId = 1 }));
        Assert.Equal(GateDecision.Ask, Gate.Decide(GestureIntents.ForHand(down, (5, 5), send, 5000)! with { IntentId = 2 }));
        Assert.Equal(GateDecision.Run, Gate.Decide(GestureIntents.ForHand(pinch, (5, 5), save, 5000)! with { IntentId = 3 }));
        var brows = new FaceGestureEvent(FaceGestureSet.Load(GestureConfig.Default.Face, Path.Combine(AppContext.BaseDirectory, "data", "gestures.yaml"))[0],
            GestureOutcome.Fired, null, 0.7, 400, 0.887, false);
        Assert.Equal(GateDecision.Ask, Gate.Decide(GestureIntents.ForFace(brows, (5, 5), send, 2, 5000)! with { IntentId = 4 }));
        Assert.Equal(GateDecision.Run, Gate.Decide(GestureIntents.ForFace(brows, (5, 5), save, 2, 5000)! with { IntentId = 5 }));
    }
}
