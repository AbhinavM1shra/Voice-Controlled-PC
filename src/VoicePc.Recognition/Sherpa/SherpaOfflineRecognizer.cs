using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using SherpaOnnx;
using VoicePc.Recognition.Models;

namespace VoicePc.Recognition.Sherpa;

/// <summary>Settings for <see cref="SherpaOfflineRecognizer"/>.</summary>
public sealed record SherpaOfflineOptions
{
    /// <summary>The model files (see <see cref="ModelCatalog"/>).</summary>
    public required ModelFiles Model { get; init; }

    /// <summary>
    /// Decoder threads. sherpa-onnx's own measurements of Parakeet TDT v2 int8 use 2 threads; on a
    /// Core Ultra 7 four P-core threads cut short-command latency further.
    /// </summary>
    public int NumThreads { get; init; } = 4;

    /// <summary>
    /// Allow per-utterance hotwords. sherpa-onnx biases only transducers and only with modified beam
    /// search, which took about 40% longer than greedy search on Parakeet TDT v2 int8 here, and the
    /// decoding method is fixed when the model loads (a second copy of a 650 MB encoder is not worth
    /// it). So turn this on only when there is something to bias towards: a vocabulary file, the app
    /// index or Layer 6's screen names.
    /// </summary>
    public bool EnableHotwords { get; init; }

    /// <summary>Hotword boost per token (sherpa-onnx's default is 1.5).</summary>
    public float HotwordsScore { get; init; } = 1.5f;

    /// <summary>Beam width for modified beam search (sherpa-onnx's default is 4).</summary>
    public int MaxActivePaths { get; init; } = 4;

    /// <summary>
    /// How many decodes may run at the same time on the one loaded model; more wait their turn. 1: one
    /// at a time. The model's weights are shared, so a second decode needs no second copy of them.
    /// </summary>
    public int MaxParallel { get; init; } = 1;

    /// <summary>Let ONNX Runtime's worker threads spin (its default). Off: see <see cref="SherpaProvider"/>.</summary>
    public bool AllowSpinning { get; init; }
}

/// <summary>
/// A sherpa-onnx offline recogniser (Layer 3's final pass): Parakeet TDT 0.6B v2 by default, or any
/// sherpa-onnx offline transducer model. Exposes what the C# wrapper hides: per-utterance
/// hotwords and per-token timestamps, durations and log-probabilities (from the result JSON).
/// </summary>
/// <remarks>
/// <para>One native recogniser: greedy search, or modified beam search with per-stream hotwords when
/// <see cref="SherpaOfflineOptions.EnableHotwords"/> is set (sherpa-onnx supports hotwords only for
/// transducers and only with modified beam search). It may be called from several threads:
/// <see cref="SherpaOfflineOptions.MaxParallel"/> decodes run at once (one, unless set), the rest wait.</para>
/// <para>NeMo models need a <c>bpe.vocab</c> to turn hotword text into tokens; the published
/// Parakeet package has none, so one is rebuilt from tokens.txt (<see cref="BpeVocab"/>).</para>
/// </remarks>
public sealed class SherpaOfflineRecognizer : ISegmentRecognizer
{
    private readonly object creating = new();
    private readonly object disposing = new();
    private readonly SemaphoreSlim slots;
    private readonly SherpaOfflineOptions options;
    private IntPtr recognizer;
    private readonly bool hotwordsEnabled;

