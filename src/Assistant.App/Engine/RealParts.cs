using Assistant.Voice;

namespace Assistant.App.Engine;

/// <summary>What is on this PC.</summary>
internal sealed class RealParts(Func<PartsOnDisk> look) : IParts
{
    /// <param name="disk">Null: where the console finds them.</param>
    public RealParts(PartsOnDisk? disk = null) : this(() => disk ?? new PartsOnDisk())
    {
    }

    public RealParts(ModelStore store) : this(() => store.Disk)
    {
    }

    public Task<PartSizes> SizesAsync() => Task.Run(() =>
    {
        var parts = look();
        return new PartSizes(parts.SizeOf(Part.Talking), parts.SizeOf(Part.LongerRequests), parts.SizeOf(Part.FaceAndHands));
    });
}
