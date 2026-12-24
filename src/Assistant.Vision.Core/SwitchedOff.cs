using Assistant.Contracts;

namespace Assistant.Vision;

/// <summary>
/// Sees gestures that the user has switched off, so that a program can say why nothing happens (24 Dec 2026: Krish blinked twice and showed two fingers,
/// and thought that the camera was broken). Each is told once. It only looks: what is off still does nothing, and nothing waits for it.
/// </summary>
public sealed class SwitchedOff
{
    /// <summary>A sign counts once it was held this long, and a picture or two in which it is not recognised don't end it.</summary>
    public const int HoldMs = 1000, GapMs = 150;

    private readonly HashSet<string> _told = new(StringComparer.Ordinal);
    private readonly DoubleBlink _blink;
    private string? _sign;
    private long _sinceTMs, _lastTMs;

    /// <param name="blink">How a double blink is recognised when it is on.</param>
    public SwitchedOff(DoubleBlinkConfig blink, FaceConfig face) => _blink = new DoubleBlink(OnlyClear(blink), face);

    /// <summary>People blink all the time, and sometimes twice. Only two firm blinks, one right after the other, are meant.</summary>
    internal static DoubleBlinkConfig OnlyClear(DoubleBlinkConfig blink) => blink with
    {
        Min = Math.Max(blink.Min, 0.6), Rise = Math.Max(blink.Rise, 0.45), MaxGapMs = Math.Min(blink.MaxGapMs, 400),
    };

    /// <summary>This gesture was made, and is off: its name the first time, and then null.</summary>
    public string? Made(string gesture, LaneChoices choices) => !choices.Allows(gesture) && _told.Add(gesture) ? gesture : null;

    /// <summary>One picture of the hand. The signs that are only held; the others are recognised by where they point or move, and come to <see cref="Made"/>.</summary>
    /// <param name="counts">A gesture would do something now: a face is there, and the user is not typing.</param>
    public string? Hand(HandObservation? hand, HandsConfig config, LaneChoices choices, bool counts, long tMs)
    {
        var sign = counts && hand is not null ? SignOf(hand, config) : null;
        if (sign is not null && sign == _sign)
        {
            _lastTMs = tMs;
            return tMs - _sinceTMs >= HoldMs ? Made(sign, choices) : null;
        }
        if (_sign is not null && counts && tMs - _lastTMs <= GapMs) return null;
        (_sign, _sinceTMs, _lastTMs) = (sign, tMs, tMs);
        return null;
    }

    private static string? SignOf(HandObservation hand, HandsConfig config) =>
        hand.GestureScore >= config.MinScore && Gestures.Of(hand.Gesture) is { } thumb ? thumb
        : Fingers.Pose(hand, config.FingerUpRatio, config.ThumbOutRatio) switch
        {
            FingerPose.One => Gestures.OneFinger,
            FingerPose.Rock => Gestures.Rock,
            FingerPose.Call => Gestures.CallMe,
            FingerPose.Little => Gestures.LittleFinger,
            _ => null,
        };

    /// <summary>One picture of the face: a clear double blink, while that is off.</summary>
    public string? Face(FaceObservation? face, GestureSuppressed? whyNot, LaneChoices choices, long tMs)
    {
        if (!choices.Face || choices.Allows(Gestures.BlinkTwice) || _told.Contains(Gestures.BlinkTwice)) return null;
        return _blink.Update(face, whyNot, tMs) is { Outcome: GestureOutcome.Fired } ? Made(Gestures.BlinkTwice, choices) : null;
    }

    /// <summary>Something else is going on, such as the measuring.</summary>
    public void Reset()
    {
        _blink.Reset();
        _sign = null;
    }
}