    public SherpaOfflineRecognizer(SherpaOfflineOptions options)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxParallel, 1);
        this.options = options;
        slots = new SemaphoreSlim(options.MaxParallel);
        options.Model.EnsurePresent();
        Name = options.Model.Spec.Name;
        if (options.EnableHotwords && options.Model.Spec.Kind == ModelKind.NemoTransducer)
        {
            string vocab = BpeVocab.EnsureFor(options.Model.Path(options.Model.Spec.Tokens));
            recognizer = Create("modified_beam_search", vocab);
            hotwordsEnabled = true;
        }
        else
        {
            recognizer = Create("greedy_search", bpeVocab: null);
        }
    }

    public string Name { get; }

    public bool SupportsHotwords => hotwordsEnabled;

    public RecognitionResult Recognize(float[] samples, IReadOnlyList<string>? hotwords = null)
    {
        string? hotwordText = hotwords is { Count: > 0 } && SupportsHotwords ? Hotwords.ToSherpaString(hotwords) : null;
        if (hotwordText is { Length: 0 })
        {
            hotwordText = null;
        }
        int silence = (int)(options.Model.Spec.SilenceAfter.TotalSeconds * 16000);
        if (silence > 0)
        {
            var longer = new float[samples.Length + silence];
            samples.CopyTo(longer, 0);
            samples = longer;
        }
        slots.Wait();
        try
        {
            ObjectDisposedException.ThrowIf(recognizer == IntPtr.Zero, this);
            var watch = Stopwatch.StartNew();
            IntPtr stream;
            lock (creating)
            {
                stream = hotwordText is null
                    ? SherpaNative.SherpaOnnxCreateOfflineStream(recognizer)
                    : SherpaNative.SherpaOnnxCreateOfflineStreamWithHotwords(recognizer, hotwordText);
            }
            try
            {
                SherpaNative.SherpaOnnxAcceptWaveformOffline(stream, 16000, samples, samples.Length);
                SherpaNative.SherpaOnnxDecodeOfflineStream(recognizer, stream);
                IntPtr json = SherpaNative.SherpaOnnxGetOfflineStreamResultAsJson(stream);
                try
                {
                    var result = ParseJson(Marshal.PtrToStringUTF8(json) ?? "{}");
                    return result with { DecodeTime = watch.Elapsed };
                }
                finally
                {
                    SherpaNative.SherpaOnnxDestroyOfflineStreamResultJson(json);
                }
            }
            finally
            {
                SherpaNative.SherpaOnnxDestroyOfflineStream(stream);
            }
        }
        finally
        {
            slots.Release();
        }
    }

    /// <summary>Waits for the decodes that are running, then frees the model; later calls throw.</summary>
    public void Dispose()
    {
        lock (disposing)
        {
            for (int i = 0; i < options.MaxParallel; i++)
            {
                slots.Wait();
            }
            try
            {
                if (recognizer != IntPtr.Zero)
                {
                    SherpaNative.SherpaOnnxDestroyOfflineRecognizer(recognizer);
                    recognizer = IntPtr.Zero;
                }
            }
            finally
            {
                slots.Release(options.MaxParallel);
            }
        }
    }

    private IntPtr Create(string decodingMethod, string? bpeVocab)
    {
        var spec = options.Model.Spec;
        var config = new OfflineRecognizerConfig();
        config.FeatConfig.SampleRate = 16000;
        config.ModelConfig.Tokens = options.Model.Path(spec.Tokens);
        config.ModelConfig.NumThreads = options.NumThreads;
        config.ModelConfig.Provider = SherpaProvider.Cpu(options.AllowSpinning);
        config.ModelConfig.Debug = 0;
        switch (spec.Kind)
        {
            case ModelKind.NemoTransducer:
                config.ModelConfig.Transducer.Encoder = options.Model.Path(spec.Encoder!);
                config.ModelConfig.Transducer.Decoder = options.Model.Path(spec.Decoder!);
                config.ModelConfig.Transducer.Joiner = options.Model.Path(spec.Joiner!);
                config.ModelConfig.ModelType = "nemo_transducer";
                break;
            default:
                throw new NotSupportedException($"{spec.Name} is not an offline model.");
        }
        config.DecodingMethod = decodingMethod;
        config.MaxActivePaths = options.MaxActivePaths;
        config.HotwordsScore = options.HotwordsScore;
        if (bpeVocab is not null)
        {
            config.ModelConfig.ModelingUnit = "bpe";
            config.ModelConfig.BpeVocab = bpeVocab;
        }
        IntPtr handle = SherpaNative.SherpaOnnxCreateOfflineRecognizer(ref config);
        if (handle == IntPtr.Zero)
        {
            throw new InvalidOperationException($"sherpa-onnx could not load {spec.Name} from {options.Model.Directory}.");
        }
        return handle;
    }

    /// <summary>Parses sherpa-onnx's offline result JSON (offline-stream.cc, AsJsonString).</summary>
    internal static RecognitionResult ParseJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string text = root.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
        var tokens = Strings(root, "tokens");
        var starts = Floats(root, "timestamps");
        var durations = Floats(root, "durations");
        var logProbs = Floats(root, "ys_log_probs");
        var list = new List<RecognizedToken>(tokens.Count);
        for (int i = 0; i < tokens.Count; i++)
        {
            list.Add(new RecognizedToken(
                DecodeByteToken(tokens[i]),
                i < starts.Count ? starts[i] : float.NaN,
                i < durations.Count ? durations[i] : null,
                i < logProbs.Count ? logProbs[i] : null));
        }
        return new RecognitionResult(text.Trim(), list, TimeSpan.Zero);
    }

    private static List<string> Strings(JsonElement root, string name)
    {
        var list = new List<string>();
        if (root.TryGetProperty(name, out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var e in arr.EnumerateArray())
            {
                list.Add(e.GetString() ?? "");
            }
        }
        return list;
    }

    private static List<float> Floats(JsonElement root, string name)
    {
        var list = new List<float>();
        if (root.TryGetProperty(name, out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var e in arr.EnumerateArray())
            {
                list.Add(e.ValueKind == JsonValueKind.Number ? e.GetSingle() : float.NaN);
            }
        }
        return list;
    }

    /// <summary>The JSON writes single non-ASCII bytes as "&lt;0xNN&gt;"; those cannot be rendered alone.</summary>
    private static string DecodeByteToken(string token) =>
        token.Length == 6 && token.StartsWith("<0x", StringComparison.Ordinal) && token.EndsWith('>') ? "" : token;
}

