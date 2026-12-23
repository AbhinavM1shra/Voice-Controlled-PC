using Assistant.Vision;

namespace Assistant.Voice;

/// <summary>What the user has chosen in the app about pointing, the camera and gestures (24 Dec 2026).</summary>
/// <param name="Pointing">"Click this" means what the pointer is on.</param>
public sealed record GestureChoices(bool Pointing = true)
{
    internal LaneChoices ForTheLane => new(Pointing);
}
