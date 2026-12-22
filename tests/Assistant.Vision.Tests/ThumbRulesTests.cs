using Assistant.Contracts;
using Assistant.Vision;

namespace Assistant.Vision.Tests;

/// <summary>
/// 22 Dec 2026: thumbs up and down answer a question, or change the volume when none is open. One hold never does both,
/// and a thumb already up when a question comes never answers it.
/// </summary>
public class ThumbRulesTests
{
    private static readonly HandsConfig Config = GestureConfig.Default.Hands;

    /// <summary>
    /// The thumb and the question over time through the rules and the yes / no machine together, as the lane runs them:
    /// the volume steps, and the answers that would be given (with the question they are for).
    /// </summary>
    private static (List<(long T, TouchpadEvent E)> Volume, List<(long T, bool Yes, int? For)> Answers, ThumbRules Rules) Run(
        Func<long, bool?> thumb, Func<long, int?> question, long ms, HandsConfig? config = null, GestureSuppressed? whyNot = null)
    {
        var rules = new ThumbRules(config ?? Config);
        var hands = new HandGestures(config ?? Config) { PinchOn = false, StopOn = false };
        var volume = new List<(long, TouchpadEvent)>();
        var answers = new List<(long, bool, int?)>();
        for (var t = 0L; t < ms; t += 33)
        {
            var up = thumb(t);
            var fired = hands.Update(up is null ? null : Hand(up.Value ? "Thumb_Up" : "Thumb_Down"), whyNot, t);
            if (rules.Update(up, question(t), whyNot, t) is { } step) volume.Add((t, step));
            foreach (var e in fired.Where(e => e.Outcome == GestureOutcome.Fired && rules.Use == ThumbUse.Answer))
                answers.Add((t, e.Action == HandAction.Yes, rules.Answers));
        }
        return (volume, answers, rules);
    }

    private static HandObservation Hand(string gesture) =>
        new(0.95f, 0.9f, new float[63], new float[63], gesture, 0.9f, new float[8], 0.9f, new RotatedRect(0, 0, 100, 100, 0), false);

