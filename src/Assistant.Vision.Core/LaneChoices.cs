namespace Assistant.Vision;

/// <summary>What the user has chosen in the app about pointing, the camera and gestures (24 Dec 2026). The console has none of this.</summary>
/// <param name="Pointing">"Click this" means what the pointer is on. False: the words go on as if there was no pointing.</param>
public sealed record LaneChoices(bool Pointing = true)
{
    /// <summary>The head moves the pointer. False: the mouse is the pointer, also for what a face gesture clicks.</summary>
    public bool Head { get; init; } = true;

    /// <summary>Smile, eyebrows, blinks and the other face gestures.</summary>
    public bool Face { get; init; } = true;

    public bool Hands { get; init; } = true;

    /// <summary>The user wants the camera to be used, and its models are not on this PC.</summary>
    public bool IsMissing { get; init; }

    /// <summary>The gestures that are on, by their names in <see cref="Gestures"/>; null: all.</summary>
    public IReadOnlySet<string>? On { get; init; }

    /// <summary>Holding still clicks. It needs the head as pointer.</summary>
    public bool Dwell { get; init; }

    /// <summary>0 to 1; null: as understand.yaml says.</summary>
    public double? Steadiness { get; init; }

    /// <summary>A part of the camera's name; null: the one in front.</summary>
    public string? Camera { get; init; }

    /// <summary>The camera goes off when nobody has been there for camera.idle_off_minutes.</summary>
    public bool OffWhenAway { get; init; } = true;

    /// <summary>This gesture is recognised, and does something.</summary>
    public bool Allows(string gesture) =>
        (Gestures.OfTheFace.Contains(gesture) ? Face : Hands) && (On?.Contains(gesture) ?? true)
        // There is no pointing by head to pause.
        && (gesture != Gestures.OpenMouth || Head);
}

/// <summary>The gestures as the user knows them: each can be on or off. One can be several of the lane's own (up and down, left and right).</summary>
public static class Gestures
{
    public const string Smile = "smile", Eyebrows = "raise_eyebrows", BlinkTwice = "double_blink", OpenMouth = "open_mouth", Tilt = "tilt",
        MouthLeft = "mouth_left", MouthRight = "mouth_right";

    public const string ThumbsUp = "thumbs_up", ThumbsDown = "thumbs_down", OneFinger = "one_finger", TwoFingers = "two_fingers", ThreeFingers = "three_fingers",
        FourFingers = "four_fingers", ThumbSideways = "thumb_sideways", Rock = "rock_sign", CallMe = "call_me", LittleFinger = "little_finger", ThumbAndFinger = "thumb_and_finger";

    public static IReadOnlyList<string> OfTheFace { get; } = [Smile, Eyebrows, BlinkTwice, OpenMouth, Tilt, MouthLeft, MouthRight];

    public static IReadOnlyList<string> OfTheHands { get; } =
        [ThumbsUp, ThumbsDown, OneFinger, ThreeFingers, TwoFingers, FourFingers, ThumbSideways, Rock, CallMe, LittleFinger, ThumbAndFinger];

    /// <summary>gestures.yaml's name for a face gesture.</summary>
    public static string Of(FaceGestureDef gesture) => gesture.Id.StartsWith("tilt_", StringComparison.Ordinal) ? Tilt : gesture.Id;

    public static string Of(TouchpadAction action) => action switch
    {
        TouchpadAction.ScrollUp or TouchpadAction.ScrollDown => OneFinger,
        TouchpadAction.NextTab or TouchpadAction.PreviousTab or TouchpadAction.PageTop or TouchpadAction.PageEnd => TwoFingers,
        TouchpadAction.NextApp or TouchpadAction.PreviousApp => ThreeFingers,
        TouchpadAction.TaskView or TouchpadAction.ShowDesktop => FourFingers,
        TouchpadAction.Back or TouchpadAction.Forward => ThumbSideways,
        TouchpadAction.Copy => Rock,
        TouchpadAction.Paste => CallMe,
        TouchpadAction.Mute => LittleFinger,
        TouchpadAction.VolumeUp => ThumbsUp,
        TouchpadAction.VolumeDown => ThumbsDown,
        _ => ThumbAndFinger,
    };

    /// <summary>The gesture that a hand held like this can become; null: none.</summary>
    public static string? Of(FingerPose pose) => pose switch
    {
        FingerPose.One => OneFinger,
        FingerPose.Two => TwoFingers,
        FingerPose.Three => ThreeFingers,
        FingerPose.Four => FourFingers,
        FingerPose.Thumb => ThumbSideways,
        FingerPose.Rock => Rock,
        FingerPose.Call => CallMe,
        FingerPose.Little => LittleFinger,
        _ => null,
    };

    /// <summary>The same for the recogniser's own labels; null: it stands for no gesture here.</summary>
    public static string? Of(string label) => label switch
    {
        "Thumb_Up" => ThumbsUp,
        "Thumb_Down" => ThumbsDown,
        _ => null,
    };
}
