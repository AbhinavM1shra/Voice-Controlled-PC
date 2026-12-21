namespace Assistant.Vision;

/// <summary>What the frame thread made of one frame: numbers only (the frame itself is already reused).</summary>
/// <param name="FrameTMs">When the camera took it (app clock).</param>
/// <param name="DoneTMs">When the models were done with it (app clock).</param>
public sealed record FrameResult(long FrameTMs, long DoneTMs, FaceObservation? Face, HandObservation? Hand)
{
    /// <summary>--gesture=hands: faces the face detector saw at its last check (no face mesh runs there, so Face is null).</summary>
    public int? FacesSeen { get; init; }

    /// <summary>Someone is in front of the camera: a tracked face, or one the face detector saw.</summary>
    public bool FacePresent => Face is not null || FacesSeen > 0;
}
