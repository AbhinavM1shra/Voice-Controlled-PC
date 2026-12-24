using System.Globalization;
using System.Text;

namespace Assistant.Voice;

/// <summary>What a version of a feature needs. The numbers are what we start with (24 Dec 2026), and not measured on other PCs yet.</summary>
/// <param name="MemoryGb">Built into the PC.</param>
/// <param name="FreeGb">Free on the drive, when it is not there yet.</param>
/// <param name="IntelGraphics">Intel graphics that OpenVINO can use.</param>
/// <param name="IntelGraphicsOrAiChip">Those, or Intel's AI chip.</param>
public sealed record Needs(int MemoryGb = 0, double FreeGb = 0, bool IntelGraphics = false, bool IntelGraphicsOrAiChip = false, bool Camera = false);

/// <summary>Whether this PC can have a feature.</summary>
/// <param name="WhyNot">What is missing, for the user; null: it can.</param>
/// <param name="OnlySpace">Only free space is missing: the user can do something about that.</param>
public sealed record Verdict(string? WhyNot = null, bool OnlySpace = false)
{
    public bool Can => WhyNot is null;
}

/// <summary>Which features this PC can run, and why not the others.</summary>
public sealed class PcCheck
{
    /// <summary>The app itself is only made for this kind of processor.</summary>
    private const string Architecture = "X64";

    public PcCheck(PcFacts pc, Func<FeatureVersion, bool>? isHere = null)
    {
        Pc = pc;
        IsHere = isHere ?? (_ => false);
    }

    public PcFacts Pc { get; }

    /// <summary>The files of a version are on this PC already, so it needs no free space.</summary>
    private Func<FeatureVersion, bool> IsHere { get; }

    public Verdict Of(FeatureVersion version)
    {
        var needs = version.Needs;
        // What can't be changed first: free space is only worth saying when everything else fits.
        if (!string.Equals(Pc.Architecture, Architecture, StringComparison.OrdinalIgnoreCase)) return new("Needs an Intel or AMD processor. This PC has another kind");
        if (Pc.MemoryGb < needs.MemoryGb) return new($"Needs {needs.MemoryGb} GB of memory. This PC has {Pc.MemoryGb} GB");
        if (needs.IntelGraphics && Pc.IntelGraphics is null) return new("Needs an Intel graphics chip");
        if (needs.IntelGraphicsOrAiChip && Pc.IntelGraphics is null && Pc.IntelAiChip is null) return new("Needs an Intel graphics or AI chip");
        if (needs.Camera && Pc.Cameras == 0) return new("Needs a camera");
        if (!IsHere(version) && Pc.FreeGb < needs.FreeGb) return new($"Needs {Gb(needs.FreeGb)} of free space. This PC has {Gb(Pc.FreeGb)}", OnlySpace: true);
        return new();
    }

    /// <summary>The best version of a part that this PC can run; null: none.</summary>
    public FeatureVersion? Best(Part part) => FeatureList.VersionsOf(part).FirstOrDefault(v => Of(v).Can);

    /// <summary>Why this PC can't have a part: what its least demanding version is missing. It can have it when that is nothing.</summary>
    public Verdict Of(Part part) => Best(part) is not null ? new() : Of(FeatureList.VersionsOf(part)[^1]);

    /// <summary>This PC, and what is on it.</summary>
    /// <param name="disk">Where the features are looked for.</param>
    public static async Task<PcCheck> OfThisPcAsync(PartsOnDisk? disk = null)
    {
        disk ??= new PartsOnDisk();
        return new PcCheck(await PcFacts.ReadAsync(disk.Models).ConfigureAwait(false), version => disk.PlacesOf(version).Count > 0);
    }

    /// <summary>The console's "check pc": says what this PC can run, and saves it when a file is named.</summary>
    /// <param name="file">Null or empty: it is only said.</param>
    public static async Task SayAsync(string? file, Action<string> print, PartsOnDisk? disk = null)
    {
        var report = (await OfThisPcAsync(disk).ConfigureAwait(false)).Report();
        print(string.Join('\n', report.TrimEnd().Split('\n').Select(line => "  " + line.TrimEnd())));
        if (file?.Trim().Trim('"') is not { Length: > 0 } path) return;
        try
        {
            await File.WriteAllTextAsync(path, report).ConfigureAwait(false);
            print($"  (saved: {path})");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            print($"  (not saved: {e.Message})");
        }
    }

    /// <summary>All of it as text, for a file: nothing in it says whose PC this is.</summary>
    public string Report()
    {
        var text = new StringBuilder();
        void Line(string name, string value) => text.AppendLine(CultureInfo.InvariantCulture, $"{name}: {value}");
        Line("Windows", $"{Pc.Windows}, build {Pc.Build.ToString(CultureInfo.InvariantCulture)}, {Pc.Architecture}");
        Line("Processor", Pc.Processor.Length > 0 ? Pc.Processor : "not known");
        Line("Graphics", Pc.Graphics.Count > 0 ? string.Join(", ", Pc.Graphics) : "none found");
        Line("AI chip", Pc.AiChip ?? "none");
        Line("Memory", $"{Pc.MemoryGb.ToString(CultureInfo.InvariantCulture)} GB");
        Line("Free space", Gb(Pc.FreeGb));
        Line("Microphones", Pc.Microphones.ToString(CultureInfo.InvariantCulture));
        Line("Cameras", Pc.Cameras.ToString(CultureInfo.InvariantCulture));
        text.AppendLine();
        foreach (var version in FeatureList.All) Line($"{version.Feature}, {version.Name}", $"{(Of(version).WhyNot is { } why ? why : "can run")}{(IsHere(version) ? " (on this PC)" : "")}");
        return text.ToString();
    }

    internal static string Gb(double gb) => gb >= 10 ? string.Create(CultureInfo.InvariantCulture, $"{gb:0} GB") : string.Create(CultureInfo.InvariantCulture, $"{gb:0.#} GB");
}
