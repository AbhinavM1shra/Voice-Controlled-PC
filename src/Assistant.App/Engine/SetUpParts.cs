using Assistant.Voice;

namespace Assistant.App.Engine;

/// <summary>What set-up needs besides voice control: how far the user got, who they are, and what their PC can do.</summary>
/// <param name="LookAtPc">Looks at this PC. It takes one or two seconds, on other threads.</param>
internal sealed record SetUpParts(SetUpProgress Progress, IProfile Profile, IWindowsUser WindowsUser, Func<Task<PcLook>> LookAtPc)
{
    /// <param name="disk">Where the features are; null: where the console finds them.</param>
    public static SetUpParts In(string folder, Func<PartsOnDisk>? disk = null) => new(new SetUpProgress(folder), new OwnProfile(folder), new WindowsUser(), () => PcLook.TakeAsync(disk?.Invoke() ?? new PartsOnDisk()));
}

/// <summary>Whether this PC can have a feature.</summary>
/// <param name="IsHere">Its files are on this PC.</param>
/// <param name="WhyNot">What is missing, for the user; null: it can.</param>
/// <param name="Size">How much its files take, here or when they are fetched; null: not known.</param>
/// <param name="OnlySmaller">Only the smaller version of it runs on this PC.</param>
/// <param name="OnlySpace">Nothing but free space is missing, and the user can make some.</param>
internal sealed record PcFeature(bool IsHere, string? WhyNot, long? Size, bool OnlySmaller = false, bool OnlySpace = false)
{
    public bool Can => IsHere || WhyNot is null || OnlySpace;
}

/// <summary>This PC, in a few words for each thing, and what it can do.</summary>
internal sealed record PcLook(string Windows, string Chip, string Memory, string FreeSpace, int Microphones, int Cameras, PcFeature Talking, PcFeature LongerRequests, PcFeature FaceAndHands)
{
    public static Task<PcLook> TakeAsync(PartsOnDisk disk) => Task.Run(async () =>
    {
        var check = await PcCheck.OfThisPcAsync(disk).ConfigureAwait(false);
        var pc = check.Pc;
        return new PcLook(pc.Windows, pc.Processor.Length > 0 ? pc.Processor : "Not known", $"{pc.MemoryGb} GB", $"{pc.FreeGb:0} GB", pc.Microphones, pc.Cameras, Of(Part.Talking), Of(Part.LongerRequests), Of(Part.FaceAndHands));

        PcFeature Of(Part part) => new(disk.PlacesOf(part).Count > 0, check.Of(part).WhyNot, disk.SizeOf(part) ?? check.Best(part)?.Bytes, check.Best(part) == FeatureList.LongerRequestsSmaller, check.Of(part).OnlySpace);
    });
}