    [Theory]
    [InlineData(true, TouchpadAction.VolumeUp, "thumbs_up")]
    [InlineData(false, TouchpadAction.VolumeDown, "thumbs_down")]
    public void With_no_question_the_thumb_changes_the_volume_while_it_is_held(bool up, TouchpadAction expected, string gesture)
    {
        var (volume, answers, _) = Run(t => t < 2000 ? up : null, _ => null, 3000);
        Assert.Empty(answers);
        Assert.All(volume, v => Assert.Equal((expected, gesture, GestureOutcome.Fired, Config.VolumeStep), (v.E.Action, v.E.Gesture, v.E.Outcome, v.E.Amount)));
        Assert.InRange(volume[0].T, Config.VolumeStartMs, Config.VolumeStartMs + 40);
        Assert.InRange(volume[1].T - volume[0].T, Config.VolumeEveryMs - 5, Config.VolumeEveryMs + 33);
        Assert.True(volume[^1].T < 2000); // stops with the thumb
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void With_a_question_open_it_answers_once_and_the_volume_stays(bool up)
    {
        // Asked at 0; the thumb from 1 s, kept up for 5 s after the answer closed the question.
        var answeredAt = long.MaxValue;
        var (volume, answers, _) = Run(t => t >= 1000 ? up : null, t =>
        {
            if (t >= 1600) answeredAt = Math.Min(answeredAt, t);
            return t < answeredAt ? 7 : null;
        }, 7000);
        var answer = Assert.Single(answers);
        Assert.Equal((up, 7), (answer.Yes, answer.For));
        Assert.Empty(volume);
    }

    [Fact]
    public void A_question_that_comes_while_the_volume_goes_up_is_not_answered_until_the_thumb_is_shown_again()
    {
        // Volume from 0; the question at 1.5 s; the thumb held on to 4 s, away, and shown again from 5 s.
        var (volume, answers, _) = Run(t => t is < 4000 or >= 5000 ? true : null, t => t >= 1500 ? 7 : null, 6000);
        Assert.NotEmpty(volume);
        Assert.True(volume[^1].T < 1500);
        var answer = Assert.Single(answers);
        Assert.InRange(answer.T, 5500, 5600);
    }

    [Theory]
    [InlineData(1400)] // the thumb up 100 ms before the question ...
    [InlineData(1700)] // ... and 200 ms after it: too soon to have read it
    public void A_thumb_raised_around_the_moment_a_question_comes_does_not_answer_it(long raisedMs)
    {
        var (volume, answers, rules) = Run(t => t >= raisedMs ? true : null, t => t >= 1500 ? 7 : null, 6000);
        Assert.Empty(answers);
        Assert.Empty(volume);
        Assert.Equal(ThumbUse.Ignored, rules.Use);
    }

    [Fact]
    public void The_camera_losing_the_thumb_for_a_moment_is_no_release()
    {
        // The question at 1.5 s; the thumb misread for two frames at 2 s: still the volume's thumb, no yes.
        var (_, answers, _) = Run(t => t is >= 2000 and < 2066 ? null : true, t => t >= 1500 ? 7 : null, 6000);
        Assert.Empty(answers);
    }

    [Fact]
    public void Turning_the_thumb_over_is_no_release_but_turns_the_volume()
    {
        var (_, answers, _) = Run(t => t < 2500, t => t >= 1500 ? 7 : null, 6000);
        Assert.Empty(answers);
        var (volume, _, _) = Run(t => t < 1500, _ => null, 3000);
        Assert.All(volume.Where(v => v.T < 1500), v => Assert.Equal(TouchpadAction.VolumeUp, v.E.Action));
        Assert.All(volume.Where(v => v.T >= 1500), v => Assert.Equal(TouchpadAction.VolumeDown, v.E.Action));
        Assert.True(volume.First(v => v.T >= 1500).T >= 1500 + Config.VolumeStartMs); // the other way starts afresh
    }

    [Fact]
    public void A_yes_does_not_answer_the_next_question_too()
    {
        // One question answered, the next one there at once (a plan's next step), the thumb still up.
        var (volume, answers, _) = Run(t => t >= 1000 ? true : null, t => t < 1600 ? 7 : 8, 6000);
        Assert.Equal(7, Assert.Single(answers).For);
        Assert.Empty(volume);
    }

    [Fact]
    public void An_answer_that_comes_too_late_is_not_the_volume()
    {
        // The question goes unanswered at 1 s; a thumb 0.5 s later does nothing, however long; one 2.5 s later is the volume.
        Assert.Empty(Run(t => t >= 1500 ? true : null, t => t < 1000 ? 7 : null, 8000).Volume);
        Assert.NotEmpty(Run(t => t >= 3500 ? true : null, t => t < 1000 ? 7 : null, 5000).Volume);
        // Raised for the question, which went before the hold was long enough: neither.
        var (volume, answers, _) = Run(t => t >= 800 ? true : null, t => t < 1000 ? 7 : null, 8000);
        Assert.Empty(volume);
        Assert.Empty(answers);
    }

    [Fact]
    public void Held_back_it_is_said_once_and_volume_false_leaves_only_the_answers()
    {
        var held = Assert.Single(Run(_ => true, _ => null, 3000, whyNot: GestureSuppressed.UserInput).Volume).E;
        Assert.Equal((GestureOutcome.Suppressed, GestureSuppressed.UserInput), (held.Outcome, held.Reason));
        var off = Config with { Volume = false };
        Assert.Empty(Run(_ => true, _ => null, 3000, off).Volume);
        Assert.Empty(Run(_ => true, t => t >= 1500 ? 7 : null, 6000, off).Answers); // the rule for a question holds all the same
        Assert.Single(Run(t => t >= 1000 ? true : null, _ => 7, 3000, off).Answers);
    }

    [Fact]
    public void A_thumb_hardly_out_is_not_the_volume()
    {
        // A resting hand read as thumbs up; then the thumb clearly out from 2 s: the wait starts there.
        var rules = new ThumbRules(Config);
        var steps = new List<long>();
        for (var t = 0L; t < 3000; t += 33)
            if (rules.Update(true, null, null, t, clear: t >= 2000) is not null) steps.Add(t);
        Assert.InRange(steps[0], 2000 + Config.VolumeStartMs - 40, 2000 + Config.VolumeStartMs + 40);
    }

    // ---- Mute -----------------------------------------------------------------------------------------------------

    private static List<TouchpadEvent> Fingers3s(double[] ratios, double thumbOut, HandsConfig? config = null)
    {
        var pad = new TouchpadGestures(config ?? Config);
        var events = new List<TouchpadEvent>();
        for (long t = 0; t <= 3000; t += 33) events.AddRange(pad.Update(ratios, (300, 300, 60), 0, null, t, (thumbOut, 0), 0));
        return events;
    }

    [Fact]
    public void The_little_finger_alone_held_mutes_once()
    {
        double[] little = [0.7, 0.65, 0.65, 1.3];
        var mute = Assert.Single(Fingers3s(little, 0.4));
        Assert.Equal((TouchpadAction.Mute, "little_finger", "mute"), (mute.Action, mute.Gesture, mute.ActionWire));
        // The index up too is copy, the thumb out is paste: never mute.
        Assert.Equal(TouchpadAction.Copy, Assert.Single(Fingers3s([1.35, 0.7, 0.65, 1.3], 0.4)).Action);
        Assert.Equal(TouchpadAction.Paste, Assert.Single(Fingers3s(little, 1.1)).Action);
        Assert.Empty(Fingers3s(little, 0.75)); // the thumb half out
        Assert.Empty(Fingers3s(little, 0.4, Config with { MuteHoldMs = 0 }));
    }

    [Theory]
    [InlineData(TouchpadAction.VolumeUp, "volume", "+2")]
    [InlineData(TouchpadAction.VolumeDown, "volume", "-2")]
    [InlineData(TouchpadAction.Mute, "mute", "toggle")]
    public void They_set_the_system_volume_not_keys(TouchpadAction action, string property, string change)
    {
        var intent = GestureIntents.ForTouchpad(new(TouchpadEvent.GestureOf(action), action, 2, GestureOutcome.Fired, null, 600, 0), (0, 0), 10_000);
        Schema.AssertValid(intent with { IntentId = 1 });
        Assert.Equal(IntentAction.SystemSet, intent.Action);
        Assert.Equal((property, change), ((string)intent.Args["property"]!, (string)intent.Args["change"]!));
        Assert.True(intent.Confidence >= 0.85); // runs without asking
        Assert.Equal(action, TouchpadEvent.Opposite(TouchpadEvent.Opposite(action)));
    }
}