/// <summary>Formats hotword phrases for sherpa-onnx.</summary>
public static class Hotwords
{
    /// <summary>
    /// Most phrases passed to one decode (a bound on the context graph sherpa-onnx builds per
    /// utterance). Command mode needs about 380 phrases plus the installed apps; passing 404 instead
    /// of 300 cost no measurable decode time here (median 309–329 ms against 318–320 ms).
    /// </summary>
    public const int MaxPhrases = 1000;

    /// <summary>
    /// Cleans phrases and joins them with "/" (sherpa-onnx's separator for per-stream hotwords). A
    /// word starting with ':' would be read as a boost score and '/' as a separator, so both are
    /// removed; so is anything outside letters, digits and simple joiners, which English BPE
    /// vocabularies cannot spell anyway.
    /// </summary>
    public static string ToSherpaString(IEnumerable<string> phrases)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var sb = new StringBuilder();
        foreach (string raw in phrases)
        {
            string phrase = Clean(raw);
            if (phrase.Length == 0 || !seen.Add(phrase))
            {
                continue;
            }
            if (seen.Count > MaxPhrases)
            {
                break;
            }
            if (sb.Length > 0)
            {
                sb.Append('/');
            }
            sb.Append(phrase);
        }
        return sb.ToString();
    }

    /// <summary>Keeps letters, digits, apostrophes, hyphens, ampersands and inner dots; collapses spaces.</summary>
    public static string Clean(string phrase)
    {
        var sb = new StringBuilder(phrase.Length);
        foreach (char c in phrase.Normalize(NormalizationForm.FormC))
        {
            if (char.IsLetterOrDigit(c) || c is '\'' or '-' or '&' or '.' or '+')
            {
                sb.Append(c);
            }
            else if (sb.Length > 0 && sb[^1] != ' ')
            {
                sb.Append(' ');
            }
        }
        var words = sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.Trim('.', '-', '\''))
            .Where(w => w.Length > 0)
            .Take(8);
        return string.Join(' ', words);
    }
}
