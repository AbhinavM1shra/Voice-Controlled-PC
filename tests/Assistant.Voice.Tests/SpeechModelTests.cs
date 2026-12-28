using Assistant.Speech.VoicePc;
using Assistant.Understand;
using Assistant.Understand.Config;
using VoicePc.Recognition.Models;

namespace Assistant.Voice.Tests;

/// <summary>28 Dec 2026: which recogniser is used (understand.yaml speech.model), and what happens when it is not on this PC.</summary>
public sealed class SpeechModelTests : IDisposable
{
    private static readonly ModelSpec V2 = ModelCatalog.ParakeetTdtV2Int8, Unified = ModelCatalog.ParakeetUnifiedInt8;
    private readonly string _models = Directory.CreateTempSubdirectory("assistant-speech-model-").FullName;
    private readonly List<string> _notes = [];

    public void Dispose() => Directory.Delete(_models, recursive: true);

    /// <summary>Files of the right size, with nothing written into them.</summary>
    private void Put(ModelSpec spec, string? without = null, string? cut = null)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_models, spec.Folder)).FullName;
        foreach (var file in spec.Files.Where(f => f.Name != without))
        {
            var path = Path.Combine(folder, file.Name);
            using var stream = File.Create(path);
            stream.SetLength(file.Name == cut ? file.Size - 1 : file.Size);
        }
    }

    private ModelSpec Chosen(string? model) => VoicePcSpeechSource.Chosen(new VoicePcOptions { Model = model ?? new VoicePcOptions().Model, VerifyModels = false }, _models, _notes).Spec;

    [Fact]
    public void The_app_asks_for_parakeet_unified_and_a_file_without_the_line_for_the_v2()
    {
        Assert.Equal(Unified.Name, UnderstandData.Load().Config.Speech.Model);
        var yaml = File.ReadAllText(Path.Combine(UnderstandData.DefaultDirectory, "understand.yaml"));
        Assert.Null(ConfigLoader.Parse(yaml.Replace($"  model: {Unified.Name}", "", StringComparison.Ordinal)).Speech.Model);
        Assert.Equal(V2.Name, new VoicePcOptions().Model);
        Assert.Equal(V2.Name, VoiceOptions.Parse(["--speech-model", V2.Name]).SpeechModel);
        Assert.Null(VoiceOptions.Parse([]).SpeechModel);
    }

    [Fact]
    public void The_model_that_is_asked_for_is_used_when_it_is_whole()
    {
        Put(V2);
        Put(Unified);
        Assert.Same(Unified, Chosen(Unified.Name));
        Assert.Same(V2, Chosen(V2.Name));
        Assert.Same(V2, Chosen(null));
        Assert.Empty(_notes);
    }

    [Theory]
    [InlineData(false, null, null)]
    [InlineData(true, "encoder.int8.weights", null)]
    [InlineData(true, null, "encoder.int8.weights")] // a download that broke off: sherpa-onnx would end the whole app
    public void Without_it_or_with_a_part_of_it_the_v2_is_used_and_the_notes_say_so(bool folder, string? without, string? cut)
    {
        Put(V2);
        if (folder) Put(Unified, without, cut);
        Assert.Same(V2, Chosen(Unified.Name));
        Assert.Contains(Unified.Name, Assert.Single(_notes));
        Assert.Contains(V2.Name, _notes[0]);
    }

    [Fact]
    public void A_name_that_is_no_recogniser_is_an_error_and_so_is_a_pc_without_any()
    {
        Put(Unified, without: "tokens.txt");
        Assert.Contains(Unified.Name, Assert.Throws<ArgumentException>(() => Chosen("parakeet-ultra")).Message);
        Assert.Throws<ArgumentException>(() => Chosen(ModelCatalog.FastConformerStreaming80ms.Name));
        Assert.Throws<FileNotFoundException>(() => Chosen(Unified.Name));
    }

    [Fact]
    public void Only_parakeet_unified_gets_silence_and_makes_yeah_of_noise()
    {
        Assert.All(ModelCatalog.All, m => Assert.Equal(m == Unified, m.HearsYeahInNoise));
        Assert.All(ModelCatalog.All, m => Assert.Equal(m == Unified ? 500 : 0, m.SilenceAfter.TotalMilliseconds));
    }
}
