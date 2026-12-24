using Assistant.Vision;

namespace Assistant.Voice;

/// <summary>What the user has chosen in the app about pointing, the camera and gestures (24 Dec 2026).</summary>
/// <param name="Pointing">"Click this" means what the pointer is on.</param>
public sealed record GestureChoices(bool Pointing = true)
{
    /// <summary>The head moves the pointer.</summary>
    public bool Head { get; init; } = true;

    public bool Face { get; init; } = true;

    public bool Hands { get; init; } = true;

    /// <summary>The gestures that are on, by the names in <see cref="GestureNames"/>, with a space between them.</summary>
    public string On { get; init; } = GestureNames.AtFirst;

    /// <summary>Holding still with the head clicks.</summary>
    public bool ClickByHolding { get; init; }

    /// <summary>0 to 100: higher is steadier and slower.</summary>
    public int Steadiness { get; init; } = 70;

    /// <summary>A part of the camera's name; empty: the one in front.</summary>
    public string Camera { get; init; } = "";

    public bool CameraOffWhenAway { get; init; } = true;

    /// <summary>The camera is wanted, and its models are not on this PC.</summary>
    public bool IsMissing { get; init; }

    internal LaneChoices ForTheLane => new(Pointing)
    {
        Head = Head, Face = Face, Hands = Hands, On = On.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal), Dwell = ClickByHolding,
        Steadiness = Math.Clamp(Steadiness, 0, 100) / 100.0, Camera = Camera.Length > 0 ? Camera : null, OffWhenAway = CameraOffWhenAway, IsMissing = IsMissing,
    };
}

/// <summary>The gestures that can be on or off, for a program that has no other business with the camera.</summary>
public static class GestureNames
{
    public static IReadOnlyList<string> Face => Gestures.OfTheFace;

    public static IReadOnlyList<string> Hands => Gestures.OfTheHands;

    /// <summary>The design's six: fewer means fewer accidents. The console has all of them.</summary>
    public static string AtFirst { get; } = string.Join(' ', Gestures.Smile, Gestures.Eyebrows, Gestures.ThumbsUp, Gestures.ThumbsDown, Gestures.OneFinger, Gestures.ThreeFingers);
}
