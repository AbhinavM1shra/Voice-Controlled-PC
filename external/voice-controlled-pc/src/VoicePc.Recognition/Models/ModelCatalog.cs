using System.Security.Cryptography;

namespace VoicePc.Recognition.Models;

/// <summary>How a model is run.</summary>
public enum ModelKind
{
    /// <summary>NeMo offline transducer (RNN-T or TDT) through sherpa-onnx's OfflineRecognizer.</summary>
    NemoTransducer,

    /// <summary>NeMo cache-aware streaming transducer through sherpa-onnx's OnlineRecognizer.</summary>
    NemoStreamingTransducer,

    /// <summary>Moonshine's non-streaming tiny/base models as packaged by sherpa-onnx ("Moonshine v2" export).</summary>
    MoonshineV2,
}

/// <summary>One model file with its pinned size and SHA-256.</summary>
public sealed record ModelFile(string Name, long Size, string Sha256);

/// <summary>A model the PoC knows how to run, with where it comes from and what it may be used for.</summary>
public sealed record ModelSpec
{
    public required string Name { get; init; }

    /// <summary>Folder name under models/ (the archive's top-level folder).</summary>
    public required string Folder { get; init; }

    public required ModelKind Kind { get; init; }

    public required string Tokens { get; init; }

    public string? Encoder { get; init; }

    public string? Decoder { get; init; }

    public string? Joiner { get; init; }

    public required IReadOnlyList<ModelFile> Files { get; init; }

    /// <summary>Where scripts/get-models.* downloads it from.</summary>
    public required string Url { get; init; }

    public required string Licence { get; init; }
}

/// <summary>
/// The models Layer 3 uses, pinned by size and SHA-256 (scripts/get-models.* download and check
/// them; at start-up only sizes are checked, because hashing 650 MB takes seconds). Choices and
/// measurements are in docs/layers-3-4-decisions.md.
/// </summary>
public static class ModelCatalog
{
    /// <summary>
    /// Final pass: NVIDIA Parakeet TDT 0.6B v2 (CC-BY-4.0), int8 export by sherpa-onnx (package
    /// re-published 7 Nov 2026). Cased and punctuated English; FLEURS English WER 6.48% in the
    /// package's own evaluation; token timestamps, durations and log-probabilities.
    /// </summary>
    public static readonly ModelSpec ParakeetTdtV2Int8 = new()
    {
        Name = "parakeet-tdt-0.6b-v2-int8",
        Folder = "sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8",
        Kind = ModelKind.NemoTransducer,
        Encoder = "encoder.int8.onnx",
        Decoder = "decoder.int8.onnx",
        Joiner = "joiner.int8.onnx",
        Tokens = "tokens.txt",
        Files =
        [
            new("encoder.int8.onnx", 652282309, "92a10bd9c23936ea0566c29f963bc57c2a5df4261b6a8921c39abea66557ca8b"),
            new("decoder.int8.onnx", 7257753, "4d097bae3bac5c96018d5293ba39f1b657296102b142affda40378f38b020f41"),
            new("joiner.int8.onnx", 1739080, "77a29f3e5ac7d37074e0af465391b80f314015d5b97f0f90c6c7767f1d56f428"),
            new("tokens.txt", 9384, "ec182b70dd42113aff6c5372c75cac58c952443eb22322f57bbd7f53977d497d"),
        ],
        Url = "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8.tar.bz2",
        Licence = "CC-BY-4.0 (NVIDIA parakeet-tdt-0.6b-v2; attribution required)",
    };

    /// <summary>
    /// Live captions: NVIDIA's cache-aware streaming FastConformer hybrid large, 80 ms look-ahead
    /// (stt_en_fastconformer_hybrid_large_streaming_80ms), transducer branch as exported by sherpa-onnx.
    /// Lowercase without punctuation, which is fine for captions. Licence: the NGC model card puts it
    /// under the NGC Terms of Use, not CC-BY-4.0, so review those terms before anything ships; the
    /// captions are optional (<c>--live none</c>) and never become typed text.
    /// </summary>
    public static readonly ModelSpec FastConformerStreaming80ms = new()
    {
        Name = "fastconformer-streaming-80ms",
        Folder = "sherpa-onnx-nemo-streaming-fast-conformer-transducer-en-80ms",
        Kind = ModelKind.NemoStreamingTransducer,
        Encoder = "encoder.onnx",
        Decoder = "decoder.onnx",
        Joiner = "joiner.onnx",
        Tokens = "tokens.txt",
        Files =
        [
            new("encoder.onnx", 456772174, "672783b1e666cda4ba17c884ef08069e70e33cd2ff3f406cb2f143c8fe92068b"),
            new("decoder.onnx", 15753086, "5aab6e8567aa2450df70c7e3e63f017b3130541397beb05aa7c284b007226490"),
            new("joiner.onnx", 5584034, "a25199ddaced87069fa8017ec58056e46fbdf8b9869b847116b3ba2273c6f5b4"),
            new("tokens.txt", 11896, "618dc110fc2213886b52e063ff42329bbdf37a266ca7705184090fa5f39f3131"),
        ],
        Url = "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-nemo-streaming-fast-conformer-transducer-en-80ms.tar.bz2",
        Licence = "NGC Terms of Use (NVIDIA stt_en_fastconformer_hybrid_large_streaming_80ms; review before shipping)",
    };

