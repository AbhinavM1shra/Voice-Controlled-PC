namespace Assistant.App.Engine;

/// <summary>How large the parts of the app are on this PC, in bytes; null: that one is not here.</summary>
internal sealed record PartSizes(long? Talking, long? LongerRequests, long? FaceAndHands);

/// <summary>
/// The parts of the app that have files of their own, for the page Features. <see cref="RealParts"/> looks at this PC; the
/// pretend one is for --pretend, the pictures and the tests.
/// </summary>
internal interface IParts
{
    /// <summary>Looks at the disk, on another thread.</summary>
    Task<PartSizes> SizesAsync();
}
