namespace Assistant.Vision;

/// <summary>What the user has chosen in the app about pointing, the camera and gestures (24 Dec 2026). The console has none of this.</summary>
/// <param name="Pointing">"Click this" means what the pointer is on. False: the words go on as if there was no pointing.</param>
public sealed record LaneChoices(bool Pointing = true);