    /// <summary>
    /// Moonshine base (MIT) as packaged by sherpa-onnx. Kept selectable for comparison only: in this
    /// build's tests it repeated words on short commands and returned no text for some 5–12 s passages.
    /// </summary>
    public static readonly ModelSpec MoonshineBaseEn = new()
    {
        Name = "moonshine-base-en",
        Folder = "sherpa-onnx-moonshine-base-en-quantized-2026-02-27",
        Kind = ModelKind.MoonshineV2,
        Encoder = "encoder_model.ort",
        Decoder = "decoder_model_merged.ort",
        Tokens = "tokens.txt",
        Files =
        [
            new("encoder_model.ort", 31326816, "7c66495948d0d08ec1af454cd4b5514862ae6511e94712a60e6d83eaec8dc8cf"),
            new("decoder_model_merged.ort", 109424400, "d9d7b333af34bc552580576ddcf248a1c6c839e0d3b43b09afb9376ed009899d"),
            new("tokens.txt", 549350, "2870d843e14c1e187bf1913a521562a63b53933814bd7f2145120468f494a049"),
        ],
        Url = "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-moonshine-base-en-quantized-2026-02-27.tar.bz2",
        Licence = "MIT (Moonshine AI English models)",
    };

    public static IReadOnlyList<ModelSpec> All { get; } = [ParakeetTdtV2Int8, FastConformerStreaming80ms, MoonshineBaseEn];

    /// <summary>Looks a model up by <see cref="ModelSpec.Name"/> or folder name.</summary>
    public static ModelSpec? Find(string name) => All.FirstOrDefault(m =>
        string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase) || string.Equals(m.Folder, name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>A model spec resolved to a folder on disk.</summary>
public sealed record ModelFiles(ModelSpec Spec, string Directory)
{
    public string Path(string file) => System.IO.Path.Combine(Directory, file);

    /// <summary>Finds <paramref name="spec"/> under <paramref name="modelsRoot"/> (models/&lt;folder&gt;), or null.</summary>
    public static ModelFiles? Locate(ModelSpec spec, string modelsRoot)
    {
        string dir = System.IO.Path.Combine(modelsRoot, spec.Folder);
        return System.IO.Directory.Exists(dir) ? new ModelFiles(spec, dir) : null;
    }

    /// <summary>
    /// Checks every file exists with its pinned size. sherpa-onnx ends the whole process when a model
    /// fails to load, so a missing or truncated download must be caught here first. Full SHA-256 checks
    /// run in scripts/get-models.* and with <see cref="VerifyHashes"/>.
    /// </summary>
    public void EnsurePresent()
    {
        foreach (var f in Spec.Files)
        {
            var info = new FileInfo(Path(f.Name));
            if (!info.Exists)
            {
                throw new FileNotFoundException(
                    $"{Spec.Name}: {info.FullName} is missing. Run scripts/get-models.ps1 (Windows) or scripts/get-models.sh.", info.FullName);
            }
            if (info.Length != f.Size)
            {
                throw new InvalidDataException(
                    $"{Spec.Name}: {info.FullName} is {info.Length} bytes, expected {f.Size} (incomplete download?). Re-run scripts/get-models.");
            }
        }
    }

    /// <summary>Full SHA-256 check of every file (slow for large models).</summary>
    public void VerifyHashes()
    {
        EnsurePresent();
        foreach (var f in Spec.Files)
        {
            using var stream = File.OpenRead(Path(f.Name));
            string actual = Convert.ToHexStringLower(SHA256.HashData(stream));
            if (!string.Equals(actual, f.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"{Spec.Name}: {f.Name} has SHA-256 {actual}, expected {f.Sha256}.");
            }
        }
    }
}
