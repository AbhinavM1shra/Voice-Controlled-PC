namespace Assistant.Vision;

/// <summary>What the rest of voice control does while the camera runs, for the camera's log.</summary>
/// <param name="Paused">It only listens for "wake up".</param>
/// <param name="HandsFree">It listens without the talk key.</param>
/// <param name="Practice">Set-up is open: only what stays in our own window is done.</param>
public sealed record LaneSurroundings(bool Paused, bool HandsFree, bool Practice);

/// <summary>What the camera and the gestures do now, for a program that shows it (stage 6 of the new UI, 24 Dec 2026).</summary>
/// <param name="CameraOn">The camera is open, or just opening: its light can be on.</param>
/// <param name="Gestures">Face or hands do something.</param>
/// <param name="Points">The head moves the pointer.</param>
/// <param name="TwoPeople">It sees more than one face, so face gestures wait.</param>
/// <param name="Thumbs">A thumb up or down is a yes or a no.</param>
/// <param name="Click">What the user can do to click where the head points: "Raise your eyebrows"; empty: nothing is on that does.</param>
public readonly record struct LaneLook(bool CameraOn, bool Gestures, bool Points, bool TwoPeople, string Click, bool Thumbs);

public enum LaneNewsKind
{
    /// <summary>Nobody was there for a while, so the camera went off by itself.</summary>
    CameraIdle,

    /// <summary>The camera did not open, or its models did not load.</summary>
    CameraFailed,

    /// <summary>A thumb was already up when the question came, so it is no answer to it.</summary>
    ThumbTooEarly,

    /// <summary>A gesture did something: <see cref="LaneNews.Gesture"/> and <see cref="LaneNews.Action"/>.</summary>
    Gesture,

    /// <summary>The camera saw a gesture that the user has switched off. Once for each until the next start; <see cref="LaneNews.Gesture"/> is its name in <see cref="Gestures"/>.</summary>
    GestureIsOff,

    /// <summary>A gesture was made, and something held it back: <see cref="LaneNews.Gesture"/> and <see cref="LaneNews.HeldBy"/>. Not each time.</summary>
    GestureHeld,

    /// <summary>The pointer is at an edge, and the head points further: the user has moved, and the middle is somewhere else now.</summary>
    PointerStuck,
}

/// <summary>Something that happened in the lane, for a program that shows it in words of its own. It comes right after the lane's own line about it.</summary>
/// <param name="Why">What went wrong.</param>
public sealed record LaneNews(LaneNewsKind Kind, string Why = "", double Minutes = 0)
{
    public string Gesture { get; init; } = "";

    public string Action { get; init; } = "";

    /// <summary>Why a gesture did nothing.</summary>
    public Assistant.Contracts.GestureSuppressed? HeldBy { get; init; }
}

/// <summary>How a program wants what the lane draws on the screen: the line around what the head points at, the ring for clicking by holding still, and the dots of the calibration.</summary>
/// <param name="Line">As 0xAARRGGBB, like the others.</param>
/// <param name="Halo">Around the line, and the part of the ring that is still empty.</param>
public sealed record LaneColors(uint Line, uint Halo, uint OnLine);
