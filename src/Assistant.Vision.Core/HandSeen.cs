using System.Globalization;

namespace Assistant.Vision;

/// <summary>
/// --gesture=hands (21 Dec 2026): what the camera makes of the hand, for the console, so the user sees at once whether
/// a pose is recognised: said when it changes and has held hands.seen_hold_ms (no hand, a hand in no known pose, open
/// palm, thumbs up, two fingers...). Numbers and names only.
/// </summary>
public sealed class HandSeen(double minScore, int holdMs)
{
    private string? _candidate;
    private long _sinceMs;
    private string? _said;
    private double _peak;

    /// <summary>One frame. The line to say ("open palm (0.93)"), or null when nothing new has held long enough.</summary>
    public string? Update(HandObservation? hand, long tMs, FingerPose pose = FingerPose.None)
    {
        var now = pose switch
        {
            FingerPose.One => OneFinger,
            FingerPose.Two => TwoFingers,
            FingerPose.Three => ThreeFingers,
            FingerPose.Four => FourFingers,
            FingerPose.Thumb => ThumbOut,
            FingerPose.Rock => RockSign,
            FingerPose.Call => CallSign,
            FingerPose.Little => LittleFinger,
            _ => Describe(hand, minScore),
        };
        if (now != _candidate)
        {
            _candidate = now;
            _sinceMs = tMs;
            _peak = hand?.GestureScore ?? 0;
            return null;
        }
        _peak = Math.Max(_peak, hand?.GestureScore ?? 0);
        if (now == _said || tMs - _sinceMs < holdMs) return null;
        _said = now;
        return hand is null || now is NoPose or OneFinger or TwoFingers or ThreeFingers or FourFingers or ThumbOut or RockSign or CallSign or LittleFinger ? now : string.Create(CultureInfo.InvariantCulture, $"{now} ({_peak:0.00})");
    }

    public const string NoHand = "no hand in view";
    public const string NoPose = "a hand, in no pose it knows";
    public const string OneFinger = "one finger: point up / down to scroll";
    public const string TwoFingers = "two fingers: hold up / down for the top / end of the page, point right / left to change tab";
    public const string ThreeFingers = "three fingers: rest, then swipe right / left to change app";
    public const string FourFingers = "four fingers: hold straight up for Task View, point down for the desktop";
    public const string ThumbOut = "thumb out: point it left for back, right for forward";
    public const string RockSign = "rock sign (index and little finger): hold to copy";
    public const string CallSign = "\"call me\" sign (thumb and little finger): hold to paste";
    public const string LittleFinger = "little finger: hold to mute, or for sound again";

    /// <summary>The classifier's label in words (below <paramref name="minScore"/>: no pose).</summary>
    public static string Describe(HandObservation? hand, double minScore) =>
        hand is null ? NoHand
        : hand.GestureScore < minScore ? NoPose
        : hand.Gesture switch
        {
            "Open_Palm" => "open palm",
            "Thumb_Up" => "thumbs up",
            "Thumb_Down" => "thumbs down",
            "Victory" => "two fingers up (victory)",
            "Pointing_Up" => "one finger up",
            "Closed_Fist" => "fist",
            "ILoveYou" => "I-love-you sign",
            _ => NoPose,
        };
}
