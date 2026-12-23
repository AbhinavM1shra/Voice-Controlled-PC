using Assistant.Voice;

namespace Assistant.App.Engine;

/// <summary>What set-up needs besides voice control: how far the user got, who they are, and what their PC can do.</summary>
/// <param name="LookAtPc">Looks at this PC. It takes one or two seconds, on other threads.</param>
internal sealed record SetUpParts(SetUpProgress Progress, IProfile Profile, IWindowsUser WindowsUser, Func<Task<PcLook>> LookAtPc)
{
    public static SetUpParts In(string folder) => new(new SetUpProgress(folder), new OwnProfile(folder), new WindowsUser(), PcLook.TakeAsync);
}

/// <summary>Whether this PC can have a feature.</summary>
/// <param name="IsHere">Its files are on this PC.</param>
/// <param name="WhyNot">What is missing, for the user; null: it can.</param>
/// <param name="Size">How much its files take, here or when they are fetched; null: not known.</param>
internal sealed record PcFeature(bool IsHere, string? WhyNot, long? Size)
{
    public bool Can => IsHere || WhyNot is null;
}

/// <summary>This PC, in a few words for each thing, and what it can do.</summary>
internal sealed record PcLook(string Windows, string Chip, string Memory, string FreeSpace, int Microphones, int Cameras, PcFeature Talking, PcFeature LongerRequests, PcFeature FaceAndHands)
{
    public static Task<PcLook> TakeAsync() => Task.Run(async () =>
    {
        var disk = new PartsOnDisk();
        var pc = await PcFacts.ReadAsync(AppContext.BaseDirectory).ConfigureAwait(false);
        var check = new PcCheck(pc, v => disk.PlacesOf(v.Part).Count > 0);
        return new PcLook(pc.Windows, pc.Processor.Length > 0 ? pc.Processor : "Not known", $"{pc.MemoryGb} GB", $"{pc.FreeGb:0} GB", pc.Microphones, pc.Cameras, Of(Part.Talking), Of(Part.LongerRequests), Of(Part.FaceAndHands));

        PcFeature Of(Part part) => new(disk.PlacesOf(part).Count > 0, check.Of(part).WhyNot, disk.SizeOf(part));
    });
}
