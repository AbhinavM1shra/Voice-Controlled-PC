namespace Assistant.Vision;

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
}

/// <summary>Something that happened in the lane, for a program that shows it in words of its own. It comes right after the lane's own line about it.</summary>
/// <param name="Why">What went wrong.</param>
public sealed record LaneNews(LaneNewsKind Kind, string Why = "", double Minutes = 0);
