namespace Assistant.Voice;

/// <summary>One file of a feature.</summary>
/// <param name="Name">Its path in the version's folder.</param>
public sealed record FeatureFile(string Name, long Bytes, string Sha256);

/// <summary>One version of a feature: a model with its files.</summary>
/// <param name="Id">As it is saved, and in the addresses.</param>
/// <param name="Feature">What the user knows it as.</param>
/// <param name="Name">The model and its size.</param>
/// <param name="Folder">Where its files are in the folder with the models.</param>
/// <param name="Files">All of them; empty: not known yet.</param>
public sealed record FeatureVersion(string Id, Part Part, string Feature, string Name, string Folder, Needs Needs, IReadOnlyList<FeatureFile> Files)
{
    public long Bytes => Files.Sum(f => f.Bytes);
}

/// <summary>The features with models of their own, their versions, and what each needs. The best version of a feature comes first.</summary>
public static class FeatureList
{
    public static FeatureVersion Talking { get; } = new("parakeet-v2-int8", Part.Talking, "Talking and typing", "Parakeet v2 int8", "sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8", new(MemoryGb: 8, FreeGb: 2), []);

    public static FeatureVersion LongerRequests { get; } = new("qwen3-4b-int8", Part.LongerRequests, "Longer requests", "Qwen3-4B int8", "OpenVINO/Qwen3-4B-int8-ov", new(MemoryGb: 32, FreeGb: 10, IntelGraphics: true), []);

    public static FeatureVersion LongerRequestsSmaller { get; } = new("qwen3-4b-int4", Part.LongerRequests, "Longer requests", "Qwen3-4B int4", "OpenVINO/Qwen3-4B-int4-ov", new(MemoryGb: 16, FreeGb: 6, IntelGraphics: true), []);

    public static FeatureVersion FaceAndHands { get; } = new("mediapipe", Part.FaceAndHands, "Face and hands", "MediaPipe", "vision", new(IntelGraphicsOrAiChip: true, Camera: true), []);

    public static IReadOnlyList<FeatureVersion> All { get; } = [Talking, LongerRequests, LongerRequestsSmaller, FaceAndHands];

    public static IReadOnlyList<FeatureVersion> VersionsOf(Part part) => [.. All.Where(v => v.Part == part)];
}
