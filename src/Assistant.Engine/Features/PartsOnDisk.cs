using Assistant.Speech.VoicePc;
using VoicePc.Recognition.Models;

namespace Assistant.Voice;

/// <summary>The parts of the app that have models of their own.</summary>
public enum Part
{
    /// <summary>Commands and dictation: the speech recogniser and the voice detector. The app needs it.</summary>
    Talking,

    /// <summary>The language model and the program that runs it.</summary>
    LongerRequests,

    /// <summary>The camera's models.</summary>
    FaceAndHands,
}

/// <summary>Where each part's files are on this PC, and how large they are. It only reads.</summary>
/// <param name="folders">The folders that can have models. The first one that has a part is where it is taken from.</param>
/// <param name="languageModels">Where else a language model can be; null: the user's folder ovms-models, as scripts/ovms-gpu.ps1 has it.</param>
/// <param name="server">The model server's own folder; null: as that script has it.</param>
public sealed class PartsOnDisk(IReadOnlyList<string> folders, string? languageModels = null, string? server = null)
{
    /// <param name="models">The folder "models"; null: where the engine finds it.</param>
    public PartsOnDisk(string? models = null, string? languageModels = null, string? server = null) : this([ModelsFolder.Resolve(models)], languageModels, server)
    {
    }

    /// <summary>The language models that scripts/ovms-gpu.ps1 starts, the one it takes first before the others.</summary>
    private static readonly string[] LanguageModels = ["Qwen3.5-4B-int4-ov", "Qwen3-4B-int8-ov", "Qwen3-4B-int4-ov"];

    /// <summary>The folder with the models, where a download goes, too.</summary>
    public string Models => folders[0];

    /// <summary>The folder with the speech recogniser and the voice detector; null: they are not on this PC.</summary>
    public string? SpeechFolder => folders.FirstOrDefault(f => ModelFiles.Locate(ModelCatalog.ParakeetTdtV2Int8, f) is not null && File.Exists(Path.Combine(f, "silero_vad.onnx")));

    /// <summary>The folder with the camera's models; null: they are not on this PC.</summary>
    public string? CameraFolder => folders.Select(f => Path.Combine(f, "vision")).FirstOrDefault(f => File.Exists(Path.Combine(f, "face_detector.tflite")));

    private static string Home(string folder) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), folder);

    /// <summary>The files and folders a part is made of; empty when it is not on this PC.</summary>
    public IReadOnlyList<string> PlacesOf(Part part)
    {
        switch (part)
        {
            case Part.Talking:
                return SpeechFolder is { } speech ? [ModelFiles.Locate(ModelCatalog.ParakeetTdtV2Int8, speech)!.Directory, Path.Combine(speech, "silero_vad.onnx")] : [];
            case Part.LongerRequests:
                if (LanguageModel is not { } model) return [];
                var program = server ?? Home("ovms");
                return Directory.Exists(program) ? [model, program] : [model];
            default:
                return CameraFolder is { } camera ? [camera] : [];
        }
    }

    /// <summary>The same for one version of a part: with another version of it on this PC it is empty.</summary>
    public IReadOnlyList<string> PlacesOf(FeatureVersion version) =>
        version.Part != Part.LongerRequests || LanguageModel is { } model && version.Files[0].Name.Split('/')[1].Equals(Path.GetFileName(model), StringComparison.OrdinalIgnoreCase) ? PlacesOf(version.Part) : [];

    /// <summary>The folder of the language model that runs; null: there is none.</summary>
    public string? LanguageModel => ((string[])[.. folders, languageModels ?? Home("ovms-models")])
        .SelectMany(where => LanguageModels.Select(name => Path.Combine(where, "OpenVINO", name)))
        .FirstOrDefault(folder => File.Exists(Path.Combine(folder, "graph.pbtxt")));

    /// <summary>How many bytes a part takes; null: it is not on this PC. This reads folders, so not on a window's thread.</summary>
    public long? SizeOf(Part part)
    {
        var places = PlacesOf(part);
        return places.Count == 0 ? null : SizeOf(places);
    }

    public long SizeOf(IReadOnlyList<string> places) => places.Sum(Size);

    private static long Size(string place)
    {
        try
        {
            if (File.Exists(place)) return new FileInfo(place).Length;
            return new DirectoryInfo(place).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true }).Sum(f => f.Length);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return 0; // it went away while it was looked at
        }
    }
}
