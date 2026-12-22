using Assistant.Contracts;
using Assistant.Vision;

namespace Assistant.Vision.Tests;

/// <summary>21 Dec 2026: the rock sign held copies, the "call me" sign held pastes, once a hold.</summary>
public class CopyPasteTests
{
    private static readonly HandsConfig Config = GestureConfig.Default.Hands;
    private static readonly double[] Rock = [1.35, 0.7, 0.65, 1.3];
    private static readonly double[] CallMe = [0.7, 0.65, 0.65, 1.3];

    [Fact]
    public void The_poses_are_read_from_the_fingers_and_the_thumb()
    {
        Assert.Equal(FingerPose.Rock, Fingers.PoseOf(Rock, Config.FingerUpRatio, 0.4, Config.ThumbOutRatio));
        Assert.Equal(FingerPose.Call, Fingers.PoseOf(CallMe, Config.FingerUpRatio, 1.1, Config.ThumbOutRatio));
        // The little finger alone, the thumb in: mute (22 Dec). Between in and out, or the thumb not known: no pose.
        Assert.Equal(FingerPose.Little, Fingers.PoseOf(CallMe, Config.FingerUpRatio, 0.4, Config.ThumbOutRatio));
        Assert.Equal(FingerPose.None, Fingers.PoseOf(CallMe, Config.FingerUpRatio, 0.75, Config.ThumbOutRatio));
        Assert.Equal(FingerPose.None, Fingers.PoseOf(CallMe, Config.FingerUpRatio));
    }

    private static List<TouchpadEvent> Hold(HandsConfig config, double[] ratios, double thumbOut, long ms, GestureSuppressed? whyNot = null)
    {
        var pad = new TouchpadGestures(config);
        var events = new List<TouchpadEvent>();
        for (long t = 0; t <= ms; t += 33) events.AddRange(pad.Update(ratios, (300, 300, 60), 0, whyNot, t, (thumbOut, 0), 0));
        return events;
    }

    [Fact]
    public void The_rock_sign_held_a_second_copies_once()
    {
        var events = Hold(Config, Rock, 0.4, 3000);
        var copy = Assert.Single(events);
        Assert.Equal((TouchpadAction.Copy, "rock_sign", GestureOutcome.Fired), (copy.Action, copy.Gesture, copy.Outcome));
        Assert.Equal(["ctrl", "c"], TouchpadEvent.Keys(copy.Action));
        Assert.Empty(Hold(Config, Rock, 0.4, 800));
    }

    [Fact]
    public void The_call_me_sign_held_a_second_pastes_once_and_is_no_thumbs_up()
    {
        var events = Hold(Config, CallMe, 1.1, 3000);
        var paste = Assert.Single(events);
        Assert.Equal((TouchpadAction.Paste, "call_sign", "paste"), (paste.Action, paste.Gesture, paste.ActionWire));
        Assert.Equal(["ctrl", "v"], TouchpadEvent.Keys(paste.Action));
        var pad = new TouchpadGestures(Config);
        for (long t = 0; t <= 500; t += 33) pad.Update(CallMe, (300, 300, 60), 0, null, t, (1.1, 0), 0);
        Assert.True(pad.ThumbSideways);
    }

    [Fact]
    public void Held_back_or_turned_off_they_do_nothing()
    {
        Assert.All(Hold(Config, Rock, 0.4, 3000, GestureSuppressed.UserInput), e => Assert.Equal(GestureOutcome.Suppressed, e.Outcome));
        Assert.Empty(Hold(Config with { CopyPaste = false }, Rock, 0.4, 3000));
        Assert.Empty(Hold(Config with { CopyPaste = false }, CallMe, 1.1, 3000));
    }
}
