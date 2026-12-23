using Assistant.Voice;

namespace Assistant.App.Engine;

/// <summary>What is on this PC.</summary>
internal sealed class RealParts(PartsOnDisk? disk = null) : IParts
{
    public Task<PartSizes> SizesAsync() => Task.Run(() =>
    {
        var parts = disk ?? new PartsOnDisk();
        return new PartSizes(parts.SizeOf(Part.Talking), parts.SizeOf(Part.LongerRequests), parts.SizeOf(Part.FaceAndHands));
    });
}
